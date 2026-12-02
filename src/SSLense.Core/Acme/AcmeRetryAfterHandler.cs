using System.Net;
using System.Text.Json;
using Certes;
using Certes.Acme;

namespace SSLense.Core.Acme;

/// <summary>
/// Reads Retry-After from the requests a CA refuses: rate limits (RFC 8555, section 6.6) and 503. Certes' errors do not
/// carry it, so the refusal is thrown from here, as the kind of exception Certes would throw.
/// </summary>
internal sealed class AcmeRetryAfterHandler(HttpMessageHandler inner, Func<DateTimeOffset>? now = null) : DelegatingHandler(inner)
{
    /// <summary>Added to the time the CA gave, so a difference between clocks does not make SSLense early.</summary>
    internal static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);

    /// <summary>The longest wait taken from a header, so a mistaken one cannot stop renewals for good.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromDays(7);

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var (type, detail) = await ReadProblemAsync(response, cancellationToken).ConfigureAwait(false);
        var rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests ||
            string.Equals(type, AcmeRateLimitedException.ProblemType, StringComparison.OrdinalIgnoreCase);
        var retryAt = RetryAt(response);
        if (!rateLimited && (response.StatusCode != HttpStatusCode.ServiceUnavailable || retryAt is null))
        {
            return response;
        }

        var error = new AcmeError
        {
            Type = rateLimited ? AcmeRateLimitedException.ProblemType : type,
            Detail = detail ?? (rateLimited ? "Too many requests." : "The service is not available.")
        };
        response.Dispose();
        throw new AcmeRefusedException(error, retryAt);
    }

    private DateTimeOffset? RetryAt(HttpResponseMessage response)
    {
        var now = _now();
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            // Measured on the CA's clock when it sent one.
            { Date: { } date } => date - (response.Headers.Date ?? now),
            _ => TimeSpan.Zero
        };
        return wait <= TimeSpan.Zero ? null : now + (wait > Longest ? Longest : wait) + Margin;
    }

    private static async Task<(string? Type, string? Detail)> ReadProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            return (null, null);
        }

        try
        {
            // Buffered by the content, so Certes can still read it.
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return (Text(problem, "type"), Text(problem, "detail"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? Text(JsonDocument problem, string name) =>
        problem.RootElement.ValueKind == JsonValueKind.Object &&
        problem.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>A refused request, with the time the CA said it may be made again.</summary>
internal sealed class AcmeRefusedException(AcmeError error, DateTimeOffset? retryAt)
    : AcmeRequestException("The certificate authority refused the request for now.", error)
{
    public DateTimeOffset? RetryAt { get; } = retryAt;
}
