# SteamStation

SteamStation is an independent Windows 11 utility that moves a dual-purpose, two-display PC between desktop use and a console-like Steam Big Picture setup. It is not affiliated with or endorsed by Valve Corporation.

The application is a tray-first, single-instance WinUI 3 app. It ships as one `SteamStation.exe` inside an x64 MSIX and has no runtime or build dependency on the former PowerShell prototype.

## Runtime requirement

- Windows 11 x64, build 26100 or later

The MSIX is self-contained. End users do not need the .NET SDK, Windows App SDK development package, or Visual Studio. Independently signed builds require explicit trust in the accompanying public certificate for installation or update.

## Developer prerequisites

- .NET SDK 10.0.302
- Windows App SDK 2.3.1 (restored through NuGet)
- Visual Studio 2026 or equivalent command-line build tools

## Build and test

```powershell
dotnet restore .\SteamStation.sln
dotnet format .\SteamStation.sln --no-restore --verify-no-changes
dotnet test .\SteamStation.sln -c Release --no-restore
.\scripts\Verify-Repository.ps1
```

CI produces an explicitly unsigned package and a separate PDB artifact. A signed local release requires an external code-signing certificate:

```powershell
.\scripts\Build-SignedRelease.ps1 -CertificateThumbprint <40-hex-thumbprint>
```

The script verifies the fresh manifest-version package, valid signature, single-executable invariant, and SHA-256 checksum. No private key is committed.

## Documentation

- [Architecture](docs/architecture.md)
- [Providers](docs/providers.md)
- [Installation and recovery](docs/installation-and-recovery.md)
- [Build and release](docs/build-and-release.md)
- [Migration](docs/migration-from-powershell.md)
- [Acceptance evidence](docs/acceptance-checklist.md)
- [Implementation ledger](docs/implementation-progress.md)