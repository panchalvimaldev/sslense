---
title: Find your way around the app
description: "The SSLense window: the certificate list, a certificate's sections and actions, Activity, and Settings."
---

Open **SSLense** from the Start menu. It asks to run as Administrator, because it changes IIS and the machine's certificate store. The window has three tabs, **Certificates**, **Activity** and **Settings**, and two buttons that are always there:

- **Renew all due** renews every certificate that is due now.
- **Add certificate** adds a new one, from any source.

Beside them, the header shows the result of the latest health check. The **Staging by default** badge is a reminder that new certificates come from Let's Encrypt's staging service unless you choose otherwise.

## Certificates

![The Certificates tab: a summary, the two certificates that need attention, and a table of all five with status, site, expiry and how each is renewed](/images/app/certificates.png)

The table lists every certificate SSLense manages or watches, with its status, IIS site, expiry date and days left, and how it is renewed. Problems come first; click a column header to sort by it instead. Click a certificate, or select it and press Enter, to open it, and **‹ All certificates** or Esc to go back. **Automatic** certificates are renewed by SSLense; **Bought** ones are renewed by you, and SSLense reminds you. Filter the table by domain or site in the box above it.

Above the table: how many certificates there are, how many need attention, and what to do about each one under **Needs your attention**.

## A certificate

Choose a certificate to see it. Its sections are tabs:

| Section | What it shows |
|---|---|
| **Status** | Whether it needs you, whether the site serves it (**Check now**), when it expires, and how it renews |
| **Certificate** | Its domains, issuer, dates, how the domains are proven, and under **Technical details** its thumbprint |
| **Reminders** | Reminders for this certificate: on, snoozed, or off. See [reminders](/guides/notifications/) |
| **After install** | [Deployment steps](/guides/deployment-steps/) that run after every install and renewal |
| **History** | Issued, renewed, failed, rolled back: see [history and rollback](/guides/renewing/#history-and-rollback) |
| **Sites** | For a certificate that can be shared, or is used by several sites: those sites, and **Add a site**. See [one certificate on several sites](/guides/certificates/#one-certificate-on-several-sites) |

![A certificate whose renewal failed: the Status section explains why and what to do](/images/app/certificate-renewal-failed.png)

The buttons at the top right:

- **Check** connects to each of its domains and compares the certificate served with this one.
- **Renew now** renews it at once, due or not. For a bought certificate, this button is **Install renewal** instead: see [certificates you bought](/guides/bought-certificates/#when-it-is-due).
- **⋯** has the rest:

| Menu item | What it does |
|---|---|
| Open the site in a browser | Opens its first domain over HTTPS |
| Turn reminders off until it is replaced | The same as on the **Reminders** tab |
| Redirect HTTP to HTTPS, Stop redirecting HTTP | See [redirect HTTP to HTTPS](/guides/day-to-day/#redirect-http-to-https) |
| Refresh | Loads it again |
| Roll back to the previous certificate… | Certificates SSLense renews. See [history and rollback](/guides/renewing/#history-and-rollback) |
| Stop managing, keep it in IIS… | SSLense stops renewing, checking and reminding about it. IIS is not changed: the site keeps serving the certificate until it expires |
| Revoke and replace (key compromised)… | Certificates SSLense renews. See [a key that may have been copied](/guides/renewing/#a-key-or-account-that-may-have-been-copied) |
| Remove certificate and HTTPS bindings… | Removes its HTTPS bindings in IIS. Visitors get a certificate error on those addresses until another certificate is bound |

The items ending in **…** say what will happen and ask first.

## Add certificate

![Add certificate: four sources, free and automatic, a PFX file you bought, a request for your provider, or a certificate already in IIS](/images/app/add-certificate.png)

| Choice | Guide |
|---|---|
| **Free and automatic** | The [quick start](/get-started/quick-start/), then [HTTP](/guides/http-validation/) or [DNS validation](/guides/dns-validation/) |
| **I bought it and have the file** | [Install a PFX](/guides/bought-certificates/#install-a-pfx) |
| **I bought it and the provider needs a request** | [Request a certificate (CSR)](/guides/bought-certificates/#request-a-certificate-csr) |
| **It's already installed in IIS** | [Watch a certificate already in IIS](/guides/bought-certificates/#watch-a-certificate-already-in-iis) |

## Activity

![The Activity tab: what is running, the health checks with what to fix, and the log](/images/app/activity.png)

- **Running now:** the steps of a renewal while it runs.
- **Health checks:** **Run checks** checks the service, IIS, each certificate, DNS and port 80, and says how to fix each problem. Below it are the **Diagnostic bundle for support** and **Unused certificates**: see [day-to-day tools](/guides/day-to-day/).
- **Log:** what the app, the service and the command line did. With **Live** ticked, new lines appear as they are written.

## Settings

![Settings, General: the default ACME email, update notices, and the maintenance window](/images/app/settings-general.png)

| Section | What it holds | Guide |
|---|---|---|
| **General** | The default ACME email, update notices, the maintenance window | [Renewing safely](/guides/renewing/#maintenance-windows) |
| **Notifications** | Email, chat, webhooks and the heartbeat | [Notifications](/guides/notifications/) |
| **Reminders** | When the daily digest starts and how often it repeats | [Notifications](/guides/notifications/#the-daily-digest) |
| **Certificate authorities** | ZeroSSL, Google, Sectigo or any ACME CA | [Certificate authorities](/guides/certificate-authorities/) |
| **DNS providers** | Cloudflare, Route 53, Azure DNS and others | [DNS providers](/guides/dns-providers/) |
| **Service** | The renewal service, which checks and renews every hour: **Restart**, **Start**, **Stop**, only when troubleshooting | |

## Keyboard, Narrator and zoom

The app works with the keyboard alone and with Narrator, follows Windows high contrast themes and text size, and zooms with **Ctrl+Plus**, **Ctrl+Minus** and **Ctrl+0**.

Everything in the app can also be done from the command line: see the [CLI reference](/reference/cli/).
