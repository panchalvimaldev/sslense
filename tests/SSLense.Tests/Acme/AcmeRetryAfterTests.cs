using System.Globalization;
using System.Net;
using System.Text;
using Certes;
using Moq;
using SSLense.Core;
using SSLense.Core.Acme;
using Xunit;

namespace SSLense.Tests.Acme;

/// <summary>When a CA refuses a request for now, SSLense takes the time to ask again from Retry-After (RFC 8555, section 6.6).</summary>
public sealed class AcmeRetryAfterTests
{
    private const string RateLimited = """{"type":"urn:ietf:params:acme:error:rateLimited","detail":"too many certificates"}""";

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static readonly CertificateAuthority Authority =
        CertificateAuthorities.LetsEncryptStaging with { DirectoryUri = new Uri("https://ca.test/dir") };

    [Theory]
    [InlineData("1200", 1200)]
    [InlineData("122400", 122400)]
    [InlineData("99999999", 7 * 24 * 3600)]
    public async Task ARateLimit_GivesTheTimeTheCaAsksFor_UpToAWeek(string header, int seconds)
    {
        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(() => OrderAsync(new Ca(HttpStatusCode.TooManyRequests, RateLimited, header)));

        Assert.Equal(Now.AddSeconds(seconds) + AcmeRetryAfterHandler.Margin, exception.RetryAt);
        Assert.Contains("too many certificates It can be asked again after", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADate_IsMeasuredOnTheCasClock()
    {
        var ca = new Ca(HttpStatusCode.TooManyRequests, RateLimited, Http(Now.AddHours(5))) { Date = Now.AddHours(3) };

        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(() => OrderAsync(ca));

        Assert.Equal(Now.AddHours(2) + AcmeRetryAfterHandler.Margin, exception.RetryAt);
    }

    [Fact]
    public async Task ADate_WithoutTheCasClock_IsMeasuredOnThisOne()
    {
        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(
            () => OrderAsync(new Ca(HttpStatusCode.TooManyRequests, RateLimited, Http(Now.AddHours(5)))));

        Assert.Equal(Now.AddHours(5) + AcmeRetryAfterHandler.Margin, exception.RetryAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("soon")]
    [InlineData("Wed, 02 Dec 2026 11:00:00 GMT")]
    public async Task WithoutAUsableTime_ThereIsNone(string? header)
    {
        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(() => OrderAsync(new Ca(HttpStatusCode.TooManyRequests, RateLimited, header)));

        Assert.Null(exception.RetryAt);
        Assert.Contains("for a day", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheProblemType_MakesARateLimit_WhateverTheStatus()
    {
        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(
            () => OrderAsync(new Ca(HttpStatusCode.ServiceUnavailable, RateLimited, "60")));

        Assert.NotNull(exception.RetryAt);
    }

    [Theory]
    [InlineData("<html>down for maintenance</html>", "text/html")]
    [InlineData("not json", "application/problem+json")]
    [InlineData("", "text/plain")]
    public async Task A503_WithATime_IsABusyServer(string body, string mediaType)
    {
        var exception = await Assert.ThrowsAsync<AcmeServerBusyException>(
            () => OrderAsync(new Ca(HttpStatusCode.ServiceUnavailable, body, "600") { MediaType = mediaType }));

        Assert.Equal(Now.AddMinutes(10) + AcmeRetryAfterHandler.Margin, exception.RetryAt);
        Assert.StartsWith("SSL2032", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A429_WithoutAProblem_IsARateLimit()
    {
        var exception = await Assert.ThrowsAsync<AcmeRateLimitedException>(
            () => OrderAsync(new Ca(HttpStatusCode.TooManyRequests, "<html></html>", "600") { MediaType = "text/html" }));

        Assert.NotNull(exception.RetryAt);
    }

    [Fact]
    public async Task OtherErrors_StayAsTheyWere()
    {
        var exception = await Assert.ThrowsAnyAsync<AcmeRequestException>(() => OrderAsync(new Ca(
            HttpStatusCode.Forbidden, """{"type":"urn:ietf:params:acme:error:unauthorized","detail":"no"}""", "600")));

        Assert.IsNotType<AcmeRefusedException>(exception);
        Assert.Equal("no", exception.Error.Detail);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, RateLimited, 1)]
    [InlineData(HttpStatusCode.Conflict, """{"type":"urn:ietf:params:acme:error:alreadyReplaced","detail":"replaced"}""", 2)]
    public async Task ARefusedRenewal_IsOrderedAgainWithoutReplaces_OnlyWhenThatCouldHelp(HttpStatusCode status, string body, int orders)
    {
        var ca = new Ca(status, body, "600");

        await Assert.ThrowsAnyAsync<Exception>(() => OrderAsync(ca, new AcmeOrderOptions { Replaces = "abc.def" }));

        Assert.Equal(orders, ca.Orders);
    }

    private static string Http(DateTimeOffset at) => at.ToString("R", CultureInfo.InvariantCulture);

    private static Task<IAcmeOrderSession> OrderAsync(Ca ca, AcmeOrderOptions? options = null) =>
        new CertesAcmeProtocolClient(
                Mock.Of<IAcmeAccountStore>(),
                Mock.Of<ISecretProtector>(),
                new HttpClient(new AcmeRetryAfterHandler(new AcmeUserAgentHandler(ca), () => Now)))
            .CreateOrderAsync("ops@example.com", ["shop.example.com"], Authority, options ?? AcmeOrderOptions.Default, CancellationToken.None);

    /// <summary>A CA that refuses every order.</summary>
    private sealed class Ca(HttpStatusCode status, string body, string? retryAfter) : HttpMessageHandler
    {
        public string MediaType { get; init; } = "application/problem+json";

        public DateTimeOffset? Date { get; init; }

        public int Orders { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            response.Headers.Add("Replay-Nonce", "nonce");
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/dir":
                    response.Content = Json("""{"newNonce":"https://ca.test/nonce","newAccount":"https://ca.test/account","newOrder":"https://ca.test/new-order","revokeCert":"https://ca.test/revoke","keyChange":"https://ca.test/key","renewalInfo":"https://ca.test/ari"}""");
                    break;
                case "/account":
                    response.StatusCode = HttpStatusCode.Created;
                    response.Headers.Location = new Uri("https://ca.test/account/1");
                    response.Content = Json("""{"status":"valid"}""");
                    break;
                case "/new-order":
                    Orders++;
                    response.StatusCode = status;
                    response.Headers.Date = Date;
                    response.Content = new StringContent(body, Encoding.UTF8, MediaType);
                    if (retryAfter is not null)
                    {
                        response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
                    }

                    break;
                default:
                    response.Content = Json("{}");
                    break;
            }

            return Task.FromResult(response);
        }

        private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
    }
}
