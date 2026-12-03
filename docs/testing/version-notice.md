# Manual tests: new version notice

Feature 18 of [the delivery plan](../delivery-plan.md); design in [docs/design/version-notice.md](../design/version-notice.md).

| # | Steps | Expected |
|---|---|---|
| 1 | Install a release older than the latest on GitHub; open the app | The header shows "SSLense <latest> is available"; clicking it opens the release page |
| 2 | `SSLense.Cli version` | The installed version and the newer one with its link |
| 3 | Activity › Run checks | "SSLense version" warns with SSL9007 |
| 4 | Settings › General › untick "Tell me when a newer SSLense is available" › Save; reopen the app | No notice; `version` says the check is off |
| 5 | With the latest release installed | No notice |
| 6 | From an address whose GitHub API limit is used up (a busy VPN, or 60 requests in an hour: `1..61 \| % { iwr https://api.github.com/rate_limit -UseBasicParsing }` uses it up), run `SSLense.Cli version` on an older release | Still names the newer release: SSLense asks the release page instead (0.24.1 and later) |
| 7 | Block `github.com` and `api.github.com` (for example in the hosts file, pointing both to 127.0.0.1), then run `SSLense.Cli version` on an older release | Still names the newer release, from docs.sslense.com (0.24.4 and later) |
| 8 | Also block `docs.sslense.com`, then run `SSLense.Cli version` and Activity › Run checks | `version` says "Could not check for a newer release" and why, without "see inner exception"; the health check's "SSLense version" says so too, and passes; the app's header shows nothing |
