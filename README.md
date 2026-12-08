# SSLense

**Free SSL certificates for IIS, installed and renewed automatically, and a reminder before any certificate expires.**

[![CI](https://github.com/panchalvimaldev/sslense/actions/workflows/ci.yml/badge.svg)](https://github.com/panchalvimaldev/sslense/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/panchalvimaldev/sslense?include_prereleases&label=release)](https://github.com/panchalvimaldev/sslense/releases)
[![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)
[![Docs](https://img.shields.io/badge/docs-docs.sslense.com-blue)](https://docs.sslense.com)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/17355/badge)](https://www.bestpractices.dev/projects/17355)

SSLense is a Windows application for IIS administrators. It gets free Let's Encrypt certificates onto your IIS sites and keeps them renewed. It also keeps track of the certificates you buy from providers such as 123-reg, Sectigo or DigiCert, and tells you in time to order the next one. It comes with a desktop app, a command line, and a background service.

**Documentation: [docs.sslense.com](https://docs.sslense.com)** · Website: [sslense.com](https://sslense.com)

![SSLense in 18 seconds: the certificates on the server, adding a free Let's Encrypt certificate to an IIS site in three steps, and the check that the site really serves it](docs/images/sslense-demo.gif)

## Why SSLense

- **A failed renewal never takes a site down.** After every change, SSLense connects to the site over HTTPS to check the new certificate is really served. If it isn't, the previous binding is restored automatically.
- **One certificate across several IIS sites.** A DNS-validated certificate, such as `*.example.com`, can serve several sites that renew together. If one site has a problem, the others are protected.
- **Wildcard certificates and sites without port 80.** DNS validation issues `*.example.com`, and works for internal servers and sites that cannot open port 80. It renews automatically through Cloudflare, Amazon Route 53, Azure DNS, Google Cloud DNS, DigitalOcean or Hetzner, through acme-dns with one CNAME at any DNS host, or through your own PowerShell script for any DNS service with an API.
- **Certificates for more than IIS.** After every renewal, SSLense can give an application pool or service access to the private key, restart a service, or run a script. Built-in steps set the certificate for Remote Desktop, SQL Server, IIS FTP sites, HTTP.sys endpoints such as WinRM, and Apache, nginx and Tomcat on Windows. With an exportable key, it can also write PFX or PEM files, or the IIS Central Certificate Store. A certificate only for such a service needs no IIS site.
- **Any ACME certificate authority, not only Let's Encrypt.** ZeroSSL, Google Trust Services, SSL.com, Sectigo, or your own internal CA, with External Account Binding, renewed automatically like Let's Encrypt.
- **Certificates from any provider.** For one bought without ACME, it creates the certificate request with a private key that never leaves the server, installs what the provider issues with the same safety checks, or simply starts watching a certificate that is already in IIS.
- **No need to log on to the server to check expiry dates.** One digest a day, sent only when something needs attention, by email (any SMTP setup, including Microsoft 365 relays), Teams, Slack, Discord, Telegram, ntfy, or the Windows Event Log.
- **Problems explained, with a fix for each one.** A health check covers the service, permissions, IIS, DNS, port 80, and the certificate authorities in use. A redacted diagnostic bundle can be attached to a bug report.
- **Secure by default.** Private keys are non-exportable, no PFX files are kept, secrets are encrypted with Windows DPAPI, and SSLense's data folder is restricted to Administrators and SYSTEM.
- **Free and open source** under the Apache License 2.0, including commercial use.

## Quick start

1. **Install:** download `SSLense-<version>-x64.msi` from [Releases](https://github.com/panchalvimaldev/sslense/releases) and run it on the IIS server. It installs the desktop app, the command line and the renewal service; no separate .NET installation is needed. Releases are not code-signed, so check the SHA-256 and expect a SmartScreen warning: [install](https://docs.sslense.com/get-started/install/) has PowerShell commands that check it for you.
2. Open **SSLense** from the Start menu.
3. **Issue a certificate:** choose **Add certificate › Free and automatic**.
   1. Choose the **IIS site**, the **Validation** (HTTP needs a public DNS record and port 80; for a wildcard or without port 80, choose a DNS provider), and the **Host names**. Choose **Continue**.
   2. Enter the **ACME account email**, leave **Certificate authority** on **Let's Encrypt staging**, choose **Run checks**, then **Issue certificate**.
   3. When staging works, issue again with **Let's Encrypt production**, and confirm.
4. **Or watch a certificate you bought:** **Add certificate › It's already installed in IIS**, tick its HTTPS binding, and choose **Watch**. When it is due, select it and choose **Install renewal**.
5. **Get told:** under **Settings › Notifications**, set up email or a chat channel and choose **Send test**; then check **Settings › Reminders**.

From then on, the service renews Let's Encrypt certificates on its own, and the daily digest tells you about anything that needs you. The [quick start](https://docs.sslense.com/get-started/quick-start/) has the details, and everything in the app can also be done from the [command line](https://docs.sslense.com/reference/cli/):

```powershell
SSLense.Cli issue --site "Default Web Site" --hosts www.example.com --email you@example.com --staging
```

## Requirements

- Windows Server, or Windows, with IIS and **IIS Management Scripts and Tools**
- Administrator access
- For HTTP validation: a public DNS record and port 80 open for each host name
- For DNS validation: a DNS provider SSLense supports, acme-dns, or your own script; port 80 and public access are not needed

More: [requirements](https://docs.sslense.com/get-started/requirements/) and [network requirements](https://docs.sslense.com/reference/network/).

## Documentation

Everything is on **[docs.sslense.com](https://docs.sslense.com)**:

- **[Get started](https://docs.sslense.com/get-started/what-is-sslense/):** what SSLense is, install, quick start, and a tour of the app.
- **[Guides](https://docs.sslense.com/guides/http-validation/):** HTTP and DNS validation, DNS providers, certificates you bought, other certificate authorities, deployment steps, renewing safely, notifications, automation, moving from another tool.
- **[When something goes wrong](https://docs.sslense.com/help/troubleshooting/):** troubleshooting by symptom, and runbooks.
- **[Reference](https://docs.sslense.com/reference/cli/):** every CLI command, every error code, data and settings, upgrading, release notes.
- **[Security](https://docs.sslense.com/security/overview/):** how keys and secrets are kept, the threat model, verifying releases.

## Get involved

- **Questions and ideas:** [GitHub Discussions](https://github.com/panchalvimaldev/sslense/discussions). **Bugs:** [Issues](https://github.com/panchalvimaldev/sslense/issues), with the output of `SSLense.Cli health` and a bundle from `SSLense.Cli diagnostics` (add `--redact-hosts` if your site names are private).
- **Contributing:** start with issues labelled [good first issue](https://github.com/panchalvimaldev/sslense/labels/good%20first%20issue) and read [CONTRIBUTING.md](CONTRIBUTING.md). The test suite runs on any Windows machine with the .NET 10 SDK. It needs no Administrator rights, never changes IIS, and never contacts Let's Encrypt.
- **What's planned:** [ROADMAP.md](ROADMAP.md).
- **Security problems:** report them privately as [SECURITY.md](SECURITY.md) describes, never in a public issue.
- **Support the project:** SSLense is free and maintained voluntarily. [GitHub Sponsors](https://github.com/sponsors/panchalvimaldev) helps pay for test servers and maintenance.

## License

SSLense is licensed under the [Apache License 2.0](LICENSE); see [NOTICE](NOTICE). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The SSLense name and logo are covered by [TRADEMARKS.md](TRADEMARKS.md), not by the code license.
