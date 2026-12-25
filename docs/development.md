# Development

SteamStation is one Rust program. [Architecture](architecture.md) says how it is
built up.

## Tools

- Rust 1.89 or later with the MSVC toolchain
- A POSIX shell for the installer script; Git for Windows brings one
- `cargo-about`, which collects the third-party licenses for the installer

## Run

```sh
STEAMSTATION_DATA=$PWD/.tmp/data cargo run
```

`STEAMSTATION_DATA` names a folder for settings, token and logs instead of
`%LOCALAPPDATA%\SteamStation`; an app started with it runs beside the installed
one. Both act on the same screens and the same TV, so leave automatic switching
off in one of them.

## Test

```sh
cargo test
```

The tests switch nothing: displays, sound and Steam are made up, and Home
Assistant is a fake one on this PC. CI runs more; see
[`build.yml`](../.github/workflows/build.yml).

## Screenshots

The README's images are drawn by the app's own views, without a window. They
show the state in `tests/fixtures/state.json`, which is made up:

```sh
cargo run --example screenshots -- docs/images
```

## Installer

```sh
sh scripts/build-installer.sh
```

It writes `artifacts/installer/SteamStation-<version>-windows-x64-setup.exe`.
The first run downloads the Inno Setup compiler. CI tries the installer with
`scripts/try-installer.sh`, which needs a machine without SteamStation.

Run with `/VERYSILENT /SUPPRESSMSGBOXES`, the installer reports a failure only by
its exit code. A silent update starts the app again.

## Release

Set the version in `Cargo.toml`, then push an annotated tag `v<version>` with the
release notes as its text. CI builds the installer and publishes it on GitHub.
