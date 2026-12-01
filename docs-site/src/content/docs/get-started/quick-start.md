---
title: Quick start
description: Issue your first certificate for an IIS site, set up notifications, and let SSLense take it from there.
---

This gets a first certificate onto an IIS site with Let's Encrypt's **staging** service, which issues test certificates that browsers do not trust. Try every new site on staging first: production has rate limits, and SSLense asks you to confirm before using it.

## 1. Install

[Install SSLense](/get-started/install/) on the IIS server, then open **SSLense** from the Start menu.

## 2. Issue a certificate

Choose **Add certificate**, then **Free and automatic**. The screen has two steps.

![Add certificate: the four places a certificate can come from, with Free and automatic recommended](/images/app/add-certificate.png)

**First, what to secure:**

![Step 1 of Add certificate: the IIS site, what it serves now, the key options, and below them Validation and Host names](/images/app/issue-step-1.png)

1. Choose the **IIS site**.
2. Under **Validation**, choose how to prove you control its names:
   - **HTTP (port 80):** the site needs a public DNS record and port 80 open. If the site has no HTTP binding on port 80, also tick **SSLense answers the challenge itself, so the site needs no HTTP binding on port 80**.
   - **DNS provider (wildcards, automatic renewal):** add your DNS provider under **Settings › DNS providers** first. Choose this for a wildcard, or when the server cannot be reached from the internet.
3. Under **Host names**, tick the names the certificate should cover.
4. Choose **Continue**.

**Then, issue it:**

1. Enter the **ACME account email**: the certificate authority uses it for important notices about your certificates. To have it filled in every time, set **Settings › General › Default ACME email**.
2. Leave **Certificate authority** on **Let's Encrypt staging**.
3. Choose **Run checks**. SSLense tests everything it can before ordering, and says what to fix.
4. Choose **Issue certificate**. SSLense gets the certificate, binds it, and checks over HTTPS that the site serves it.

![Step 2 of Add certificate: Let's Encrypt staging chosen, every check passed, and Issue certificate ready](/images/app/issue-step-2.png)

The certificate then appears under **Certificates**, with its days left. To find your way around the rest of the window, see [the app](/get-started/the-app/).

The same from the command line:

```powershell
SSLense.Cli issue --site "Default Web Site" --hosts www.example.com --email you@example.com --staging
```

## 3. Switch to production

When staging works, issue again from **Add certificate**. In the second step, choose **Let's Encrypt production** as the **Certificate authority**, and tick the confirmation SSLense then shows: production certificates are trusted by browsers, and Let's Encrypt's rate limits apply. From the command line, use `--production --accept-production-risk` instead of `--staging`.

## 4. Get told when something needs you

1. Under **Settings › Notifications**, set up email or a chat channel, and choose **Send test**.
2. Check **Settings › Reminders**: when the daily digest starts before expiry, and how often it repeats.

## From now on

The renewal service renews Let's Encrypt certificates on its own, well before they expire, and the daily digest tells you about anything that needs you: a renewal that keeps failing, or a bought certificate due for renewal.
