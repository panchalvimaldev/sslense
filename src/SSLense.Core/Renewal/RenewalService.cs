using SSLense.Core.Acme;
using SSLense.Core.Certificates;
using SSLense.Core.Config;
using SSLense.Core.Errors;
using SSLense.Core.Iis;
using SSLense.Core.Notifications;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SSLense.Core.Renewal;

internal sealed class RenewalService : IRenewalService
{
    // Failure 1 and 2 retry quickly; later failures settle into a steady cadence that stays well
    // inside Let's Encrypt's failed-validation limits.
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6)
    ];

    private static readonly TimeSpan RateLimitedRetryDelay = TimeSpan.FromHours(24);
    private static readonly TimeSpan UrgentWindow = TimeSpan.FromDays(2);
    private static readonly TimeSpan UrgentRetryDelay = TimeSpan.FromHours(1);

    /// <summary>Scheduled runs notify on this failure and then about once a day while failures continue.</summary>
    private const int NotifyAfterFailures = 3;

    private readonly IManagedCertificateStore _managedStore;
    private readonly ICertificateHistoryStore? _history;
    private readonly IConfigStore _configStore;
    private readonly IAcmeService _acmeService;
    private readonly IIisService _iisService;
    private readonly ICertificateStore _certificateStore;
    private readonly INotifier _notifier;
    private readonly IRenewalInfoProvider _renewalInfoProvider;
    private readonly ICertificateAuthorityRegistry _authorities;
    private readonly ICertificateSharingService? _sharing;
    private readonly Reminders.IReminderStateStore? _reminderState;

    /// <summary>The server's time zone, in which the maintenance window is set; tests choose one.</summary>
    internal TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    public RenewalService(
        IManagedCertificateStore managedStore,
        IConfigStore configStore,
        IAcmeService acmeService,
        IIisService iisService,
        ICertificateStore certificateStore,
        INotifier notifier,
        IRenewalInfoProvider? renewalInfoProvider = null,
        ICertificateAuthorityRegistry? authorities = null,
        ICertificateSharingService? sharing = null,
        ICertificateHistoryStore? history = null,
        Reminders.IReminderStateStore? reminderState = null)
    {
        _history = history;
        _reminderState = reminderState;
        _sharing = sharing;
        _managedStore = managedStore;
        _configStore = configStore;
        _acmeService = acmeService;
        _iisService = iisService;
        _certificateStore = certificateStore;
        _notifier = notifier;
        _renewalInfoProvider = renewalInfoProvider ?? new NoOpRenewalInfoProvider();
        _authorities = authorities ?? CertificateAuthorityRegistry.BuiltInOnly;
    }

    public async Task<IReadOnlyList<ManagedCertificateStatus>> GetStatusAsync(
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var records = await _managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var checks = await GetReminderStateAsync(cancellationToken).ConfigureAwait(false);
        var statuses = new List<ManagedCertificateStatus>();
        foreach (var value in records.OrderBy(value => value.NotAfter))
        {
            var authority = await _authorities.DescribeAsync(value, cancellationToken).ConfigureAwait(false);
            statuses.Add(new ManagedCertificateStatus(
                value.SiteName,
                value.Hosts,
                value.NotBefore,
                value.NotAfter,
                (int)Math.Floor((value.NotAfter - now).TotalDays),
                value.Thumbprint,
                value.LastRenewalAttempt,
                value.LastRenewalSucceeded,
                value.LastRenewalMessage,
                value.AuthorityId,
                value.ConsecutiveFailures,
                value.NextRetryAt,
                authority.Name,
                authority.IsTest,
                value.Source,
                value.Issuer,
                value.Reminders,
                value.SnoozedUntil,
                value.LastRemindedAt,
                value.ValidationMethod,
                value.CertificateNames,
                value.AdditionalTargets,
                value.SitePendingSince,
                value.DeploymentSteps?.Count ?? 0,
                value.Deployment,
                value.HasPendingDeployment(),
                value.NoSite,
                value.ExportableKey,
                value.KeyType,
                value.PreferredChain,
                value.Profile,
                value.ReuseKey,
                value.RemotePort,
                checks?.ReadinessProblem(value.SiteName),
                checks?.ServedProblem(value.SiteName),
                checks?.LastChecksDate));
        }

        return statuses;
    }

    /// <summary>The daily checks' last findings. A state file that cannot be read must not stop the certificates from being listed.</summary>
    private async Task<Reminders.ReminderState?> GetReminderStateAsync(CancellationToken cancellationToken)
    {
        if (_reminderState is null)
        {
            return null;
        }

        try
        {
            return await _reminderState.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<RenewalResult>> RenewAsync(
        RenewalRequest request,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var records = await _managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var selected = request.All
            ? records
            : records.Where(value => value.ManagesSite(request.SiteName!)).ToArray();
        if (!request.All && selected.Count == 0)
        {
            throw ManagedCertificateNotFound.Create(request.SiteName!, records);
        }

        var config = await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (config.RenewalThresholdDays < 0)
        {
            throw new InvalidDataException("RenewalThresholdDays cannot be negative.");
        }

        var results = new List<RenewalResult>();
        foreach (var certificate in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CatchUpSitesLeftBehindAsync(certificate, progress, cancellationToken).ConfigureAwait(false);

            // A certificate on another machine is renewed there; SSLense only watches it (docs/design/remote-certificates.md).
            if (certificate.Source == CertificateSource.Remote)
            {
                results.Add(new RenewalResult(
                    certificate.SiteName,
                    false,
                    true,
                    $"Skipped: served by {certificate.Hosts[0]}:{certificate.RemotePort ?? 443}, another machine, where it is renewed. SSLense watches it and reminds you.",
                    certificate.Thumbprint));
                continue;
            }

            // No CA renews an imported certificate for SSLense; the reminder digest reminds the administrator instead.
            if (certificate.Source == CertificateSource.Imported)
            {
                results.Add(new RenewalResult(
                    certificate.SiteName,
                    false,
                    true,
                    "Skipped: a certificate from another provider, renewed by hand. Order the replacement from " +
                    $"{certificate.Issuer ?? "the provider"}, then select the certificate in the app and use Install renewal, or use 'SSLense.Cli csr --site \"{certificate.SiteName}\"' then 'complete'.",
                    certificate.Thumbprint));
                continue;
            }

            // Each manual validation needs a person to create DNS records, so renewal never runs on its own.
            if (certificate.ValidationMethod == ValidationMethod.Dns01Manual)
            {
                results.Add(new RenewalResult(
                    certificate.SiteName,
                    false,
                    true,
                    $"Skipped: this certificate uses manual DNS validation. Renew it by hand with '{ManualDnsRenewal.Command(certificate)}'.",
                    certificate.Thumbprint));
                continue;
            }

            // Only the service honors the saved backoff; an administrator renewing by hand means "now".
            if (request.Scheduled && !request.Force &&
                certificate.NextRetryAt is { } retryAt && DateTimeOffset.UtcNow < retryAt)
            {
                results.Add(new RenewalResult(
                    certificate.SiteName,
                    false,
                    false,
                    certificate.ConsecutiveFailures == 0
                        ? $"Waiting: renewal is held until {retryAt:yyyy-MM-dd HH:mm} UTC after a rollback. Renew by hand to renew now."
                        : $"Waiting: attempt {certificate.ConsecutiveFailures + 1} is scheduled for " +
                          $"{retryAt:yyyy-MM-dd HH:mm} UTC after {certificate.ConsecutiveFailures} failure(s).",
                    certificate.Thumbprint,
                    // A hold after a rollback was chosen; a backoff after failures is still failing.
                    Waiting: certificate.ConsecutiveFailures == 0));
                continue;
            }

            var renewalAt = request.Force
                ? DateTimeOffset.MinValue
                : await GetRenewalTimeAsync(certificate, config, progress, cancellationToken)
                    .ConfigureAwait(false);
            if (!request.Force && DateTimeOffset.UtcNow < renewalAt)
            {
                results.Add(new RenewalResult(
                    certificate.SiteName,
                    false,
                    true,
                    $"Skipped: renewal is scheduled for {renewalAt:yyyy-MM-dd HH:mm} UTC " +
                    $"(certificate expires {certificate.NotAfter:yyyy-MM-dd}).",
                    certificate.Thumbprint));
                continue;
            }

            // A scheduled renewal that is due waits for the maintenance window, but never so close to expiry that it
            // could expire waiting. A renewal started by an administrator runs now.
            if (request.Scheduled && !request.Force && config.MaintenanceWindow is { } maintenance)
            {
                if (maintenance.Wait(certificate, DateTimeOffset.UtcNow, TimeZone) is { } wait)
                {
                    // Waiting for the window is only a wait when nothing has failed: a renewal that failed and now waits
                    // for the next window is still failing, so the heartbeat and monitoring must keep saying so.
                    var failing = certificate.ConsecutiveFailures > 0;
                    results.Add(new RenewalResult(
                        certificate.SiteName,
                        false,
                        false,
                        failing ? $"{wait.Reason} The last {certificate.ConsecutiveFailures} attempt(s) failed: {certificate.LastRenewalMessage}" : wait.Reason,
                        certificate.Thumbprint,
                        Waiting: !failing));
                    continue;
                }

                if (!maintenance.IsOpen(DateTimeOffset.UtcNow, TimeZone))
                {
                    progress?.Report(new ProgressEvent(
                        "schedule",
                        $"Renewing {certificate.SiteName} outside the maintenance window: it expires {certificate.NotAfter:yyyy-MM-dd HH:mm} UTC, " +
                        "too soon to wait for the next one."));
                }
            }

            results.Add(await RenewOneAsync(certificate, request.Scheduled, progress, cancellationToken)
                .ConfigureAwait(false));
        }

        return results;
    }

    private async Task<RenewalResult> RenewOneAsync(
        ManagedCertificate certificate,
        bool scheduled,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            progress?.Report(new ProgressEvent(
                "renewal",
                $"Renewing {certificate.SiteName} (attempt {certificate.ConsecutiveFailures + 1})."));
            var issued = await _acmeService.IssueAsync(
                    new AcmeIssueRequest(
                        certificate.SiteName,
                        certificate.Hosts,
                        certificate.Email,
                        certificate.OutputDirectory,
                        true,
                        certificate.AuthorityId,
                        certificate.Thumbprint,
                        certificate.ValidationMethod,
                        CertificateNames: certificate.CertificateNames,
                        NoSite: certificate.NoSite,
                        ExportableKey: certificate.ExportableKey,
                        KeyType: certificate.KeyType,
                        PreferredChain: certificate.PreferredChain,
                        Profile: certificate.Profile,
                        ReuseKey: certificate.ReuseKey,
                        SelfHostedHttp: certificate.SelfHostedHttp,

                        // Confirmed when the certificate was first issued from this CA.
                        AcceptProductionRisk: true),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
            var newThumbprint = issued.CertificateThumbprint
                ?? throw new SslenseException(ErrorCodes.RenewedWithoutThumbprint, "The renewed certificate has no thumbprint.");

            IReadOnlyList<LeftOutSite> leftOut = issued.LeftOutSites ?? [];
            var keyNotice = issued.KeyReused == false
                ? "The private key could not be reused, so the certificate has a new key; update any pins or TLSA records."
                : null;
            // Kept while deployment steps are pending: services such as Remote Desktop may still use it.
            var cleanupMessage = issued.PreviousCertificateKept
                ? null
                : await RemoveOldCertificateIfUnusedAsync(
                    certificate.Thumbprint,
                    newThumbprint,
                    leftOut.Select(site => site.SiteName).ToArray(),
                    cancellationToken)
                .ConfigureAwait(false);
            await TryNotifyAsync(
                    new NotificationMessage(
                        NotificationKind.RenewalSuccess,
                        $"SSLense renewal succeeded: {certificate.SiteName}",
                        $"The {CertificateAuthorities.Label(certificate.AuthorityId)} certificate for {certificate.DescribeSites()} " +
                        $"was renewed successfully. New thumbprint: {newThumbprint}." +
                        (cleanupMessage is null ? string.Empty : $" {cleanupMessage}") +
                        (issued.Deployment is { } steps ? $" {steps.Message}" : string.Empty) +
                        (keyNotice is null ? string.Empty : $" {keyNotice}")),
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
            var leftOutMessage = DescribeLeftOut(leftOut, certificate.NotAfter);
            if (leftOutMessage is not null)
            {
                // Sent every time: the renewal looks successful, but these sites will still expire.
                await TryNotifyAsync(
                        new NotificationMessage(
                            NotificationKind.RenewalFailure,
                            $"SSLense: sites left on the old certificate: {string.Join(", ", leftOut.Select(site => site.SiteName))}",
                            leftOutMessage),
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return new RenewalResult(
                certificate.SiteName,
                true,
                true,
                string.Join(" ", new[] { cleanupMessage ?? (certificate.NoSite ? "Renewed successfully." : "Renewed and rebound successfully."), leftOutMessage, issued.Deployment?.Message, keyNotice }.OfType<string>()),
                certificate.Thumbprint,
                newThumbprint);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CertificateStateChangedException exception)
        {
            return new RenewalResult(
                certificate.SiteName,
                false,
                true,
                $"Skipped: {exception.Message}",
                certificate.Thumbprint);
        }
        catch (Exception exception)
        {
            return await RecordFailureAsync(certificate, exception, scheduled, progress).ConfigureAwait(false);
        }
    }

    private async Task<RenewalResult> RecordFailureAsync(
        ManagedCertificate certificate,
        Exception exception,
        bool scheduled,
        IProgress<ProgressEvent>? progress)
    {
        var now = DateTimeOffset.UtcNow;
        var rateLimited = exception is AcmeRateLimitedException;
        var retryAfter = (exception as AcmeRetryLaterException)?.RetryAt - now;
        var failures = certificate.ConsecutiveFailures + 1;
        var usedUpCertificate = certificate.IsShared() && exception is IisBindingException;
        var nextRetryAt = now + GetRetryDelay(failures, rateLimited, certificate.NotAfter - now, usedUpCertificate, retryAfter);

        // A CA may ask for short waits; only the first limit in a row, or a long wait, is worth a message of its own.
        var notableLimit = rateLimited &&
            (certificate.LastRenewalSucceeded != false ||
             certificate.LastRenewalMessage?.StartsWith(ErrorCodes.AcmeRateLimited.Code, StringComparison.Ordinal) != true ||
             nextRetryAt - now >= RateLimitedRetryDelay);
        var updated = await _managedStore.RecordRenewalFailureAsync(
                certificate.SiteName,
                now,
                ErrorCode.Describe(exception),
                nextRetryAt,
                CancellationToken.None)
            .ConfigureAwait(false);
        failures = updated?.ConsecutiveFailures ?? failures;
        await _history.TryAddAsync(new CertificateHistoryEntry(
                now, certificate.Id, certificate.SiteName, CertificateHistoryKind.RenewalFailed,
                $"Renewal attempt {failures} failed: {ErrorCode.Describe(exception)}", certificate.Thumbprint, NotAfter: certificate.NotAfter))
            .ConfigureAwait(false);

        var message = $"{ErrorCode.Describe(exception)} Next automatic attempt: {nextRetryAt:yyyy-MM-dd HH:mm} UTC.";
        progress?.Report(new ProgressEvent("retry", $"Renewal failed for {certificate.SiteName}. {message}"));
        if (ShouldNotifyFailure(failures, scheduled, notableLimit))
        {
            await TryNotifyAsync(
                    new NotificationMessage(
                        NotificationKind.RenewalFailure,
                        $"SSLense renewal failed: {certificate.SiteName}",
                        $"The {CertificateAuthorities.Label(certificate.AuthorityId)} certificate renewal for {certificate.DescribeSites()} " +
                        $"has failed {failures} consecutive time(s). " +
                        $"The existing IIS binding was retained. The certificate expires at {certificate.NotAfter:O}. " +
                        $"Error: {message}"),
                    progress,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }

        return new RenewalResult(
            certificate.SiteName,
            true,
            false,
            message,
            certificate.Thumbprint);
    }

    /// <param name="usedUpCertificate">
    /// A shared certificate was issued and could not be used. Each retry would use another of the CA's weekly certificates,
    /// so it waits a day, until close to expiry.
    /// </param>
    /// <param name="retryAfter">How long the CA asked to be left alone. SSLense never asks sooner, even close to expiry.</param>
    internal static TimeSpan GetRetryDelay(int consecutiveFailures, bool rateLimited, TimeSpan remainingLifetime, bool usedUpCertificate = false, TimeSpan? retryAfter = null)
    {
        if (rateLimited)
        {
            return retryAfter ?? RateLimitedRetryDelay;
        }

        var delay = usedUpCertificate
            ? RateLimitedRetryDelay
            : RetryDelays[Math.Clamp(consecutiveFailures, 1, RetryDelays.Length) - 1];

        // Close to expiry, keep trying hourly, unless the CA asked for longer.
        if (remainingLifetime < UrgentWindow && delay > UrgentRetryDelay)
        {
            delay = UrgentRetryDelay;
        }

        return retryAfter > delay ? retryAfter.Value : delay;
    }

    internal static bool ShouldNotifyFailure(int consecutiveFailures, bool scheduled, bool notableLimit) =>
        !scheduled || notableLimit || consecutiveFailures == NotifyAfterFailures ||
        (consecutiveFailures > NotifyAfterFailures && (consecutiveFailures - NotifyAfterFailures) % 4 == 0);

    private async Task CatchUpSitesLeftBehindAsync(
        ManagedCertificate certificate,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        if (_sharing is null || !certificate.HasPendingSites())
        {
            return;
        }

        try
        {
            var moved = await _sharing.CatchUpAsync(certificate.SiteName, progress, cancellationToken).ConfigureAwait(false);
            if (moved.Count > 0)
            {
                await TryNotifyAsync(
                        new NotificationMessage(
                            NotificationKind.RenewalSuccess,
                            $"SSLense: sites caught up: {string.Join(", ", moved)}",
                            $"{string.Join(", ", moved.Select(site => $"'{site}'"))} now {(moved.Count == 1 ? "uses" : "use")} the current certificate for {certificate.SiteName}."),
                        progress,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            progress?.Report(new ProgressEvent("binding", $"Sites left behind on '{certificate.SiteName}' could not be checked: {exception.Message}"));
        }
    }

    private static string? DescribeLeftOut(IReadOnlyList<LeftOutSite> leftOut, DateTimeOffset previousExpiry) =>
        leftOut.Count == 0
            ? null
            // The alert and the result carry the code too, like every problem SSLense explains (docs/design/error-codes.md).
            : ErrorCodes.SharingNeedsAttention.Format(
                $"These IIS sites stay on the previous certificate, which expires on {previousExpiry:yyyy-MM-dd}: " +
                $"{string.Join(" ", leftOut.Select(site => $"'{site.SiteName}': {site.Reason}"))} " +
                "SSLense keeps trying to move them. Fix the site, or stop sharing with 'SSLense.Cli share remove --site <site>'.");

    private async Task TryNotifyAsync(
        NotificationMessage message,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            await _notifier.NotifyAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            progress?.Report(new ProgressEvent(
                "notification",
                $"Notification could not be sent: {exception.Message}"));
        }
    }

    public async Task<DateTimeOffset> GetScheduledRenewalAsync(
        ManagedCertificate certificate,
        CancellationToken cancellationToken = default)
    {
        var config = await _configStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        return await GetRenewalTimeAsync(certificate, config, progress: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DateTimeOffset> GetRenewalTimeAsync(
        ManagedCertificate certificate,
        AppConfig config,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        var window = await _renewalInfoProvider
            .GetWindowAsync(certificate, cancellationToken)
            .ConfigureAwait(false);
        if (window is not null)
        {
            var selected = SelectTimeInWindow(window, certificate.Thumbprint);
            progress?.Report(new ProgressEvent(
                "schedule",
                $"ACME ARI scheduled {certificate.SiteName} for {selected:yyyy-MM-dd HH:mm} UTC."));
            return selected;
        }

        var fallback = GetFallbackRenewalTime(certificate, config.RenewalThresholdDays);
        progress?.Report(new ProgressEvent(
            "schedule",
            $"ARI is unavailable for {certificate.SiteName}; using the lifetime-relative fallback " +
            $"of {fallback:yyyy-MM-dd HH:mm} UTC."));
        return fallback;
    }

    /// <summary>
    /// When to renew without a renewal window from the CA: the configured days before expiry, capped at a third of the
    /// lifetime so short-lived certificates are not renewed too early.
    /// </summary>
    internal static DateTimeOffset GetFallbackRenewalTime(ManagedCertificate certificate, int renewalThresholdDays)
    {
        var lifetime = certificate.NotAfter - certificate.NotBefore;
        var relativeLeadDays = Math.Max(1, lifetime.TotalDays / 3d);
        var configuredLeadDays = Math.Max(1, renewalThresholdDays);
        return certificate.NotAfter.AddDays(-Math.Min(configuredLeadDays, relativeLeadDays));
    }

    internal static DateTimeOffset SelectTimeInWindow(RenewalWindow window, string seed)
    {
        if (window.End <= window.Start)
        {
            throw new ArgumentException("The renewal window end must be after its start.", nameof(window));
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var sample = BinaryPrimitives.ReadUInt64BigEndian(hash);
        var fraction = sample / (double)ulong.MaxValue;
        return window.Start + TimeSpan.FromTicks((long)((window.End - window.Start).Ticks * fraction));
    }

    private async Task<string?> RemoveOldCertificateIfUnusedAsync(
        string oldThumbprint,
        string newThumbprint,
        IReadOnlyList<string> sitesLeftOut,
        CancellationToken cancellationToken)
    {
        var message = await ReplacedCertificateCleanup
            .RemoveIfUnusedAsync(_iisService, _certificateStore, oldThumbprint, newThumbprint, cancellationToken, sitesLeftOut)
            .ConfigureAwait(false);
        return message is null ? null : $"Renewed successfully; {message}";
    }

    private static void ValidateRequest(RenewalRequest request)
    {
        var hasSite = !string.IsNullOrWhiteSpace(request.SiteName);
        if (request.All == hasSite)
        {
            throw new ArgumentException(ErrorCodes.RenewChooseAllOrSite.Format("Specify exactly one of --all or --site."), nameof(request));
        }
    }
}
