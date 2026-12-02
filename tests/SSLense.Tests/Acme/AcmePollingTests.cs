using System.Net;
using System.Text;
using Moq;
using SSLense.Core;
using SSLense.Core.Acme;
using SSLense.Core.Errors;
using Xunit;

namespace SSLense.Tests.Acme;

/// <summary>
/// How SSLense waits for a CA: it never asks sooner than Retry-After, and every request names SSLense. The CA here is a
/// minimal ACME server behind the HTTP client, through the real Certes library; waiting moves a clock instead of sleeping.
/// </summary>
public sealed class AcmePollingTests
{
    private static readonly CertificateAuthority Authority =
        CertificateAuthorities.LetsEncryptStaging with { DirectoryUri = new Uri("https://ca.test/dir") };

    private readonly List<TimeSpan> _waits = [];
    private DateTimeOffset _now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Validation_WaitsAsLongAsTheCaAsks()
    {
        await ValidateAsync(new Ca { PendingAnswers = 2, AuthorizationRetryAfter = "7" });

        Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7)], _waits);
    }

    [Fact]
    public async Task ARetryAfterGivenAsADate_IsHonoredToo()
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(60).ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        await ValidateAsync(new Ca { PendingAnswers = 1, AuthorizationRetryAfter = at });

        Assert.InRange(Assert.Single(_waits).TotalSeconds, 45, 61);
    }

    [Fact]
    public async Task Validation_WithoutRetryAfter_AsksEveryThreeSecondsForTwoMinutes()
    {
        await Assert.ThrowsAsync<TimeoutException>(() => ValidateAsync(new Ca { PendingAnswers = int.MaxValue }));

        Assert.All(_waits, wait => Assert.Equal(TimeSpan.FromSeconds(3), wait));
        Assert.Equal(TimeSpan.FromMinutes(2), _waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait));
    }

    [Fact]
    public async Task Validation_WaitsPastItsOwnTimeoutOnce_WhenTheCaAsks()
    {
        await ValidateAsync(new Ca { PendingAnswers = 1, AuthorizationRetryAfter = "180" });

        Assert.Equal([TimeSpan.FromMinutes(3)], _waits);
    }

    [Fact]
    public async Task Validation_GivesUpRatherThanAskEarly_WhenTheCaAsksForTooLong()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ValidateAsync(new Ca { PendingAnswers = int.MaxValue, AuthorizationRetryAfter = "3600" }));

        Assert.Empty(_waits);
    }

    [Fact]
    public async Task ARepeatedRetryAfter_ExtendsTheTimeoutByAtMostOneWait()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ValidateAsync(new Ca { PendingAnswers = int.MaxValue, AuthorizationRetryAfter = "50" }));

        Assert.Equal(3, _waits.Count);
    }

    [Fact]
    public async Task Finalizing_WaitsAsLongAsTheCaAsks()
    {
        var session = await CreateOrderAsync(new Ca { ProcessingAnswers = 2, OrderRetryAfter = "5" });

        // This CA has no certificate to give: the order ends invalid, which is enough to see the waits.
        await Assert.ThrowsAsync<SslenseException>(() => session.FinalizeWithRequestAsync([1], CancellationToken.None));

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)], _waits);
    }

    [Fact]
    public async Task Cancelling_StopsTheWait()
    {
        using var cancellation = new CancellationTokenSource();
        var session = await CreateOrderAsync(
            new Ca { PendingAnswers = int.MaxValue },
            (_, token) =>
            {
                cancellation.Cancel();
                return Task.Delay(Timeout.Infinite, token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.ValidateAsync(session.Challenges[0], cancellation.Token));
    }

    [Fact]
    public async Task EveryRequest_NamesSslenseFirst_ThenCertes()
    {
        var ca = new Ca();

        await ValidateAsync(ca);

        Assert.NotEmpty(ca.UserAgents);
        Assert.All(ca.UserAgents, agent =>
        {
            Assert.StartsWith("SSLense/", agent, StringComparison.Ordinal);
            Assert.Contains("Certes/", agent, StringComparison.Ordinal);
        });
    }

    private async Task ValidateAsync(Ca ca)
    {
        var session = await CreateOrderAsync(ca);
        await session.ValidateAsync(session.Challenges[0], CancellationToken.None);
    }

    private Task<IAcmeOrderSession> CreateOrderAsync(Ca ca, Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new CertesAcmeProtocolClient(
                Mock.Of<IAcmeAccountStore>(),
                Mock.Of<ISecretProtector>(),
                new HttpClient(new AcmeUserAgentHandler(ca)),
                () => _now,
                delay ?? ((wait, _) =>
                {
                    _waits.Add(wait);
                    _now += wait;
                    return Task.CompletedTask;
                }))
            .CreateOrderAsync("ops@example.com", ["shop.example.com"], Authority, CancellationToken.None);

    private sealed class Ca : HttpMessageHandler
    {
        private const string Challenge = """{"type":"http-01","url":"https://ca.test/challenge","token":"abc","status":"pending"}""";

        private int _nonce;
        private bool _validating;
        private bool _finalizing;

        public int PendingAnswers { get; set; }

        public int ProcessingAnswers { get; set; }

        public string? AuthorizationRetryAfter { get; init; }

        public string? OrderRetryAfter { get; init; }

        public List<string> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UserAgents.Add(request.Headers.UserAgent.ToString());
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            response.Headers.Add("Replay-Nonce", $"nonce-{_nonce++}");
            var body = Answer(request.RequestUri!.AbsolutePath, response);
            response.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return Task.FromResult(response);
        }

        private string Answer(string path, HttpResponseMessage response)
        {
            switch (path)
            {
                case "/dir":
                    return """{"newNonce":"https://ca.test/nonce","newAccount":"https://ca.test/account","newOrder":"https://ca.test/new-order","revokeCert":"https://ca.test/revoke","keyChange":"https://ca.test/key"}""";
                case "/account":
                    return Created(response, "https://ca.test/account/1", """{"status":"valid"}""");
                case "/new-order":
                    return Created(response, "https://ca.test/order", Order("pending"));
                case "/challenge":
                    _validating = true;
                    return Challenge;
                case "/authz":
                    var pending = !_validating || PendingAnswers > 0;
                    if (_validating && PendingAnswers > 0)
                    {
                        PendingAnswers--;
                        Retry(response, AuthorizationRetryAfter);
                    }

                    return $$"""{"status":"{{(pending ? "pending" : "valid")}}","identifier":{"type":"dns","value":"shop.example.com"},"challenges":[{{Challenge}}]}""";
                case "/finalize":
                case "/order":
                    _finalizing |= path == "/finalize";
                    if (!_finalizing || ProcessingAnswers == 0)
                    {
                        return Order(_finalizing ? "invalid" : "pending");
                    }

                    ProcessingAnswers--;
                    Retry(response, OrderRetryAfter);
                    return Order("processing");
                default:
                    return "{}";
            }
        }

        private static string Created(HttpResponseMessage response, string location, string body)
        {
            response.StatusCode = HttpStatusCode.Created;
            response.Headers.Location = new Uri(location);
            return body;
        }

        private static void Retry(HttpResponseMessage response, string? seconds)
        {
            if (seconds is not null)
            {
                response.Headers.Add("Retry-After", seconds);
            }
        }

        private static string Order(string status) =>
            $$"""{"status":"{{status}}","identifiers":[{"type":"dns","value":"shop.example.com"}],"authorizations":["https://ca.test/authz"],"finalize":"https://ca.test/finalize"}""";
    }
}
