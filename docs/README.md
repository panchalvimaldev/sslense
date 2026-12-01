# SSLense documentation

The documentation is at **[docs.sslense.com](https://docs.sslense.com)**. Its source is in [docs-site/](../docs-site/), and it copies in some of the pages in this folder, so each has one source:

| In this folder | On the site |
|---|---|
| [cli.md](cli.md), generated from the CLI | [Command line](https://docs.sslense.com/reference/cli/) |
| [errors.md](errors.md), generated from the error catalogue | [Error codes](https://docs.sslense.com/reference/error-codes/) |
| [network-requirements.md](network-requirements.md) | [Network requirements](https://docs.sslense.com/reference/network/) |
| [upgrading.md](upgrading.md) | [Upgrading and known issues](https://docs.sslense.com/reference/upgrading/) |
| [release-notes.md](release-notes.md) | [Release notes](https://docs.sslense.com/reference/release-notes/) |
| [migration.md](migration.md) | [Moving to SSLense](https://docs.sslense.com/guides/moving-to-sslense/) |
| [runbooks/](runbooks/) | [When something goes wrong](https://docs.sslense.com/help/troubleshooting/) |
| [threat-model.md](threat-model.md) | [Threat model](https://docs.sslense.com/security/threat-model/) |
| [images/app/](images/app/), rendered by the GUI tests | The app's screenshots |

Also here: [automation.md](automation.md), on JSON output, exit codes, settings export and import, and the PowerShell module.

## For contributors

- [Automated tests](testing/automated-tests.md): what runs in CI and on a test server, and what it covers.
- [Manual test plan](testing/manual-test-plan.md): the combined test before a release, with sign-off.
- Each feature has a design in [design/](design/) and manual test steps in [testing/](testing/). The [delivery plan](delivery-plan.md) lists them in order.
- [Dependency scanning and the software bill of materials](design/supply-chain.md).
