# Toolchain baseline

SteamStation targets Windows 11 x64 with a pinned development and installer toolchain.

- .NET 10 LTS; SDK 10.0.302 pinned by `global.json`.
- Windows 11 build 26100 minimum.
- Windows App SDK 2.3.1, used by the unpackaged self-contained WinUI application.
- Inno Setup 7.0.2, restored as a pinned private build dependency.
- `win-x64` runtime and x64 solution/platform configuration.

## Distribution decision

The release artifact is the conventional per-user `SteamStation-Setup.exe`, not MSIX. It installs under the current user's LocalAppData, requires no elevation or certificate trust, registers with Installed apps, supplies the normal uninstaller, and optionally creates desktop and sign-in-start entries.

The application publish is self-contained. `SteamStation.exe` is the only executable in the application payload; PDBs are retained separately. The installer itself and its standard uninstaller are installation infrastructure, not alternate application/recovery binaries.

CI and local builds use `scripts/Build-Installer.ps1`. Development uses `scripts/Run-Development.ps1` without installation.

## Maintenance references

- [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
- [Windows App SDK stable-channel release notes](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/stable-channel)
- [Inno Setup](https://jrsoftware.org/isinfo.php)

Recheck time-sensitive inputs before changing a pinned version.