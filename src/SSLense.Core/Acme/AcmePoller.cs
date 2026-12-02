namespace SSLense.Core.Acme;

/// <summary>
/// Paces the requests that wait for a CA to validate or issue. When the CA says when to ask again (Retry-After, RFC 8555,
/// sections 7.4 and 7.5.1), SSLense never asks sooner; otherwise it waits <paramref name="pause"/>. It gives up after
/// <paramref name="patience"/>, or after one last wait the CA asked for that started within it, and never waits past
/// <paramref name="limit"/>: a server that asks for longer is left alone rather than asked early.
/// </summary>
internal sealed class AcmePoller(
    TimeSpan pause,
    TimeSpan patience,
    TimeSpan limit,
    Func<DateTimeOffset> now,
    Func<TimeSpan, CancellationToken, Task> delay)
{
    private readonly DateTimeOffset _started = now();

    /// <param name="retryAfterSeconds">The CA's Retry-After, or 0 when its answer had none.</param>
    /// <returns>Whether to ask again, after waiting; false, without waiting, when it is time to give up.</returns>
    public async Task<bool> WaitAsync(int retryAfterSeconds, CancellationToken cancellationToken)
    {
        var elapsed = now() - _started;
        var asked = retryAfterSeconds > 0;
        var wait = asked ? TimeSpan.FromSeconds(retryAfterSeconds) : pause;
        if (elapsed >= patience || elapsed + wait > (asked ? limit : patience))
        {
            return false;
        }

        await delay(wait, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
