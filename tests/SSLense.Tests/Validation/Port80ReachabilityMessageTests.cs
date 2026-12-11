using System.Net.Sockets;
using SSLense.Core.Validation;
using Xunit;

namespace SSLense.Tests.Validation;

/// <summary>A timeout, an unknown name and a refused connection need different fixes, so each says which it was.</summary>
public sealed class Port80ReachabilityMessageTests
{
    private const string Otherwise = "Check DNS or tunnel routing and the HTTP Host header.";

    [Fact]
    public void Timeout_SaysItTimedOutTwice_AndMentionsASlowStart()
    {
        var message = PreflightService.UnreachableMessage(new TaskCanceledException("timed out"), retried: true, Otherwise);

        Assert.StartsWith("Could not reach the host on port 80: it did not answer within 10 seconds, twice.", message, StringComparison.Ordinal);
        Assert.Contains("starts slowly after being idle", message, StringComparison.Ordinal);
        Assert.EndsWith(Otherwise, message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownName_PointsAtDns()
    {
        var failure = new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.");

        Assert.Equal(
            "Could not reach the host on port 80: its name could not be resolved. Check its DNS record.",
            PreflightService.UnreachableMessage(failure, retried: true, Otherwise));
    }

    [Fact]
    public void RefusedConnection_PointsAtTheFirewall()
    {
        var failure = new HttpRequestException(
            HttpRequestError.ConnectionError,
            "No connection could be made because the target machine actively refused it.",
            new SocketException((int)SocketError.ConnectionRefused));

        Assert.Contains("the connection was refused", PreflightService.UnreachableMessage(failure, retried: true, Otherwise), StringComparison.Ordinal);
    }

    [Fact]
    public void AnythingElse_KeepsTheReason()
    {
        var failure = new HttpRequestException("The SSL connection could not be established.");

        Assert.Equal(
            $"Could not reach the host on port 80 (The SSL connection could not be established). {Otherwise}",
            PreflightService.UnreachableMessage(failure, retried: true, Otherwise));
    }
}
