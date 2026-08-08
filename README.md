# SteamStation

SteamStation is a free Windows 11 utility for moving a dual-purpose PC between
desktop use and a console-like Steam experience. It is under active development;
the milestone evidence and verification status are recorded in
`docs/implementation-progress.md`.

SteamStation is an independent open-source project and is not affiliated with
or endorsed by Valve Corporation.

## Development baseline

- Windows 11 x64, build 26100 or later
- .NET SDK 10.0.302
- Windows App SDK 2.3.1
- Visual Studio 2026 or the equivalent command-line build tools

From this directory, run:

```powershell
dotnet restore .\SteamStation.sln
dotnet build .\SteamStation.sln -c Debug --no-restore
dotnet test .\SteamStation.sln -c Debug --no-build --no-restore
```

The repository is deliberately self-contained. It has no build or runtime
dependency on the PowerShell prototype used during incubation.
