---
title: DNS validation and wildcards
description: Prove you control a name with a DNS record, for wildcard certificates and servers the internet cannot reach.
---

With DNS validation, SSLense publishes a TXT record at `_acme-challenge.<name>`, waits until every name server for the zone has it, asks the certificate authority to validate, and removes it.

It is the only way to get a **wildcard certificate**, such as `*.example.com`, and it needs **no inbound access**: the server does not have to be reachable from the internet, and port 80 can stay closed.

## Ways to publish the record

| Method | Works with | Renewal |
|---|---|---|
| **A built-in provider** | Cloudflare, Amazon Route 53, Azure DNS, Google Cloud DNS, DigitalOcean, Hetzner | Automatic |
| **acme-dns** | Any DNS host, even without an API, with one CNAME created once | Automatic |
| **Your own script** | Any DNS service with an API | Automatic |
| **CNAME delegation** | Any DNS service, plus a zone one of the above can change | Automatic |
| **Manual** | Any DNS service | By hand, every time |

Set up a provider first: see [DNS providers](/guides/dns-providers/).

## Issue a certificate

In the app:

1. Choose **Add certificate › Free and automatic**, and the **IIS site**.
2. Under **Validation**, choose **DNS provider (wildcards, automatic renewal)**. SSLense picks the provider whose zone contains the names.
3. For a wildcard, fill in **Certificate names**, for example `example.com, *.example.com`. Left empty, the certificate covers the host names you tick.
4. Under **Host names**, tick the real IIS bindings the certificate is for, and choose **Continue**. Step 2 is the same as for HTTP: **Run checks**, then **Issue certificate**.

![Step 1 with DNS provider chosen: a wildcard among the certificate names, and the host names ready for DNS validation](/images/app/issue-dns-provider.png)

From the command line, `--names` lists what the certificate covers, and `--hosts` lists the real IIS bindings to manage:

```powershell
SSLense.Cli preflight --site "Shop" --validation dns --names "*.example.com,example.com" --hosts "shop.example.com,example.com"
SSLense.Cli issue --site "Shop" --email ops@example.com --validation dns --names "*.example.com,example.com" --hosts "shop.example.com,example.com" --staging
```

- **Without `--names`**, the certificate covers the hosts.
- **A wildcard covers one level** and does not include the name itself: `*.example.com` covers `shop.example.com`, not `example.com` or `a.b.example.com`. List both if you need both.
- **`*.example.com` cannot be an IIS binding** SSLense manages. Use real host names in `--hosts`. A host added to the site later is not bound on its own: the health check reports it, and you run `issue --force` with the new host in `--hosts`.
- **To use one wildcard on several sites,** [share it](/guides/certificates/#one-certificate-on-several-sites) rather than issuing it again.

## CNAME delegation

Your DNS service has no API, or you would rather not give SSLense a token for your main zone? Create one permanent record at your DNS service, pointing the challenge name into a zone SSLense can change:

```text
_acme-challenge.example.com  CNAME  example-com.acme.example.net
```

Then issue with `--validation dns` and a provider for `example.net`. If your DNS service can proxy records, as Cloudflare can, turn that off for this one record.

## Manual DNS

With `--validation dns-manual`, or **DNS manual (any DNS service)** in the app, SSLense shows each record, waits for you to create it, and checks it is visible.

In the app, after **Issue certificate**, step 3 shows each record's **Name** and **Value**. Create every one at your DNS service, even when two have the same name, then choose **I have created the records**. SSLense checks they are visible for up to 5 minutes before asking the certificate authority to validate. Keep the window open meanwhile.

![Step 3 with manual DNS: two TXT records to create, with the same name and different values, and I have created the records](/images/app/issue-manual-dns-records.png)

**A manual certificate cannot renew automatically.** Each renewal needs new records, so the daily digest reminds you, with the command to run; in the app, select the certificate and choose **Renew by hand**. With certificate lifetimes getting shorter, that becomes frequent work, so CNAME delegation is usually better.

## Good to know

- **SSLense only removes the TXT records it published,** and leaves other values at the same name alone. If it cannot remove one, it tries again when it next starts.
- **It checks before asking the certificate authority,** including CAA records and the zone's own name servers. If outbound port 53 is blocked, it cannot check, so it says so, waits 2 minutes, and continues.
- **A provider's token can usually change every record in its zone.** Anyone who takes over the server could use it to redirect the domain. For an important domain, use CNAME delegation to a separate zone, so the token cannot touch the main one.
