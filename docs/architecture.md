# Architecture

SteamStation is a single-process, single-binary, tray-first WinUI 3 application for Windows 11 x64. The installed app and the development build use the same native code paths; no PowerShell prototype or recovery executable is invoked.

## Projects

- `SteamStation.App`: composition root, WinUI settings, tray menu, single-instance activation, startup registration, and automation orchestration.
- `SteamStation.Core`: settings contracts, transition coordinator, display/control abstractions, validation, and diagnostics contracts.
- `SteamStation.Windows`: native `QueryDisplayConfig` / `SetDisplayConfig` topology control, exact display-mode pins, DPAPI secret storage, atomic JSON settings, logging, diagnostics, and prototype-settings import.
- `SteamStation.Triggers.Steam`: event-driven visible-window detection for Steam Big Picture with a low-frequency reconciliation pass and one internal two-second stabilization delay in both directions.
- `SteamStation.HomeAssistant`: REST transport, entity discovery, verified power/readiness behavior, and certificate policy scoped to the configured host.
- `SteamStation.Tcl`: the known-working TCL Google TV remote-key HDMI sequence.
- `SteamStation.GoogleTv`: shared Google TV contracts used by the TCL implementation; it is not exposed as a separate input choice.

## Runtime flow

1. A visible stable Steam Big Picture window requests Play mode when automatic monitoring is enabled.
2. Home Assistant powers the Play screen and confirms readiness.
3. The TCL remote sequence selects the configured HDMI input.
4. Windows activates only the explicitly selected Play screen.
5. Optional exact resolution, refresh-rate, and HDR pins are applied.
6. The Big Picture window is located again after the topology change, maximized, brought to the foreground, and verified.
7. Leaving Big Picture requests Desktop mode: Windows activates every connected screen except the Play screen, then Home Assistant powers the Play screen off.

Identical quick actions in the tray and General page open or close Steam Big Picture; with monitoring off they invoke the same coordinator directly. Transitions are serialized, a newer request cancels an older one, and a failed Play transition attempts to restore Desktop mode before reporting an error.

## Display model

Only the Play screen is configured. It is never guessed. Its stable monitor-device path is retained while disconnected and resolves again when the screen returns. Desktop screens are the complement of that selection, so one or many desktop monitors are supported.

Windows display inventory includes current mode, supported resolutions and refresh rates, and HDR capability. The settings page automatically preselects current supported values as optional pins. Missing screens and unsupported capabilities disable their controls without discarding saved configuration.

## UI and state

Navigation order is General, Displays, Play screen control. A persistent top-right setup indicator reports missing or unverified Play-screen, Home Assistant, and HDMI configuration. General contains automatic monitoring, startup, notifications, snapshots, and redacted-diagnostics export. Displays separates explicit Play-screen selection from optional quality pins; inactive displays never borrow another screen's mode list. Play screen control separates generic Home Assistant connection settings from method-specific options. Google TV (TCL), the only current method, uses one discovered remote entity for power, readiness, and HDMI navigation. Ordinary edits persist immediately. The token row alone requires an explicit Store or Replace action and protects an entered-but-unstored token on navigation or close.

The tray item `Monitor Steam Big Picture automatically` is the same persisted setting as the General checkbox. It is checked when enabled. Toggling it starts or stops observation and updates an open General page; it never changes the tray icon. The icon represents only Desktop, Play active, Transition, or Error.

Settings are atomically stored under `%LOCALAPPDATA%\SteamStation`. The Home Assistant token is encrypted with current-user DPAPI and is excluded from settings snapshots and diagnostics. Diagnostics use a Save dialog and redact credential-like data.

## Distribution

`scripts/Run-Development.ps1` publishes and launches the unpackaged self-contained app for iteration. `scripts/Build-Installer.ps1` produces one conventional per-user `SteamStation-Setup.exe`; it does not require MSIX, Developer Mode, or certificate trust.

After TV readiness is verified, the transition waits two seconds before sending any navigation command. The TCL sequence sends Home twice with a 2,000 ms settling interval: the first press may wake or leave the previous external input, while the second idempotent press establishes the launcher as the navigation baseline. It then waits 2,000 ms, requests the input selector with F3, and waits another 2,000 ms before the first Right key. Sign-in startup uses `--startup` and remains hidden in the tray; ordinary launches still open Settings.
