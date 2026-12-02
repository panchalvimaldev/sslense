namespace SSLense.Core.Acme;

/// <summary>
/// Names SSLense in front of Certes in the User-Agent of every ACME request, as RFC 8555, section 6.1, asks, so a CA can
/// tell which client is talking to it. Certes sets its own User-Agent on each request, so the HTTP client's default headers
/// cannot do this.
/// </summary>
internal sealed class AcmeUserAgentHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var library = request.Headers.UserAgent.Where(value => !value.Equals(AcmeHttp.UserAgent)).ToArray();
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(AcmeHttp.UserAgent);
        foreach (var value in library)
        {
            request.Headers.UserAgent.Add(value);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
