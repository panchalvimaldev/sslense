using Certes.Acme;
using Certes.Acme.Resource;
using Certes;
using SSLense.Core.Errors;

namespace SSLense.Core.Acme;

internal sealed class CertesAcmeProtocolClient : IAcmeProtocolClient
{
    private readonly IAcmeAccountStore _accountStore;
    private readonly ISecretProtector _protector;
    // Connections are renewed now and then, so the long-running service follows the CA's DNS changes.
    private static readonly HttpClient SharedHttpClient = new(new AcmeRetryAfterHandler(new AcmeUserAgentHandler(
        new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(15) })));

    private static readonly TimeSpan PollLimit = TimeSpan.FromMinutes(5);

    private readonly HttpClient _httpClient;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public CertesAcmeProtocolClient(IAcmeAccountStore accountStore, ISecretProtector protector)
        : this(accountStore, protector, null)
    {
    }

    /// <param name="httpClient">Only for tests against a local CA such as Pebble, whose certificate only they trust.</param>
    /// <param name="now">Only for tests: the time, which <paramref name="delay"/> moves on.</param>
    internal CertesAcmeProtocolClient(
        IAcmeAccountStore accountStore,
        ISecretProtector protector,
        HttpClient? httpClient,
        Func<DateTimeOffset>? now = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _accountStore = accountStore;
        _protector = protector;
        _httpClient = httpClient ?? SharedHttpClient;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    private AcmeHttpClient Http(Uri directoryUri) => new(directoryUri, _httpClient);

    private AcmePoller NewPoller(TimeSpan pause, TimeSpan patience) => new(pause, patience, PollLimit, _now, _delay);

    public Task<IAcmeOrderSession> CreateOrderAsync(
        string email,
        IReadOnlyList<string> hosts,
        CertificateAuthority authority,
        CancellationToken cancellationToken) =>
        CreateOrderAsync(email, hosts, authority, AcmeOrderOptions.Default, cancellationToken);

    public async Task<IAcmeOrderSession> CreateOrderAsync(
        string email,
        IReadOnlyList<string> hosts,
        CertificateAuthority authority,
        AcmeOrderOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(authority);
        try
        {
            return await CreateOrderCoreAsync(email, hosts, authority, options, cancellationToken).ConfigureAwait(false);
        }
        catch (AcmeRequestException exception) when (IsRefusedForNow(exception))
        {
            throw ToRetryLaterException(exception, authority);
        }
    }

    public Task<IAcmeOrderSession> CreateDnsOrderAsync(
        string email,
        IReadOnlyList<string> names,
        CertificateAuthority authority,
        CancellationToken cancellationToken) =>
        CreateDnsOrderAsync(email, names, authority, AcmeOrderOptions.Default, cancellationToken);

    public async Task<IAcmeOrderSession> CreateDnsOrderAsync(
        string email,
        IReadOnlyList<string> names,
        CertificateAuthority authority,
        AcmeOrderOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(authority);
        try
        {
            return await CreateDnsOrderCoreAsync(email, names, authority, options, cancellationToken).ConfigureAwait(false);
        }
        catch (AcmeRequestException exception) when (IsRefusedForNow(exception))
        {
            throw ToRetryLaterException(exception, authority);
        }
    }

    internal static bool IsRateLimited(AcmeRequestException exception) =>
        string.Equals(exception.Error?.Type, AcmeRateLimitedException.ProblemType, StringComparison.OrdinalIgnoreCase);

    /// <summary>A rate limit, or a 503 with the time to come back.</summary>
    internal static bool IsRefusedForNow(AcmeRequestException exception) =>
        IsRateLimited(exception) || exception is AcmeRefusedException;

    internal static AcmeRetryLaterException ToRetryLaterException(
        AcmeRequestException exception,
        CertificateAuthority authority)
    {
        var retryAt = (exception as AcmeRefusedException)?.RetryAt;
        var detail = exception.Error?.Detail ?? exception.Message;
        if (!IsRateLimited(exception) && retryAt is { } busyUntil)
        {
            return new AcmeServerBusyException(
                $"{authority.Name} is not available now: {detail} {AskAgain(busyUntil)}", busyUntil, exception);
        }

        return new AcmeRateLimitedException(
            $"The {authority.Name} rate limit was reached: {detail} " +
            (retryAt is { } at ? AskAgain(at) : "SSLense will not retry automatically for a day.") + " " +
            (authority.Id is CertificateAuthorities.LetsEncryptId or CertificateAuthorities.LetsEncryptStagingId
                ? "See https://letsencrypt.org/docs/rate-limits/ for limits and reset times."
                : "See the certificate authority's documentation for its limits."),
            exception,
            retryAt);

        static string AskAgain(DateTimeOffset at) => $"It can be asked again after {at.UtcDateTime:yyyy-MM-dd HH:mm} UTC.";
    }

    private async Task<IAcmeOrderSession> CreateOrderCoreAsync(
        string email,
        IReadOnlyList<string> hosts,
        CertificateAuthority authority,
        AcmeOrderOptions options,
        CancellationToken cancellationToken)
    {
        var context = await OpenAccountAsync(email, authority, cancellationToken).ConfigureAwait(false);
        var order = await NewOrderAsync(context, hosts, options, cancellationToken).ConfigureAwait(false);
        var authorizations = await order.Authorizations().WaitAsync(cancellationToken).ConfigureAwait(false);
        var challenges = new List<CertesChallenge>(authorizations.Count());
        foreach (var authorization in authorizations)
        {
            var authorizationResource = await authorization.Resource()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            // A reused authorization is already valid; asking to validate it again is refused by stricter CAs.
            if (string.Equals(authorizationResource.Status.ToString(), "Valid", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var challenge = await authorization.Http().WaitAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new SslenseException(ErrorCodes.Http01NotOffered, 
                    $"The ACME server did not offer HTTP-01 for '{authorizationResource.Identifier.Value}'.");
            challenges.Add(new CertesChallenge(
                new AcmeHttpChallenge(
                    authorizationResource.Identifier.Value,
                    challenge.Token,
                    challenge.KeyAuthz),
                authorizationResource.Identifier.Value,
                "HTTP-01",
                authorization,
                challenge));
        }

        return new CertesOrderSession(order, challenges, authority, options, NewPoller);
    }

    private async Task<IAcmeOrderSession> CreateDnsOrderCoreAsync(
        string email,
        IReadOnlyList<string> names,
        CertificateAuthority authority,
        AcmeOrderOptions options,
        CancellationToken cancellationToken)
    {
        var context = await OpenAccountAsync(email, authority, cancellationToken).ConfigureAwait(false);
        var order = await NewOrderAsync(context, names, options, cancellationToken).ConfigureAwait(false);
        var authorizations = await order.Authorizations().WaitAsync(cancellationToken).ConfigureAwait(false);
        var challenges = new List<CertesChallenge>(authorizations.Count());
        foreach (var authorization in authorizations)
        {
            var authorizationResource = await authorization.Resource()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            // A reused authorization needs no record, so it changes nothing in DNS.
            if (string.Equals(authorizationResource.Status.ToString(), "Valid", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var host = authorizationResource.Identifier.Value;
            var challenge = await authorization.Dns().WaitAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new SslenseException(ErrorCodes.Dns01NotOffered, $"The ACME server did not offer DNS-01 for '{host}'.");
            challenges.Add(new CertesChallenge(
                new AcmeDnsChallenge(
                    host,
                    authorizationResource.Wildcard == true,
                    DnsValidation.DnsNames.ChallengeRecord(host),
                    context.AccountKey.DnsTxt(challenge.Token)),
                host,
                "DNS-01",
                authorization,
                challenge));
        }

        return new CertesOrderSession(order, challenges, authority, options, NewPoller);
    }

    public async Task RevokeAsync(
        string email,
        CertificateAuthority authority,
        byte[] certificateDer,
        CertificateRevocationReason reason,
        CancellationToken cancellationToken)
    {
        var context = await OpenAccountAsync(email, authority, cancellationToken).ConfigureAwait(false);
        var acmeReason = reason switch
        {
            CertificateRevocationReason.KeyCompromise => RevocationReason.KeyCompromise,
            CertificateRevocationReason.Superseded => RevocationReason.Superseded,
            CertificateRevocationReason.CessationOfOperation => RevocationReason.CessationOfOperation,
            _ => RevocationReason.Unspecified
        };
        try
        {
            await context.RevokeCertificate(certificateDer, acmeReason, null).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AcmeRequestException or HttpRequestException)
        {
            throw new SslenseException(ErrorCodes.RevocationFailed, $"{authority.Name} did not revoke the certificate: {exception.Message}", exception);
        }
    }

    public async Task ChangeAccountKeyAsync(CertificateAuthority authority, CancellationToken cancellationToken)
    {
        var savedKey = await _accountStore.LoadKeyAsync(authority.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new SslenseException(ErrorCodes.NoAcmeAccount, $"SSLense has no account with {authority.Name} yet, so there is no key to replace.");
        var context = new AcmeContext(authority.DirectoryUri, KeyFactory.FromPem(savedKey), Http(authority.DirectoryUri));
        await context.Account().WaitAsync(cancellationToken).ConfigureAwait(false);
        var newKey = KeyFactory.NewKey(KeyAlgorithm.ES256);

        // Once the CA accepts the new key, the old one no longer works, so the new key is saved before anything else.
        await context.ChangeKey(newKey).WaitAsync(cancellationToken).ConfigureAwait(false);
        await _accountStore.SaveKeyAsync(authority.Id, newKey.ToPem(), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the order, telling the CA which certificate it replaces when the options say (RFC 9773). That is only a
    /// hint, so an order the CA refuses with it is created again without it.
    /// </summary>
    private static async Task<IOrderContext> NewOrderAsync(
        IAcmeContext context,
        IReadOnlyList<string> identifiers,
        AcmeOrderOptions options,
        CancellationToken cancellationToken)
    {
        if (options.Replaces is { } replaces)
        {
            try
            {
                return await (options.Profile is { } withProfile
                        ? context.NewOrderWithProfile(identifiers.ToList(), withProfile, null, null, replaces)
                        : NewOrderReplacingAsync(context, identifiers, replaces))
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException ||
                                              exception is AcmeRequestException refused && !IsRefusedForNow(refused))
            {
                // For example, the certificate was already replaced, or the CA does not support replaces.
                // A refusal for now is not about replaces, and asking again at once is what it forbids.
            }
        }

        return await (options.Profile is { } profile
                ? context.NewOrderWithProfile(identifiers.ToList(), profile)
                : context.NewOrder(identifiers.ToArray()))
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>A new order with <c>replaces</c> and no profile, which Certes has no method for.</summary>
    private static async Task<IOrderContext> NewOrderReplacingAsync(IAcmeContext context, IReadOnlyList<string> identifiers, string replaces)
    {
        var directory = await context.GetDirectory().ConfigureAwait(false);
        if (directory.RenewalInfo is null || directory.NewOrder is null)
        {
            throw new NotSupportedException("The CA does not support ACME Renewal Information.");
        }

        var order = new Certes.Acme.Resource.Order
        {
            Identifiers = [.. identifiers.Select(value => new Certes.Acme.Resource.Identifier
            {
                Type = Uri.CheckHostName(value) is UriHostNameType.IPv4 or UriHostNameType.IPv6 ? Certes.Acme.Resource.IdentifierType.Ip : Certes.Acme.Resource.IdentifierType.Dns,
                Value = value
            })],
            Replaces = replaces
        };
        var payload = await context.Sign(order, directory.NewOrder).ConfigureAwait(false);
        var response = await context.HttpClient.Post<Certes.Acme.Resource.Order>(directory.NewOrder, payload).ConfigureAwait(false);
        if (response.Error is not null || response.Location is null)
        {
            throw new AcmeRequestException(response.Error?.Detail ?? "The CA did not create the order.", response.Error);
        }

        return context.Order(response.Location);
    }

    private async Task<AcmeContext> OpenAccountAsync(
        string email,
        CertificateAuthority authority,
        CancellationToken cancellationToken)
    {
        var savedKey = await _accountStore.LoadKeyAsync(authority.Id, cancellationToken).ConfigureAwait(false);
        AcmeContext context;
        if (savedKey is null)
        {
            context = new AcmeContext(authority.DirectoryUri, null, Http(authority.DirectoryUri));
            if (authority.HasExternalAccountBinding)
            {
                // The HMAC key is decrypted only for this request, and binds the new account to the CA account.
                await context.NewAccount([$"mailto:{email}"], true, authority.EabKeyId, UnprotectHmacKey(authority), "HS256")
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await context.NewAccount(email, true)
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            await _accountStore.SaveKeyAsync(authority.Id, context.AccountKey.ToPem(), cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            context = new AcmeContext(authority.DirectoryUri, KeyFactory.FromPem(savedKey), Http(authority.DirectoryUri));
            await context.Account().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return context;
    }

    private string UnprotectHmacKey(CertificateAuthority authority)
    {
        byte[] plaintext;
        try
        {
            plaintext = _protector.Unprotect(Convert.FromBase64String(authority.ProtectedEabHmacKey!));
        }
        catch (Exception exception) when (exception is FormatException or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception)
        {
            throw new SslenseException(ErrorCodes.EabKeyUnreadable, 
                $"The EAB key for {authority.Name} cannot be decrypted on this server. Remove the CA and add it again with its EAB credentials.",
                exception);
        }

        try
        {
            return System.Text.Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private sealed record CertesChallenge(
        object Model,
        string Host,
        string Method,
        IAuthorizationContext Authorization,
        IChallengeContext Context);

    internal static IKey NewCertificateKey(CertificateKeyType type) => type switch
    {
        CertificateKeyType.EcdsaP256 => KeyFactory.NewKey(KeyAlgorithm.ES256),
        CertificateKeyType.EcdsaP384 => KeyFactory.NewKey(KeyAlgorithm.ES384),
        CertificateKeyType.Rsa2048 => KeyFactory.NewKey(KeyAlgorithm.RS256, 2048),
        CertificateKeyType.Rsa3072 => KeyFactory.NewKey(KeyAlgorithm.RS256, 3072),
        CertificateKeyType.Rsa4096 => KeyFactory.NewKey(KeyAlgorithm.RS256, 4096),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown key type.")
    };

    /// <summary>
    /// The request in DER: every identifier as a subject alternative name (IP addresses as IP addresses), and SSLense's
    /// choice of common name rather than Certes': never an IP address, and none at all for IP addresses only.
    /// </summary>
    internal static byte[] BuildRequest(IKey key, IReadOnlyList<string> identifiers)
    {
        var builder = new Certes.Pkcs.CertificationRequestBuilder(key);
        foreach (var identifier in identifiers)
        {
            builder.SubjectAlternativeNames.Add(identifier);
        }

        if (CsrSubject.CommonNameFor(identifiers) is { } commonName)
        {
            builder.AddName("CN", commonName);
        }

        return builder.Generate();
    }

    private sealed class CertesOrderSession : IAcmeOrderSession
    {
        private readonly IOrderContext _order;
        private readonly IReadOnlyList<CertesChallenge> _challenges;
        private readonly CertificateAuthority _authority;
        private readonly AcmeOrderOptions _options;
        private readonly Func<TimeSpan, TimeSpan, AcmePoller> _newPoller;

        public CertesOrderSession(
            IOrderContext order,
            IReadOnlyList<CertesChallenge> challenges,
            CertificateAuthority authority,
            AcmeOrderOptions options,
            Func<TimeSpan, TimeSpan, AcmePoller> newPoller)
        {
            _newPoller = newPoller;
            _options = options;
            _order = order;
            _challenges = challenges;
            _authority = authority;
            Challenges = challenges.Select(item => item.Model).OfType<AcmeHttpChallenge>().ToArray();
            DnsChallenges = challenges.Select(item => item.Model).OfType<AcmeDnsChallenge>().ToArray();
        }

        public IReadOnlyList<AcmeHttpChallenge> Challenges { get; }

        public IReadOnlyList<AcmeDnsChallenge> DnsChallenges { get; }

        public Task ValidateAsync(AcmeHttpChallenge challenge, CancellationToken cancellationToken) =>
            ValidateModelAsync(challenge, cancellationToken);

        public Task ValidateAsync(AcmeDnsChallenge challenge, CancellationToken cancellationToken) =>
            ValidateModelAsync(challenge, cancellationToken);

        private async Task ValidateModelAsync(object challenge, CancellationToken cancellationToken)
        {
            try
            {
                await ValidateCoreAsync(challenge, cancellationToken).ConfigureAwait(false);
            }
            catch (AcmeRequestException exception) when (IsRefusedForNow(exception))
            {
                throw ToRetryLaterException(exception, _authority);
            }
        }

        private async Task ValidateCoreAsync(object challenge, CancellationToken cancellationToken)
        {
            var item = _challenges.Single(candidate => candidate.Model.Equals(challenge));
            await item.Context.Validate().WaitAsync(cancellationToken).ConfigureAwait(false);

            var poller = _newPoller(TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(2));
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var authorization = await item.Authorization.Resource()
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
                var status = authorization.Status.ToString();
                if (string.Equals(status, "Valid", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (string.Equals(status, "Invalid", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(status, "Deactivated", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(status, "Expired", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(status, "Revoked", StringComparison.OrdinalIgnoreCase))
                {
                    var challengeResource = await item.Context.Resource()
                        .WaitAsync(cancellationToken)
                        .ConfigureAwait(false);
                    var detail = challengeResource.Error?.Detail ?? "The ACME server rejected the authorization.";
                    throw new SslenseException(ErrorCodes.AcmeValidationFailed, 
                        $"{item.Method} validation failed for '{item.Host}': {detail}");
                }
            }
            while (await poller.WaitAsync(item.Authorization.RetryAfter, cancellationToken).ConfigureAwait(false));

            throw new TimeoutException(
                ErrorCodes.AcmeValidationTimeout.Format($"Timed out waiting for {item.Method} validation of '{item.Host}'. " +
                (item.Model is AcmeDnsChallenge
                    ? "Confirm the TXT record is visible in public DNS, then try again."
                    : "Confirm public DNS and inbound port 80 access, then try again.")));
        }

        public async Task<CertificateBundle> FinalizeAsync(
            string commonName,
            string pfxPassword,
            CancellationToken cancellationToken)
        {
            try
            {
                return await FinalizeCoreAsync(commonName, pfxPassword, cancellationToken).ConfigureAwait(false);
            }
            catch (AcmeRequestException exception) when (IsRefusedForNow(exception))
            {
                throw ToRetryLaterException(exception, _authority);
            }
        }

        public async Task<string> FinalizeWithRequestAsync(byte[] certificateRequest, CancellationToken cancellationToken)
        {
            try
            {
                return (await FinalizeAndDownloadAsync(certificateRequest, cancellationToken).ConfigureAwait(false)).ToPem();
            }
            catch (AcmeRequestException exception) when (IsRefusedForNow(exception))
            {
                throw ToRetryLaterException(exception, _authority);
            }
        }

        private async Task<CertificateChain> FinalizeAndDownloadAsync(byte[] certificateRequest, CancellationToken cancellationToken)
        {
            var order = await _order.Finalize(certificateRequest).WaitAsync(cancellationToken).ConfigureAwait(false);
            var poller = _newPoller(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
            while (order.Status is Certes.Acme.Resource.OrderStatus.Ready or Certes.Acme.Resource.OrderStatus.Processing &&
                   await poller.WaitAsync(_order.RetryAfter, cancellationToken).ConfigureAwait(false))
            {
                order = await _order.Resource().WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            if (order.Status != Certes.Acme.Resource.OrderStatus.Valid)
            {
                throw new SslenseException(ErrorCodes.AcmeOrderNotIssued,
                    $"{_authority.Name} did not issue the certificate: the order is {order.Status?.ToString().ToLowerInvariant() ?? "in an unknown state"}.");
            }

            return await _order.Download(_options.PreferredChain).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<CertificateBundle> FinalizeCoreAsync(
            string commonName,
            string pfxPassword,
            CancellationToken cancellationToken)
        {
            var certificateKey = NewCertificateKey(_options.KeyType);

            // SSLense chooses the common name, not Certes: never an IP address, and none at all for IP addresses only.
            var identifiers = (await _order.Resource().WaitAsync(cancellationToken).ConfigureAwait(false)).Identifiers
                .Select(identifier => identifier.Value)
                .ToArray();
            var certificate = await FinalizeAndDownloadAsync(BuildRequest(certificateKey, identifiers), cancellationToken)
                .ConfigureAwait(false);
            var certificatePem = certificate.ToPem();
            var pfx = certificate.ToPfx(certificateKey)
                .Build($"SSLense: {commonName}", pfxPassword);
            return new CertificateBundle(certificatePem, pfx);
        }
    }
}
