# Build and release

## Development run

`./scripts/Run-Development.ps1` publishes an unpackaged Debug build to `artifacts/unpackaged/` and starts it. Use `-NoBuild` to relaunch that output immediately. This path requires no installation, package registration, Developer Mode, or certificate trust.

## Automated gate

```powershell
dotnet restore .\SteamStation.sln
dotnet format .\SteamStation.sln --no-restore --verify-no-changes
dotnet test .\SteamStation.sln -c Release --no-restore
.\scripts\Verify-Repository.ps1
```

## Conventional installer

```powershell
.\scripts\Build-Installer.ps1
```

The script restores the pinned Inno Setup compiler, publishes a self-contained unpackaged Release build, removes `createdump.exe` and the unused Windows App SDK `RestartAgent.exe`, requires `SteamStation.exe` to be the only application executable in the payload, compiles the per-user setup wizard, and prints SHA-256.

Output: `artifacts/installer/SteamStation-Setup.exe`.

The installer defaults to `%LocalAppData%\Programs\SteamStation`, requires no administrator access, creates a Start-menu shortcut and Installed apps entry, optionally creates a desktop shortcut and sign-in startup entry, and includes the standard uninstaller. PDBs remain a separate CI artifact.

The setup executable is currently unsigned. Windows may show SmartScreen/Unknown publisher for a file downloaded from the Internet, but installation does not require importing or trusting a certificate. Code signing can be added later solely for publisher reputation; it is not part of installation mechanics.