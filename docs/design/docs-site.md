# Design: the documentation site, docs.sslense.com

Status: **approved** November 30, 2026, with its npm packages; phase 2 (skeleton) built the same day. After 0.24.0, so that people who find SSLense can learn it, trust it and contribute to it.

## Why

Today the help is spread across an 846-line README and about 80 Markdown files in `docs/`, where design notes and test plans sit next to user guides. An administrator deciding whether to trust a tool with their certificates reads its documentation first. A site gives them one place, organised by task, with search.

## Who reads it

1. **Administrators trying SSLense**: what it does, whether it fits, how to install it safely.
2. **Administrators running it**: how to do a task, what an error means, what to do when renewal fails.
3. **Contributors**: how to build, test and propose a change.

The site is written for the first two. Contributors get one section that leads into the repository, where design notes and test plans stay.

## Decisions

| Topic | Decision | Why |
|---|---|---|
| Tool | **Starlight** (Astro) | Actively developed; search built in (Pagefind), which runs in the reader's browser with no third-party service; accessible by default; plain Markdown. Material for MkDocs is in maintenance mode until May 2027, its successor Zensical is pre-1.0, and Docusaurus is between major versions |
| Where the source lives | A new `docs-site/` folder in this repository | Docs change in the same pull request as the code they describe. (`site/` is the sslense.com website, deployed to Cloudflare; the two stay apart.) `docs/` keeps the design notes, test plans and generated files it has today, so existing links keep working |
| Hosting | **GitHub Pages**, built and published by a GitHub Actions workflow | Free, no server, HTTPS included |
| Domain | `docs.sslense.com`: one CNAME record to `panchalvimaldev.github.io`, set in the repository's Pages settings, with HTTPS enforced | The owner owns sslense.com |
| Versions | One version: the latest release. Each page says which version it describes; the release notes cover changes | Versioned docs add work before there are users on several versions. A Starlight plugin can add them later |
| Packages | Node.js build tools only, pinned exactly, with a committed lockfile, a waiting period before new versions (Dependabot's cooldown) and Dependabot for npm | They run only when the site is built and never reach the MSI. **They need the owner's approval**, as every new package does |
| Analytics and cookies | None | Nothing to consent to, nothing tracked |

## What the site contains

**Get started**
- What SSLense is, and what it is not (scope: IIS administrators; what was removed and why).
- Requirements.
- Install: the MSI with its SHA-256, the PowerShell commands, winget once published, SmartScreen explained.
- Quick start: the first staging certificate, then production.

**Guides**, one task per page, each with the app's steps and the matching CLI command:
- HTTP validation, and HTTP answered by SSLense (no port 80 binding).
- DNS validation: one page per provider (Cloudflare, Route 53, Azure DNS, Google Cloud DNS, DigitalOcean, Hetzner, acme-dns, scripts, manual), wildcards.
- Certificates for IP addresses; internationalized domain names.
- Certificates bought elsewhere: import, CSR, watching, installing renewals.
- Several sites on one certificate; several certificates on one site; bindings without a host name or on other ports.
- After install: deployment steps for application pools, services, scripts, PFX and PEM, the Central Certificate Store, FTP, HTTP.sys, Remote Desktop, SQL Server, Apache, nginx, Tomcat.
- Renewing safely: history and rollback, maintenance windows, ARI, a key or account that may have been copied.
- Notifications and reminders: email, chat, signed webhooks, heartbeat, the Event Log.
- Redirect HTTP to HTTPS; clean-up of unused certificates; certificates on other machines; bulk operations.
- Other certificate authorities (ZeroSSL, Google, Sectigo, any ACME CA).
- Automation: JSON, exit codes, settings export and import, the PowerShell module.
- Moving to SSLense from another tool; moving SSLense to another server.

**Reference**
- **CLI:** every command and option, **generated** from the CLI itself, so it cannot drift from the code.
- **Error codes:** one entry per code, **generated** from the catalogue, as `docs/errors.md` is today. The CLI's "More:" links keep pointing at `docs/errors.md` on GitHub, which stays, so links printed by released versions keep working.
- Settings and data: what is stored where, permissions, backups.
- Network requirements; Event Log IDs; the Windows service.
- Upgrading, versions and known issues; release notes.

**When something goes wrong**
- The runbooks: expiring certificate, wrong certificate served, service not running, compromised key or account.
- Troubleshooting by symptom (from the README), the health check, and the diagnostic bundle.

**Security**
- Threat model, how secrets are kept, the SBOM and dependency checks, unsigned releases and how to verify them, reporting a vulnerability.

**Contributing**
- Build and test, the combined test, the DCO sign-off, and where design notes live.

The README shrinks to what a GitHub visitor needs: what SSLense is, a screenshot, install, the quick start, and a link to the site.

## How it is built

- **Workflow `docs.yml`:** on every push to `main` that touches `docs-site/`, `docs/errors.md` or the CLI, it builds the site and publishes it to Pages. Pull requests build it too, so a broken link or page fails before merge.
- **Generated pages, built in phase 4:** `docs/cli.md` is written by the CLI from its own command tree (a hidden `write-cli-reference` command, `src/SSLense.Cli/CliReference.cs`), and `docs/errors.md` from the error catalogue, as before. Both are committed, and a test fails when either no longer matches the code, so CI catches drift; `SSLENSE_UPDATE_CLI_DOCS=1` and `SSLENSE_UPDATE_ERROR_DOCS=1` rewrite them. The site builds on Linux, where the Windows CLI cannot run, so it copies the committed files rather than generating them.
- **Shared pages:** `scripts/prepare.mjs` copies the CLI reference, the error codes, the network requirements, upgrading and the release notes from `docs/` into the site at every build. Links between them go to the site's pages, and other relative links to the files on GitHub. Each page's edit link points at its source in `docs/`.
- **Exact characters:** typographic quotes and dashes are off, so `--names` is never turned into a dash in text copied from a page.
- **Checks:** the CLI and error pages are compared with the code in CI. Internal links and anchors were checked by hand for phases 3 and 4; an automatic check in the workflow is still to come.
- **Screenshots:** the GUI screenshot test renders the app's screens with sample data. Run with `SSLENSE_UPDATE_SCREENSHOTS=1`, it copies the ones the site uses to `docs/images/app/`, so they are regenerated after a change to the app rather than captured by hand. They are not compared in CI, because they show the day they were made.

## Phases

One pull request each, built and checked before the next.

1. **This design**, approved by the owner, including the npm packages.
2. **Skeleton:** the Starlight project, the workflow, the domain and HTTPS, the home page, Get started. The site is live from here on.
3. **Guides.**
4. **Reference**, with the generated CLI and error pages.
5. **When something goes wrong, Security, Contributing**; the README is trimmed and points to the site. Built December 1, 2026 in two parts: 5a, the app in every guide with generated screenshots; 5b, these sections. The runbooks, the threat model, migration, SECURITY.md and CONTRIBUTING.md are copied in by `prepare.mjs`, so each keeps one source.

## What the owner does

- Approves this design and the npm packages.
- At phase 2: adds the CNAME record `docs` → `panchalvimaldev.github.io` at the DNS host for sslense.com, and turns on GitHub Pages (Source: GitHub Actions) in the repository's settings.
