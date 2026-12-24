# Development

SteamStation is two programs: the tray app in `app/` (Rust) and the engine in
`src/` (C#). [Architecture](architecture.md) says what each does.

## Tools

- Rust 1.89 or later with the MSVC toolchain
- The .NET SDK that `global.json` names
- A POSIX shell for the installer script; Git for Windows brings one
- `cargo-about`, which collects the third-party licenses for the installer

## Run

```sh
dotnet build src/SteamStation.Engine
STEAMSTATION_ENGINE=$PWD/src/SteamStation.Engine/bin/Debug/net10.0-windows/win-x64/SteamStation.Engine.exe \
STEAMSTATION_DATA=$PWD/.tmp/data \
    cargo run --manifest-path app/Cargo.toml
```

`STEAMSTATION_ENGINE` names the engine program, which an installed app finds
beside itself. `STEAMSTATION_DATA` names a folder for settings, token and logs
instead of `%LOCALAPPDATA%\SteamStation`; an app started with it runs beside
the installed one. Both act on the same screens and the same TV, so leave
automatic switching off in one of them.

## Test

```sh
dotnet test
cd app && cargo test
```

The files in `tests/fixtures/engine/` are the protocol between the programs.
Both sides test against them, and the screenshots show the state in them.

CI runs more; see [`build.yml`](../.github/workflows/build.yml).

## Screenshots

The README's images are drawn by the app's own views, without a window:

```sh
cd app && cargo run --example screenshots -- ../docs/images
```

## Installer

```sh
sh scripts/build-installer.sh
```

It writes `artifacts/installer/SteamStation-<version>-windows-x64-setup.exe`.
The version comes from `app/Cargo.toml` and must match the one in
`SteamStation.Engine.csproj`. CI tries the installer with
`scripts/try-installer.sh`, which needs a machine without SteamStation.

Run with `/VERYSILENT /SUPPRESSMSGBOXES`, the installer reports a failure only by
its exit code. A silent update starts the app again.

## Release

Set the version in both files, then push an annotated tag `v<version>` with the
release notes as its text. CI builds the installer and publishes it on GitHub.
