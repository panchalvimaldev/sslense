# Manual test plan: the combined test

Everything to check by hand before the next release (0.24.0), in one pass. Run it after the [automated tests](automated-tests.md) pass on the same build. Each feature's steps live in its own document, linked below, so the steps and the design stay together. This plan sets the order, the environment and the sign-off.

**Record each result:** in the Result column, write ✅, ❌ (with an issue link) or *n/a* (with the reason). A ❌ in a section marked **Blocks release** stops the release.

## 1. Environment

| What | Used by | Notes |
|---|---|---|
| **Test server A**: Windows Server 2022 with IIS, Management Tools, FTP Server and URL Rewrite (`tests/SSLense.Acceptance/setup-server.ps1`) | Everything | Snapshot it before starting |
| **Test server B**: same, joined to the same network | Moving SSLense to another server | |
| A public test domain with a **Cloudflare** zone, a token limited to it, and `*.accept.<zone>` pointing at A | HTTP and DNS validation, acceptance checks | Delete the token afterwards |
| Port 80 and 443 on A open to the internet | HTTP validation | |
| A share both servers can write (computer accounts) | Central Certificate Store | |
| SQL Server Express on A; Remote Desktop on | Service steps | |
| Apache, nginx (as a service) and Tomcat on A | Web server step | Any one is enough for a pass; all three for full coverage |
| An Azure test subscription with an app registration | Azure DNS | |
| Test accounts at Route 53, Google Cloud DNS, DigitalOcean and Hetzner | DNS providers | Each optional; untested ones stay listed as untested |
| webhook.site (or any request bin) and the ntfy app | Notifications | |
| A Windows 11 desktop | The app, accessibility | |
| SSLense **0.23.0** MSI, and the **0.24.0** release candidate MSI with its `.sha256`, SBOM and winget zip | Install and upgrade | |

**Let's Encrypt staging only**, except where a step names another test CA. Never production.

## 2. Install and upgrade (blocks release)

| # | Steps | Expected | Result |
|---|---|---|---|
| 1 | On A, install 0.23.0, issue two staging certificates (one HTTP, one DNS), add a deployment step | Working 0.23.0 setup | ✅ (0.23.0) |
| 2 | Check the 0.24.0 MSI's SHA-256 against the published `.sha256`; install it over 0.23.0; then renew one certificate with `--force` | Upgraded; the service runs; both certificates and the step are still there, unchanged; the renewal succeeds and, as the first save in the new format, leaves `.v<n>.bak` copies | ✅ (5ffea16) |
| 3 | `SSLense.Cli health` | No failures | ✅ 28 passed, 1 warning (no notifications set up) |
| 4 | Reinstall 0.23.0 over 0.24.0 | 0.23.0 refuses the newer data (SSL6023) and changes nothing. 0.23.0 itself reports it as invalid JSON (SSL6022) when it meets a value it does not know; fixed from 0.24.0 ([#83](https://github.com/panchalvimaldev/sslense/pull/83)) | ✅ |
| 5 | Install 0.24.0 again; uninstall; install | `C:\ProgramData\SSLense` kept and used again | ✅ |
| 6 | On a clean VM, download the MSI in Edge and run it | SmartScreen may warn ("Windows protected your PC"); the README's steps (check the SHA-256, then More info › Run anyway or Unblock) install it | ✅ v0.24.0 release, on a fresh Windows Server 2022 (EC2): Edge downloaded the MSI with no SmartScreen window; its SHA-256 matched; the interactive install showed the Apache-2.0 license; service Running, version 0.24.0 |
| 7 | On a clean VM, run the README's PowerShell download-and-verify commands | The SHA-256 check passes and the installer runs; note whether SmartScreen prompts | ✅ v0.24.0 release: the README's block, unchanged, downloaded, verified and installed it |

## 3. Acceptance checks on real IIS (blocks release)

Run each command from [tests/SSLense.Acceptance](../../tests/SSLense.Acceptance/README.md) on A, with the release candidate's CLI (`--cli`).

| # | Command | Result |
|---|---|---|
| 1 | `parta` | ✅ 83/83 (79b9460) |
| 2 | `partb --zone <zone>` | ✅ 124/124 (482c14c); the first run on 79b9460 found [#82](https://github.com/panchalvimaldev/sslense/pull/82) |
| 3 | `httpcheck --zone <zone>` | ✅ 14/14 (482c14c) |
| 4 | `scriptcheck --zone <zone>` | ✅ 38/38 (79b9460) |
| 5 | `servicecheck --zone <zone>` | ✅ 13/13 (79b9460) |

## 4. Features

Five features were removed before release and are no longer tested here: the Azure Key Vault and App Service steps, web farm challenge copies, fleet reports and email through Microsoft Graph ([#88](https://github.com/panchalvimaldev/sslense/pull/88)).

Run each linked document's steps in order. The count is its number of steps.

### Renewing safely (blocks release)

| Feature | Steps | Result |
|---|---|---|
| [Certificate history and rollback](history-and-rollback.md) | 9 | ✅ 9/9 (5ffea16); step 1 checked through the CLI |
| [Maintenance windows](maintenance-windows.md) | 7 | ✅ 7/7 (5ffea16); steps 3 and 5 used revoked certificates, which ARI makes due at once |
| [ARI replaces](ari-replaces.md) | 2 | ✅ 2/2 (5ffea16) |
| [Recovery from a compromised key or account](compromise-recovery.md) | 7 | ✅ 7/7 (5ffea16) |
| [Error codes](error-codes.md) | 7 | ✅ 7/7 (5ffea16) |

### Validation

| Feature | Steps | Result |
|---|---|---|
| [HTTP validation without a port 80 binding](self-hosted-http-validation.md) — **blocks release** | 7 | ✅ 7/7 (5ffea16) |
| [Built-in DNS providers](dns-providers.md) | 6 per provider | ✅ Route 53 6/6 (5ffea16); Azure DNS, Google Cloud DNS, DigitalOcean and Hetzner untested (no accounts) |
| [Certificates for IP addresses](ip-certificates.md) | 5 | ✅ 1-3, 5 (6ab101b, after fixes [#85](https://github.com/panchalvimaldev/sslense/pull/85): IP in the common name, binding behind NAT); 4 passed: the 6-day certificate renewed on its own on 2026-11-29 at 12:54 |

### Where certificates go

| Feature | Steps | Result |
|---|---|---|
| [IIS FTP sites](ftp-sites.md) | 8 | ✅ 8/8 (6ab101b); steps 4-5 checked the served certificate with PowerShell instead of FileZilla |
| [HTTP.sys bindings outside IIS](httpsys-bindings.md) | 6 | ✅ 2-6 (6ab101b); step 1 failed: 0.0.0.0:443 was accepted where every port 443 binding had a host name, fixed in [#87](https://github.com/panchalvimaldev/sslense/pull/87) and passed on 1f313ee (refused, naming site 'Blog'); step 3 used `New-Item WSMan:\localhost\Listener` with a self-signed certificate, and `-SkipRevocationCheck` for the staging certificate |
| [Remote Desktop and SQL Server](service-targets.md) | 6 | ✅ 1-2 (6ab101b; mstsc's only warning was the untrusted staging root, and the session stayed connected through the renewal); 3, 4 and 6 n/a: SQL Server not installed, the test server has no disk space for it; 5 n/a: turning Remote Desktop off would lock us out of the cloud server, and SSL4058 is covered by the automated tests |
| [Apache, nginx and Tomcat](web-servers.md) | 6 | ✅ 6/6 (6ab101b; Apache Lounge 2.4.71, nginx 1.30.8 under WinSW 2.14.0, Tomcat 10.1.62 on Temurin 21, all on C: on ports 9444-9446; step 6 was SSL8025 for Tomcat10 before its service existed). The step's "Nginx" is written "nginx" from [#87](https://github.com/panchalvimaldev/sslense/pull/87) |
| [Sharing from a site with several certificates](sharing-from-multi-certificate-site.md) | 4 | ✅ 4/4 (6ab101b). The renewal's progress named the certificate `Main/www2…` as an IIS site; it names the site from [#87](https://github.com/panchalvimaldev/sslense/pull/87) |
| [Bindings without a host name, and on other ports](other-bindings.md) — **blocks release** | 10 | ✅ 10/10 (6ab101b; step 1 is `parta`, 83/83) |

### Day-to-day

| Feature | Steps | Result |
|---|---|---|
| [Certificates on other machines](remote-certificates.md) | 8 | ✅ 8/8 (6ab101b), with Apache on the server's private address and port 9444 as the other machine. Step 1 used `watch --port`: in the app, the "On another machine" card was below a long binding list on a screen that did not scroll, fixed in [#87](https://github.com/panchalvimaldev/sslense/pull/87). Step 4's digest also wrongly said that IIS sites 'Main' and 'selfhosted' used their own second certificates, fixed in #87. Both fixes passed on 1f313ee |
| [HTTP-to-HTTPS redirect](https-redirect.md) | 7 | ✅ 7/7 (6ab101b). Step 3's renewal reused a valid authorization, so the challenge path was checked directly: `/.well-known/acme-challenge/` answered 404, not 301. Step 6 uninstalled URL Rewrite 2.1 and reinstalled it after |
| [Bulk operations](bulk-operations.md) | 5 | ✅ 5/5 (1f313ee). On 6ab101b, Tick all and `bulk watch` tried two certificates bound only on port 8443 and failed them with SSL4001; [#87](https://github.com/panchalvimaldev/sslense/pull/87) greys them out and skips them, and on 1f313ee `bulk watch` said "Nothing to do." Step 5's production row failed with SSL2001 and no production account key was created |
| [New version notice](version-notice.md) | 5 | ✅ 5 (1f313ee: 0.24.0 is newer than the latest release, 0.23.0, so no notice). Step 4 failed: `version` printed "No newer release was found, or the check is off" either way, fixed in [#91](https://github.com/panchalvimaldev/sslense/pull/91) and passed on 27ec4f9. Steps 1-3 wait for the first release after 0.24.0: the notice is new in 0.24.0, so 0.23.0 cannot show it; the automated tests cover the comparison |
| [Clean-up of unused certificates](certificate-cleanup.md) | 4 | ✅ 4/4 (1f313ee). The server had no leftovers, because renewals remove what they replace, so step 1 used self-signed certificates: an expired one and a replaced one were listed with their reasons, a newer one and an unrelated valid one were not. Step 2: the WinRM certificate on HTTP.sys port 5986 was not listed; step 4 refused it with SSL4054 |
| [Signed webhooks](more-notifications.md) | 5 | ✅ 5/5 (1f313ee), with a PowerShell HttpListener on `http://localhost:8099/` as the receiver instead of webhook.site, so the signature was checked on the server and the secret never left it. Step 5 was a round trip on the same server (export with secrets, `notifications clear`, import): the imported channel's signature matched the original secret |
| [Automation: JSON, exit codes, settings export, PowerShell](automation.md) | 10 | ✅ 10/10 (1f313ee). Step 2 ran through `runas /trustlevel:0x20000`, because the built-in Administrator is always elevated: exit code 3 in the JSON and from the process. Step 7 was the import round trip on the same server (signed webhooks, step 5); there is no second server. Step 5's file held only empty `protectedToken` fields |

### For everyone

| Feature | Steps | Result |
|---|---|---|
| [Accessibility](accessibility.md) — **blocks release** | 7 | ✅ 7/7 (27ec4f9). Step 3 failed on 1f313ee: in High Contrast Black, cards and banners stayed white under white text and the title stayed dark blue, because the theme's styles had taken their brushes before high contrast replaced them; fixed in [#92](https://github.com/panchalvimaldev/sslense/pull/92), which also gave the progress log its own pair of colours (found by Codex). On Server 2022, steps 3-4 applied `hcblack.theme` and `hcwhite.theme` from `C:\Windows\Resources\Ease of Access Themes`, and steps 5 and 7 set `TextScaleFactor` (150, 200); step 7 used a 1366×768 Remote Desktop window |
| [Dependency scanning and the SBOM](supply-chain.md) | 6 | ✅ 6/6. Step 2: CycloneDX 1.5, SSLense 0.24.0 under Apache-2.0, 51 components, all `pkg:nuget`, none test-only. Step 3 was run locally, not on a pushed branch: Newtonsoft.Json 12.0.3 stopped the restore with NU1903 naming GHSA-5crp-9r3c-p9vr, so CI fails before "Check dependencies" is reached. Step 4: CI run 45411297604 on main. Step 6: Dependabot PRs #68-#76. Step 5: the v0.24.0 release has `SSLense-0.24.0-sbom.cdx.json` next to the MSI |
| [The winget package](winget.md) | 5 | ✅ 5/5 (v0.24.0, fresh Windows Server 2022, winget 1.9). Steps 3 and 5 failed first: winget installed SSLense but could not find it again ("No installed package found"), because the manifest had no ProductCode; fixed in [#99](https://github.com/panchalvimaldev/sslense/pull/99), and the release's winget zip was replaced. From a local folder, winget showed SmartScreen for the MSI on the first install; `winget list` shows `ARP\Machine\…` for a local manifest, as expected. Step 4 upgraded 0.23.0 in place |

## 5. Compatibility

One check per row: issue a staging certificate, renew it with `--force`, and open the site. For desktop rows, open the app.

| Environment | Result |
|---|---|
| Windows Server 2016, IIS 10 | n/a: no such server |
| Windows Server 2019, IIS 10 | n/a: no such server |
| Windows Server 2022, IIS 10 | ✅ the whole combined test ran on it (AWS EC2) |
| Windows Server 2025, IIS 10 | n/a: no such server |
| Windows 11 with IIS (desktop app and CLI) | n/a: not set up |
| Server Core (CLI and service only) | n/a: no such server |
| Behind an HTTP proxy set with `setx /M HTTPS_PROXY` ([requirements](../network-requirements.md)) | n/a: no proxy |
| Behind NAT, with port 80 forwarded | ✅ EC2's public address is not on the server; HTTP validation and IP address certificates work after [#85](https://github.com/panchalvimaldev/sslense/pull/85) |
| An IPv6-only host name (AAAA record only) | n/a: the server has no IPv6 address |
| An internationalized domain name (for example `bücher.<zone>`) | ✅ on 976318f, after [#96](https://github.com/panchalvimaldev/sslense/pull/96): on 27ec4f9, `--hosts bücher…` failed with SSL1003. IIS also refused to start a site bound to the `xn--` form, so the plan's "as punycode in IIS" was wrong: IIS needs the Unicode form. SSLense now works in ASCII and writes Unicode bindings. `New-Website` had left the site stopped, which gave a misleading 404; [#97](https://github.com/panchalvimaldev/sslense/pull/97) refuses that case with SSL1033 |
| Text size 175% and a contrast theme on Windows 11 | ✅ on Windows Server 2022 instead (accessibility steps 3-7: 150% and 200%, both high contrast themes) |
| A non-English Windows display language (netsh output is translated) | n/a: no language pack installed |

## 6. Documentation

| # | Check | Result |
|---|---|---|
| 1 | Follow the [quick start](../../README.md#quick-start) on a clean server, word for word | ✅ v0.24.0 on a fresh Windows Server 2022 (server B): installed from the release, opened from the Start menu, issued a staging certificate for a new site with DNS validation, set up notifications and reminders; the README's words matched the app |
| 2 | Follow [moving SSLense to another server](../runbooks/move-or-restore-server.md) from A to B | ✅ v0.24.0, A to the fresh server B: the export with secrets moved both DNS providers, and their tokens worked on B; `bulk issue` reissued UpgradeDns, with the other 14 rows refused with SSL1001 as their sites were not on B; the key access step was added again; `unmanage` on A stopped its renewal. `C:\` stood in for `D:\`, and the site's own application pool had to be created on B for the key access step |
| 3 | Every link in [docs/README.md](../README.md) opens | ✅ all 21. Every relative link and section anchor in every Markdown file was checked too: the only broken ones were this plan's rows for features removed in [#88](https://github.com/panchalvimaldev/sslense/pull/88), which this PR removes |
| 4 | [Known issues](../upgrading.md#known-issues) match what this test found | ✅ Updated in this PR: Route 53 and Cloudflare are now tested; port 80 registration passed; what the test could not cover is listed; the PowerShell 5.1 console's character substitutions are noted |

## 7. Sign-off

| | |
|---|---|
| Build tested (version, SHA-256) | 0.24.0, tag `v0.24.0` on `52c9125`; MSI SHA-256 `5ab47ed4658e716ebd33b314cbfd5f268cfe10af2df89ef7e05b3829d7f271ec`. The features were tested on builds 5ffea16 to 976318f, each fix retested on the build that carried it; the clean-server checks ran on the release itself |
| Automated tests (CI run link) | [CI run 46441367567](https://github.com/panchalvimaldev/sslense/actions/runs/46441367567) on `52c9125`: 1011 passed, none skipped, Pebble included. The [release run](https://github.com/panchalvimaldev/sslense/actions/runs/46443120072) built and tested the same commit again |
| Tested by, dates | The owner, with Claude Code, November 23 to 30, 2026, on two AWS EC2 Windows Server 2022 servers and Let's Encrypt staging |
| Open ❌ items and their issues | None. Every failure was fixed and retested: [#82](https://github.com/panchalvimaldev/sslense/pull/82), [#83](https://github.com/panchalvimaldev/sslense/pull/83), [#85](https://github.com/panchalvimaldev/sslense/pull/85), [#86](https://github.com/panchalvimaldev/sslense/pull/86), [#87](https://github.com/panchalvimaldev/sslense/pull/87), [#90](https://github.com/panchalvimaldev/sslense/pull/90), [#91](https://github.com/panchalvimaldev/sslense/pull/91), [#92](https://github.com/panchalvimaldev/sslense/pull/92), [#96](https://github.com/panchalvimaldev/sslense/pull/96), [#97](https://github.com/panchalvimaldev/sslense/pull/97), [#98](https://github.com/panchalvimaldev/sslense/pull/98), [#99](https://github.com/panchalvimaldev/sslense/pull/99). Five features were removed instead ([#88](https://github.com/panchalvimaldev/sslense/pull/88)). Not run (n/a, with reasons above): the environments section 5 lists as n/a, the SQL Server steps, four DNS providers without accounts, web farms, and version notice steps 1-3, which need a release after 0.24.0 |
| Decision: release / fix first | **Release** 0.24.0 |

After a release decision:
1. Tag the release.
2. Publish the release notes from [release-notes.md](../release-notes.md).
3. Submit the winget manifests ([winget.md](../design/winget.md)).
4. Submit the release's MSI to Microsoft Security Intelligence (https://www.microsoft.com/wdsi/filesubmission) as a software developer, so SmartScreen has an analysis of it.
5. Never rebuild or replace a published MSI: its SmartScreen reputation belongs to that exact file. A fix is a new version.
