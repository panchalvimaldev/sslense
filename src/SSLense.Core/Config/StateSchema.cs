using SSLense.Core.Errors;

namespace SSLense.Core.Config;

/// <summary>
/// Schema versions for SSLense state files. Increment a version whenever its file's shape changes,
/// and add a migration from every earlier version.
/// </summary>
internal static class StateSchema
{
    /// <summary>
    /// Version 0 was a bare JSON array; version 1 wraps it with a version and adds record IDs. Version 2 replaces
    /// the Let's Encrypt environment with a certificate authority ID and adds the certificate source
    /// (see <see cref="ManagedCertificateMigrations"/>). Version 3 replaces the fixed reminder and expiry-warning markers
    /// with the per-certificate reminder setting; the new fields default and the old ones are dropped. Version 4 adds
    /// the validation method and certificate names, which default to HTTP-01 and the record's hosts. Version 5 adds the
    /// sites sharing a certificate, which default to none. Version 6 adds deployment steps and their state, which an
    /// older version would drop on its next save. Version 7 adds certificates with no IIS site, which
    /// 0.18 would try to bind to a site. Version 8 adds exportable keys and the export steps, which 0.19 would not
    /// know. Version 9 adds the key type, preferred chain, and profile, which 0.20 would
    /// replace with the defaults at renewal. Version 10 adds reusing the key at renewal, which 0.21 would not do. Version 11 adds
    /// further certificates on an IIS site, named "site/host", which 0.22 would report as sites that do not exist. Version 12
    /// adds HTTP validation answered by SSLense, which 0.23 would drop on its next save. Version 13 adds
    /// certificates on other machines, which 0.23 would try to renew. Version 14 adds the previous certificate kept for rollback,
    /// which 0.23 would drop on its next save and then leave in the store. Version 15 adds the
    /// deployment step that gives an IIS FTP site the certificate, which 0.23 would not know. Version 16 adds the
    /// Azure Key Vault deployment step, which 0.23 would not know either. Version 17 adds the HTTP.sys
    /// binding step. Version 18 adds the Remote Desktop and SQL Server steps. Version 19 adds the web server step. Version 20 adds the Azure App Service step. Version 21 adds the web farm folders for HTTP validation.
    /// The Key Vault (16), App Service (20) and web farm (21) additions were removed before 0.24.0 was released; the
    /// numbers stay, because test builds wrote them, and the removed values are ignored when read.
    /// </summary>
    public const int ManagedCertificates = 21;

    /// <summary>
    /// Version 0 had no version field. Version 2 replaced the single SMTP server and generic webhook with
    /// email, chat channels, a heartbeat, and the Event Log (see <see cref="ConfigMigrations"/>). Version 3 adds
    /// configured certificate authorities. Version 4 adds reminder settings, which default when absent. Version 5 adds
    /// the proactive-checks and repeat-automatic-reminders settings, which also default when absent. Version 6 adds
    /// DNS providers, which default to none. Version 7 adds script DNS providers with their script hash and timeout,
    /// which an older version would not recognize. Version 8 adds acme-dns providers with their server, account, and
    /// domain, which 0.16 would not recognize either. Version 9 adds the maintenance window and the built-in Amazon Route 53,
    /// Azure DNS, Google Cloud DNS, DigitalOcean and Hetzner providers, which 0.23 would not recognize. Version 10
    /// adds email through Microsoft Graph and signed webhook payloads, which 0.23 would not recognize. Version 11 adds the fleet
    /// report folder. Email through Microsoft Graph (10) and the fleet folder (11) were removed before 0.24.0 was
    /// released; the numbers stay, and a saved fleet folder is ignored when read.
    /// </summary>
    public const int Config = 11;

    /// <summary>Version 2 stores the certificate snapshot in managed-certificate schema 2. Version 3 can list several sites, which an older version would only partly recover.</summary>
    public const int Transactions = 3;

    public const int DnsChallenges = 1;

    public const int ServiceHeartbeat = 1;

    public const int PendingRequests = 1;

    /// <summary>
    /// Version 2 adds the proactive-check failure counts, which default to none. Version 3 adds the problems the checks last
    /// reported, which default to none.
    /// </summary>
    public const int ReminderState = 3;

    public const int History = 1;

    public static void EnsureSupported(int version, int supportedVersion, string path)
    {
        if (version > supportedVersion)
        {
            throw new InvalidDataException(
                ErrorCodes.DataFromNewerVersion.Format($"'{path}' uses state schema version {version}, but this SSLense version supports up to " +
                $"version {supportedVersion}. Install the newer SSLense version that created it. The file was not changed."));
        }
    }

    /// <summary>
    /// Checks the file's <c>schemaVersion</c> before it is read into its type. A newer SSLense may store values this one cannot
    /// read, such as a DNS provider added later, and that must be reported as newer data, not as a damaged file.
    /// Text that is not a JSON object, or has no version, is left for the caller to read and report.
    /// </summary>
    public static void EnsureSupported(string json, int supportedVersion, string path)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            // A number, or a number in quotes, which the settings file's reader also accepts. Any other value is the reader's to report.
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                document.RootElement.TryGetProperty("schemaVersion", out var value) &&
                value.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.Number => value.TryGetInt32(out var number) ? number : (int?)null,
                    System.Text.Json.JsonValueKind.String => int.TryParse(value.GetString(), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var quoted) ? quoted : null,
                    _ => null
                } is { } version)
            {
                EnsureSupported(version, supportedVersion, path);
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Damaged: the caller's own read reports it.
        }
    }

    /// <summary>
    /// Copies the file to <c>&lt;path&gt;.v&lt;version&gt;.bak</c> before its first rewrite in a newer schema.
    /// An existing backup is kept, so the oldest copy of each version survives.
    /// </summary>
    public static async Task BackupBeforeMigrationAsync(
        IFileSystem fileSystem,
        string path,
        int fromVersion,
        CancellationToken cancellationToken)
    {
        var backupPath = $"{path}.v{fromVersion}.bak";
        if (!fileSystem.FileExists(path) || fileSystem.FileExists(backupPath))
        {
            return;
        }

        var contents = await fileSystem.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        await fileSystem.WriteAllTextAtomicAsync(backupPath, contents, cancellationToken).ConfigureAwait(false);
    }
}
