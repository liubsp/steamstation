# Architecture

SteamStation is a single, unelevated, per-user Windows 11 application. It moves a two-display PC between desktop mode and a Steam Big Picture play mode while keeping device integrations, display control, and orchestration independently testable.

## Runtime shape

The packaged process is `SteamStation.exe`. There is no service, recovery executable, helper process, or PowerShell runtime dependency.

- `SteamStation.App` owns WinUI 3 activation, the settings window, tray icon, startup task, notifications, dependency injection, and application lifetime.
- `SteamStation.Core` owns configuration contracts, provider contracts, transition planning, cancellation, compensation, journaling abstractions, and policies. It has no dependency on WinUI or concrete integrations.
- `SteamStation.Windows` owns Steam-independent Windows integration: stable display identities, topology/mode/HDR control, pointer movement, settings/secrets/log storage, migration, and diagnostics export.
- `SteamStation.Triggers.Steam` observes Steam/Big Picture window signals and publishes debounced intent.
- `SteamStation.HomeAssistant` owns authenticated REST transport, discovery, power/state, source, and script providers.
- `SteamStation.GoogleTv` owns generic Android/Google TV remote-key input.
- `SteamStation.Tcl` owns the named TCL Google TV navigation sequence.

Dependency direction is inward toward Core:

```text
SteamStation.App -> Core + integration implementations
integration implementations -> SteamStation.Core
SteamStation.Core -> .NET platform libraries only
tests -> the component under test
```

## Activation and lifetime

Launching `SteamStation.exe` enters `SteamStation.App`. `AppInstance` enforces one instance and redirects later activations to the first instance's UI dispatcher. The app normally runs tray-first; the settings window is created on demand. App shutdown owns cancellation, bounded cleanup, tray removal, window close, and instance-key release.

The tray state represents idle, transitioning, play mode, paused, and error. Its commands open Settings or Diagnostics, pause/resume monitoring, return to desktop, and exit. Explorer's `TaskbarCreated` message recreates the tray icon.

## Settings and setup

The compact settings window uses this navigation order:

1. Device control
2. Displays
3. Input selection
4. General
5. Diagnostics

First run starts at Device control. Back/Next controls are visually separated from page actions; the final input step uses Finish setup. Automatic Steam monitoring cannot be enabled until the required device, display, and input configuration is complete.

Settings are versioned JSON stored in the package's per-user local data. Writes are atomic; invalid data is quarantined and replaced with safe defaults. The Home Assistant token is stored separately using DPAPI `CurrentUser`. Logs, transition journals, and diagnostic exports redact credentials and private identifiers.

## Provider model

Provider descriptors expose stable IDs, schema versions, capabilities, validation, discovery, and optional tests. The UI lists only implementations present in the installed build. The coordinator consumes provider capabilities and does not branch on brands or Home Assistant entity domains.

A selected controller is persisted only after a successful read-only test. Input selection is persisted after a successful test or explicit acceptance of an untested choice.

## Transition model

Steam observation produces desired mode; it never changes hardware directly. Debounce and the coordinator turn observations or manual commands into serialized transitions. A newer intent cancels an older intent, while a semaphore prevents overlapping hardware operations.

Enter play mode performs bounded stages: verify/power the device, select input, activate the calibrated play display, enforce configured quality safeguards, and park the pointer. If a later stage fails after power was attempted, compensation returns toward a safe state.

Return to desktop restores the calibrated desktop display before any network-dependent TV shutdown. TV-off verification accepts only continuously stable `off` or `standby`; unavailable, unknown, empty, transient, and request-error states are failures. The tray's Return to desktop action does not require Home Assistant. If the app is unavailable, standard Windows `Win+P` remains the independent display recovery path.

## Display safety

Display calibration requires exactly two connected stable monitor paths returned by QueryDisplayConfig. Switching targets one calibrated identity; it does not rely on mutable friendly labels or generic Internal/External topology names.

Before every topology change, SteamStation snapshots each screen's resolution, refresh rate, and HDR state. Returning restores the exact desktop snapshot. Quality policy is granular: preserve width, height, refresh, and HDR can be enabled independently, and only compatible reported modes are selected. The pointer target is computed relative to the active display.

## Packaging and release

SteamStation runs unpackaged and publishes self-contained for Windows 11 x64. The conventional Inno Setup artifact is `SteamStation-Setup.exe`. It installs per user under `%LocalAppData%\Programs\SteamStation`, creates Start-menu and Installed apps entries, supports optional desktop/startup tasks, and requires neither elevation nor certificate trust.

The installed application payload contains one application executable, `SteamStation.exe`; the setup system also supplies its standard uninstaller. CI publishes the setup executable and separate PDB symbols. `scripts/Build-Installer.ps1` verifies the payload executable invariant and emits SHA-256.

Sign-in startup uses `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` with `--startup`; the same registration is managed by both the installer option and the General settings toggle. Single-instance redirection remains Windows App SDK `AppInstance` behavior and was verified unpackaged.

Developers use `scripts/Run-Development.ps1` to publish and launch without installation. `-NoBuild` relaunches the existing unpackaged output.

The installer is currently unsigned. SmartScreen may identify a downloaded setup as an unknown publisher, but no certificate is required to install it.

## Source and security boundaries

No source, build import, project reference, runtime path, fixture, or release script escapes the SteamStation directory. The former PowerShell prototype is neither executed nor referenced by runtime code. Secrets and private machine identifiers are prohibited from committed fixtures and evidence. External calls are cancellable, time-bounded, and redacted in diagnostics.