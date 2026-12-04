# Design: the winget package

Status: **ready** November 20, 2026, and not submitted yet. Feature 31 of [the delivery plan](../delivery-plan.md). The owner submits it after the first release that follows the combined test.

## What it gives

Once it is accepted into `microsoft/winget-pkgs`, administrators install and upgrade with:

```powershell
winget install panchalvimal.SSLense
winget upgrade panchalvimal.SSLense
```

## How the manifests are made

- **The script:** `installer/New-WingetManifest.ps1 -Version <x.y.z>` writes the three files of winget's multi-file format (version, installer and en-US locale, schema 1.28.0, which winget-pkgs asks for) under `artifacts/winget/manifests/p/panchalvimal/SSLense/<version>/`.
  - It reads the MSI's SHA-256 from the `.sha256` file published with the release, so the manifest matches exactly what users download.
- **Every release:** the release workflow runs the script with the SHA-256 it has just computed and the MSI it has just built, and attaches `SSLense-<version>-winget.zip` to the release.
- **The installer entry:**
  - the WiX MSI, per machine, elevating itself;
  - silent and interactive modes;
  - Windows 10 1607 / Server 2016 or later, the oldest versions .NET 10 supports;
  - the MSI's **ProductCode**, read from the built MSI (`-MsiPath`) or given (`-ProductCode`), on the installer and in its Apps & features entry. winget finds the installed copy by it. Without it, the combined test found that winget installed SSLense but then listed it as `ARP\Machine\X64\{…}` and could not uninstall it ("No installed package found"); the script now refuses to run without it;
  - the MSI's fixed **UpgradeCode**, so `winget upgrade` finds every earlier version.
- **The publisher:** `panchalvimal`, the MSI's manufacturer, so winget matches the entry in Apps & features.
- **Checked:** generated manifests pass `winget validate`.

## Submitting (owner)

1. Take the manifests from the release's `winget.zip`, or run the script.
2. Run `winget validate --manifest <folder>`, then `winget install --manifest <folder>` on a clean test VM.
3. Open a pull request to `microsoft/winget-pkgs` with the folder under `manifests/p/panchalvimal/SSLense/<version>/`.

**SmartScreen and unsigned installers:** winget-pkgs accepts unsigned installers, but its validation may scan and comment on them. Code signing is not planned. In the combined test, `winget install --manifest` from a local folder showed SmartScreen's "Windows protected your PC" for the MSI: winget checks installers from local manifests with SmartScreen. Whether it does so for the package from winget-pkgs is to be checked once it is published.

Manual steps: [docs/testing/winget.md](../testing/winget.md).
