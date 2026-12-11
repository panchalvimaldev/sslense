# Release notes

Older releases are described on their [GitHub release pages](https://github.com/panchalvimaldev/sslense/releases).

## 0.24.6 (December 11, 2026)

A security update: install it over any 0.24 version soon. Certificates and settings use the same files as 0.24.0 to 0.24.5; only `reminder-state.json` moves to a new version.

### Security

- **.NET runtime 10.0.16.** The runtime bundled into the apps fixes CVE-2026-128145, a denial-of-service vulnerability in .NET (System.Text.Json and the runtime), rated high. 0.24.5 and earlier bundle 10.0.14. The Microsoft.Extensions packages move to 11.0.1 for the same fix.
- **Dependencies updated:** MailKit 5.1.0, Serilog.Extensions.Hosting 11.0.1, Serilog.Sinks.Console 6.1.2, Serilog.Sinks.File 8.0.0, System.CommandLine 3.0.1, System.Diagnostics.EventLog 11.0.1, and WiX 7.0.1 for the installer. Builds use the .NET SDK 10.0.405.

### Fixed

- **The app now shows what the daily checks email about.** A "renewal is likely to fail" or served-certificate problem in the daily digest only went out by email; the window showed the certificate as healthy. It now appears in **Needs your attention** and on the certificate's Status tab, with the day of the check, and in `SSLense.Cli status`. It clears when the next daily check passes.
- **"Could not reach the host on port 80" says why.** The check now tells a timeout, a name that cannot be resolved, and a refused connection apart, because each needs a different fix. A timeout is tried once more first: IIS starts an idle site's application pool on the first request, which can take longer than the 10-second limit, so a site that was only slow to start no longer counts as unreachable.
- `reminder-state.json` moves to schema version 3, so 0.24.5 and older cannot read it after the upgrade.

### Documentation

- **"Could not reach the host on port 80" when the site works from outside:** the notifications guide explains NAT loopback and the hosts-file fix.

## 0.24.5 (December 7, 2026)

A small update, which uses the same data files as 0.24.0 to 0.24.4. Install it over any of them.

### Changed

- **The Certificates tab is a table.** Every certificate is listed with its status, IIS site, expiry date and days left, how it is renewed and its certificate authority, problems first. Click a column header to sort by it. Choosing a certificate opens it in place of the table; **‹ All certificates** or Esc goes back.

### Documentation

- **Windows Server 2016 and Windows 10 version 1607 are supported.** The requirements said Server 2019 or later, but nothing in SSLense needs it: .NET 10 and the IIS features SSLense uses work on Server 2016. Server 2016 was not part of the release test; reports are welcome.
- **Screenshots have no transparent background.** Their page background was transparent, which a dark page or image viewer shows as black. The app itself was not affected.

## 0.24.4 (December 3, 2026)

A small update, which uses the same data files as 0.24.0 to 0.24.3. Install it over any of them.

### Fixed

- **The new-version notice on servers that do not trust GitHub's certificate.** Some servers lack the root it needs, because they cannot download roots from Microsoft. When GitHub cannot be asked, SSLense now reads the newest version from docs.sslense.com, whose Let's Encrypt certificate those servers normally trust ([design](design/version-notice.md)).
- **When nothing can be asked,** it gives the underlying reason instead of "see inner exception", and the health check says so without a warning, because no certificate depends on it.

## 0.24.3 (December 3, 2026)

A small update, which uses the same data files as 0.24.0 to 0.24.2. Install it over any of them.

### Fixed

- **Rate limits: SSLense waits as long as the certificate authority says.** It always waited 24 hours, which was too long when the authority asked for minutes, and too short when it asked for more than a day. It now uses Retry-After, up to 7 days, even close to expiry, and 24 hours only when there is none. It does the same when the authority is unavailable (503) and says when to come back (SSL2032), but never sooner than its usual retries. Errors give the time, and a series of short waits does not notify you each time.
- **A rate-limited renewal** is no longer ordered again at once without naming the certificate it replaces.
- **Hints for SSL1013, SSL1024 and SSL1025.** They suggested checking a proxy, CDN or DNS, although SSLense checks an IIS site on the server itself, on the IP address of its binding. They now say so, and what to check instead.

## 0.24.2 (December 2, 2026)

A small update, which uses the same data files as 0.24.0 and 0.24.1. Install it over either.

### Fixed

- **Retry-After while waiting for a certificate authority.** SSLense asked again every few seconds while a name was validated or a certificate was issued, even when a busy certificate authority asked it to wait longer. It now waits as long as it is asked, up to 5 minutes; a certificate authority that asks for longer is left alone, and the next scheduled attempt tries again.
- **SSLense names itself** in the User-Agent of every request to a certificate authority, in front of the library it uses. Most requests named only the library.
- **After `adopt`, `import` and `complete`,** the command line says when the daily digest reminds you, instead of a fixed schedule that no longer exists.

### Also

- **Build provenance:** the MSI comes with a signed statement of how and from which source it was built. Check it with `gh attestation verify` ([how](https://docs.sslense.com/security/overview/#releases-are-not-code-signed)).

## 0.24.1 (December 1, 2026)

A small update to 0.24.0, which uses the same data files. Install it over 0.24.0.

### Fixed

- **The new-version notice behind a VPN, proxy or shared company address.** GitHub's API answers only 60 requests an hour from each address, and where many people share one, others use them up. SSLense then said "No newer release was found." It now asks GitHub's release page instead, which has no such limit. If neither answers, `version` says "Could not check for a newer release" and why, and the health check warns, instead of reporting that nothing is newer ([design](design/version-notice.md)).
- **Narrator** can now name the progress list while a certificate is being issued.
- **Activity › Unused certificates** names the certificate store correctly, `LocalMachine\My`.

### Also

- **Documentation** is now at [docs.sslense.com](https://docs.sslense.com), with the app's steps and screenshots for every task.
- **Updated:** Serilog.Extensions.Hosting 11.0.0.
- **winget:** the manifest made with each release includes the MSI's product code, so winget can tell an installed SSLense apart.

## 0.24.0 (November 30, 2026)

Tested end to end on Windows Server 2022 with Let's Encrypt staging ([combined test](testing/manual-test-plan.md)). Read [upgrading.md](upgrading.md) first: this version rewrites the state files, and 0.23 cannot read them afterwards.

### Safer renewals

- **History and rollback:** each certificate has a timeline (History tab, `history`). If a renewal breaks something, roll back to the previous certificate with **⋯ › Roll back…** or `rollback`, and roll forward the same way.
- **Maintenance windows:** scheduled renewals wait for the hours you choose, but never so long that a certificate could expire.
- **Renewal information (ARI):** each order tells the CA which certificate it replaces.
- **Compromised key or account:** `revoke` replaces the certificate first and then revokes it, and `account change-key` replaces the ACME account key ([runbook](runbooks/compromised-key-or-account.md)).

### More ways to validate

- **HTTP validation answered by SSLense** on port 80, so a site needs no HTTP binding (`--validation http-self`).
- **Built-in DNS providers:** Amazon Route 53, Azure DNS, Google Cloud DNS, DigitalOcean and Hetzner, without SDKs.
- **Certificates for IP addresses**, also on servers behind NAT.
- **Internationalized domain names** such as `bücher.example.com`: SSLense uses the ASCII form with the CA and DNS, and the Unicode form in IIS bindings, which IIS needs ([design](design/idn-host-names.md)).
- **A stopped IIS site** is refused for HTTP validation before anything is ordered (SSL1033), instead of failing with a misleading 404.

### More places for a certificate

- **New deployment steps:**
  - IIS FTP sites;
  - HTTP.sys endpoints outside IIS, such as WinRM;
  - Remote Desktop;
  - SQL Server;
  - Apache, nginx and Tomcat on Windows.
- **Certificates on other machines:** load balancers and appliances are watched and reminded about (`watch`).
- **Older binding layouts:** HTTPS bindings without a host name are renewed in place, and bindings on other ports, such as 8443, follow the certificate. Sites with them can now be adopted.

### Day-to-day work

- **HTTP-to-HTTPS redirect** for a site, which leaves validation alone (`redirect`).
- **Bulk operations:** watch every unmanaged certificate, and issue for many sites from a CSV file (`bulk`).
- **Clean-up** of expired, test and replaced certificates that nothing uses.
- **New-version notice:** shown in the app's header, and can be turned off.
- **Notifications:** signed webhook payloads.

### Automation

- **JSON output:** `--json` on every command.
- **Exit codes:** 0 success, 1 failed, 2 invalid command line, 3 not elevated.
- **Settings export and import:** with secrets encrypted by a password if you choose.
- **PowerShell module:** a script module over the CLI.

### For everyone

- **Accessibility:** keyboard and screen readers on every screen, Windows high contrast, and larger text with Ctrl+Plus and Ctrl+Minus.
- **Error codes:** every error has a code linked to [what to do](errors.md).
- **Supply chain:** each build checks the dependencies for known vulnerabilities, and each release carries a software bill of materials.

### Changes that may affect you

- **Exit codes:** an invalid command line now exits 2 instead of 1, and a command run without elevation exits 3 instead of 1. Check scripts that test for 1.
- **Previous certificate kept:** after a renewal, the replaced certificate stays in `LocalMachine\My` until the next renewal, for rollback. Revoke and replace still removes it.
- **SQL Server step restarts the instance:** the new built-in step restarts the instance at every renewal. To restart it yourself, keep the ready-made script instead.

### Dependencies

- **MailKit 5.0** (from 4.18), which sends email over SMTP. It now uses MimeKit.Core 5.0 instead of MimeKit. Sending works as before, but this is a major version, so test email notifications after upgrading.
- **System.CommandLine 3.0** (from 2.0), which parses the CLI's commands and options. Commands, options, help and the documented exit codes are unchanged.
- **Microsoft.Extensions 11.0 and System.Diagnostics.EventLog 11.0** (from 10.0), for hosting, the Windows service and the Event Log. SSLense still runs on .NET 10.
- **CommunityToolkit.Mvvm 8.4.2** (from 8.4.0).
- **For contributors:** Moq 4.21 and the newer test SDK; the build uses newer GitHub Actions.

### Not tested on real accounts yet

The Azure DNS, Google Cloud DNS, DigitalOcean and Hetzner providers. Amazon Route 53 passed the combined test. See [known issues](upgrading.md#known-issues).

### Left out of this release

To keep SSLense focused on IIS administrators, five features built during development were removed before release: Azure Key Vault and Azure App Service steps, web farm challenge copies, fleet reports, and email through Microsoft Graph. Their designs are kept in [docs/design](design/) and they can return if users ask; see the [roadmap](../ROADMAP.md).
