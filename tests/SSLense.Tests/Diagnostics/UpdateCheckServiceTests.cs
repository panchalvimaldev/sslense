using System.Net;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Moq;
using SSLense.Core.Config;
using SSLense.Core.Diagnostics;
using Xunit;

namespace SSLense.Tests.Diagnostics;

/// <summary>The new-version notice (docs/design/version-notice.md).</summary>
public sealed class UpdateCheckServiceTests
{
    private const string Releases = """
        [
          {"tag_name":"v0.26.0","html_url":"https://github.com/x/releases/tag/v0.26.0","draft":true,"prerelease":false},
          {"tag_name":"v0.25.1","html_url":"https://github.com/x/releases/tag/v0.25.1","draft":false,"prerelease":true},
          {"tag_name":"v0.24.0","html_url":"https://github.com/x/releases/tag/v0.24.0","draft":false,"prerelease":true},
          {"tag_name":"nightly","html_url":"https://github.com/x/releases/tag/nightly","draft":false,"prerelease":true}
        ]
        """;

    private const string LatestTag = "https://github.com/panchalvimaldev/sslense/releases/tag/v0.24.0";

    [Fact]
    public async Task ANewerRelease_IsReported_IgnoringDraftsAndOddTags()
    {
        var github = new GitHub(Api: (HttpStatusCode.OK, Releases));
        var update = await Service(github, "0.24.0").CheckAsync();

        Assert.NotNull(update);
        Assert.Equal("0.25.1", update.LatestVersion);
        Assert.True(update.IsPrerelease);
        Assert.Equal("https://github.com/x/releases/tag/v0.25.1", update.ReleaseUrl.ToString());
        Assert.StartsWith("SSLense/0.24.0", github.UserAgent, StringComparison.Ordinal);
        Assert.Equal(0, github.PageCalls);
    }

    [Theory]
    [InlineData("0.25.1")]
    [InlineData("0.30.0")]
    public async Task TheCurrentOrANewerVersion_HasNothingToReport(string current)
    {
        var result = await Service(new GitHub(Api: (HttpStatusCode.OK, Releases)), current).CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task WhenTurnedOff_GitHubIsNotAsked()
    {
        var github = new GitHub(Api: (HttpStatusCode.OK, Releases), Page: LatestTag);
        var result = await Service(github, "0.1.0", enabled: false).CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Null(result.Problem);
        Assert.Equal(0, github.ApiCalls + github.PageCalls + github.DocsCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhetherTheCheckIsOn_IsReported_SoOffIsNotMistakenForUpToDate(bool enabled)
    {
        // Found in the combined test: 'version' said "No newer release was found, or the check is off" either way.
        Assert.Equal(enabled, await Service(new GitHub(Api: (HttpStatusCode.OK, Releases)), "0.1.0", enabled).IsOnAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task WhenTheApiLimitIsUsedUp_TheReleasePageIsAsked(HttpStatusCode refused)
    {
        // Found before 0.24.1: behind a shared VPN address, the API's 60 requests an hour were used up by others, and
        // 'version' said "No newer release was found."
        var github = new GitHub(Api: (refused, "{\"message\":\"API rate limit exceeded\"}"), Page: LatestTag);
        var result = await Service(github, "0.23.9").CheckWithReasonAsync();

        var update = Assert.IsType<UpdateInfo>(result.Update);
        Assert.Equal("0.24.0", update.LatestVersion);
        Assert.False(update.IsPrerelease);
        Assert.Equal(LatestTag, update.ReleaseUrl.ToString());
        Assert.Null(result.Problem);
        Assert.StartsWith("SSLense/0.23.9", github.UserAgent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReleasePage_LeadingToThisVersion_HasNothingToReport()
    {
        var result = await Service(new GitHub(Api: (HttpStatusCode.Forbidden, "limit"), Page: LatestTag), "0.24.0").CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Null(result.Problem);
    }

    [Fact]
    public async Task AnOddApiAnswer_FallsBackToTheReleasePage()
    {
        var result = await Service(new GitHub(Api: (HttpStatusCode.OK, "{\"message\":\"moved\"}"), Page: LatestTag), "0.23.9").CheckWithReasonAsync();

        Assert.Equal("0.24.0", result.Update?.LatestVersion);
    }

    [Fact]
    public async Task WhenNeitherAnswers_ItSaysWhy_InsteadOfNothingNewer()
    {
        var service = Service(new GitHub(Api: (HttpStatusCode.Forbidden, "limit"), Page: null), "0.1.0");
        var result = await service.CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Contains("60 requests an hour", result.Problem, StringComparison.Ordinal);
        Assert.Contains("release page could not be read", result.Problem, StringComparison.Ordinal);
        // The app's header stays quiet: only a notice, never an error.
        Assert.Null(await service.CheckAsync());
    }

    [Fact]
    public async Task NoNetwork_IsAProblem_NeverAnError()
    {
        var result = await Service(new GitHub(Api: null, Page: null), "0.1.0").CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Contains("could not be reached", result.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReleasePageThatLeadsNowhere_IsAProblem()
    {
        var result = await Service(new GitHub(Api: (HttpStatusCode.Forbidden, "limit"), Page: "https://github.com/login"), "0.1.0").CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Contains("did not lead to a release", result.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.23.9", "0.24.4")]
    [InlineData("0.24.4", null)]
    [InlineData("0.25.0", null)]
    public async Task WhenGitHubIsNotTrusted_TheDocsSiteIsAsked(string current, string? expected)
    {
        // Found with 0.24.3: a server without the root GitHub's certificate needs, which Windows had not downloaded.
        var result = await Service(new GitHub(Api: null) { Docs = (HttpStatusCode.OK, """{"version":"0.24.4"}""") }, current).CheckWithReasonAsync();

        Assert.Equal(expected, result.Update?.LatestVersion);
        Assert.Null(result.Problem);
        if (expected is not null)
        {
            Assert.Equal("https://github.com/panchalvimaldev/sslense/releases/tag/v0.24.4", result.Update!.ReleaseUrl.ToString());
        }
    }

    [Fact]
    public async Task WhenGitHubAnswers_TheDocsSiteIsNotAsked()
    {
        var github = new GitHub(Api: (HttpStatusCode.Forbidden, "limit"), Page: LatestTag);
        await Service(github, "0.23.9").CheckWithReasonAsync();

        Assert.Equal(0, github.DocsCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", "HTTP 404")]
    [InlineData(HttpStatusCode.OK, "<html></html>", "not a version")]
    [InlineData(HttpStatusCode.OK, "[]", "not a version")]
    [InlineData(HttpStatusCode.OK, "{}", "not a version")]
    [InlineData(HttpStatusCode.OK, """{"version":7}""", "not a version")]
    [InlineData(HttpStatusCode.OK, """{"version":null}""", "not a version")]
    [InlineData(HttpStatusCode.OK, """{"version":"0.99.0/../../evil"}""", "not a version")]
    public async Task AnOddDocsAnswer_IsAProblem(HttpStatusCode status, string body, string problem)
    {
        var result = await Service(new GitHub(Api: null) { Docs = (status, body) }, "0.1.0").CheckWithReasonAsync();

        Assert.Null(result.Update);
        Assert.Contains(problem, result.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACertificateWindowsDoesNotTrust_SaysWhyAndWhatToDo()
    {
        var github = new GitHub(Api: null)
        {
            Failure = new HttpRequestException("The SSL connection could not be established, see inner exception.",
                new AuthenticationException("The remote certificate is invalid because of errors in the certificate chain: PartialChain"))
        };
        var result = await Service(github, "0.1.0").CheckWithReasonAsync();

        Assert.DoesNotContain("inner exception", result.Problem, StringComparison.Ordinal);
        Assert.Contains("chain: PartialChain.", result.Problem, StringComparison.Ordinal);
        Assert.Equal(2, result.Problem!.Split("ctldl.windowsupdate.com").Length);
    }

    [Fact]
    public async Task ATimeout_IsAProblem()
    {
        var result = await Service(new GitHub(Api: null) { Failure = new TaskCanceledException() }, "0.1.0").CheckWithReasonAsync();

        Assert.Contains("no answer in time", result.Problem, StringComparison.Ordinal);
    }

    /// <summary>The published version file and the install page are changed together, after each release.</summary>
    [Fact]
    public void ThePublishedVersion_IsTheOneOnTheInstallPage()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Directory.Build.props")))
        {
            root = root.Parent!;
        }

        var site = Path.Combine(root.FullName, "docs-site");
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(site, "public", "latest-version.json")));
        var version = file.RootElement.GetProperty("version").GetString();

        Assert.True(Version.TryParse(version, out _));
        Assert.Contains($"$version = '{version}'", File.ReadAllText(Path.Combine(site, "src", "content", "docs", "get-started", "install.md")), StringComparison.Ordinal);
    }

    private static UpdateCheckService Service(HttpMessageHandler handler, string current, bool enabled = true) =>
        new(Mock.Of<IConfigStore>(value => value.LoadAsync(It.IsAny<CancellationToken>()) == Task.FromResult(new AppConfig { CheckForUpdates = enabled })),
            handler, current);

    /// <summary>
    /// GitHub: the releases API answers <paramref name="Api"/> (null: unreachable); the latest-release page redirects to
    /// <paramref name="Page"/> (null: unreachable), as HttpClient reports a followed redirect, by the final request's address.
    /// </summary>
    private sealed class GitHub((HttpStatusCode Status, string Body)? Api, string? Page = null) : HttpMessageHandler
    {
        public int ApiCalls { get; private set; }

        public int PageCalls { get; private set; }

        /// <summary>What docs.sslense.com answers (null: unreachable).</summary>
        public (HttpStatusCode Status, string Body)? Docs { get; init; }

        public int DocsCalls { get; private set; }

        public Exception Failure { get; init; } = new HttpRequestException("No route to host.");

        public string UserAgent { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UserAgent = request.Headers.UserAgent.ToString();
            if (request.RequestUri!.Host == "api.github.com")
            {
                ApiCalls++;
                return Api is { } answer
                    ? Task.FromResult(new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json"), RequestMessage = request })
                    : Task.FromException<HttpResponseMessage>(Failure);
            }

            if (request.RequestUri.Host == "docs.sslense.com")
            {
                DocsCalls++;
                return Docs is { } docs
                    ? Task.FromResult(new HttpResponseMessage(docs.Status) { Content = new StringContent(docs.Body, Encoding.UTF8, "application/json"), RequestMessage = request })
                    : Task.FromException<HttpResponseMessage>(Failure);
            }

            PageCalls++;
            return Page is { } landed
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>"), RequestMessage = new HttpRequestMessage(HttpMethod.Get, landed) })
                : Task.FromException<HttpResponseMessage>(Failure);
        }
    }
}
