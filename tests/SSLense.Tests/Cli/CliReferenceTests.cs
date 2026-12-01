using System.Diagnostics;
using System.Text;
using Xunit;

namespace SSLense.Tests.Cli;

/// <summary>
/// docs/cli.md is the command reference on docs.sslense.com, written by the CLI from its own commands
/// (docs/design/docs-site.md). Run the tests with SSLENSE_UPDATE_CLI_DOCS=1 to write it.
/// </summary>
public sealed class CliReferenceTests
{
    [Fact]
    public void TheCommandReference_MatchesTheCommandLine()
    {
        var root = FindRoot();
        var path = Path.Combine(root, "docs", "cli.md");
        var expected = Generate(root);
        if (Environment.GetEnvironmentVariable("SSLENSE_UPDATE_CLI_DOCS") == "1")
        {
            File.WriteAllText(path, expected, new UTF8Encoding(false));
        }

        var actual = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : string.Empty;
        Assert.True(actual == expected, "docs/cli.md is out of date: run the tests with SSLENSE_UPDATE_CLI_DOCS=1.");
    }

    [Fact]
    public void TheCommandReference_LeavesOutItsOwnHiddenCommand_AndListsTheMainOnes()
    {
        var reference = Generate(FindRoot());

        Assert.DoesNotContain("write-cli-reference", reference, StringComparison.Ordinal);
        Assert.Contains("\n## SSLense.Cli issue\n", reference, StringComparison.Ordinal);
        Assert.Contains("\n### SSLense.Cli dns add\n", reference, StringComparison.Ordinal);
        Assert.Contains("**Required.** Email address for the ACME account", reference, StringComparison.Ordinal);
    }

    /// <summary>Runs the CLI built next to these tests: same configuration, same .NET version.</summary>
    private static string Generate(string root)
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var cli = Path.Combine(root, "src", "SSLense.Cli", "bin", testOutput.Parent!.Name, testOutput.Name, "SSLense.Cli.exe");
        Assert.True(File.Exists(cli), $"The CLI is not built at {cli}: build the solution first.");

        var file = Path.Combine(Path.GetTempPath(), $"sslense-cli-{Guid.NewGuid():N}.md");
        try
        {
            using var process = Process.Start(new ProcessStartInfo(cli, ["write-cli-reference", "--file", file])
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(TimeSpan.FromMinutes(1)), "The CLI did not finish writing the reference within a minute.");
            Assert.True(process.ExitCode == 0, $"The CLI failed to write the reference (exit code {process.ExitCode}): {errors.Result}");
            return File.ReadAllText(file).ReplaceLineEndings("\n");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SSLense.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }
}
