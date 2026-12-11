using SSLense.Core.Renewal;
using SSLense.Gui.ViewModels;
using Xunit;

namespace SSLense.Tests.Gui;

/// <summary>The window shows what the daily email reported (docs/design/proactive-checks.md).</summary>
public sealed class CertificateRowStatusTests
{
    private static ManagedCertificateStatus Status(int daysLeft) => new(
        "TestDrives-Demo",
        ["demo.example.com"],
        DateTimeOffset.UtcNow.AddDays(daysLeft - 64),
        DateTimeOffset.UtcNow.AddDays(daysLeft),
        daysLeft,
        "AABB",
        LastRenewalAttempt: null,
        LastRenewalSucceeded: true,
        LastRenewalMessage: null);

    [Fact]
    public void ReadinessProblem_NeedsAttention_WithTheCheckDayAndProblem()
    {
        var row = new CertificateRowViewModel(Status(daysLeft: 40) with
        {
            ReadinessProblem = "'HTTP reachability: demo.example.com' failed: Could not reach the host on port 80.",
            ChecksDate = new DateOnly(2026, 12, 11)
        });

        Assert.True(row.NeedsAttention);
        Assert.Equal("Amber", row.StatusKey);
        Assert.Equal("Renewal may fail", row.Status);
        Assert.Equal("Renewal is likely to fail", row.StatusHead);
        Assert.Contains(new DateOnly(2026, 12, 11).ToString("dd MMM", System.Globalization.CultureInfo.CurrentCulture), row.StatusText, StringComparison.Ordinal);
        Assert.Contains("Could not reach the host on port 80", row.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadinessProblem_WinsOverRenewSoon()
    {
        var row = new CertificateRowViewModel(Status(daysLeft: 20) with { ReadinessProblem = "'HTTP binding: demo.example.com' failed." });

        Assert.Equal("Renewal may fail", row.Status);
    }

    [Fact]
    public void ServedProblem_NeedsAttention()
    {
        var row = new CertificateRowViewModel(Status(daysLeft: 200) with { ServedProblem = "https://demo.example.com serves a different certificate." });

        Assert.True(row.NeedsAttention);
        Assert.Equal("Check failed", row.Status);
        Assert.Contains("serves a different certificate", row.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public void FailedRenewal_StillWinsOverACheckProblem()
    {
        var row = new CertificateRowViewModel(Status(daysLeft: 20) with
        {
            LastRenewalSucceeded = false,
            LastRenewalMessage = "Validation failed",
            ReadinessProblem = "'HTTP binding: demo.example.com' failed."
        });

        Assert.Equal("Renewal failed", row.Status);
    }

    [Fact]
    public void NoProblem_IsHealthy()
    {
        Assert.Equal("Healthy", new CertificateRowViewModel(Status(daysLeft: 200)).Status);
    }
}
