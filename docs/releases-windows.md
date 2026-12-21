# Windows packages

Jaggermail has no Windows release script yet. Wino Mail's script for its Store, Beta and sideload channels is not in this fork: it needs Wino Mail's Store identity and signing account.

## What exists

- A Debug build installs as the package `Jaggermail` (publisher `CN=Jaggermail`) from `branding/jaggermail/release-profile.json`. The [Windows development guide](harness/development-windows.md) describes the package identity.
- `scripts/release/windows/WinoPackageProfile.ps1` applies a profile to the package manifest.
- `src/Wino.Mail.WinUI/Package.appxmanifest` and `src/Wino.Mail.WinUI/release-profile.json` are the upstream templates. Every platform reads the app version from that manifest.

## A signed package

A signed MSIX needs a certificate whose subject is exactly the profile's `Publisher`. Changing the publisher changes the package family, so Windows installs the result as a different app with its own data.
