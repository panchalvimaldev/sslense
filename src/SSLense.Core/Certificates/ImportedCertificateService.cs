using SSLense.Core.Acme;
using SSLense.Core.Config;
using SSLense.Core.Errors;
using SSLense.Core.Iis;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;

namespace SSLense.Core.Certificates;

/// <summary>An HTTPS binding in IIS and the certificate it uses, for choosing what to adopt.</summary>
/// <param name="ManagedAs">The name SSLense manages the binding's certificate under, when it does.</param>
/// <param name="NeedsPort443">
/// The site serves this certificate only on ports other than 443, so it cannot be adopted until it has a port 443 binding
/// (SSL4001, docs/design/other-bindings.md).
/// </param>
public sealed record DiscoveredBinding(
    string SiteName,
    string Host,
    int Port,
    string? Thumbprint,
    string? IssuerName,
    DateTimeOffset? NotAfter,
    bool IsManaged,
    string? ManagedAs = null,
    bool NeedsPort443 = false)
{
    /// <summary>Whether watching it can work now: a certificate is bound, SSLense does not manage it, and it is on port 443.</summary>
    public bool CanAdopt => Thumbprint is not null && !IsManaged && !NeedsPort443;
}

/// <param name="Notes">Things the administrator should know, such as a previous certificate left in the store.</param>
public sealed record ImportResult(ManagedCertificate Certificate, IReadOnlyList<string> Notes);

/// <summary>
/// Certificates obtained outside SSLense (bought from a reseller, or issued by another CA): create the request,
/// complete it, import a PFX, or adopt one already bound in IIS. SSLense installs and monitors them but never renews them.
/// </summary>
public interface IImportedCertificateService
{
    Task<IReadOnlyList<DiscoveredBinding>> DiscoverAsync(CancellationToken cancellationToken = default);

    /// <summary>Starts monitoring the certificate already bound to the site, without changing IIS.</summary>
    Task<ManagedCertificate> AdoptAsync(string siteName, string? thumbprint = null, CancellationToken cancellationToken = default);

    /// <summary>Creates a non-exportable key in Windows and a certificate request (CSR) to send to the CA.</summary>
    Task<PendingCertificateRequest> CreateRequestAsync(
        string siteName,
        IReadOnlyList<string> hosts,
        string keyType = PrivateKeyTypes.Default,
        CancellationToken cancellationToken = default);

    Task<PendingCertificateRequest?> GetRequestAsync(string siteName, CancellationToken cancellationToken = default);

    Task CancelRequestAsync(string siteName, CancellationToken cancellationToken = default);

    /// <summary>Installs the certificate the CA issued for the site's pending request, with its intermediate bundle.</summary>
    Task<ImportResult> CompleteRequestAsync(
        string siteName,
        byte[] certificateFile,
        byte[]? chainFile,
        bool force = false,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default);

    /// <param name="hosts">Hosts to bind; when empty, the site's binding host names that the certificate covers.</param>
    Task<ImportResult> ImportPfxAsync(
        string siteName,
        IReadOnlyList<string> hosts,
        byte[] pfxBytes,
        string password,
        bool force = false,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default);
}

internal sealed class ImportedCertificateService(
    IIisService iisService,
    ICertificateStore certificateStore,
    IManagedCertificateStore managedStore,
    IPendingRequestStore pendingRequests,
    IPrivateKeyStore privateKeys,
    ICertificateOperationLock operationLock,
    ICertificateTransactionJournal journal,
    IReadOnlyList<X509Certificate2>? trustedRootsForTesting = null) : IImportedCertificateService
{
    public async Task<IReadOnlyList<DiscoveredBinding>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        var sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
        var managed = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var certificates = new Dictionary<string, InstalledCertificate?>(StringComparer.OrdinalIgnoreCase);
        var discovered = new List<DiscoveredBinding>();
        foreach (var site in sites)
        {
            foreach (var binding in site.Bindings.Where(value =>
                         string.Equals(value.Protocol, "https", StringComparison.OrdinalIgnoreCase)))
            {
                InstalledCertificate? certificate = null;
                if (binding.CertificateThumbprint is { } thumbprint &&
                    !certificates.TryGetValue(thumbprint, out certificate))
                {
                    certificate = await certificateStore.FindByThumbprintAsync(thumbprint, cancellationToken).ConfigureAwait(false);
                    certificates[thumbprint] = certificate;
                }

                // Any certificate on the site, or shared with it, that this binding uses. Two on a site can use one wildcard
                // or SAN certificate for different host names, so the one with this binding's host name is preferred.
                var candidates = managed.Where(record =>
                    !record.NoSite &&
                    record.AllSiteNames().Any(name =>
                        string.Equals(ManagedCertificateNames.IisSiteOf(name), site.Name, StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(record.Thumbprint, binding.CertificateThumbprint, StringComparison.OrdinalIgnoreCase)).ToArray();
                var owner = candidates.FirstOrDefault(record => record.AllTargets().Any(target =>
                                string.Equals(ManagedCertificateNames.IisSiteOf(target.SiteName), site.Name, StringComparison.OrdinalIgnoreCase) &&
                                target.Hosts.Contains(binding.HostName, StringComparer.OrdinalIgnoreCase)))
                            ?? candidates.FirstOrDefault();
                discovered.Add(new DiscoveredBinding(
                    site.Name,
                    binding.HostName,
                    binding.Port,
                    binding.CertificateThumbprint,
                    certificate?.IssuerName,
                    certificate?.NotAfter,
                    owner is not null,
                    owner?.SiteName,
                    // As AdoptAsync checks: a site's bindings of this certificate, none of them on port 443.
                    binding.CertificateThumbprint is { } bound && !site.Bindings.Any(other =>
                        string.Equals(other.Protocol, "https", StringComparison.OrdinalIgnoreCase) &&
                        other.Port == 443 &&
                        other.CertificateThumbprint is not null &&
                        string.Equals(Normalize(other.CertificateThumbprint), Normalize(bound), StringComparison.Ordinal))));
            }
        }

        return discovered;
    }

    public async Task<ManagedCertificate> AdoptAsync(
        string siteName,
        string? thumbprint = null,
        CancellationToken cancellationToken = default)
    {
        var site = await FindSiteAsync(siteName, cancellationToken).ConfigureAwait(false);
        await ThrowIfSharedAsync(siteName.Trim(), cancellationToken).ConfigureAwait(false);
        await using var siteLock = await operationLock.AcquireAsync(site.Name, cancellationToken).ConfigureAwait(false);

        var bindings = site.Bindings
            .Where(binding => string.Equals(binding.Protocol, "https", StringComparison.OrdinalIgnoreCase) &&
                              binding.CertificateThumbprint is not null &&
                              (thumbprint is null || string.Equals(Normalize(binding.CertificateThumbprint), Normalize(thumbprint), StringComparison.Ordinal)))
            .ToArray();
        // Bindings on other ports follow the site's port 443 bindings when the certificate is replaced, so one on port 443 is
        // needed for them to follow (docs/design/other-bindings.md).
        var otherPorts = bindings.Where(binding => binding.Port != 443).ToArray();
        if (otherPorts.Length > 0 && otherPorts.Length == bindings.Length)
        {
            throw new SslenseException(ErrorCodes.AdoptOtherPort,
                $"IIS site '{site.Name}' serves this certificate only on port " +
                $"{string.Join(", ", otherPorts.Select(binding => binding.Port).Distinct())} " +
                $"({string.Join(", ", otherPorts.Select(binding => $"{binding.HostName}:{binding.Port}"))}). SSLense replaces a " +
                "certificate on the site's port 443 bindings, and other ports follow them. Add an HTTPS binding on port 443 for " +
                "the site, then adopt it again.");
        }

        var thumbprints = bindings.Select(binding => binding.CertificateThumbprint!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (thumbprints.Length == 0)
        {
            throw new SslenseException(ErrorCodes.AdoptNothingBound, thumbprint is null
                ? $"IIS site '{site.Name}' has no HTTPS binding with a certificate to adopt."
                : $"No HTTPS binding of IIS site '{site.Name}' uses certificate {thumbprint}.");
        }

        if (thumbprints.Length > 1)
        {
            throw new SslenseException(ErrorCodes.AdoptSeveralCertificates, 
                $"IIS site '{site.Name}' uses several certificates ({string.Join(", ", thumbprints)}). " +
                "Choose which one to adopt (--thumbprint in the CLI, or select its binding in the app); adopt each one to " +
                "manage them all.");
        }

        var certificate = await certificateStore.FindByThumbprintAsync(thumbprints[0], cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.BoundCertificateMissing, $"Certificate {thumbprints[0]} is bound in IIS but missing from LocalMachine\\My.");
        if (!certificate.HasPrivateKey)
        {
            throw new SslenseException(ErrorCodes.CertificateHasNoPrivateKey, $"Certificate {certificate.Thumbprint} has no private key on this server.");
        }

        var hosts = bindings
            .Where(binding => binding.Port == 443)
            .Select(binding => NormalizeHost(binding.HostName))
            .Where(host => host.Length > 0)
            .Distinct()
            .ToArray();
        if (hosts.Length == 0)
        {
            // A binding without a host name serves every name that reaches it: the certificate says which names those are,
            // except names the site serves through a binding of their own, with whatever certificate that holds.
            hosts = (certificate.DnsNames ?? [])
                .Where(name => !name.StartsWith("*.", StringComparison.Ordinal))
                .Select(NormalizeHost)
                .Where(name => name.Length > 0)
                .Distinct()
                .Where(name => site.ServingBindings(name).All(binding => binding.HostName.Length == 0 &&
                    string.Equals(Normalize(binding.CertificateThumbprint ?? string.Empty), Normalize(certificate.Thumbprint), StringComparison.Ordinal)))
                .ToArray();
        }

        if (hosts.Length == 0)
        {
            throw new SslenseException(ErrorCodes.BindingsWithoutHostNames,
                $"The HTTPS bindings of IIS site '{site.Name}' have no host names, and certificate {certificate.Thumbprint} names " +
                "no host either (only a wildcard, or none). Add a host name to the site's binding, then adopt it again.");
        }

        // Each certificate on the site is managed on its own: the first under the site's name, others as "site/host".
        var records = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var name = ManagedCertificateNames.Resolve(records, siteName, hosts);
        await ThrowIfSharedAsync(name, cancellationToken).ConfigureAwait(false);
        if (await FindRecordAsync(name, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            throw new SslenseException(ErrorCodes.HostsAlreadyManaged, 
                $"This certificate's host names on IIS site '{site.Name}' are already managed by SSLense as '{existing.SiteName}' " +
                $"(certificate {existing.Thumbprint}). Import a certificate or complete a request to replace it.");
        }

        ManagedCertificateNames.ThrowIfHostsTaken(records, name, hosts);

        var record = new ManagedCertificate(
            name,
            hosts,
            string.Empty,
            certificate.Thumbprint,
            certificate.NotBefore,
            certificate.NotAfter,
            LastRenewalMessage: "Existing certificate adopted for monitoring.",
            Source: CertificateSource.Imported,
            Issuer: certificate.IssuerName);
        await managedStore.UpsertAsync(record, CancellationToken.None).ConfigureAwait(false);
        return record;
    }

    public async Task<PendingCertificateRequest> CreateRequestAsync(
        string siteName,
        IReadOnlyList<string> hosts,
        string keyType = PrivateKeyTypes.Default,
        CancellationToken cancellationToken = default)
    {
        await FindSiteAsync(siteName, cancellationToken).ConfigureAwait(false);
        var normalizedHosts = NormalizeHosts(hosts);
        if (!PrivateKeyTypes.All.Contains(keyType))
        {
            throw new ArgumentException(ErrorCodes.InvalidKeyType.Format($"Unknown key type '{keyType}'. Use {string.Join(", ", PrivateKeyTypes.All)}."), nameof(keyType));
        }

        // The site's lock comes first: an import or adoption running now may create the certificate these host names
        // belong to, and the name is resolved after it. Held while saving, so a completion of the request being
        // replaced cannot run at the same time.
        await using var siteLock = await operationLock.AcquireAsync(siteName, cancellationToken).ConfigureAwait(false);

        // The request belongs to the certificate on the site with these host names, or to a new one.
        var name = await ResolveNameAsync(siteName, normalizedHosts, cancellationToken).ConfigureAwait(false);

        var keyName = $"SSLense-request-{Guid.NewGuid():N}";
        string csr;
        using (var key = privateKeys.Create(keyName, keyType))
        {
            try
            {
                csr = BuildRequest(key, normalizedHosts).CreateSigningRequestPem();
            }
            catch
            {
                privateKeys.Delete(keyName);
                throw;
            }
        }

        var request = new PendingCertificateRequest(name, normalizedHosts, keyName, keyType, csr, DateTimeOffset.UtcNow);
        PendingCertificateRequest? replaced;
        try
        {
            replaced = await pendingRequests.SaveAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            DeleteKeyQuietly(keyName);
            throw;
        }

        if (replaced is not null)
        {
            await ReleaseRequestKeyAsync(replaced, CancellationToken.None).ConfigureAwait(false);
        }

        return request;
    }

    public Task<PendingCertificateRequest?> GetRequestAsync(string siteName, CancellationToken cancellationToken = default) =>
        FindRequestAsync(siteName, cancellationToken);

    public async Task CancelRequestAsync(string siteName, CancellationToken cancellationToken = default)
    {
        // Looked up first so a request can be cancelled even after its IIS site was deleted.
        var found = await FindRequestAsync(siteName, cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.NoPendingRequest, $"IIS site '{siteName}' has no pending certificate request.");
        await using var siteLock = await operationLock.AcquireAsync(found.SiteName, cancellationToken).ConfigureAwait(false);
        var request = await pendingRequests.GetAsync(found.SiteName, cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.NoPendingRequest, $"IIS site '{siteName}' has no pending certificate request.");
        await pendingRequests.RemoveAsync(request.SiteName, CancellationToken.None).ConfigureAwait(false);
        await ReleaseRequestKeyAsync(request, CancellationToken.None).ConfigureAwait(false);
    }

    public async Task<ImportResult> CompleteRequestAsync(
        string siteName,
        byte[] certificateFile,
        byte[]? chainFile,
        bool force = false,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(certificateFile);
        var site = await FindSiteAsync(siteName, cancellationToken).ConfigureAwait(false);
        var name = (await FindRequestAsync(siteName, cancellationToken).ConfigureAwait(false))?.SiteName ?? site.Name;
        await ThrowIfSharedAsync(name, cancellationToken).ConfigureAwait(false);

        // Held for the whole completion, so the request and its key cannot be replaced or cancelled meanwhile.
        await using var siteLock = await operationLock.AcquireAsync(name, cancellationToken).ConfigureAwait(false);
        await ThrowIfSharedAsync(name, cancellationToken).ConfigureAwait(false);
        var request = await pendingRequests.GetAsync(name, cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.NoPendingRequest, 
                $"IIS site '{siteName}' has no pending certificate request. Create one with 'csr', or use 'import' for a PFX file.");
        ManagedCertificateNames.ThrowIfHostsTaken(
            await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false), name, request.Hosts);
        var certificates = CertificateInspector.LoadCertificates(certificateFile).ToList();
        if (chainFile is not null)
        {
            certificates.AddRange(CertificateInspector.LoadCertificates(chainFile));
        }

        try
        {
            using var key = privateKeys.Open(request.KeyName)
                ?? throw new SslenseException(ErrorCodes.RequestKeyMissing, 
                    "The private key for this request no longer exists on this server. Create a new request with 'csr' " +
                    "and ask the certificate provider to reissue the certificate for it.");
            var publicKey = key.ExportSubjectPublicKeyInfo();
            var leaf = certificates.FirstOrDefault(certificate =>
                    certificate.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey))
                ?? throw new SslenseException(ErrorCodes.CertificateNotForRequest, 
                    "None of the certificates in the file belongs to this server's pending request. Check that the " +
                    "provider issued it for the CSR SSLense created, not an older or different request.");
            var intermediates = certificates.Where(value => !ReferenceEquals(value, leaf) && CertificateInspector.IsCertificateAuthority(value)).ToArray();
            ThrowIfInvalid(leaf, request.Hosts, intermediates);

            using var withKey = key switch
            {
                RSA rsa => leaf.CopyWithPrivateKey(rsa),
                ECDsa ecdsa => leaf.CopyWithPrivateKey(ecdsa),
                _ => throw new SslenseException(ErrorCodes.RequestKeyUnsupported, "The pending request uses an unsupported key type.")
            };
            var result = await InstallAsync(
                    name,
                    site,
                    request.Hosts,
                    leaf,
                    intermediates,
                    token => certificateStore.AddAsync(withKey, FriendlyName(request.Hosts), token),
                    force,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);

            // The key now belongs to the installed certificate; only the request record goes.
            await pendingRequests.RemoveAsync(request.SiteName, CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }

    public async Task<ImportResult> ImportPfxAsync(
        string siteName,
        IReadOnlyList<string> hosts,
        byte[] pfxBytes,
        string password,
        bool force = false,
        IProgress<ProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pfxBytes);
        var site = await FindSiteAsync(siteName, cancellationToken).ConfigureAwait(false);

        // Inspect an in-memory copy first; nothing is written to the key store until validation passes.
        X509Certificate2Collection collection;
        try
        {
            collection = X509CertificateLoader.LoadPkcs12Collection(pfxBytes, password, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException exception)
        {
            throw await ExplainUnreadablePfxAsync(pfxBytes, exception, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var leaf = collection.OfType<X509Certificate2>().SingleOrDefault(value => value.HasPrivateKey)
                ?? throw new SslenseException(ErrorCodes.PfxNotOneCertificate, "The PFX must contain exactly one certificate with its private key.");
            var intermediates = collection.OfType<X509Certificate2>()
                .Where(value => !ReferenceEquals(value, leaf) && CertificateInspector.IsCertificateAuthority(value))
                .ToArray();
            var dnsNames = CertificateInspector.GetDnsNames(leaf);
            var targetHosts = hosts.Count > 0
                ? NormalizeHosts(hosts)
                : await InferHostsAsync(siteName, site, dnsNames, cancellationToken).ConfigureAwait(false);
            if (targetHosts.Count == 0)
            {
                throw new SslenseException(ErrorCodes.PfxCoversNoHost, 
                    $"None of IIS site '{site.Name}''s binding host names is covered by the certificate " +
                    $"({string.Join(", ", dnsNames)}). Enter the host names to bind (--hosts in the CLI).");
            }

            ThrowIfInvalid(leaf, targetHosts, intermediates);
            await ThrowIfSharedAsync(siteName.Trim(), cancellationToken).ConfigureAwait(false);
            await using var siteLock = await operationLock.AcquireAsync(site.Name, cancellationToken).ConfigureAwait(false);

            // The certificate on the site with these host names is replaced; host names no certificate has yet get a new one.
            var name = await ResolveNameAsync(siteName, targetHosts, cancellationToken).ConfigureAwait(false);
            return await InstallAsync(
                    name,
                    site,
                    targetHosts,
                    leaf,
                    intermediates,
                    token => certificateStore.ImportPfxWithChainAsync(pfxBytes, password, FriendlyName(targetHosts), token),
                    force,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            foreach (var certificate in collection.OfType<X509Certificate2>())
            {
                certificate.Dispose();
            }
        }
    }

    /// <summary>
    /// The same safe swap as ACME issuance: journal first, then the store, then IIS with live HTTPS verification and
    /// automatic rollback, then the record. The previous certificate is never deleted, because SSLense did not obtain it.
    /// The caller holds the site's operation lock.
    /// </summary>
    private async Task<ImportResult> InstallAsync(
        string name,
        IisSite site,
        IReadOnlyList<string> hosts,
        X509Certificate2 leaf,
        IReadOnlyList<X509Certificate2> intermediates,
        Func<CancellationToken, Task<InstalledCertificate>> addToStore,
        bool force,
        IProgress<ProgressEvent>? progress,
        CancellationToken cancellationToken)
    {
        var existing = await FindRecordAsync(name, cancellationToken).ConfigureAwait(false);
        if (existing?.Source == CertificateSource.Acme && !force)
        {
            throw new SslenseException(ErrorCodes.ImportOverAutomatic, 
                $"The certificate '{name}' is one SSLense renews automatically. Importing replaces it with " +
                "one you must renew manually. Confirm the replacement to continue (--force in the CLI).");
        }

        var thumbprint = Normalize(leaf.Thumbprint);
        if (existing is not null && string.Equals(Normalize(existing.Thumbprint), thumbprint, StringComparison.Ordinal))
        {
            throw new SslenseException(ErrorCodes.CertificateAlreadyInstalled, $"Certificate {thumbprint} is already installed and bound for '{name}'.");
        }

        var record = new ManagedCertificate(
            name,
            hosts,
            existing?.Email ?? string.Empty,
            thumbprint,
            leaf.NotBefore.ToUniversalTime(),
            leaf.NotAfter.ToUniversalTime(),
            LastRenewalAttempt: DateTimeOffset.UtcNow,
            LastRenewalSucceeded: true,
            LastRenewalMessage: "Certificate imported and bound successfully.",
            Id: existing?.Id ?? default,
            Source: CertificateSource.Imported,
            Issuer: leaf.GetNameInfo(X509NameType.SimpleName, forIssuer: true));

        // The same certificate may already be installed, for example bound to another site; a rollback must leave it.
        var alreadyInStore = await certificateStore.FindByThumbprintAsync(thumbprint, cancellationToken).ConfigureAwait(false) is not null;
        var transaction = await journal.BeginAsync(record, existing?.Thumbprint, CancellationToken.None).ConfigureAwait(false);
        InstalledCertificate installed;
        try
        {
            progress?.Report(new ProgressEvent("install", "Importing the certificate into LocalMachine\\My with a non-exportable key."));
            await certificateStore.AddIntermediatesAsync(intermediates, cancellationToken).ConfigureAwait(false);
            installed = await addToStore(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Failed before installing: retire the entry, or recovery would find the certificate (possibly one that was
            // already there) and finish an import that was reported as failed.
            if (!alreadyInStore)
            {
                await RemoveQuietlyAsync(thumbprint).ConfigureAwait(false);
            }

            await journal.CompleteAsync(transaction.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.CertificateImported, CancellationToken.None).ConfigureAwait(false);
        try
        {
            progress?.Report(new ProgressEvent(
                "binding",
                "Creating or updating IIS HTTPS bindings with SNI, then confirming over HTTPS that the new certificate is served."));
            await iisService.ConfigureHttpsBindingsAsync(site.Name, hosts, installed.Thumbprint, "My", cancellationToken).ConfigureAwait(false);
            await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.BindingsUpdated, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IisBindingException exception) when (exception.PreviousBindingsRestored)
        {
            // The site is back on its previous certificate; the new one is removed only if this import added it. Its key
            // is kept, so a completed request can be retried.
            if (!alreadyInStore)
            {
                await certificateStore.RemoveAsync(installed.Thumbprint, CancellationToken.None).ConfigureAwait(false);
            }

            await journal.CompleteAsync(transaction.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        progress?.Report(new ProgressEvent("state", "Saving the managed certificate record."));
        await managedStore.UpsertAsync(record, CancellationToken.None).ConfigureAwait(false);
        await journal.UpdateStageAsync(transaction.Id, CertificateTransactionStage.StateSaved, CancellationToken.None).ConfigureAwait(false);
        await journal.CompleteAsync(transaction.Id, CancellationToken.None).ConfigureAwait(false);

        var notes = new List<string>();
        if (existing is not null)
        {
            notes.Add(
                $"The previous certificate {existing.Thumbprint} was left in LocalMachine\\My, because other software may " +
                "use it. Delete it in certlm.msc when it is no longer needed.");
        }

        if (leaf.NotAfter.ToUniversalTime() < DateTime.UtcNow.AddDays(30))
        {
            notes.Add($"This certificate expires on {leaf.NotAfter.ToUniversalTime():yyyy-MM-dd}; order its replacement soon.");
        }

        return new ImportResult(record, notes);
    }

    private void ThrowIfInvalid(X509Certificate2 leaf, IReadOnlyList<string> hosts, IReadOnlyList<X509Certificate2> intermediates)
    {
        // Production always validates against the machine's trusted roots; tests supply their own test CA.
        var problems = CertificateInspector.Validate(leaf, hosts, intermediates, DateTimeOffset.UtcNow, trustedRootsForTesting);
        if (problems.Count > 0)
        {
            throw new SslenseException(ErrorCodes.CertificateRejected, 
                $"The certificate {CertificateInspector.Describe(leaf)} was not installed: {string.Join(" ", problems)}");
        }
    }

    internal static CertificateRequest BuildRequest(AsymmetricAlgorithm key, IReadOnlyList<string> hosts)
    {
        // Never an IP address in the common name, and none at all for IP addresses only (see CsrSubject).
        var commonName = Acme.CsrSubject.CommonNameFor(hosts);
        var subject = commonName is null
            ? new X500DistinguishedName(string.Empty)
            : new X500DistinguishedName($"CN={commonName}");
        var request = key switch
        {
            RSA rsa => new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            ECDsa ecdsa => new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256),
            _ => throw new ArgumentException("Unsupported key type.", nameof(key))
        };
        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in hosts)
        {
            // An IP address goes in as one, not as a DNS name (RFC 8738).
            if (Uri.CheckHostName(host) is UriHostNameType.IPv4 or UriHostNameType.IPv6 && System.Net.IPAddress.TryParse(host, out var address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(host);
            }
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        return request;
    }

    /// <summary>
    /// The usual mistake is choosing the provider's .cer or .crt, which has no private key. Say so, and say which
    /// path fits: completing this server's pending request, or exporting a PFX from where the key was created.
    /// </summary>
    private async Task<Exception> ExplainUnreadablePfxAsync(byte[] file, CryptographicException exception, CancellationToken cancellationToken)
    {
        IReadOnlyList<X509Certificate2> certificates;
        try
        {
            certificates = CertificateInspector.LoadCertificates(file);
        }
        catch (InvalidDataException)
        {
            return new SslenseException(ErrorCodes.PfxImportFailed, "The PFX could not be opened. Check the file and its password.", exception);
        }

        try
        {
            foreach (var request in await pendingRequests.GetAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var requestKey = CertificateRequest.LoadSigningRequestPem(request.CsrPem, HashAlgorithmName.SHA256)
                    .PublicKey.ExportSubjectPublicKeyInfo();
                if (certificates.Any(certificate =>
                        certificate.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(requestKey)))
                {
                    return new SslenseException(ErrorCodes.CertificateIsForPendingRequest,
                        $"This is the certificate issued for the pending request of IIS site '{request.SiteName}'. It has no " +
                        "private key of its own: the key is already on this server. Install it with 'Complete a request' " +
                        $"(in the CLI: complete --site \"{request.SiteName}\" --certificate <file>).");
                }
            }

            var leaf = certificates.FirstOrDefault(certificate => !CertificateInspector.IsCertificateAuthority(certificate))
                ?? certificates[0];
            return new SslenseException(ErrorCodes.CertificateWithoutKey,
                $"This file is a certificate without its private key ({CertificateInspector.Describe(leaf)}), so it cannot be " +
                "imported on its own; a PFX contains both. If SSLense created the request on this server, use 'Complete a " +
                "request'. Otherwise, on the server where the request was created, export the certificate with its private " +
                "key as a PFX (certlm.msc, Personal, Certificates, the certificate, All Tasks, Export, 'Yes, export the " +
                "private key') and import that PFX. If your provider created the key for you, download the PFX or the key " +
                "file from them.");
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }

    private async Task<IisSite> FindSiteAsync(string siteName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteName);
        var sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
        return sites.FindSite(siteName)
            ?? throw new SslenseException(ErrorCodes.IisSiteNotFound, 
                $"IIS site '{ManagedCertificateNames.IisSiteOf(siteName)}' was not found. Run 'list-sites' to see the site names.");
    }

    /// <summary>
    /// Refuses a site that shares a certificate, whether it uses another site's certificate or is the first site. Checked
    /// before waiting for the site lock, to fail fast, and again once it is held, because sharing may finish meanwhile.
    /// </summary>
    private async Task ThrowIfSharedAsync(string siteName, CancellationToken cancellationToken)
    {
        var records = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        ManagedCertificateTargets.ThrowIfAdditionalSite(records, siteName);
        ManagedCertificateTargets.ThrowIfSharedFirstSite(records, siteName);

        // Phase 1 of docs/design/multiple-certificates-per-site.md: a site sharing a certificate has only that one.
        if (ManagedCertificateNames.IsAdditional(siteName))
        {
            var site = ManagedCertificateNames.IisSiteOf(siteName);
            if (records.FirstOrDefault(record => record.IsShared() && record.ManagesSite(site)) is { } shared)
            {
                throw new SslenseException(ErrorCodes.SharedSiteSecondCertificate, 
                    $"IIS site '{site}' shares the certificate managed as '{shared.SiteName}', so it cannot have a second certificate " +
                    "yet. Run 'SSLense.Cli share remove' first.");
            }
        }
    }

    private async Task<ManagedCertificate?> FindRecordAsync(string siteName, CancellationToken cancellationToken) =>
        (await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false))
        .FirstOrDefault(record => string.Equals(record.SiteName, siteName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The host names a PFX is installed for when none are given: the site's bindings it covers. When it is for a
    /// certificate managed under the name (it covers that one's host names), the host names of the site's other
    /// certificates are left out, since one wildcard or SAN file can serve several certificates on a site. Otherwise
    /// the host names decide which certificate it replaces.
    /// </summary>
    private async Task<IReadOnlyList<string>> InferHostsAsync(
        string siteName,
        IisSite site,
        IReadOnlyList<string> dnsNames,
        CancellationToken cancellationToken)
    {
        var onSite = ManagedCertificateNames.OnSite(await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false), siteName);
        var bound = site.Bindings.Select(binding => NormalizeHost(binding.HostName))
            .Where(host => host.Length > 0 && CertificateInspector.Covers(dnsNames, host))
            .Distinct()
            .ToArray();
        if (onSite.FirstOrDefault(record => string.Equals(record.SiteName, siteName.Trim(), StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            if (named.Hosts.Any(host => CertificateInspector.Covers(dnsNames, NormalizeHost(host))))
            {
                var others = onSite.Where(record => !ReferenceEquals(record, named))
                    .SelectMany(record => record.Hosts)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return bound.Where(host => !others.Contains(host)).ToArray();
            }
        }

        return bound;
    }

    /// <summary>The certificate on the site that these host names belong to, or a new one (docs/design/multiple-certificates-per-site.md).</summary>
    private async Task<string> ResolveNameAsync(string siteName, IReadOnlyList<string> hosts, CancellationToken cancellationToken)
    {
        var records = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var name = ManagedCertificateNames.Resolve(records, siteName, hosts);
        ManagedCertificateNames.ThrowIfHostsTaken(records, name, hosts);
        await ThrowIfSharedAsync(name, cancellationToken).ConfigureAwait(false);
        return name;
    }

    /// <summary>
    /// The pending request for a certificate name, or, given just a site, the site's only pending request: a request
    /// for a second certificate on a site is filed under "site/host".
    /// </summary>
    private async Task<PendingCertificateRequest?> FindRequestAsync(string name, CancellationToken cancellationToken)
    {
        if (await pendingRequests.GetAsync(name, cancellationToken).ConfigureAwait(false) is { } exact)
        {
            return exact;
        }

        if (ManagedCertificateNames.IsAdditional(name))
        {
            return null;
        }

        var onSite = (await pendingRequests.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(request => string.Equals(ManagedCertificateNames.IisSiteOf(request.SiteName), name.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return onSite.Length switch
        {
            0 => null,
            1 => onSite[0],
            _ => throw new SslenseException(ErrorCodes.SeveralPendingRequests, 
                $"IIS site '{name.Trim()}' has {onSite.Length} pending certificate requests " +
                $"({string.Join(", ", onSite.Select(request => $"'{request.SiteName}'"))}). Choose one by its name (--site in the CLI).")
        };
    }

    private static IReadOnlyList<string> NormalizeHosts(IReadOnlyList<string> hosts)
    {
        var normalized = hosts.Select(NormalizeHost).Where(host => host.Length > 0).Distinct().ToArray();
        if (normalized.Length == 0)
        {
            throw new ArgumentException(ErrorCodes.NoHostNamesGiven.Format("Specify at least one host name."));
        }

        foreach (var host in normalized)
        {
            if (host.Contains('*') || Uri.CheckHostName(host) != UriHostNameType.Dns)
            {
                throw new ArgumentException(ErrorCodes.InvalidHostName.Format($"'{host}' is not a valid DNS host name for an IIS binding."));
            }
        }

        return normalized;
    }

    private static string NormalizeHost(string host) => SSLense.Core.DnsValidation.DnsNames.Normalize(host);

    private static string Normalize(string thumbprint) => string.Concat(thumbprint.Where(Uri.IsHexDigit)).ToUpperInvariant();

    private static string FriendlyName(IReadOnlyList<string> hosts) => $"SSLense: {hosts[0]} (imported {DateTimeOffset.UtcNow:yyyy-MM-dd})";

    /// <summary>
    /// Deletes a replaced or cancelled request's key, unless an installed certificate uses it. That happens when a
    /// completion was interrupted after installing and recovery finished the binding but not the request cleanup;
    /// deleting the key then would break HTTPS for the site, and the key cannot be restored.
    /// </summary>
    private async Task ReleaseRequestKeyAsync(PendingCertificateRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var requestKey = CertificateRequest.LoadSigningRequestPem(request.CsrPem, HashAlgorithmName.SHA256)
                .PublicKey.ExportSubjectPublicKeyInfo();
            var sites = await iisService.GetSitesAsync(cancellationToken).ConfigureAwait(false);
            var managed = await managedStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var thumbprints = managed.Select(record => record.Thumbprint)
                .Concat(sites.SelectMany(site => site.Bindings).Select(binding => binding.CertificateThumbprint).OfType<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var thumbprint in thumbprints)
            {
                using var certificate = await certificateStore.OpenAsync(thumbprint, cancellationToken).ConfigureAwait(false);
                if (certificate is not null &&
                    certificate.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(requestKey))
                {
                    return;
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // When in doubt, keep the key: an orphaned key is harmless, a deleted one in use is not.
            return;
        }

        DeleteKeyQuietly(request.KeyName);
    }

    private async Task RemoveQuietlyAsync(string thumbprint)
    {
        try
        {
            await certificateStore.RemoveAsync(thumbprint, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException)
        {
            // Usually it was never added; anything left is reported by the health check, not worth masking the failure.
        }
    }

    private void DeleteKeyQuietly(string keyName)
    {
        try
        {
            privateKeys.Delete(keyName);
        }
        catch (CryptographicException)
        {
            // An orphaned key is harmless; it cannot be exported and is no longer referenced.
        }
    }
}
