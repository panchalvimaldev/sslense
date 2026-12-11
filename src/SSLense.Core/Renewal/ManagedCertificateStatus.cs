using SSLense.Core.Acme;
using SSLense.Core.Config;

namespace SSLense.Core.Renewal;

/// <param name="AuthorityName">Display name of the issuing certificate authority profile.</param>
/// <param name="IsTestAuthority">True when the certificate comes from a test CA that browsers do not trust.</param>
/// <param name="ReadinessProblem">What the daily readiness check last reported: renewal is likely to fail. Null when nothing.</param>
/// <param name="ServedProblem">What the daily check of the certificate this server serves last reported. Null when nothing.</param>
/// <param name="ChecksDate">The day of the daily checks those problems come from.</param>
public sealed record ManagedCertificateStatus(
    string SiteName,
    IReadOnlyList<string> Hosts,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    int DaysRemaining,
    string Thumbprint,
    DateTimeOffset? LastRenewalAttempt,
    bool? LastRenewalSucceeded,
    string? LastRenewalMessage,
    string AuthorityId = CertificateAuthorities.LetsEncryptStagingId,
    int ConsecutiveFailures = 0,
    DateTimeOffset? NextRetryAt = null,
    string AuthorityName = "Let's Encrypt staging",
    bool IsTestAuthority = true,
    CertificateSource Source = CertificateSource.Acme,
    string? Issuer = null,
    ReminderMode Reminders = ReminderMode.On,
    DateTimeOffset? SnoozedUntil = null,
    DateTimeOffset? LastRemindedAt = null,
    ValidationMethod ValidationMethod = ValidationMethod.Http01,
    IReadOnlyList<string>? CertificateNames = null,
    IReadOnlyList<CertificateTarget>? AdditionalTargets = null,
    DateTimeOffset? SitePendingSince = null,
    int DeploymentStepCount = 0,
    DeploymentState? Deployment = null,
    bool DeploymentPending = false,
    bool NoSite = false,
    bool ExportableKey = false,
    CertificateKeyType KeyType = CertificateKeyType.EcdsaP256,
    string? PreferredChain = null,
    string? Profile = null,
    bool ReuseKey = false,
    int? RemotePort = null,
    string? ReadinessProblem = null,
    string? ServedProblem = null,
    DateOnly? ChecksDate = null);
