---
title: Privacy policy
description: What SSLense keeps on your server, what it sends and to whom, how long it keeps it, and how to remove it.
---

*Last updated: January 1, 2027.* This policy covers SSLense, the desktop app, command line and Windows service.

**In short:** SSLense runs on your server and keeps its data there. It has no telemetry, no analytics and no account with the project. The project never receives your data. SSLense only sends data to the services and places you configure, such as a certificate authority, a DNS provider or an export folder, plus a version check that you can turn off.

## What SSLense keeps, and where

Everything is kept in `C:\ProgramData\SSLense` on your server and the Windows certificate store, except the files written by deployment steps you add (see [Deployment steps](#deployment-steps) below). [Data and settings](/reference/data/) lists every file.

| Data | Why it is kept |
|---|---|
| The email address you give a certificate authority, if you give one | The CA uses it to contact you about your account |
| ACME account keys, one for each certificate authority | To sign requests to that CA |
| Settings, including DNS provider tokens, EAB keys, mail server passwords, webhook URLs and chat tokens | To validate, deploy and notify as you set up |
| Managed certificates: IIS site names, host names, dates, thumbprints, renewal results and deployment steps | To renew and deploy them |
| Certificates and their private keys, in the Windows machine certificate store | For IIS to serve them |
| Each certificate's history, the last 50 events | To show what happened |
| Logs | To find problems |
| The last check results and the last digest sent | So notifications are not repeated |

**Protection:** account keys and every secret in the settings are encrypted with Windows DPAPI for the machine. Only Administrators and SYSTEM can open the folder. Private keys stay in the certificate store, and SSLense saves one as a file only when a deployment step you add exports it. Secrets never appear in logs. [How SSLense keeps you safe](/security/overview/) has the details.

## Deployment steps

Some [deployment steps](/guides/deployment-steps/) write a certificate and its private key to files, in folders you choose, which may be network shares. They need a certificate whose key you chose to make exportable.

| Step | What it writes |
|---|---|
| PFX export | A PFX file with the certificate, intermediates and private key, protected by the password you set |
| Central Certificate Store | One PFX file per host name, protected by the password you set |
| PEM export | `cert.pem`, `chain.pem`, `fullchain.pem` and an unencrypted `key.pem` |
| Apache, nginx or Tomcat | The certificate and key files that server reads, or a Tomcat keystore protected by the password you set |

SSLense creates each unencrypted `key.pem` readable only by Administrators, SYSTEM and the account that wrote it. A PFX file is protected by its password and gets the folder's permissions, so choose a folder, or a share, that only the right accounts can read. The export passwords are kept in the settings, encrypted with DPAPI. SSLense rewrites these files at each renewal and does not delete them when you remove a step or a certificate.

A **script** step runs your own PowerShell script, which can read the certificate and send data wherever it is written to. SSLense does not control what a script does.

## What SSLense sends, and to whom

SSLense contacts only these. None of them is run by the SSLense project, except the documentation site in the last row.

| Recipient | When | What is sent |
|---|---|---|
| The certificate authority you choose (Let's Encrypt by default; also ZeroSSL, Google Trust Services, SSL.com, Sectigo or one you add) | When you create an account, issue, renew or revoke | Your account email if you gave one, your account's public key, the host names or IP addresses on the certificate, and certificate requests. A certificate authority publishes every certificate it issues, with its host names, in public Certificate Transparency logs. |
| Your DNS provider (Cloudflare, Azure DNS, Route 53, Google Cloud DNS, DigitalOcean, Hetzner, acme-dns, or your own script) | For DNS validation | Your API credentials and the validation records to add and remove |
| Public DNS resolvers (Cloudflare 1.1.1.1 and Google 8.8.8.8), and your server's own resolver | When checking DNS before and during validation | The DNS names being checked |
| Your own sites | When checking a site before renewal, after deployment and each day | Ordinary HTTP and HTTPS requests to your host names |
| The folders and network shares your deployment steps write to | At each install and renewal | The certificate files and, for exports, the private key, as described under [Deployment steps](#deployment-steps) |
| Your mail server, and the chat services you set up (Teams, Slack, Discord, Telegram, ntfy, or a webhook of your own) | When a notification or digest is sent | The message: site names, host names, dates and the problem found. Your mail server or chat service then delivers it. |
| GitHub, then docs.sslense.com if GitHub cannot be reached | When the app or a health check looks for a newer version, unless you turn off **Tell me when a newer SSLense is available** in **Settings › General** | An ordinary request with no data about you or your server. Like any web request, it shows your server's IP address to the site. |

Each of these services handles the data under its own privacy policy. Let's Encrypt's is at <https://letsencrypt.org/privacy/>.

SSLense never sends anything to the SSLense project, and it does not download or install updates by itself.

## Diagnostics bundles

**Create bundle** on the app's Health page writes a zip on your server. It contains the settings, managed certificates, IIS sites and logs, with every password, key, token and webhook URL removed. If you tick the option to use placeholders, site names, host names and site folders are replaced too. SSLense never sends the bundle anywhere. It reaches someone else only if you attach it to a GitHub issue yourself. Anything posted on GitHub is public and covered by [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

## How long data is kept

- Logs: one file for each day SSLense runs. The newest 30 files are kept and older ones deleted, so on a server where SSLense runs only now and then, the logs can go back further than 30 days.
- Certificate history: the last 50 events for each certificate.
- Files written by deployment steps: until you delete them.
- Everything else: until you remove the certificate or setting, or delete the folder.
- The data a certificate authority or other service receives is kept under that service's policy. Certificate Transparency logs are permanent.

## Your controls

- **Turn off the version check:** clear **Tell me when a newer SSLense is available** in **Settings › General**.
- **Leave out the account email**, or change the **Default ACME email** in **Settings › General**.
- **Remove a certificate** from SSLense, and delete the certificate itself from the certificate store if you wish. Delete any files its deployment steps wrote. Revoke it first if its key may have been copied; see [A key may have been copied](/help/compromised-key/).
- **Remove all data:** uninstalling keeps your data, so that reinstalling or upgrading loses nothing. To remove it, uninstall SSLense, delete `C:\ProgramData\SSLense`, and delete the certificates you no longer need from the Windows certificate store. Also delete the files your deployment steps wrote, in the folders and shares they name, because SSLense never deletes those.

## The websites

[sslense.com](https://sslense.com) and this documentation site use no cookies, no analytics and no tracking scripts. Search runs in your browser. sslense.com is hosted on Cloudflare and this documentation site on GitHub Pages. Each processes visitors' requests and IP addresses to serve the pages, under [Cloudflare's privacy policy](https://www.cloudflare.com/privacypolicy/) and [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

## Changes and contact

Changes to this policy are made in the open, in the [SSLense repository](https://github.com/panchalvimaldev/sslense), and the date above changes with them. Questions go in a [GitHub issue](https://github.com/panchalvimaldev/sslense/issues). For anything private, use a [private report](https://github.com/panchalvimaldev/sslense/security/advisories/new).
