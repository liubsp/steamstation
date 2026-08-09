# Toolchain baseline

SteamStation targets one pinned Windows 11 x64 baseline. Dependency updates require the same format, test, repository, package, signature, and applicable live-hardware gates.

## Pinned versions

- .NET 10 LTS; SDK feature band pinned by `global.json` (currently 10.0.302).
- Windows 11 version 24H2, build 26100 minimum.
- Windows App SDK 2.3.1, centrally pinned in `Directory.Packages.props`.
- `win-x64` runtime and x64 solution/platform configuration.

## Packaging decision

SteamStation uses Windows App SDK single-project MSIX and publishes self-contained for x64. The package identity is `org.steamstation.app`, the executable and user-data product name are `SteamStation`, and the current independent publisher is `CN=SteamStation Development`.

CI has no private key and therefore labels its package artifact unsigned. A signed artifact is produced with `scripts/Build-SignedRelease.ps1` and a private key supplied from the CurrentUser certificate store. The public certificate is exported beside the package; trust is always an explicit installation decision. SteamStation is not Microsoft Store signed.

PDBs are retained separately from the installable package. The MSIX contains exactly one executable and declares the StartupTask.

## Maintenance references

- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Windows SDK overview](https://learn.microsoft.com/en-us/windows/apps/windows-sdk/)
- [Windows App SDK stable-channel release notes](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/stable-channel)
- [Single-project MSIX packaging](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/single-project-msix)

These pages are time-sensitive inputs. Recheck them before changing a pin; this document records the chosen baseline rather than claiming a version will remain current indefinitely.