using SSLense.Core.DnsValidation;
using Xunit;

namespace SSLense.Tests.DnsValidation;

public sealed class DnsNamesTests
{
    [Theory]
    [InlineData("example.com", "_acme-challenge.example.com")]
    [InlineData("WWW.Example.com.", "_acme-challenge.www.example.com")]
    [InlineData("*.example.com", "_acme-challenge.example.com")]
    public void ChallengeRecord_UsesTheBaseNameOfAWildcard(string name, string expected) =>
        Assert.Equal(expected, DnsNames.ChallengeRecord(name));

    [Theory]
    [InlineData("bücher.example.com", "xn--bcher-kva.example.com")]
    [InlineData("BÜCHER.Example.com.", "xn--bcher-kva.example.com")]
    [InlineData("*.bücher.example.com", "*.xn--bcher-kva.example.com")]
    [InlineData("xn--bcher-kva.example.com", "xn--bcher-kva.example.com")]
    [InlineData("shop.example.com", "shop.example.com")]
    public void AnInternationalizedName_IsUsedInItsAsciiForm(string typed, string expected)
    {
        // Found in the combined test: 'issue --hosts bücher...' never matched the binding IIS keeps as xn--bcher-kva...
        Assert.Equal(expected, DnsNames.Normalize(typed));
        Assert.Equal(expected, DnsNames.ChallengeRecord(typed).Replace("_acme-challenge.", expected.StartsWith("*.", StringComparison.Ordinal) ? "*." : string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void ANameThatIsNotValid_IsLeftForTheCallersChecks() =>
        Assert.Equal("badü..name", DnsNames.ToAscii("badü..name"));

    [Fact]
    public void SelectProfile_PrefersTheLongestMatchingZone()
    {
        var parent = Profile("Parent", "example.com");
        var child = Profile("Child", "dev.example.com");

        Assert.Equal(child, DnsNames.SelectProfile([parent, child], "_acme-challenge.app.dev.example.com"));
        Assert.Equal(parent, DnsNames.SelectProfile([parent, child], "_acme-challenge.www.example.com"));
    }

    [Theory]
    [InlineData("_acme-challenge.notexample.com")]
    [InlineData("_acme-challenge.example.com.evil.net")]
    [InlineData("com")]
    public void SelectProfile_MatchesWholeLabelsOnly(string record) =>
        Assert.Null(DnsNames.SelectProfile([Profile("Main", "example.com")], record));

    private static DnsProviderProfile Profile(string name, string zone) =>
        new(name, DnsProviderType.Cloudflare, zone, new string('a', 32), "protected");
}
