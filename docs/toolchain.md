# Toolchain baseline

Milestone 0 pins one reproducible x64 baseline. Dependency maintenance may move
these versions forward only after the same build, test, package, and live gates
are repeated.

## Decisions

- **.NET 10 / SDK 10.0.302.** Microsoft's [.NET support
  policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
  identifies .NET 10 as an LTS release. SteamStation targets the current LTS
  line and pins the installed feature-band SDK in `global.json`.
- **Windows 11 build 26100 minimum.** The [Windows SDK
  overview](https://learn.microsoft.com/en-us/windows/apps/windows-sdk/)
  documents the SDK/header contract used to target Windows releases.
  SteamStation's first supported baseline is Windows 11 version 24H2 (build
  26100), which is recorded in the target framework and
  `SupportedOSPlatformVersion`. Supporting earlier builds is not claimed until
  they receive their own verification.
- **Windows App SDK 2.3.1.** Microsoft's [Windows App SDK stable-channel release
  notes](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/stable-channel)
  identify 2.3.1 as the current stable release. The centrally managed package
  pin is 2.3.1; restore verification proved that exact package is available.
- **x64 first.** SteamStation is initially verified for the target PC and its
  native display/window APIs as x64. `RuntimeIdentifier`, `PlatformTarget`, and
  solution configurations agree on `win-x64`/x64 so an AnyCPU build cannot be
  mistaken for a verified artifact.
- **Framework-dependent single-project MSIX.** Microsoft's [single-project MSIX
  guidance](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/single-project-msix)
  is the packaging model for the future WinUI application project. A
  framework-dependent package lets the Windows App SDK framework be serviced
  independently. Private package signing and certificate trust remain explicit
  user actions.

## Recorded identities

- Product, namespaces, executable, and user-data directory: `SteamStation`
- Package identity: `org.steamstation.app`
- Development publisher: `CN=SteamStation Development`
- Release publisher: supplied by the future trusted signing certificate and
  changed together with package metadata and upgrade verification

The official pages above are time-sensitive inputs. They must be rechecked when
updating a toolchain or preparing a release; this file records the decision made
for the pinned baseline, not a promise that a version remains latest forever.
