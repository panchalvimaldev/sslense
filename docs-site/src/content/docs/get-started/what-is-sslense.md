---
title: What SSLense is
description: What SSLense does for IIS administrators, what it does not do, and how it is put together.
---

SSLense is a Windows application for **IIS administrators**. It gets free certificates from Let's Encrypt, or any other ACME certificate authority, onto your IIS sites and keeps them renewed. It also keeps track of certificates you buy elsewhere, such as from Sectigo or DigiCert, and reminds you in time to order the next one.

## What it does

- **Issues and renews certificates** for IIS sites, and binds them, checking over HTTPS that each site really serves the new certificate. If one does not, the previous binding comes back on its own.
- **Validates** over HTTP, with or without a port 80 binding of the site's own, or through DNS, with built-in support for Cloudflare, Amazon Route 53, Azure DNS, Google Cloud DNS, DigitalOcean and Hetzner, and acme-dns or your own script for any other DNS service. DNS validation gives wildcard certificates and works for servers the internet cannot reach.
- **Renews safely:** it keeps the previous certificate so you can roll back, waits for your maintenance window, and follows the certificate authority's renewal advice (ARI).
- **Hands certificates on** after each renewal: to application pools and services, IIS FTP sites, HTTP.sys endpoints such as WinRM, Remote Desktop, SQL Server, Apache, nginx and Tomcat on Windows, PFX and PEM files, and the IIS Central Certificate Store.
- **Watches** certificates you bought, and certificates on load balancers and appliances, and sends one digest a day when something needs attention: by email, Teams, Slack, Discord, Telegram, ntfy, a webhook, or the Windows Event Log.
- **Explains problems:** every error has a code and advice, and a health check covers the service, permissions, IIS, DNS, port 80 and the certificate authority.

## How it is put together

| Part | What it is for |
|---|---|
| **The desktop app** | Day-to-day work: issue, watch, renew, roll back, settings |
| **The command line**, `SSLense.Cli` | Everything the app does, for scripts and automation, with JSON output |
| **The renewal service** | Renews certificates and sends reminders on its own, every hour |

All three share the same settings and data in `C:\ProgramData\SSLense`, which only Administrators and SYSTEM can read.

## What it is not

- **Not for other web servers on their own.** SSLense manages IIS. It can hand a certificate to Apache, nginx or Tomcat on the same Windows server, but it does not manage their configuration.
- **Not a cloud service.** Everything runs on your server. Nothing is sent anywhere except to the certificate authority, your DNS provider and the notification channels you set up.
- **Not code-signed yet.** Releases are published with their SHA-256 so you can check them; see [Install](/get-started/install/).

SSLense is free and open source under the [Apache License 2.0](https://github.com/panchalvimaldev/sslense/blob/main/LICENSE), including for commercial use.
