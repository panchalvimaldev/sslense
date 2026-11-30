---
title: Requirements
description: The Windows versions, IIS features, permissions and network access SSLense needs.
---

## The server

- **Windows Server 2019 or later**, or **Windows 10 version 1809 or later**, with **IIS** and its **Management Scripts and Tools**.
- **Administrator** rights, for the app and the command line. The renewal service runs as LocalSystem.
- **Nothing else to install.** The MSI includes everything SSLense needs; no separate .NET installation.

SSLense is tested on Windows Server 2022. Other versions are supported but were not part of the last release test; see [known issues](https://github.com/panchalvimaldev/sslense/blob/main/docs/upgrading.md#known-issues).

## For HTTP validation

The certificate authority fetches a file from each host name over HTTP, on port 80.

- **A public DNS record** for each host name, pointing to the server, or to a load balancer that passes port 80 on to it.
- **Port 80** open from the internet to the server.
- **Either** an IIS HTTP binding on port 80 for each host name, **or** none at all, if you let SSLense answer the request itself (HTTP answered by SSLense).

## For DNS validation

The certificate authority reads a TXT record that SSLense creates in your DNS.

- **The host names in public DNS**, in a zone SSLense can change: through Cloudflare, Amazon Route 53, Azure DNS, Google Cloud DNS, DigitalOcean, Hetzner, acme-dns, or a PowerShell script of your own for any other DNS service.
- **An IIS binding**, HTTP or HTTPS, for each host name on the site.
- **No inbound access at all**: the server does not have to be reachable from the internet. DNS validation is also the only way to get a wildcard certificate, such as `*.example.com`.

## Outbound access

The server must reach the certificate authority (for Let's Encrypt, `acme-v02.api.letsencrypt.org`) over HTTPS, and your DNS provider's API when you use DNS validation. The full list, including proxies, is in the [network requirements](https://github.com/panchalvimaldev/sslense/blob/main/docs/network-requirements.md).
