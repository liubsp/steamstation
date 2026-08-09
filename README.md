# SteamStation

SteamStation is an independent Windows 11 utility that moves a gaming PC between a multi-monitor desktop and a console-like Steam Big Picture setup. It is not affiliated with or endorsed by Valve Corporation.

The tray-first, single-instance WinUI 3 app uses one explicitly selected Play screen. Play mode shows only that screen; Desktop mode shows every other connected screen. It installs with a conventional per-user setup wizard and has no runtime or build dependency on the former PowerShell prototype.

## Runtime requirement

- Windows 11 x64, build 26100 or later

End users do not need .NET, Visual Studio, Developer Mode, or certificate installation.

## Fast development run

```powershell
.\scripts\Run-Development.ps1
```

Relaunch the existing build:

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

Build the installer with `.\scripts\Build-Installer.ps1`. Output: `artifacts\installer\SteamStation-Setup.exe`.

## Documentation

- [Product design](docs/design.md)
- [Architecture](docs/architecture.md)
- [Supported integrations](docs/providers.md)
- [Installation and recovery](docs/installation-and-recovery.md)
- [Build and release](docs/build-and-release.md)
- [Migration](docs/migration-from-powershell.md)
- [Acceptance checklist](docs/acceptance-checklist.md)
- [Implementation status](docs/implementation-progress.md)