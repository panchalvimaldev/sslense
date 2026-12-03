using SSLense.Core.Acme;
using SSLense.Core.Certificates;
using SSLense.Core.Config;
using SSLense.Core.Errors;
using SSLense.Core.Iis;
using SSLense.Core.Renewal;
using SSLense.Core.Validation;
using SSLense.Core.WindowsServices;
using System.Net;

namespace SSLense.Core.Diagnostics;

/// <summary>Resolves host names; behind an interface so tests never depend on real DNS.</summary>
public interface IHostResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

internal sealed class DnsHostResolver : IHostResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);
}

internal sealed class HealthCheckService(
    IConfigStore configStore,
    IManagedCertificateStore managedStore,
    ICertificateTransactionJournal journal,
    IWindowsServiceManager serviceManager,
    IServiceHeartbeatStore heartbeatStore,
    IIisService iisService,
    ICertificateStore certificateStore,
    IPreflightService preflightService,
    IHostResolver hostResolver,
    HttpClient httpClient,
    ICertificateAuthorityRegistry authorities,
    IPendingRequestStore pendingRequests,
    Reminders.IServedCertificateCheck servedCheck,
    DnsValidation.IDnsScriptStore? scripts = null,
    IRemoteCertificateReader? remoteReader = null,
    IUpdateCheckService? updates = null) : IHealthCheckService
{
    private readonly DnsValidation.IDnsScriptStore _scripts = scripts ?? new DnsValidation.DnsScriptStore();

    /// <summary>The service runs only SSLense's own unchanged copy, so a problem here stops every renewal through it.</summary>
    private HealthCheckResult CheckDnsScript(string name, DnsValidation.DnsProviderProfile provider)
    {
        var problems = _scripts.Inspect(provider.Name, provider.ScriptSha256 ?? string.Empty);
        return problems.Count == 0
            ? Pass(name, $"SSLense's copy of the script is unchanged (SHA-256 starting {provider.ScriptSha256?[..Math.Min(16, provider.ScriptSha256.Length)]}).")
            : new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.DnsScriptRefused.Format($"{string.Join(" ", problems)} Renewals through this provider will stop until you take a new copy with " +
                $"'SSLense.Cli dns update-script --name \"{provider.Name}\" --script <path>'."));
    }

    // The service checks hourly; three missed cycles means it is stuck or not running its loop.
    private static readonly TimeSpan HeartbeatStaleAfter = TimeSpan.FromHours(3);
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(15);

    public Task<IReadOnlyList<HealthCheckResult>> RunAsync(
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(full: true, progress, cancellationToken);

    public Task<IReadOnlyList<HealthCheckResult>> RunQuickAsync(CancellationToken cancellationToken = default) =>
        RunCoreAsync(full: false, progress: null, cancellationToken);

    private async Task<IReadOnlyList<HealthCheckResult>> RunCoreAsync(
        bool full,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        var results = new List<HealthCheckResult>();

        async Task Check(string name, Func<Task<HealthCheckResult>> check)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ProgressEvent("health", $"Checking {name}."));
            try
            {
                results.Add(await check().ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                results.Add(new HealthCheckResult(name, HealthStatus.Fail, ErrorCode.Describe(exception)));
            }
        }

        if (full)
        {
            if (updates is not null)
            {
                await Check("SSLense version", async () => !await updates.IsOnAsync(cancellationToken).ConfigureAwait(false)
                    ? Pass("SSLense version", $"{updates.CurrentVersion}; the check for newer releases is off.")
                    : await updates.CheckWithReasonAsync(cancellationToken).ConfigureAwait(false) switch
                    {
                        { Update: { } update } => new HealthCheckResult("SSLense version", HealthStatus.Warning,
                            ErrorCodes.UpdateAvailable.Format($"SSLense {update.LatestVersion} is available; this is {update.CurrentVersion}."), update.ReleaseUrl.ToString()),
                        // Not knowing is not the same as up to date, so it is said, but it needs no attention: no certificate depends on it.
                        { Problem: { } problem } => new HealthCheckResult("SSLense version", HealthStatus.Pass,
                            $"{updates.CurrentVersion}; could not check for a newer release, which does not affect certificates. {problem} " +
                            "Allow HTTPS to api.github.com, github.com or docs.sslense.com, or turn the check off under Settings › General."),
                        _ => Pass("SSLense version", $"{updates.CurrentVersion}; no newer release was found.")
                    }).ConfigureAwait(false);
            }

            await Check("Administrator", () => Task.FromResult(CheckElevation())).ConfigureAwait(false);
        }

        await Check("Data folder permissions", () => Task.FromResult(CheckPermissions())).ConfigureAwait(false);

        AppConfig? config = null;
        await Check("Configuration", async () =>
        {
            config = await configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            return Pass("Configuration", "config.json is readable.");
        }).ConfigureAwait(false);

        foreach (var provider in config?.DnsProviders.Where(value => value.Provider == DnsValidation.DnsProviderType.Script) ?? [])
        {
            var name = $"DNS script: {provider.Name}";
            await Check(name, () => Task.FromResult(CheckDnsScript(name, provider))).ConfigureAwait(false);
        }

        IReadOnlyList<ManagedCertificate> certificates = [];
        await Check("Managed certificates", async () =>
        {
            certificates = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
            return Pass("Managed certificates", $"{certificates.Count} managed certificate(s).");
        }).ConfigureAwait(false);

        await Check("Interrupted operations", () => CheckJournalAsync(cancellationToken)).ConfigureAwait(false);
        await Check("Renewal service", () => CheckServiceAsync(certificates.Count, cancellationToken)).ConfigureAwait(false);
        await Check("Service heartbeat", () => CheckHeartbeatAsync(cancellationToken)).ConfigureAwait(false);

        // IIS, per-certificate, DNS, port 80, and network checks are slower and run only in the full check.
        if (full)
        {
            IReadOnlyList<IisSite> sites = [];
            await Check("IIS", async () =>
            {
                sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
                return Pass("IIS", $"IIS configuration is readable ({sites.Count} site(s)).");
            }).ConfigureAwait(false);

            foreach (var certificate in certificates)
            {
                var site = certificate.SiteName;
                if (certificate.Source == CertificateSource.Remote)
                {
                    // On another machine: only what it serves, and when that expires (docs/design/remote-certificates.md).
                    await Check($"Served by {certificate.Hosts[0]}:{certificate.RemotePort ?? 443}", () => CheckRemoteAsync(certificate, cancellationToken)).ConfigureAwait(false);
                    await Check($"Expiry: {site}", () => Task.FromResult(CheckExpiry(certificate))).ConfigureAwait(false);
                    continue;
                }

                await Check($"Certificate installed: {site}", () => CheckInstalledAsync(certificate, cancellationToken))
                    .ConfigureAwait(false);
                if (certificate.NoSite)
                {
                    // Nothing is bound in IIS; its deployment steps hand it to the services that use it.
                    await CheckNoSiteAsync(certificate, results, Check, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await Check($"HTTPS bindings: {site}", () => Task.FromResult(CheckBindings(certificate, sites)))
                    .ConfigureAwait(false);
                await Check($"Served certificate: {site}", () => CheckServedAsync(certificate, sites, cancellationToken))
                    .ConfigureAwait(false);
                if (Reminders.ServedCertificateCheck.DescribeSharing(certificate, sites, certificates) is { } shared)
                {
                    results.Add(new HealthCheckResult($"Shared certificate: {site}", HealthStatus.Warning, ErrorCodes.SharingNeedsAttention.Format(shared)));
                }

                if (FindUnmanagedCoveredHosts(certificate, sites) is { Length: > 0 } unmanaged)
                {
                    results.Add(new HealthCheckResult(
                        $"Wildcard coverage: {site}",
                        HealthStatus.Warning,
                        ErrorCodes.WildcardBindingUnmanaged.Format($"{string.Join(", ", unmanaged)} on this site {(unmanaged.Length == 1 ? "is" : "are")} covered by the wildcard, but SSLense does not manage the HTTPS binding."),
                        $"Issue the certificate again with those hosts in --hosts, for example 'SSLense.Cli issue --site \"{site}\" --force --hosts ...'."));
                }

                foreach (var target in certificate.AdditionalTargets ?? [])
                {
                    await CheckAdditionalSiteAsync(certificate, target, sites, results, Check, cancellationToken).ConfigureAwait(false);
                }

                await Check($"Expiry: {site}", () => Task.FromResult(CheckExpiry(certificate))).ConfigureAwait(false);
                if (certificate.Source == CertificateSource.Imported)
                {
                    await Check($"Certificate chain: {site}", () => CheckChainAsync(certificate, cancellationToken))
                        .ConfigureAwait(false);
                }
                else
                {
                    await Check($"Renewal history: {site}", () => Task.FromResult(CheckRenewalHistory(certificate)))
                        .ConfigureAwait(false);
                }

                foreach (var host in certificate.Hosts)
                {
                    await Check($"DNS: {host}", () => CheckDnsAsync(host, cancellationToken)).ConfigureAwait(false);
                }

                // Imported certificates are validated by their CA, and DNS certificates through DNS, not over HTTP on this server.
                if (certificate.Source == CertificateSource.Imported || certificate.ValidationMethod != ValidationMethod.Http01)
                {
                    continue;
                }

                // Port 80 reachability and challenge-folder access, exactly as checked before issuance.
                progress?.Report(new ProgressEvent("health", $"Running pre-flight checks for {site}."));
                try
                {
                    var checks = await (certificate.SelfHostedHttp ? preflightService.CheckAsync(site, certificate.Hosts, selfHosted: true, cancellationToken) : preflightService.CheckAsync(site, certificate.Hosts, cancellationToken))
                        .ConfigureAwait(false);
                    results.AddRange(checks
                        .Where(check => check.Name != "Administrator")
                        .Select(check => new HealthCheckResult(
                            $"{check.Name} ({site})",
                            check.Succeeded ? HealthStatus.Pass : HealthStatus.Fail,
                            check.Message)));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    results.Add(new HealthCheckResult($"Pre-flight ({site})", HealthStatus.Fail, ErrorCode.Describe(exception)));
                }
            }

            await Check("Pending certificate requests", () => CheckPendingRequestsAsync(cancellationToken)).ConfigureAwait(false);

            // Every CA that renews a managed certificate; Let's Encrypt staging when nothing is managed yet.
            var authorityIds = certificates
                .Where(value => value.Source == CertificateSource.Acme)
                .Select(value => value.AuthorityId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .DefaultIfEmpty(CertificateAuthorities.LetsEncryptStagingId);
            foreach (var authorityId in authorityIds)
            {
                await Check(
                        authorityId,
                        async () => await CheckAcmeAsync(
                                await authorities.GetAsync(authorityId, cancellationToken).ConfigureAwait(false),
                                cancellationToken)
                            .ConfigureAwait(false))
                    .ConfigureAwait(false);
            }
        }

        await Check("Notifications", () => Task.FromResult(CheckNotifications(config))).ConfigureAwait(false);
        await Check("Reminders", () => Task.FromResult(CheckReminders(config, certificates))).ConfigureAwait(false);
        return results;
    }

    /// <summary>Host names added to the site after a wildcard was issued are not bound automatically.</summary>
    private static string[] FindUnmanagedCoveredHosts(ManagedCertificate certificate, IReadOnlyList<IisSite> sites)
    {
        if (certificate.CertificateNames is not { } names)
        {
            return [];
        }

        var site = sites.FindSite(certificate.SiteName);
        return site is null
            ? []
            : site.Bindings
                .Where(binding => binding.Protocol is "http" or "https" && binding.HostName.Length > 0 && !binding.HostName.Contains('*'))
                .Select(binding => binding.HostName.ToLowerInvariant())
                .Distinct()
                .Where(host => CertificateInspector.Covers(names, host) &&
                               !certificate.Hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                .ToArray();
    }

    /// <summary>The same binding checks as the first site. A deleted site is a warning: it no longer has anything to serve.</summary>
    private async Task CheckAdditionalSiteAsync(
        ManagedCertificate certificate,
        CertificateTarget target,
        IReadOnlyList<IisSite> sites,
        List<HealthCheckResult> results,
        Func<string, Func<Task<HealthCheckResult>>, Task> check,
        CancellationToken cancellationToken)
    {
        if (sites.FindSite(target.SiteName) is null)
        {
            results.Add(new HealthCheckResult(
                $"HTTPS bindings: {target.SiteName}",
                HealthStatus.Warning,
                ErrorCodes.SharingSiteGone.Format($"IIS site '{target.SiteName}' uses the certificate for '{certificate.SiteName}' but no longer exists."),
                $"If it was deleted, run 'SSLense.Cli share remove --site \"{target.SiteName}\"'."));
            return;
        }

        var view = certificate with { SiteName = target.SiteName, Hosts = target.Hosts, AdditionalTargets = null };
        await check($"HTTPS bindings: {target.SiteName}", () => Task.FromResult(CheckBindings(view, sites))).ConfigureAwait(false);
        await check($"Served certificate: {target.SiteName}", () => CheckServedAsync(view, sites, cancellationToken)).ConfigureAwait(false);
        if (FindUnmanagedCoveredHosts(view, sites) is { Length: > 0 } unmanaged)
        {
            results.Add(new HealthCheckResult(
                $"Wildcard coverage: {target.SiteName}",
                HealthStatus.Warning,
                ErrorCodes.WildcardBindingUnmanaged.Format($"{string.Join(", ", unmanaged)} on this site {(unmanaged.Length == 1 ? "is" : "are")} covered by the wildcard, but SSLense does not manage the HTTPS binding.")));
        }
    }

    /// <summary>What IIS really serves from this server, which may differ from what visitors receive through a CDN or proxy.</summary>
    private async Task<HealthCheckResult> CheckServedAsync(
        ManagedCertificate certificate,
        IReadOnlyList<IisSite> sites,
        CancellationToken cancellationToken)
    {
        var name = $"Served certificate: {certificate.SiteName}";
        var site = sites.FindSite(certificate.SiteName);
        if (site is null || site.State != Reminders.ServedCertificateCheck.StartedState)
        {
            return Pass(name, site is null ? "Not checked: the IIS site was not found." : $"Not checked: the IIS site is {site.State}.");
        }

        return await servedCheck.CheckAsync(certificate, site, cancellationToken).ConfigureAwait(false) is { } problem
            ? new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.ServedCertificateMismatch.Format(problem),
                $"Compare the site's HTTPS bindings in IIS Manager with 'SSLense.Cli details --site \"{certificate.SiteName}\"'.")
            : Pass(name, "This server serves the expected certificate for every host name.");
    }

    /// <summary>
    /// Summarises the reminder settings, and warns about a certificate whose reminders are off or snoozed while it
    /// expires within a week: the one case a muted reminder would have mattered.
    /// </summary>
    private static HealthCheckResult CheckReminders(AppConfig? config, IReadOnlyList<ManagedCertificate> certificates)
    {
        const string name = "Reminders";
        if (config is null)
        {
            return new HealthCheckResult(name, HealthStatus.Warning, ErrorCodes.ConfigurationUnreadable.Format("Configuration could not be read."));
        }

        var settings = config.Reminders;
        var now = DateTimeOffset.UtcNow;
        var summary = $"Daily digest from {settings.SendAtHour:00}:00, starting {settings.StartDays} days before expiry, " +
                      $"repeating every {settings.RepeatDays} day(s).";
        var mutedSoon = certificates
            .Where(certificate => Reminders.ReminderDigestBuilder.IsMuted(certificate, now) &&
                                  certificate.NotAfter - now <= TimeSpan.FromDays(Reminders.ReminderDigestBuilder.DailyFinalDays))
            .ToArray();
        return mutedSoon.Length == 0
            ? Pass(name, summary)
            : new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.RemindersMutedBeforeExpiry.Format($"{summary} Reminders are off or snoozed for {string.Join(", ", mutedSoon.Select(certificate => $"'{certificate.SiteName}' (expires {certificate.NotAfter:yyyy-MM-dd})"))}."),
                "Turn its reminders back on in the certificate's Reminders tab, or with 'SSLense.Cli reminders site --site <site> --mode on'.");
    }

    private static HealthCheckResult CheckElevation() =>
        WindowsElevation.IsAdministrator()
            ? Pass("Administrator", "Running elevated.")
            : new HealthCheckResult(
                "Administrator",
                HealthStatus.Fail,
                ErrorCodes.NotAdministrator.Format("Not running as Administrator; several checks cannot read IIS or SSLense state."),
                "Run SSLense from an elevated terminal.");

    private static HealthCheckResult CheckPermissions()
    {
        var problems = DataDirectorySecurity.Verify();
        return problems.Count == 0
            ? Pass("Data folder permissions", $"'{AppPaths.DataDirectory}' is restricted to Administrators and SYSTEM.")
            : new HealthCheckResult(
                "Data folder permissions",
                HealthStatus.Fail,
                ErrorCodes.DataFolderPermissions.Format(string.Join(" ", problems.Take(3)) + (problems.Count > 3 ? $" (+{problems.Count - 3} more)" : string.Empty)),
                "Run 'SSLense.Cli secure-data' from an elevated terminal.");
    }

    /// <summary>The checks that apply to a certificate with no IIS site: no bindings or served-certificate checks.</summary>
    private static async Task CheckNoSiteAsync(
        ManagedCertificate certificate,
        List<HealthCheckResult> results,
        Func<string, Func<Task<HealthCheckResult>>, Task> check,
        CancellationToken cancellationToken)
    {
        var name = certificate.SiteName;
        await check($"Expiry: {name}", () => Task.FromResult(CheckExpiry(certificate))).ConfigureAwait(false);
        await check($"Renewal history: {name}", () => Task.FromResult(CheckRenewalHistory(certificate))).ConfigureAwait(false);
        results.Add(certificate switch
        {
            _ when !certificate.HasDeploymentSteps() => new HealthCheckResult(
                $"Deployment steps: {name}",
                HealthStatus.Warning,
                ErrorCodes.NoSiteNoSteps.Format("This certificate has no IIS site and no deployment steps, so nothing uses it after a renewal."),
                $"Add the steps that hand it to its service, for example 'SSLense.Cli deploy add --site \"{name}\" --script <path>'."),
            _ when certificate.HasPendingDeployment() => new HealthCheckResult(
                $"Deployment steps: {name}",
                HealthStatus.Fail,
                ErrorCodes.DeploymentPending.Format($"The deployment steps have not succeeded for this certificate. {certificate.Deployment?.LastError}".Trim()),
                $"Run 'SSLense.Cli deploy list --site \"{name}\"' to see why, then 'deploy run'."),
            _ => new HealthCheckResult($"Deployment steps: {name}", HealthStatus.Pass, "The deployment steps succeeded for this certificate.")
        });
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<HealthCheckResult> CheckJournalAsync(CancellationToken cancellationToken)

    {
        var pending = await journal.GetPendingAsync(cancellationToken).ConfigureAwait(false);
        return pending.Count == 0
            ? Pass("Interrupted operations", "No interrupted certificate operations.")
            : new HealthCheckResult(
                "Interrupted operations",
                HealthStatus.Warning,
                ErrorCodes.InterruptedOperations.Format($"{pending.Count} interrupted operation(s) for: " +
                string.Join(", ", pending.Select(value => value.Certificate.SiteName).Distinct()) + "."),
                "They are completed or rolled back automatically the next time the service, GUI, or CLI starts.");
    }

    private async Task<HealthCheckResult> CheckServiceAsync(int certificateCount, CancellationToken cancellationToken)
    {
        const string name = "Renewal service";
        return await serviceManager.GetStatusAsync(cancellationToken).ConfigureAwait(false) switch
        {
            WindowsServiceStatus.Running => Pass(name, "The SSLense service is running."),
            WindowsServiceStatus.NotInstalled => new HealthCheckResult(
                name,
                certificateCount > 0 ? HealthStatus.Fail : HealthStatus.Warning,
                ErrorCodes.ServiceNotInstalled.Format("The SSLense service is not installed, so certificates are not renewed automatically."),
                "Install SSLense with the MSI, or run 'SSLense.Cli install-service'."),
            WindowsServiceStatus.Stopped => new HealthCheckResult(
                name,
                certificateCount > 0 ? HealthStatus.Fail : HealthStatus.Warning,
                ErrorCodes.ServiceStopped.Format("The SSLense service is stopped, so certificates are not renewed automatically."),
                "Run 'SSLense.Cli start-service' or start it in services.msc."),
            var status => new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.ServiceStateUnusual.Format($"The SSLense service state is {status}."),
                "Check it again in a minute, or look in services.msc.")
        };
    }

    private async Task<HealthCheckResult> CheckHeartbeatAsync(CancellationToken cancellationToken)
    {
        const string name = "Service heartbeat";
        var heartbeat = await heartbeatStore.GetAsync(cancellationToken).ConfigureAwait(false);
        if (heartbeat?.LastCycleCompletedAt is not { } completed)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.NoRenewalCheckYet.Format("The service has not recorded a completed renewal check yet."),
                "If the service has been running for more than an hour, check the log in C:\\ProgramData\\SSLense\\logs.");
        }

        var age = DateTimeOffset.UtcNow - completed;
        var when = $"{completed:yyyy-MM-dd HH:mm} UTC ({FormatAge(age)} ago, version {heartbeat.Version})";
        if (age > HeartbeatStaleAfter)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.RenewalCheckOverdue.Format($"The last completed renewal check was {when}."),
                "The service checks hourly. Restart it, then check the log in C:\\ProgramData\\SSLense\\logs.");
        }

        return heartbeat.LastCycleSucceeded == false
            ? new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.RenewalCheckProblem.Format($"The last renewal check ran {when} but reported a problem: {heartbeat.LastCycleMessage}"),
                "See the per-certificate results below and the service log.")
            : Pass(name, $"The last renewal check completed {when}.");
    }

    private async Task<HealthCheckResult> CheckInstalledAsync(ManagedCertificate certificate, CancellationToken cancellationToken)
    {
        var name = $"Certificate installed: {certificate.SiteName}";
        var installed = await certificateStore.FindByThumbprintAsync(certificate.Thumbprint, cancellationToken)
            .ConfigureAwait(false);
        if (installed is null)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.CertificateNotInStore.Format($"Certificate {certificate.Thumbprint} is not in LocalMachine\\My."),
                Reinstall(certificate, $"Run 'SSLense.Cli renew --site \"{certificate.SiteName}\" --force' to issue and bind a new one."));
        }

        return installed.HasPrivateKey
            ? Pass(name, $"Certificate {certificate.Thumbprint} is installed with its private key.")
            : new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.CertificateHasNoPrivateKey.Format($"Certificate {certificate.Thumbprint} is installed without its private key."),
                Reinstall(certificate, $"Run 'SSLense.Cli renew --site \"{certificate.SiteName}\" --force'."));
    }

    private static HealthCheckResult CheckBindings(ManagedCertificate certificate, IReadOnlyList<IisSite> sites)
    {
        var name = $"HTTPS bindings: {certificate.SiteName}";
        var site = sites.FindSite(certificate.SiteName);
        if (site is null)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.IisSiteNotFound.Format($"IIS site '{certificate.SiteName}' no longer exists."),
                $"Remove the managed certificate with 'SSLense.Cli remove --site \"{certificate.SiteName}\" --yes', or recreate the site.");
        }

        var missing = certificate.Hosts
            .Where(host => !site.ServingBindings(host).Any(binding =>
                string.Equals(binding.CertificateThumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        return missing.Length == 0
            ? Pass(name, $"Every host is bound on port 443 to certificate {certificate.Thumbprint}.")
            : new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.BindingMissing.Format($"No HTTPS binding with the managed certificate for: {string.Join(", ", missing)}."),
                Reinstall(certificate, $"Run 'SSLense.Cli renew --site \"{certificate.SiteName}\" --force' to rebind."));
    }

    private static HealthCheckResult CheckExpiry(ManagedCertificate certificate)
    {
        var name = $"Expiry: {certificate.SiteName}";
        var days = (int)Math.Floor((certificate.NotAfter - DateTimeOffset.UtcNow).TotalDays);
        if (certificate.Source == CertificateSource.Imported)
        {
            var issued = $"Imported certificate from {certificate.Issuer ?? "an external CA"} expires {certificate.NotAfter:yyyy-MM-dd HH:mm} UTC";
            var replace = $"Order a replacement, then run 'SSLense.Cli csr --site \"{certificate.SiteName}\"' and 'complete', or 'import' a PFX.";
            return days < 0 ? new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.BoughtCertificateExpiring.Format($"{issued} and has expired."), replace)
                : days <= 7 ? new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.BoughtCertificateExpiring.Format($"{issued} ({days} days left)."), replace)
                : days <= 30 ? new HealthCheckResult(name, HealthStatus.Warning, ErrorCodes.BoughtCertificateExpiring.Format($"{issued} ({days} days left)."), replace)
                : Pass(name, $"{issued} ({days} days left). It is renewed manually.");
        }

        var environment = CertificateAuthorities.Label(certificate.AuthorityId);
        var expires = $"{environment} certificate expires {certificate.NotAfter:yyyy-MM-dd HH:mm} UTC";
        if (certificate.ValidationMethod == ValidationMethod.Dns01Manual)
        {
            var renew = $"Renew it by hand: '{ManualDnsRenewal.Command(certificate)}'.";
            return days < 0 ? new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.ManualDnsCertificateExpiring.Format($"{expires} and has expired."), renew)
                : days <= 7 ? new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.ManualDnsCertificateExpiring.Format($"{expires} ({days} days left)."), renew)
                : days <= 30 ? new HealthCheckResult(name, HealthStatus.Warning, ErrorCodes.ManualDnsCertificateExpiring.Format($"{expires} ({days} days left)."), renew)
                : Pass(name, $"{expires} ({days} days left). It uses manual DNS validation, so it is renewed by hand.");
        }

        return ExpiryLevels.GetLevel(certificate, DateTimeOffset.UtcNow) switch
        {
            ExpiryWarningLevel.None => Pass(name, $"{expires} ({days} days left)."),
            ExpiryWarningLevel.Warning => new HealthCheckResult(
                name, HealthStatus.Warning, ErrorCodes.AutomaticCertificateNotRenewed.Format($"{expires} ({days} days left) and has not been renewed yet."),
                "Check the renewal history below; renew manually if it keeps failing."),
            ExpiryWarningLevel.Critical => new HealthCheckResult(
                name, HealthStatus.Fail, ErrorCodes.AutomaticCertificateNotRenewed.Format($"{expires} ({Math.Max(days, 0)} days left)."),
                $"Renew now: 'SSLense.Cli renew --site \"{certificate.SiteName}\" --force'."),
            _ => new HealthCheckResult(
                name, HealthStatus.Fail, ErrorCodes.AutomaticCertificateNotRenewed.Format($"{environment} certificate expired {certificate.NotAfter:yyyy-MM-dd HH:mm} UTC."),
                $"Renew now: 'SSLense.Cli renew --site \"{certificate.SiteName}\" --force'.")
        };
    }

    /// <summary>The fix for a missing or unbound certificate: renew for ACME certificates, reinstall for imported ones.</summary>
    private static string Reinstall(ManagedCertificate certificate, string acmeFix) =>
        certificate.Source == CertificateSource.Imported
            ? $"Reinstall it with 'SSLense.Cli import --site \"{certificate.SiteName}\" --pfx <file>', or create a request with " +
              "'csr' and install the issued certificate with 'complete'."
            : certificate.ValidationMethod == ValidationMethod.Dns01Manual
                ? $"Renew it by hand: '{ManualDnsRenewal.Command(certificate)}'."
                : acmeFix;

    private async Task<HealthCheckResult> CheckRemoteAsync(ManagedCertificate certificate, CancellationToken cancellationToken)
    {
        var host = certificate.Hosts[0];
        var port = certificate.RemotePort ?? 443;
        var name = $"Served by {host}:{port}";
        if (remoteReader is null)
        {
            return new HealthCheckResult(name, HealthStatus.Warning, ErrorCodes.RemoteUnreachable.Format("This SSLense process cannot read certificates on other machines."));
        }

        try
        {
            using var served = await remoteReader.ReadAsync(host, port, cancellationToken).ConfigureAwait(false);
            return string.Equals(served.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)
                ? Pass(name, $"Serves the watched certificate, which expires {certificate.NotAfter:yyyy-MM-dd}.")
                : new HealthCheckResult(name, HealthStatus.Warning,
                    ErrorCodes.ServedCertificateMismatch.Format($"Serves another certificate, which expires {served.NotAfter.ToUniversalTime():yyyy-MM-dd}."),
                    "The daily check takes the new certificate over; or run the reminder check now with 'SSLense.Cli reminders preview'.");
        }
        catch (SslenseException exception)
        {
            return new HealthCheckResult(name, HealthStatus.Fail, exception.Message, $"Check that this server can reach {host} on port {port}.");
        }
    }

    private async Task<HealthCheckResult> CheckChainAsync(ManagedCertificate certificate, CancellationToken cancellationToken)
    {
        var name = $"Certificate chain: {certificate.SiteName}";
        using var installed = await certificateStore.OpenAsync(certificate.Thumbprint, cancellationToken).ConfigureAwait(false);
        if (installed is null)
        {
            return new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.CertificateNotInStore.Format($"Certificate {certificate.Thumbprint} is not installed."), Reinstall(certificate, string.Empty));
        }

        // Intermediates are looked up in the machine stores, as HTTP.sys does when it sends the chain.
        return CertificateInspector.GetChainProblem(installed, []) is { } problem
            ? new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.ChainProblem.Format(problem),
                "Without the intermediate certificate, some browsers and most API clients reject the site. Reinstall with the " +
                "bundle: 'SSLense.Cli complete ... --chain <bundle>', or 'import' a PFX that includes the chain.")
            : Pass(name, "The certificate chains to a trusted root.");
    }

    private async Task<HealthCheckResult> CheckPendingRequestsAsync(CancellationToken cancellationToken)
    {
        const string name = "Pending certificate requests";
        var requests = await pendingRequests.GetAllAsync(cancellationToken).ConfigureAwait(false);
        if (requests.Count == 0)
        {
            return Pass(name, "No certificate requests are waiting for a certificate.");
        }

        var stale = requests.Where(request => DateTimeOffset.UtcNow - request.CreatedAt > TimeSpan.FromDays(30)).ToArray();
        var list = string.Join(", ", requests.Select(request => $"{request.SiteName} ({request.CreatedAt:yyyy-MM-dd})"));
        return stale.Length == 0
            ? Pass(name, $"Waiting for the certificate authority: {list}.")
            : new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.StalePendingRequests.Format($"Requests older than 30 days: {string.Join(", ", stale.Select(request => request.SiteName))}."),
                "Install the issued certificate with 'SSLense.Cli complete', or remove the request with 'SSLense.Cli cancel-request'.");
    }

    private static HealthCheckResult CheckRenewalHistory(ManagedCertificate certificate)
    {
        var name = $"Renewal history: {certificate.SiteName}";
        if (certificate.ConsecutiveFailures == 0)
        {
            return Pass(name, certificate.LastRenewalSucceeded == true
                ? "The last renewal succeeded."
                : "No failed renewal attempts.");
        }

        var next = certificate.NextRetryAt is { } retryAt ? $" Next automatic attempt: {retryAt:yyyy-MM-dd HH:mm} UTC." : string.Empty;
        return new HealthCheckResult(
            name,
            certificate.ConsecutiveFailures >= 3 ? HealthStatus.Fail : HealthStatus.Warning,
            ErrorCodes.RenewalFailing.Format($"{certificate.ConsecutiveFailures} consecutive failed renewal(s). Last error: {certificate.LastRenewalMessage}{next}"),
            "Fix the cause shown in the error, then run 'SSLense.Cli renew --site \"" + certificate.SiteName + "\"'.");
    }

    private async Task<HealthCheckResult> CheckDnsAsync(string host, CancellationToken cancellationToken)
    {
        var name = $"DNS: {host}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(NetworkTimeout);
        try
        {
            var addresses = await hostResolver.ResolveAsync(host, timeout.Token).ConfigureAwait(false);
            return addresses.Length == 0
                ? new HealthCheckResult(name, HealthStatus.Fail, ErrorCodes.HostDoesNotResolve.Format($"'{host}' has no DNS addresses."), "Add an A or AAAA record for the host.")
                : Pass(name, $"Resolves to {string.Join(", ", addresses.Take(4).Select(value => value.ToString()))}.");
        }
        catch (Exception exception) when (exception is System.Net.Sockets.SocketException ||
                                          exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.HostDoesNotResolve.Format($"'{host}' does not resolve: {exception.Message}"),
                "Check the DNS record for the host, or the tunnel route that publishes it.");
        }
    }

    private async Task<HealthCheckResult> CheckAcmeAsync(CertificateAuthority authority, CancellationToken cancellationToken)
    {
        // A directory GET creates nothing and needs no account; it only proves outbound HTTPS works.
        var name = authority.Name;
        var isLetsEncrypt = authority.Id is CertificateAuthorities.LetsEncryptId or CertificateAuthorities.LetsEncryptStagingId;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(NetworkTimeout);
        try
        {
            using var request = AcmeHttp.Get(authority.DirectoryUri);
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? Pass(name, $"The ACME directory responded with HTTP {(int)response.StatusCode}.")
                : new HealthCheckResult(
                    name,
                    HealthStatus.Fail,
                    ErrorCodes.AcmeDirectoryHttpError.Format($"The ACME directory responded with HTTP {(int)response.StatusCode}."),
                    isLetsEncrypt
                        ? "Check https://letsencrypt.status.io for outages, and any outbound proxy."
                        : "Check the certificate authority's status page for outages, and any outbound proxy.");
        }
        catch (Exception exception) when (exception is HttpRequestException ||
                                          exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(
                name,
                HealthStatus.Fail,
                ErrorCodes.AcmeDirectoryUnreachable.Format($"Could not reach {authority.DirectoryUri}: {exception.Message}"),
                $"Allow outbound HTTPS (port 443) to {authority.DirectoryUri.Host}, and check DNS, proxy, and TLS-inspection settings.");
        }
    }

    private static HealthCheckResult CheckNotifications(AppConfig? config)
    {
        const string name = "Notifications";
        if (config is null)
        {
            return new HealthCheckResult(name, HealthStatus.Warning, ErrorCodes.ConfigurationUnreadable.Format("Configuration could not be read."));
        }

        var notifications = config.Notifications;
        var channels = new List<string>();
        if (notifications.Email is { } email)
        {
            channels.Add($"email via {email.Host}");
        }

        channels.AddRange(notifications.Chat.Select(Notifications.Notifier.DescribeChat));
        if (notifications.Heartbeat is not null)
        {
            channels.Add("heartbeat");
        }

        var eventLog = notifications.EventLogEnabled ? "The Windows Event Log also records every notification." : "The Windows Event Log is turned off.";
        if (channels.Count > 0)
        {
            return Pass(name, $"Configured: {string.Join(", ", channels)}. {eventLog} Use 'SSLense.Cli notifications test' to check delivery.");
        }

        const string fix = "Add email, Teams, Slack, ntfy, or a heartbeat with 'SSLense.Cli notifications' or in Settings.";
        return notifications.EventLogEnabled
            ? new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.OnlyEventLog.Format("Problems are only written to the Windows Event Log, so nobody is alerted unless that log is monitored."),
                fix)
            : new HealthCheckResult(
                name,
                HealthStatus.Warning,
                ErrorCodes.NoNotificationChannels.Format("No notification channel is configured and the Event Log is off, so renewal failures and expiry warnings are recorded only in SSLense's own log."),
                fix);
    }

    private static HealthCheckResult Pass(string name, string message) => new(name, HealthStatus.Pass, message);

    private static string FormatAge(TimeSpan age) =>
        age.TotalMinutes < 90 ? $"{Math.Max(0, (int)age.TotalMinutes)} min" :
        age.TotalHours < 48 ? $"{(int)age.TotalHours} h" :
        $"{(int)age.TotalDays} days";
}
