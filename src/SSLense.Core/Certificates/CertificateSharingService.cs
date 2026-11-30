using SSLense.Core.Config;
using SSLense.Core.Errors;
using SSLense.Core.Iis;
using SSLense.Core.Reminders;

namespace SSLense.Core.Certificates;

internal sealed class CertificateSharingService(
    IManagedCertificateStore managedStore,
    ICertificateStore certificateStore,
    IIisService iisService,
    ICertificateOperationLock operationLock,
    ICertificateTransactionJournal journal) : ICertificateSharingService
{
    public async Task<IReadOnlyList<string>> AddSiteAsync(
        string fromSite,
        string toSite,
        IReadOnlyList<string> hosts,
        bool replaceExisting = false,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromSite);
        ArgumentException.ThrowIfNullOrWhiteSpace(toSite);
        ArgumentNullException.ThrowIfNull(hosts);

        var before = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var ownerBefore = FindOwner(before, fromSite);
        await using var siteLocks = await operationLock
            .AcquireAllAsync([.. ownerBefore.AllSiteNames(), toSite], cancellationToken)
            .ConfigureAwait(false);

        var records = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var owner = FindOwner(records, fromSite);
        if (!owner.AllSiteNames().ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ownerBefore.AllSiteNames()))
        {
            throw new CertificateStateChangedException(
                $"The sites sharing the certificate for IIS site '{fromSite}' changed while the operation was waiting. " +
                "Refresh status before trying again.");
        }

        ThrowIfCannotShare(owner);
        // A certificate on a site with several certificates holds only its own host names, so it can be shared from there;
        // a site that receives it must have no certificates of its own besides (docs/design/multiple-certificates-per-site.md, 9.5).
        ThrowIfSeveralCertificates(records, toSite);
        var sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
        var site = sites.FirstOrDefault(value => string.Equals(value.Name, toSite.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new SslenseException(ErrorCodes.IisSiteNotFound, $"IIS site '{toSite}' was not found. Run 'list-sites' to see the site names.");
        var existing = FindExistingRecordToReplace(records, owner, site.Name, replaceExisting);
        var targetHosts = ResolveHosts(owner, site, sites, hosts);
        var installed = await certificateStore.FindByThumbprintAsync(owner.Thumbprint, cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.SharedCertificateMissing, 
                $"Certificate {owner.Thumbprint} is not in LocalMachine\\My. Renew it first with 'SSLense.Cli renew --site \"{owner.SiteName}\" --force'.");
        if (!installed.HasPrivateKey)
        {
            throw new SslenseException(ErrorCodes.SharedCertificateNoKey, $"Certificate {owner.Thumbprint} has no usable private key, so no site can use it.");
        }

        // The HTTPS confirmation checks only which certificate is served, not whether it is valid, so it would not catch this.
        var now = DateTimeOffset.UtcNow;
        if (installed.NotAfter <= now || installed.NotBefore > now)
        {
            throw new SslenseException(ErrorCodes.SharedCertificateNotValidNow, 
                $"Certificate {owner.Thumbprint} is not valid now (valid from {installed.NotBefore:yyyy-MM-dd HH:mm} to " +
                $"{installed.NotAfter:yyyy-MM-dd HH:mm} UTC), so sharing it would break HTTPS on IIS site '{site.Name}'. " +
                $"Renew it first with 'SSLense.Cli renew --site \"{owner.SiteName}\" --force'.");
        }

        var updated = owner.WithTargets([.. owner.AllTargets(), new CertificateTarget(site.Name, targetHosts)]);
        var transaction = await journal.BeginAsync(updated, owner.Thumbprint, CancellationToken.None).ConfigureAwait(false);
        await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.CertificateImported, CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            progress?.Report(new ProgressEvent("binding", $"Binding IIS site '{site.Name}' to certificate {owner.Thumbprint}, then confirming over HTTPS."));
            await iisService.ConfigureHttpsBindingsAsync(site.Name, targetHosts, owner.Thumbprint, "My", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (IisBindingException exception) when (exception.PreviousBindingsRestored)
        {
            await journal.CompleteAsync(transaction.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.BindingsUpdated, CancellationToken.None)
            .ConfigureAwait(false);
        progress?.Report(new ProgressEvent("state", "Saving the managed certificate record."));
        await managedStore.UpsertAsync(updated, CancellationToken.None).ConfigureAwait(false);
        if (existing is not null)
        {
            await managedStore.RemoveAsync(existing.SiteName, CancellationToken.None).ConfigureAwait(false);
        }

        await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.StateSaved, CancellationToken.None)
            .ConfigureAwait(false);
        await journal.CompleteAsync(transaction.Id, CancellationToken.None).ConfigureAwait(false);

        // Only a certificate SSLense obtained is removed; one from another provider may have cost money or be used elsewhere.
        // The one its record kept for rollback goes too, because nothing refers to it once the record is gone.
        if (existing is { Source: CertificateSource.Acme })
        {
            string?[] obtained = [existing.Thumbprint, existing.PreviousThumbprint];
            foreach (var thumbprint in obtained.OfType<string>()
                         .Where(value => !string.Equals(value, owner.Thumbprint, StringComparison.OrdinalIgnoreCase))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (await ReplacedCertificateCleanup
                            .RemoveIfUnusedAsync(iisService, certificateStore, thumbprint, owner.Thumbprint, CancellationToken.None)
                            .ConfigureAwait(false) is { } message)
                    {
                        progress?.Report(new ProgressEvent("cleanup", $"The site is shared, but {message}"));
                    }
                }
                catch (Exception exception)
                {
                    progress?.Report(new ProgressEvent("cleanup", $"The site is shared, but its old certificate could not be checked for removal: {exception.Message}"));
                }
            }
        }

        return targetHosts;
    }

    public async Task<string> RemoveSiteAsync(string siteName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteName);
        var before = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var ownerBefore = FindOwner(before, siteName);
        await using var siteLocks = await operationLock
            .AcquireAllAsync(ownerBefore.AllSiteNames(), cancellationToken)
            .ConfigureAwait(false);

        var owner = FindOwner(await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false), siteName);
        if (!owner.IsShared())
        {
            throw new SslenseException(ErrorCodes.CertificateNotShared, 
                $"The certificate for IIS site '{owner.SiteName}' is not shared. To stop managing it and remove its HTTPS bindings, " +
                $"use 'SSLense.Cli remove --site \"{owner.SiteName}\"'.");
        }

        var remaining = owner.AllTargets()
            .Where(target => !string.Equals(target.SiteName, siteName.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        await managedStore.ReplaceAsync(owner.SiteName, owner.WithTargets(remaining), CancellationToken.None).ConfigureAwait(false);
        return $"SSLense no longer manages IIS site '{siteName.Trim()}'. Its HTTPS binding was not changed, so the site keeps working until " +
               $"certificate {owner.Thumbprint} expires on {owner.NotAfter:yyyy-MM-dd}. Give the site its own certificate before then.";
    }

    public async Task<IReadOnlyList<string>> CatchUpAsync(
        string siteName,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteName);
        var before = (await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(record => record.ManagesSite(siteName));
        if (before is null || !before.HasPendingSites())
        {
            return [];
        }

        // An operation in progress changes bindings; these sites are looked at again at the next check.
        await using var siteLocks = operationLock.TryAcquireAll(before.AllSiteNames());
        if (siteLocks is null)
        {
            return [];
        }

        var record = (await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(value => value.ManagesSite(siteName));
        if (record is null || !record.HasPendingSites() ||
            !record.AllSiteNames().ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(before.AllSiteNames()))
        {
            return [];
        }

        var sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
        var moved = new List<string>();
        var targets = new List<CertificateTarget>();
        foreach (var target in record.AllTargets())
        {
            targets.Add(target);
            if (target.PendingSince is null ||
                sites.FindSite(target.SiteName) is not { } site ||
                !target.Hosts.All(host => HasWebBinding(site, host)))
            {
                continue;
            }

            try
            {
                progress?.Report(new ProgressEvent("binding", $"Moving IIS site '{target.SiteName}', which was left behind, to certificate {record.Thumbprint}."));
                await iisService.ConfigureHttpsBindingsAsync(target.SiteName, target.Hosts, record.Thumbprint, "My", cancellationToken)
                    .ConfigureAwait(false);
                targets[^1] = target with { PendingSince = null };
                moved.Add(target.SiteName);
            }
            catch (IisBindingException exception)
            {
                progress?.Report(new ProgressEvent("binding", $"IIS site '{target.SiteName}' stays on its previous certificate for now: {exception.Message}"));
            }
        }

        if (moved.Count > 0)
        {
            await managedStore.UpsertAsync(record.WithTargets(targets), CancellationToken.None).ConfigureAwait(false);
        }

        return moved;
    }

    private static ManagedCertificate FindOwner(IReadOnlyList<ManagedCertificate> records, string siteName) =>
        records.FirstOrDefault(record => record.ManagesSite(siteName)) ?? throw ManagedCertificateNotFound.Create(siteName, records);

    /// <summary>A site with several certificates does not share (docs/design/multiple-certificates-per-site.md, section 9.5).</summary>
    private static void ThrowIfSeveralCertificates(IReadOnlyList<ManagedCertificate> records, string siteName)
    {
        var onSite = ManagedCertificateNames.OnSite(records, siteName);
        if (ManagedCertificateNames.IsAdditional(siteName) || onSite.Any(record => ManagedCertificateNames.IsAdditional(record.SiteName)))
        {
            throw new SslenseException(ErrorCodes.SeveralCertificatesCannotShare, 
                $"IIS site '{ManagedCertificateNames.IisSiteOf(siteName)}' has several certificates " +
                $"({string.Join(", ", onSite.Select(record => $"'{record.SiteName}'"))}). A certificate cannot be shared to a site that has several of its own. " +
                "Issue a certificate for the host names instead, or share it from that site to another.");
        }
    }

    private static void ThrowIfCannotShare(ManagedCertificate owner)
    {
        if (owner.Source != CertificateSource.Acme)
        {
            throw new SslenseException(ErrorCodes.SharingNeedsAcme, 
                $"The certificate for IIS site '{owner.SiteName}' came from another provider. Only certificates SSLense obtains can be shared for now.");
        }

        if (owner.ValidationMethod == ValidationMethod.Http01)
        {
            throw new SslenseException(ErrorCodes.SharingNeedsDns, 
                $"The certificate for IIS site '{owner.SiteName}' uses HTTP validation. Sharing needs DNS validation, because HTTP validation would have to reach every site. " +
                "Issue the certificate again with DNS validation.");
        }
    }

    private static ManagedCertificate? FindExistingRecordToReplace(
        IReadOnlyList<ManagedCertificate> records,
        ManagedCertificate owner,
        string siteName,
        bool replaceExisting)
    {
        if (owner.ManagesSite(siteName))
        {
            throw new SslenseException(ErrorCodes.SiteAlreadyShares, $"IIS site '{siteName}' already uses this certificate.");
        }

        ManagedCertificateTargets.ThrowIfAdditionalSite(records, siteName);
        var existing = records.FirstOrDefault(record => string.Equals(record.SiteName, siteName, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return null;
        }

        if (existing.IsShared())
        {
            throw new SslenseException(ErrorCodes.SiteHasSharedCertificate, 
                $"IIS site '{siteName}' has its own certificate, shared with other sites. Stop sharing that one first with 'SSLense.Cli share remove'.");
        }

        return replaceExisting
            ? existing
            : throw new SslenseException(ErrorCodes.SiteHasOwnCertificate, 
                $"IIS site '{siteName}' has its own certificate ({existing.Thumbprint}). To replace it with the shared one, add --replace-existing.");
    }

    private static string[] ResolveHosts(
        ManagedCertificate owner,
        IisSite site,
        IReadOnlyList<IisSite> sites,
        IReadOnlyList<string> requested)
    {
        var names = owner.CertificateNames ?? owner.Hosts;
        var hosts = (requested.Count > 0
                ? requested
                : site.Bindings.Where(IsWebBinding).Select(binding => binding.HostName)
                    .Where(host => host.Length > 0 && !host.Contains('*') && CertificateInspector.Covers(names, host)))
            .Select(NormalizeHost)
            .Where(host => host.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (hosts.Length == 0)
        {
            throw new SslenseException(ErrorCodes.SiteHasNoCoveredBindings, 
                $"IIS site '{site.Name}' has no named bindings that the certificate covers ({string.Join(", ", names)}). Add a binding, or list the hosts with --hosts.");
        }

        foreach (var host in hosts)
        {
            if (host.Contains('*') || Uri.CheckHostName(host) != UriHostNameType.Dns)
            {
                throw new ArgumentException(ErrorCodes.InvalidHostName.Format($"'{host}' cannot be used as a host name, because SSLense manages IIS bindings for real host names only."), nameof(requested));
            }

            if (!CertificateInspector.Covers(names, host))
            {
                throw new SslenseException(ErrorCodes.SharedHostNotCovered, $"The certificate does not cover host name '{host}'. It covers {string.Join(", ", names)}.");
            }

            if (!HasWebBinding(site, host))
            {
                throw new SslenseException(ErrorCodes.HostHasNoBinding, $"Host name '{host}' does not have an HTTP or HTTPS binding for IIS site '{site.Name}'.");
            }

            if (sites.FirstOrDefault(other =>
                    !string.Equals(other.Name, site.Name, StringComparison.OrdinalIgnoreCase) &&
                    other.Bindings.Any(binding =>
                        string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase) &&
                        binding.Port == 443 &&
                        string.Equals(NormalizeHost(binding.HostName), host, StringComparison.OrdinalIgnoreCase))) is { } conflict)
            {
                throw new SslenseException(ErrorCodes.HostBoundElsewhere, $"Host name '{host}' is already bound to HTTPS on IIS site '{conflict.Name}'.");
            }
        }

        return hosts;
    }

    private static bool HasWebBinding(IisSite site, string host) =>
        site.Bindings.Any(binding => IsWebBinding(binding) &&
            string.Equals(NormalizeHost(binding.HostName), NormalizeHost(host), StringComparison.OrdinalIgnoreCase));

    private static bool IsWebBinding(IisBinding binding) =>
        string.Equals(binding.Protocol, "http", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeHost(string host) => SSLense.Core.DnsValidation.DnsNames.Normalize(host);
}
