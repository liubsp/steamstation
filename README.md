# SteamStation

SteamStation is an independent Windows 11 utility that moves a dual-purpose, two-display PC between desktop use and a console-like Steam Big Picture setup. It is not affiliated with or endorsed by Valve Corporation.

The application is a tray-first, single-instance WinUI 3 app. It installs with a conventional per-user setup wizard and has no runtime or build dependency on the former PowerShell prototype.

## Runtime requirement

- Windows 11 x64, build 26100 or later

The installer and application are self-contained. End users do not need .NET, Visual Studio, Developer Mode, or certificate installation.

## Fast development run

Build and launch without installing:

```powershell
.\scripts\Run-Development.ps1
```

Relaunch the existing build immediately:

```powershell
.\scripts\Run-Development.ps1 -NoBuild
```

## Build and test

```powershell
dotnet restore .\SteamStation.sln
dotnet format .\SteamStation.sln --no-restore --verify-no-changes
dotnet test .\SteamStation.sln -c Release --no-restore
.\scripts\Verify-Repository.ps1
```

Build the conventional installer:

```powershell
.\scripts\Build-Installer.ps1
```

Output: `artifacts\installer\SteamStation-Setup.exe`.

## Documentation

- [Architecture](docs/architecture.md)
- [Providers](docs/providers.md)
- [Installation and recovery](docs/installation-and-recovery.md)
- [Build and release](docs/build-and-release.md)
- [Migration](docs/migration-from-powershell.md)
- [Acceptance evidence](docs/acceptance-checklist.md)
- [Implementation ledger](docs/implementation-progress.md)