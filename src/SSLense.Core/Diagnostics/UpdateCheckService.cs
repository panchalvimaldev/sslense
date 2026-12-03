using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using SSLense.Core.Config;

namespace SSLense.Core.Diagnostics;

/// <summary>A newer SSLense release than the one running.</summary>
public sealed record UpdateInfo(string CurrentVersion, string LatestVersion, Uri ReleaseUrl, bool IsPrerelease);

/// <summary>
/// What a check found: a newer release, nothing newer (both null), or that nobody could be asked
/// (<paramref name="Problem"/>), so "could not check" is never shown as "nothing newer".
/// </summary>
public sealed record UpdateCheckResult(UpdateInfo? Update, string? Problem = null);

/// <summary>
/// Tells the administrator when a newer SSLense is published (docs/design/version-notice.md). It reads the project's
/// releases on GitHub, or the newest version from the documentation site when GitHub cannot be asked; it never downloads
/// or installs anything, and can be turned off in Settings.
/// </summary>
public interface IUpdateCheckService
{
    /// <summary>The newer release, or null when this one is current, the check is off, or nobody could be asked.</summary>
    Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>The same check, saying why when nobody could be asked. With the check off, nothing is asked and nothing is found.</summary>
    Task<UpdateCheckResult> CheckWithReasonAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether the check is on (Settings › General), so "nothing newer" can be told apart from "not checked".</summary>
    Task<bool> IsOnAsync(CancellationToken cancellationToken = default);

    /// <summary>The version running, such as 0.24.0.</summary>
    string CurrentVersion { get; }
}

internal sealed class UpdateCheckService : IUpdateCheckService, IDisposable
{
    internal const string ReleasesUrl = "https://api.github.com/repos/panchalvimaldev/sslense/releases?per_page=20";

    /// <summary>
    /// GitHub's web address for the newest full release, which redirects to its tag. It is not subject to the API's limit of
    /// 60 requests an hour for each address, which is soon used up behind a VPN, proxy or company network that many share.
    /// </summary>
    internal const string LatestReleaseUrl = "https://github.com/panchalvimaldev/sslense/releases/latest";

    /// <summary>
    /// The newest full release, kept with the documentation (docs-site/public). GitHub's certificate needs a root that some
    /// servers do not have, because they cannot download roots from Microsoft; this site's is from Let's Encrypt, whose root
    /// a server that renews with Let's Encrypt already has.
    /// </summary>
    internal const string DocsVersionUrl = "https://docs.sslense.com/latest-version.json";

    private const string ReleaseTagUrl = "https://github.com/panchalvimaldev/sslense/releases/tag/v";

    /// <summary>The chain errors of a root Windows does not have or trust, as .NET names them in its messages.</summary>
    private static readonly string[] UntrustedChain = [nameof(X509ChainStatusFlags.PartialChain), nameof(X509ChainStatusFlags.UntrustedRoot)];

    private readonly IConfigStore _configStore;
    private readonly HttpClient _httpClient;
    private readonly string? _currentOverride;

    public UpdateCheckService(IConfigStore configStore)
        : this(configStore, new HttpClientHandler(), null)
    {
    }

    internal UpdateCheckService(IConfigStore configStore, HttpMessageHandler handler, string? currentVersion)
    {
        _configStore = configStore;
        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        _currentOverride = currentVersion;
    }

    public string CurrentVersion => _currentOverride ??
        (typeof(UpdateCheckService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+')[0];

    public async Task<bool> IsOnAsync(CancellationToken cancellationToken = default) =>
        (await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false)).CheckForUpdates;

    public async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken = default) =>
        (await CheckWithReasonAsync(cancellationToken).ConfigureAwait(false)).Update;

    public async Task<UpdateCheckResult> CheckWithReasonAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsOnAsync(cancellationToken).ConfigureAwait(false))
        {
            return new UpdateCheckResult(null);
        }

        var current = Parse(CurrentVersion);
        var (fromApi, apiProblem) = await AskApiAsync(current, cancellationToken).ConfigureAwait(false);
        if (apiProblem is null)
        {
            return new UpdateCheckResult(fromApi);
        }

        // Only a notice: when one cannot answer, the next may, and if none can, say so rather than "nothing newer". It
        // never gets in the way of anything else.
        var (fromPage, pageProblem) = await AskReleasePageAsync(current, cancellationToken).ConfigureAwait(false);
        if (pageProblem is null)
        {
            return new UpdateCheckResult(fromPage);
        }

        var (fromDocs, docsProblem) = await AskDocsAsync(current, cancellationToken).ConfigureAwait(false);
        if (docsProblem is null)
        {
            return new UpdateCheckResult(fromDocs);
        }

        var problem = $"{apiProblem} The release page could not be read either: {pageProblem} Nor could docs.sslense.com: {docsProblem}";
        return new UpdateCheckResult(null, UntrustedChain.Any(status => problem.Contains(status, StringComparison.Ordinal))
            ? $"{problem} Windows does not trust a certificate's root: let Windows download roots from ctldl.windowsupdate.com (TCP 80), and check whether something inspects HTTPS."
            : problem);
    }

    /// <summary>Every release, previews included: the newest one, or why the API did not answer.</summary>
    private async Task<(UpdateInfo? Update, string? Problem)> AskApiAsync(Version? current, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(ReleasesUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                    ? $"GitHub refused the check (HTTP {(int)response.StatusCode}): its limit of 60 requests an hour for this network's address is used up, usually by others sharing the address through a VPN or proxy."
                    : $"GitHub answered HTTP {(int)response.StatusCode}.");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var latest = document.RootElement.EnumerateArray()
                .Where(release => !(release.TryGetProperty("draft", out var draft) && draft.GetBoolean()))
                .Select(release => (
                    Version: Parse(release.GetProperty("tag_name").GetString() ?? string.Empty),
                    Tag: release.GetProperty("tag_name").GetString() ?? string.Empty,
                    Url: release.GetProperty("html_url").GetString(),
                    Prerelease: release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()))
                .Where(release => release.Version is not null && release.Url is not null)
                .OrderByDescending(release => release.Version)
                .FirstOrDefault();
            return (latest.Version is not null && current is not null && latest.Version > current
                ? new UpdateInfo(CurrentVersion, latest.Tag.TrimStart('v'), new Uri(latest.Url!), latest.Prerelease)
                : null, null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return (null, "GitHub's answer was not a list of releases.");
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            return (null, $"GitHub could not be reached: {Reason(exception)}");
        }
    }

    /// <summary>The newest full release, from where the release page redirects; previews are not found this way.</summary>
    private async Task<(UpdateInfo? Update, string? Problem)> AskReleasePageAsync(Version? current, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(LatestReleaseUrl);
            // Only where it leads matters, so the page itself is not read.
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var landed = response.RequestMessage?.RequestUri;
            var segments = landed?.AbsolutePath.Trim('/').Split('/') ?? [];
            if (!response.IsSuccessStatusCode || segments.Length < 2 || segments[^2] != "tag")
            {
                return (null, response.IsSuccessStatusCode ? "it did not lead to a release." : $"HTTP {(int)response.StatusCode}.");
            }

            var tag = Uri.UnescapeDataString(segments[^1]);
            return Parse(tag) is { } latest
                ? (current is not null && latest > current ? new UpdateInfo(CurrentVersion, tag.TrimStart('v'), landed!, false) : null, null)
                : (null, $"its tag '{tag}' is not a version.");
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            return (null, Reason(exception));
        }
    }

    /// <summary>The newest full release, from the documentation site. Only the version is taken from there; the link is SSLense's own.</summary>
    private async Task<(UpdateInfo? Update, string? Problem)> AskDocsAsync(Version? current, CancellationToken cancellationToken)
    {
        try
        {
            using var request = Request(DocsVersionUrl);
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"HTTP {(int)response.StatusCode}.");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (!Version.TryParse(document.RootElement.GetProperty("version").GetString(), out var latest))
            {
                return (null, "its answer was not a version.");
            }

            return (current is not null && latest > current
                ? new UpdateInfo(CurrentVersion, latest.ToString(), new Uri(ReleaseTagUrl + latest), false)
                : null, null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return (null, "its answer was not a version.");
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            return (null, Reason(exception));
        }
    }

    /// <summary>What went wrong, rather than "see inner exception".</summary>
    private static string Reason(Exception exception) => exception is TaskCanceledException
        ? "no answer in time."
        : exception.GetBaseException().Message.TrimEnd('.') + ".";

    private HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SSLense", CurrentVersion));
        return request;
    }

    /// <summary>No network, a proxy, or a timeout; a cancellation asked for by the caller still cancels.</summary>
    private static bool IsUnreachable(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException || exception is TaskCanceledException && !cancellationToken.IsCancellationRequested;

    public void Dispose() => _httpClient.Dispose();

    /// <summary>"v0.24.1" or "0.24.1-beta" as a version; null when it is not one.</summary>
    internal static Version? Parse(string value) =>
        Version.TryParse(value.Trim().TrimStart('v', 'V').Split('-', '+')[0], out var version) ? version : null;
}
