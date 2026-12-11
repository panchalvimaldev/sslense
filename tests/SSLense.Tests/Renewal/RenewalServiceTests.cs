using Moq;
using SSLense.Core;
using SSLense.Core.Acme;
using SSLense.Core.Certificates;
using SSLense.Core.Config;
using SSLense.Core.Deployment;
using SSLense.Core.Iis;
using SSLense.Core.Renewal;
using SSLense.Core.Notifications;
using Xunit;

namespace SSLense.Tests.Renewal;

public sealed class RenewalServiceTests
{
    [Fact]
    public async Task RenewAsync_NotDueWithoutForce_SkipsIssuance()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(60))]);
        var config = new Mock<IConfigStore>(MockBehavior.Strict);
        config.Setup(value => value.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppConfig { RenewalThresholdDays = 30 });
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        var service = CreateService(managed, config, acme);

        var results = await service.RenewAsync(new RenewalRequest(All: true));

        var result = Assert.Single(results);
        Assert.False(result.Attempted);
        Assert.True(result.Succeeded);
        acme.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_ManualDnsCertificate_IsNeverAttempted()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with { ValidationMethod = ValidationMethod.Dns01Manual }]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        var service = CreateService(managed, MockConfig(), acme);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Force: true)));

        Assert.False(result.Attempted);
        Assert.Contains("dns-manual", result.Message, StringComparison.Ordinal);
        acme.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_DnsProviderCertificate_RenewsThroughDns()
    {
        var managed = new Mock<IManagedCertificateStore>();
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with { ValidationMethod = ValidationMethod.Dns01Provider }]);
        var acme = new Mock<IAcmeService>();
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), It.IsAny<IProgress<ProgressEvent>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("stop here"));
        var service = CreateService(managed, MockConfig(), acme);

        await service.RenewAsync(new RenewalRequest(All: true, Force: true));

        acme.Verify(value => value.IssueAsync(
            It.Is<AcmeIssueRequest>(request => request.ValidationMethod == ValidationMethod.Dns01Provider),
            It.IsAny<IProgress<ProgressEvent>?>(),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RenewAsync_Wildcard_OrdersTheSameNamesAndHosts()
    {
        var managed = new Mock<IManagedCertificateStore>();
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with
            {
                ValidationMethod = ValidationMethod.Dns01Provider,
                CertificateNames = ["*.example.com", "example.com"]
            }]);
        var acme = new Mock<IAcmeService>();
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), It.IsAny<IProgress<ProgressEvent>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("stop here"));
        var service = CreateService(managed, MockConfig(), acme);

        await service.RenewAsync(new RenewalRequest(All: true, Force: true));

        acme.Verify(value => value.IssueAsync(
            It.Is<AcmeIssueRequest>(request =>
                request.CertificateNames!.SequenceEqual(new[] { "*.example.com", "example.com" }) &&
                request.Hosts.SequenceEqual(new[] { "example.com" })),
            It.IsAny<IProgress<ProgressEvent>?>(),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RenewAsync_ManualDnsWildcard_TheHintKeepsTheNamesAndHosts()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with
            {
                ValidationMethod = ValidationMethod.Dns01Manual,
                CertificateNames = ["*.example.com"]
            }]);
        var service = CreateService(managed, MockConfig(), new Mock<IAcmeService>(MockBehavior.Strict));

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.Contains("--names \"*.example.com\" --hosts \"example.com\"", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_ManualDnsWithoutSeparateNames_TheHintStillKeepsTheHosts()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with { ValidationMethod = ValidationMethod.Dns01Manual, OutputDirectory = @"D:\certs" }]);
        var service = CreateService(managed, MockConfig(), new Mock<IAcmeService>(MockBehavior.Strict));

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.Contains("--hosts \"example.com\" --output \"D:\\certs\"", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--names", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_OldCertificateStillBoundElsewhere_NamesTheSitesInTheResultAndNotification()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "NEW"));
        var iis = new Mock<IIisService>(MockBehavior.Strict);
        iis.Setup(value => value.GetSitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new IisSite(2, "Blog", "Started", null, [new IisBinding("https", "*", 443, "blog.example.com", "OLD", "My", true)])]);
        var notifier = new Mock<INotifier>();
        var service = CreateService(managed, MockConfig(), acme, iis, new Mock<ICertificateStore>(MockBehavior.Strict), notifier: notifier);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.Contains("'Blog'", result.Message, StringComparison.Ordinal);
        notifier.Verify(value => value.NotifyAsync(
            It.Is<NotificationMessage>(message => message.Body.Contains("'Blog'", StringComparison.Ordinal)),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task RenewAsync_ImportedCertificate_IsNeverSentToAnAcmeCa()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(2)) with
            {
                Source = CertificateSource.Imported,
                Issuer = "Sectigo RSA DV"
            }]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        var service = CreateService(managed, MockConfig(), acme);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Force: true)));

        Assert.False(result.Attempted);
        Assert.True(result.Succeeded);
        Assert.Contains("Sectigo RSA DV", result.Message, StringComparison.Ordinal);
        acme.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_AriWindowOverridesFallbackSchedule()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        var ari = new Mock<IRenewalInfoProvider>(MockBehavior.Strict);
        ari.Setup(value => value.GetWindowAsync(
                It.IsAny<ManagedCertificate>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RenewalWindow(
                DateTimeOffset.UtcNow.AddDays(2),
                DateTimeOffset.UtcNow.AddDays(3)));
        var service = CreateService(managed, MockConfig(), acme, renewalInfoProvider: ari);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.False(result.Attempted);
        Assert.Contains("scheduled", result.Message, StringComparison.OrdinalIgnoreCase);
        acme.VerifyNoOtherCalls();
        ari.VerifyAll();
    }

    [Fact]
    public void SelectTimeInWindow_IsStableAndInsideWindow()
    {
        var window = new RenewalWindow(
            new DateTimeOffset(2026, 10, 28, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 10, 29, 0, 0, 0, TimeSpan.Zero));

        var first = RenewalService.SelectTimeInWindow(window, "AABBCC");
        var second = RenewalService.SelectTimeInWindow(window, "AABBCC");

        Assert.Equal(first, second);
        Assert.InRange(first, window.Start, window.End);
    }

    [Fact]
    public async Task RenewAsync_StateChangedWhileWaiting_IsSuccessfulSkip()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CertificateStateChangedException("another process renewed it"));
        var service = CreateService(managed, MockConfig(), acme);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.False(result.Attempted);
        Assert.True(result.Succeeded);
        Assert.Contains("Skipped", result.Message, StringComparison.Ordinal);
        managed.Verify(
            value => value.RecordRenewalFailureAsync(
                It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Never());
    }

    [Fact]
    public async Task RenewAsync_Due_SwapsBindingBeforeRemovingUnusedOldCertificate()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var config = MockConfig();
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.Is<AcmeIssueRequest>(request => request.Force && request.SiteName == "My Site"),
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult(
                "certificate.pem",
                "certificate.pfx",
                ["example.com"],
                "NEW"));
        var iis = new Mock<IIisService>(MockBehavior.Strict);
        iis.Setup(value => value.GetSitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new IisSite(1, "My Site", "Started", "C:\\inetpub\\site", [
                    new IisBinding("https", "*", 443, "example.com", "NEW", "My", true)
                ])
            ]);
        iis.Setup(value => value.GetFtpSitesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var certificateStore = new Mock<ICertificateStore>(MockBehavior.Strict);
        certificateStore.Setup(value => value.RemoveAsync("OLD", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        // Expiry warnings now come from ExpiryMonitor, so renewal sends only the success message.
        var notifier = new Mock<INotifier>(MockBehavior.Strict);
        notifier.Setup(value => value.NotifyAsync(
                It.Is<NotificationMessage>(message => message.Kind == NotificationKind.RenewalSuccess),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("notification offline"));
        var service = CreateService(managed, config, acme, iis, certificateStore, notifier: notifier);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.True(result.Succeeded);
        Assert.Equal("NEW", result.NewThumbprint);
        certificateStore.VerifyAll();
        notifier.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_OldCertificateStillUsedByIis_DoesNotRemoveIt()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.IsAny<AcmeIssueRequest>(),
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "NEW"));
        var iis = new Mock<IIisService>(MockBehavior.Strict);
        iis.Setup(value => value.GetSitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new IisSite(2, "Other Site", "Started", null, [
                    new IisBinding("https", "*", 443, "other.example.com", "OLD", "My", true)
                ])
            ]);
        var certificateStore = new Mock<ICertificateStore>(MockBehavior.Strict);
        var service = CreateService(managed, MockConfig(), acme, iis, certificateStore);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.True(result.Succeeded);
        Assert.Contains("retained", result.Message, StringComparison.OrdinalIgnoreCase);
        certificateStore.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_KeepsTheKeyTypeChainProfileAndExportableKey()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with
            {
                KeyType = CertificateKeyType.Rsa4096,
                PreferredChain = "ISRG Root X1",
                Profile = "tlsserver",
                ExportableKey = true
            }]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.Is<AcmeIssueRequest>(request => request.KeyType == CertificateKeyType.Rsa4096 && request.PreferredChain == "ISRG Root X1" &&
                                                   request.Profile == "tlsserver" && request.ExportableKey),
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "NEW", PreviousCertificateKept: true, KeyReused: false));
        var service = CreateService(managed, MockConfig(), acme, new Mock<IIisService>(MockBehavior.Strict), new Mock<ICertificateStore>(MockBehavior.Strict));

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.Contains("update any pins", result.Message, StringComparison.Ordinal);
        Assert.True(result.Succeeded, result.Message);
        acme.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_DeploymentStepsPending_KeepsTheOldCertificate_AndReportsTheSteps()

    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult(
                "pem",
                "pfx",
                ["example.com"],
                "NEW",
                Deployment: new DeploymentRunResult("My Site", "NEW", false, 0, 1, "Step 1 (Restart the service 'MSSQLSERVER') failed."),
                PreviousCertificateKept: true));
        var iis = new Mock<IIisService>(MockBehavior.Strict);
        var certificateStore = new Mock<ICertificateStore>(MockBehavior.Strict);
        var service = CreateService(managed, MockConfig(), acme, iis, certificateStore);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true)));

        Assert.True(result.Succeeded);
        Assert.Contains("MSSQLSERVER", result.Message, StringComparison.Ordinal);
        certificateStore.VerifyNoOtherCalls();
        iis.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_Failure_PersistsRetryScheduleInsteadOfWaiting()

    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        DateTimeOffset? recordedRetry = null;
        managed.Setup(value => value.RecordRenewalFailureAsync(
                "My Site", It.IsAny<DateTimeOffset>(), "SSL9999: ACME unavailable", It.IsAny<DateTimeOffset>(), CancellationToken.None))
            .Callback<string, DateTimeOffset, string, DateTimeOffset, CancellationToken>(
                (_, _, _, retryAt, _) => recordedRetry = retryAt)
            .ReturnsAsync(CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with { ConsecutiveFailures = 1 });
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("ACME unavailable"));
        var notifier = new Mock<INotifier>(MockBehavior.Strict);
        var service = CreateService(managed, MockConfig(), acme, notifier: notifier);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true)));

        Assert.True(result.Attempted);
        Assert.False(result.Succeeded);
        Assert.Contains("Next automatic attempt", result.Message, StringComparison.Ordinal);
        Assert.NotNull(recordedRetry);
        Assert.InRange(recordedRetry.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));
        acme.Verify(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()), Times.Once());

        // The first scheduled failure is retried quietly; escalation starts at the third.
        notifier.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RenewAsync_ScheduledRunInBackoff_SkipsOnlyThatCertificate()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with
                {
                    ConsecutiveFailures = 2,
                    NextRetryAt = DateTimeOffset.UtcNow.AddHours(1)
                },
                CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with { SiteName = "Healthy Site" }
            ]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.Is<AcmeIssueRequest>(request => request.SiteName == "Healthy Site"), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "OLD"));
        var service = CreateService(managed, MockConfig(), acme);

        var results = await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true));

        Assert.Collection(
            results,
            result =>
            {
                Assert.False(result.Attempted);
                // Backing off after failures is still failing, so the heartbeat reports it.
                Assert.False(result.Waiting);
                Assert.Contains("attempt 3", result.Message, StringComparison.Ordinal);
            },
            result => Assert.True(result.Succeeded));
        acme.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_ScheduledRunHeldAfterARollback_IsWaiting_NotFailing()
    {
        // Found in the combined test: a hold the administrator chose showed as "Renewal is failing" in the health check.
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with { NextRetryAt = DateTimeOffset.UtcNow.AddDays(6) }]);
        var service = CreateService(managed, MockConfig(), new Mock<IAcmeService>(MockBehavior.Strict));

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true)));

        Assert.False(result.Attempted);
        Assert.False(result.Succeeded);
        Assert.True(result.Waiting);
        Assert.Contains("after a rollback", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_ManualRunInBackoff_AttemptsImmediately()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with
            {
                ConsecutiveFailures = 1,
                NextRetryAt = DateTimeOffset.UtcNow.AddHours(1)
            }]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "OLD"));
        var service = CreateService(managed, MockConfig(), acme);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(SiteName: "My Site")));

        Assert.True(result.Succeeded);
        acme.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_ThirdScheduledFailure_SendsFailureNotification()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with
            {
                ConsecutiveFailures = 2,
                NextRetryAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            }]);
        managed.Setup(value => value.RecordRenewalFailureAsync(
                "My Site", It.IsAny<DateTimeOffset>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), CancellationToken.None))
            .ReturnsAsync(CreateCertificate(DateTimeOffset.UtcNow.AddDays(5)) with { ConsecutiveFailures = 3 });
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("ACME unavailable"));
        var notifier = new Mock<INotifier>(MockBehavior.Strict);
        notifier.Setup(value => value.NotifyAsync(
                It.Is<NotificationMessage>(message =>
                    message.Kind == NotificationKind.RenewalFailure &&
                    message.Body.Contains("3 consecutive", StringComparison.Ordinal)),
                CancellationToken.None))
            .Returns(Task.CompletedTask);
        var service = CreateService(managed, MockConfig(), acme, notifier: notifier);

        await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true));

        notifier.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_RateLimited_WaitsADayAndNotifiesImmediately()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(5))]);
        DateTimeOffset? recordedRetry = null;
        managed.Setup(value => value.RecordRenewalFailureAsync(
                "My Site", It.IsAny<DateTimeOffset>(), "SSL2025: rate limit reached", It.IsAny<DateTimeOffset>(), CancellationToken.None))
            .Callback<string, DateTimeOffset, string, DateTimeOffset, CancellationToken>(
                (_, _, _, retryAt, _) => recordedRetry = retryAt)
            .ReturnsAsync((ManagedCertificate?)null);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AcmeRateLimitedException("rate limit reached"));
        var notifier = new Mock<INotifier>(MockBehavior.Strict);
        notifier.Setup(value => value.NotifyAsync(
                It.Is<NotificationMessage>(message => message.Kind == NotificationKind.RenewalFailure),
                CancellationToken.None))
            .Returns(Task.CompletedTask);
        var service = CreateService(managed, MockConfig(), acme, notifier: notifier);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true)));

        Assert.False(result.Succeeded);
        Assert.InRange(recordedRetry!.Value - DateTimeOffset.UtcNow, TimeSpan.FromHours(23.9), TimeSpan.FromHours(24));
        notifier.VerifyAll();
    }

    [Theory]
    [InlineData("acme-test.sslense.com", "is a host name of IIS site 'My Site'")]
    [InlineData("Unknown Site", "Managed IIS sites: 'My Site'")]
    public async Task RenewAsync_UnknownSite_SuggestsTheRightSiteName(string siteName, string expectedHint)
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(30)) with { Hosts = ["acme-test.sslense.com"] }]);
        var service = CreateService(managed, MockConfig(), new Mock<IAcmeService>(MockBehavior.Strict));

        var exception = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            service.RenewAsync(new RenewalRequest(SiteName: siteName, Force: true)));

        Assert.Contains(expectedHint, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, false, 30, 1)]
    [InlineData(2, false, 30, 2)]
    [InlineData(3, false, 30, 6)]
    [InlineData(9, false, 30, 6)]
    [InlineData(5, false, 1, 1)]
    [InlineData(1, true, 30, 24)]
    [InlineData(1, true, 1, 24)]
    public void GetRetryDelay_BacksOffAndStaysHourlyNearExpiry(
        int failures,
        bool rateLimited,
        int daysRemaining,
        int expectedHours)
    {
        Assert.Equal(
            TimeSpan.FromHours(expectedHours),
            RenewalService.GetRetryDelay(failures, rateLimited, TimeSpan.FromDays(daysRemaining)));
    }

    [Theory]
    [InlineData(true, 30, 0.5, 0.5)]
    [InlineData(true, 30, 34, 34)]
    [InlineData(true, 1, 34, 34)]
    [InlineData(false, 30, 0.5, 1)]
    [InlineData(false, 30, 5, 5)]
    [InlineData(false, 1, 5, 5)]
    public void GetRetryDelay_NeverAsksBeforeTheCaAllows(bool rateLimited, int daysRemaining, double retryAfterHours, double expectedHours) =>
        Assert.Equal(
            TimeSpan.FromHours(expectedHours),
            RenewalService.GetRetryDelay(1, rateLimited, TimeSpan.FromDays(daysRemaining), retryAfter: TimeSpan.FromHours(retryAfterHours)));

    [Theory]
    [InlineData(null, 0.5, true)]
    [InlineData("SSL2021: refused", 0.5, true)]
    [InlineData("SSL2025: rate limit reached", 0.5, false)]
    [InlineData("SSL2025: rate limit reached", 34, true)]
    public async Task RenewAsync_RateLimited_WaitsForRetryAfter_AndDoesNotNotifyForEachShortWait(string? lastMessage, double hours, bool notified)
    {
        var certificate = CreateCertificate(DateTimeOffset.UtcNow.AddDays(5));
        if (lastMessage is not null)
        {
            certificate = certificate with { LastRenewalSucceeded = false, LastRenewalMessage = lastMessage, ConsecutiveFailures = 1 };
        }

        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([certificate]);
        DateTimeOffset? recordedRetry = null;
        managed.Setup(value => value.RecordRenewalFailureAsync(
                "My Site", It.IsAny<DateTimeOffset>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), CancellationToken.None))
            .Callback<string, DateTimeOffset, string, DateTimeOffset, CancellationToken>((_, _, _, at, _) => recordedRetry = at)
            .ReturnsAsync((ManagedCertificate?)null);
        var retryAt = DateTimeOffset.UtcNow.AddHours(hours);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new AcmeRateLimitedException("rate limit reached", retryAt: retryAt));
        var notifier = new Mock<INotifier>();
        var service = CreateService(managed, MockConfig(), acme, notifier: notifier);

        await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true));

        Assert.Equal(retryAt, recordedRetry);
        notifier.Verify(
            value => value.NotifyAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()),
            notified ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(1, true, false, false)]
    [InlineData(2, true, false, false)]
    [InlineData(3, true, false, true)]
    [InlineData(4, true, false, false)]
    [InlineData(7, true, false, true)]
    [InlineData(1, true, true, true)]
    [InlineData(1, false, false, true)]
    public void ShouldNotifyFailure_EscalatesAboutDailyForScheduledRuns(
        int failures,
        bool scheduled,
        bool rateLimited,
        bool expected)
    {
        Assert.Equal(expected, RenewalService.ShouldNotifyFailure(failures, scheduled, rateLimited));
    }

    /// <summary>A window two days from now, so it is closed now (docs/design/maintenance-windows.md).</summary>
    private static Mock<IConfigStore> ConfigWithClosedWindow()
    {
        var config = new Mock<IConfigStore>(MockBehavior.Strict);
        var opens = DateTimeOffset.UtcNow.AddDays(2);
        config.Setup(value => value.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppConfig { RenewalThresholdDays = 30, MaintenanceWindow = new MaintenanceWindow([opens.DayOfWeek], 1, 2) });
        return config;
    }

    [Fact]
    public async Task RenewAsync_ScheduledDueRenewal_WaitsForTheMaintenanceWindow_AndOneCloseToExpiryDoesNot()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                CreateCertificate(DateTimeOffset.UtcNow.AddDays(20)),
                CreateCertificate(DateTimeOffset.UtcNow.AddDays(1)) with { SiteName = "Urgent Site" }
            ]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(
                It.Is<AcmeIssueRequest>(request => request.SiteName == "Urgent Site"), It.IsAny<IProgress<SSLense.Core.ProgressEvent>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "OLD"));
        var service = new RenewalService(managed.Object, ConfigWithClosedWindow().Object, acme.Object,
            new Mock<IIisService>(MockBehavior.Strict).Object, new Mock<ICertificateStore>(MockBehavior.Strict).Object, new Mock<INotifier>().Object)
        {
            TimeZone = TimeZoneInfo.Utc
        };
        var progress = new List<string>();

        var results = await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true), new SynchronousProgress(value => progress.Add(value.Message)));

        Assert.Collection(
            results,
            waiting =>
            {
                Assert.False(waiting.Attempted);
                Assert.True(waiting.Waiting);
                Assert.StartsWith("Waiting for the maintenance window", waiting.Message, StringComparison.Ordinal);
            },
            urgent => Assert.True(urgent.Succeeded));
        Assert.Contains(progress, line => line.Contains("outside the maintenance window", StringComparison.Ordinal));
        acme.VerifyAll();
    }

    [Fact]
    public async Task RenewAsync_AFailedRenewalWaitingForTheWindow_IsStillFailing()
    {
        // Codex on #89: a renewal that failed near the end of a window, with its backoff over, waited for the next one
        // as "waiting", so the heartbeat looked healthy while it was still failing.
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(20)) with
            {
                ConsecutiveFailures = 2,
                NextRetryAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                LastRenewalMessage = "SSL1003: the challenge was not reachable."
            }]);
        var service = new RenewalService(managed.Object, ConfigWithClosedWindow().Object, new Mock<IAcmeService>(MockBehavior.Strict).Object,
            new Mock<IIisService>(MockBehavior.Strict).Object, new Mock<ICertificateStore>(MockBehavior.Strict).Object, new Mock<INotifier>().Object)
        {
            TimeZone = TimeZoneInfo.Utc
        };

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(All: true, Scheduled: true)));

        Assert.False(result.Attempted);
        Assert.False(result.Waiting);
        Assert.StartsWith("Waiting for the maintenance window", result.Message, StringComparison.Ordinal);
        Assert.Contains("The last 2 attempt(s) failed: SSL1003", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewAsync_ByAnAdministrator_IgnoresTheMaintenanceWindow()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(20))]);
        var acme = new Mock<IAcmeService>(MockBehavior.Strict);
        acme.Setup(value => value.IssueAsync(It.IsAny<AcmeIssueRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AcmeIssueResult("pem", "pfx", ["example.com"], "OLD"));
        var service = CreateService(managed, ConfigWithClosedWindow(), acme);

        var result = Assert.Single(await service.RenewAsync(new RenewalRequest(SiteName: "My Site")));

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task GetStatusAsync_ShowsWhatTheDailyChecksLastReported()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(20)), CreateCertificate(DateTimeOffset.UtcNow.AddDays(50)) with { SiteName = "Other" }]);
        var state = new Mock<SSLense.Core.Reminders.IReminderStateStore>(MockBehavior.Strict);
        state.Setup(value => value.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new SSLense.Core.Reminders.ReminderState(
            LastChecksDate: new DateOnly(2026, 12, 11),
            CheckProblems: new Dictionary<string, string> { ["readiness:My Site"] = "'HTTP reachability: example.com' failed: Could not reach the host on port 80." }));
        var service = new RenewalService(managed.Object, MockConfig().Object, new Mock<IAcmeService>(MockBehavior.Strict).Object,
            new Mock<IIisService>(MockBehavior.Strict).Object, new Mock<ICertificateStore>(MockBehavior.Strict).Object, new Mock<INotifier>().Object,
            reminderState: state.Object);

        var statuses = await service.GetStatusAsync();

        var site = statuses.Single(value => value.SiteName == "My Site");
        Assert.Contains("Could not reach the host on port 80", site.ReadinessProblem, StringComparison.Ordinal);
        Assert.Null(site.ServedProblem);
        Assert.Equal(new DateOnly(2026, 12, 11), site.ChecksDate);
        Assert.Null(statuses.Single(value => value.SiteName == "Other").ReadinessProblem);
    }

    [Fact]
    public async Task GetStatusAsync_ReminderStateThatCannotBeRead_StillListsTheCertificates()
    {
        var managed = new Mock<IManagedCertificateStore>(MockBehavior.Strict);
        managed.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([CreateCertificate(DateTimeOffset.UtcNow.AddDays(20))]);
        var state = new Mock<SSLense.Core.Reminders.IReminderStateStore>(MockBehavior.Strict);
        state.Setup(value => value.GetAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidDataException("damaged"));
        var service = new RenewalService(managed.Object, MockConfig().Object, new Mock<IAcmeService>(MockBehavior.Strict).Object,
            new Mock<IIisService>(MockBehavior.Strict).Object, new Mock<ICertificateStore>(MockBehavior.Strict).Object, new Mock<INotifier>().Object,
            reminderState: state.Object);

        Assert.Null(Assert.Single(await service.GetStatusAsync()).ReadinessProblem);
    }

    private sealed class SynchronousProgress(Action<SSLense.Core.ProgressEvent> report) : IProgress<SSLense.Core.ProgressEvent>
    {
        public void Report(SSLense.Core.ProgressEvent value) => report(value);
    }

    private static RenewalService CreateService(
        Mock<IManagedCertificateStore> managed,
        Mock<IConfigStore> config,
        Mock<IAcmeService> acme,
        Mock<IIisService>? iis = null,
        Mock<ICertificateStore>? certificateStore = null,
        Mock<INotifier>? notifier = null,
        Mock<IRenewalInfoProvider>? renewalInfoProvider = null) =>
        new(
            managed.Object,
            config.Object,
            acme.Object,
            (iis ?? new Mock<IIisService>(MockBehavior.Strict)).Object,
            (certificateStore ?? new Mock<ICertificateStore>(MockBehavior.Strict)).Object,
            (notifier ?? new Mock<INotifier>()).Object,
            renewalInfoProvider?.Object);

    private static Mock<IConfigStore> MockConfig()
    {
        var config = new Mock<IConfigStore>(MockBehavior.Strict);
        config.Setup(value => value.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AppConfig { RenewalThresholdDays = 30 });
        return config;
    }

    private static ManagedCertificate CreateCertificate(DateTimeOffset expires) => new(
        "My Site",
        ["example.com"],
        "admin@example.com",
        "OLD",
        DateTimeOffset.UtcNow.AddDays(-60),
        expires);
}
