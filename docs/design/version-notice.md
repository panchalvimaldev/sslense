# Design: new version notice

Status: **built** November 19, 2026. Feature 18 of [the delivery plan](../delivery-plan.md); ROADMAP section 4, item 8.

## What the administrator gets

- **A link in the app's header,** "SSLense 0.25.1 is available", when a newer release is published; it opens the release page. Checked in the background when the app opens.
- **The health check** shows the version, with a warning (SSL9007) and the release page when a newer one exists.
- **`SSLense.Cli version`** prints the version and any newer release.
- **Never an install.** SSLense only reads the list of releases; the administrator downloads the installer and runs it.
- **Can be turned off:** Settings › General › "Tell me when a newer SSLense is available", on by default. When off, nothing is contacted at all.

## How it works

One request to `https://api.github.com/repos/panchalvimaldev/sslense/releases`, with SSLense's version as the user agent and nothing about the server. Drafts and tags that are not versions are ignored; previews count, since every release so far is one, and the notice says so. GitHub sees the server's address, which the setting's tooltip says.

**When the API refuses** (added in 0.24.1): GitHub's API answers 60 requests an hour for each address without sign-in, and behind a VPN, proxy or company network that many people share, others use them up. Before 0.24.1, `version` then said "No newer release was found." Now SSLense asks `https://github.com/panchalvimaldev/sslense/releases/latest` instead, which redirects to the newest full release's tag and is not limited that way; only where it leads is read, not the page. Previews are not found this way.

**When GitHub cannot be asked at all** (added in 0.24.4): GitHub's certificate needs the USERTrust ECC root, and a server that cannot download roots from Microsoft may not have it. SSLense then reads `https://docs.sslense.com/latest-version.json`, a static file on GitHub Pages whose certificate is from Let's Encrypt, so a server that renews with Let's Encrypt normally trusts it. Only the version is read; the link is built by SSLense. The file holds the newest full release, and is changed with the install page after each release (`docs-site/public/latest-version.json`; a test keeps the two in step). Certificate checks are never skipped, and SSLense never installs a root.

**When none answers:** the app's header shows nothing, because it is only a notice. `version` says "Could not check for a newer release" and why, and so does the health check's "SSLense version" line, so "could not check" is never shown as "up to date". From 0.24.4 that line passes instead of warning, because no certificate depends on it. Neither is ever an error.

## Tests

A newer release found, ignoring drafts and odd tags; nothing when current or newer; no request at all when turned off; the documentation site when GitHub cannot be asked; no error on a refusal, an odd answer or no network. Manual steps: [docs/testing/version-notice.md](../testing/version-notice.md).
