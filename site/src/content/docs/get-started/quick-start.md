---
title: Quick start
description: Issue your first certificate for an IIS site, set up notifications, and let SSLense take it from there.
---

This gets a first certificate onto an IIS site with Let's Encrypt's **staging** service, which issues test certificates that browsers do not trust. Try every new site on staging first: production has rate limits, and SSLense asks you to confirm before using it.

## 1. Install

[Install SSLense](/get-started/install/) on the IIS server, then open **SSLense** from the Start menu.

## 2. Issue a certificate

1. Choose **Add certificate › Free and automatic**. Let's Encrypt staging is already chosen as the certificate authority.
2. Choose the **IIS site**, and tick the **host names** the certificate should cover.
3. Choose how to prove you control them:
   - **HTTP (port 80):** the site needs a public DNS record and port 80 open. If the site has no HTTP binding on port 80, also tick **SSLense answers the challenge itself, so the site needs no HTTP binding on port 80**.
   - **DNS provider (wildcards, automatic renewal):** add your DNS provider under **Settings › DNS providers** first. Choose this for a wildcard, or when the server cannot be reached from the internet.
4. Choose **Run checks**. SSLense tests everything it can before ordering, and says what to fix.
5. Choose **Continue**, confirm the site and host names, and choose **Issue certificate**. SSLense gets the certificate, binds it, and checks over HTTPS that the site serves it.

The same from the command line:

```powershell
SSLense.Cli issue --site "Default Web Site" --hosts www.example.com --email you@example.com --staging
```

## 3. Switch to production

When staging works, issue again from **Add certificate**, choose **Let's Encrypt** instead of staging, and confirm. From the command line, use `--production --accept-production-risk` instead of `--staging`.

## 4. Get told when something needs you

1. Under **Settings › Notifications**, add an email address or a chat channel, and choose **Send test**.
2. Check **Settings › Reminders**: when the daily digest starts before expiry, and how often it repeats.

## From now on

The renewal service renews Let's Encrypt certificates on its own, well before they expire, and the daily digest tells you about anything that needs you: a renewal that keeps failing, or a bought certificate due for renewal.
