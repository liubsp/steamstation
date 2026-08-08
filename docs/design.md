# SteamStation Windows application design

Status: proposed implementation plan
Target: Windows 11, x64 first
Technology: C#, WinUI 3, Windows App SDK, packaged as MSIX
Name: SteamStation

## 1. Goal

Make console-like gaming easy on a dual-purpose Windows PC. One controller action should be enough to move the PC from normal desktop use into a ready-to-play, big-screen Steam experience; leaving Big Picture should return the same machine and room to desktop use without a manual shutdown ritual.

Replace the current command-window workflow with one small per-user Windows application that:

- runs quietly in the notification area;
- detects Steam entering or leaving Big Picture Mode;
- switches between the desktop monitor and TV automatically;
- applies the configured minimum TV resolution, refresh rate, and HDR state without reducing a better current mode;
- controls TV power and input through Home Assistant;
- exposes setup, status, manual actions, diagnostics, and automatic-start settings in a simple WinUI 3 window;
- installs and uninstalls like a normal Windows 11 application.

The existing PowerShell prototype is a working reference implementation, not merely old code. Its successfully tested display switching, delayed Home Assistant verification, Google TV power behavior, TCL input navigation, Steam monitoring, and recovery behavior define the initial acceptance baseline. The new application must reproduce that behavior before it replaces the prototype. It must not depend on or invoke the prototype at runtime, build time, or test time. The prototype remains untouched as a read-only comparison source until cutover; it is not a SteamStation recovery mechanism.

## 2. Name

**SteamStation** is the strongest name for this community-made, free, open-source utility. It immediately communicates the goal: make a dual-purpose Windows PC behave like a Steam-focused console when gaming on a TV. “Station” suggests a complete place to play rather than one isolated display or power action.

The project must present itself as independent community software, not an official Valve or Sony product. Do not use Valve, Steam, Sony, or PlayStation logos; do not imitate PlayStation trade dress; and do not describe the app as endorsed by either company. The README and About page use a concise statement such as: “SteamStation is an independent open-source project and is not affiliated with or endorsed by Valve Corporation.” Steam is referenced to explain compatibility.

## 3. Product behavior

### Normal operation

This sequence describes the initially supported provider selection proven by the working PowerShell prototype. Other future provider combinations use the same coordinator states but may contribute different validated steps.

1. The application starts after the user signs in, if that setting is enabled.
2. It places an icon in the notification area and does not open a window.
3. It observes Steam windows without repeatedly launching or controlling Steam.
4. When Big Picture appears, it begins one serialized transition into the configured play mode.
5. It powers on the TV, waits for Home Assistant and the TV to settle, selects the configured input, activates the TV display topology, enforces minimum display quality, and moves the pointer to the bottom-right corner.
6. It remains running and monitors Big Picture and Steam.
7. When Big Picture or Steam exits, it restores the desktop display first, then requests TV power-off and verifies the settled result.
8. A failed Home Assistant action never prevents restoration of the desktop monitor.

### State model

Only one transition may run at a time.

| State | Meaning | Valid next states |
|---|---|---|
| `Desktop` | Desktop monitor active; waiting for Big Picture | `EnteringTarget`, `Paused`, `Error` |
| `EnteringTarget` | The configured play-mode transition is running | `TargetActive`, `LeavingTarget`, `Error` |
| `TargetActive` | The configured play mode is active; monitoring Steam | `LeavingTarget`, `Paused`, `Error` |
| `LeavingTarget` | Desktop restoration and device shutdown are running | `Desktop`, `EnteringTarget`, `Error` |
| `Paused` | Automatic reactions are disabled; manual actions remain available | previous stable state |
| `Error` | A transition failed and the user is informed | `Desktop`, `EnteringTarget`, `Paused` |

Events are debounced. A new event may request cancellation or a subsequent transition, but it cannot start a second overlapping workflow.

### Settled-state verification

Home Assistant state changes are asynchronous and sometimes temporarily wrong. Power actions therefore use a deadline and stability window rather than treating the first matching response as confirmation.

For example, TV power-off succeeds only when the preferred power entity has continuously reported `off` or `standby` for the configured stability period. `unavailable`, `unknown`, an empty state, and request errors are not success. A sequence such as `on -> off -> on` is not success. If it returns to on, the application waits until the device is ready and retries within a bounded policy. The Android TV `remote` entity is preferred for Google TV power state when available; a Cast-style `media_player` entity may still be used for media/source features. Entity IDs are discovered and saved, never hard-coded.

## 4. User experience

### Notification-area menu

- current state and last result (non-clickable);
- Enter TV mode;
- Return to desktop;
- Pause/resume automatic switching;
- Settings;
- Open diagnostics log;
- Exit.

The icon and tooltip reflect `Desktop`, `TargetActive`, `Transition`, `Paused`, or `Error`. The application restores the icon when Explorer restarts by handling the `TaskbarCreated` message.

WinUI 3 does not supply a native tray-icon control, so the application uses the Windows `Shell_NotifyIconW` API directly. No Windows Forms dependency is required solely for the icon.

### Settings window

The window opens from the tray icon, Start menu, or a second launch of the application. It contains:

1. **General**
   - Monitor Steam Big Picture automatically.
   - Start automatically when I sign in.
   - Show transition/error notifications.
   - Big Picture enter/exit debounce values.
2. **Displays**
   - Re-run desktop-monitor/TV calibration.
   - Show the detected display identities and current modes.
   - Choose the minimum TV resolution and refresh rate from modes Windows reports for that TV.
   - Require HDR when available.
   - Test TV mode and restore desktop.
3. **Device control**
   - Choose a supported control provider. The initial release supports Home Assistant; the architecture permits direct-device, HDMI-CEC, or other providers later.
   - Show connection and authentication fields supplied by the selected provider rather than hard-coding Home Assistant fields into the page.
   - For Home Assistant: base URL, connection test, replace/remove token, and explicit opt-in for a self-signed or otherwise untrusted certificate. Validation is bypassed only for the configured host while requests are made; the host itself is not hard-coded and the certificate is not pinned.
   - Discover devices and capabilities, then recommend a power/state controller without assuming that both `media_player` and `remote` entities exist.
4. **Input selection**
   - Show only input strategies compatible with the selected device/control provider.
   - Initially: no input change, Home Assistant source selection, Home Assistant script, generic Google/Android TV remote keys, and TCL Google TV navigation.
   - Reuse the previously tested input choice when its provider and target device still match.
   - Show TCL-specific settings only when the TCL adapter is selected. Input number and Home/F3/overlay/navigation delays belong to that adapter. After Home and F3, HDMI 1 is three positions to the right, so HDMI `N` sends `3 + (N - 1)` right-navigation presses after opening the input overlay.
5. **Diagnostics**
   - Current app, Steam, display, TV, and Home Assistant state.
   - Last transition timeline and redacted errors.
   - Export a redacted diagnostic bundle.

The first run opens a guided setup that uses the same pages in a required order. Provider discovery drives the questions and hides irrelevant fields. A user selecting a future non-Home-Assistant or non-TCL implementation must not encounter Home Assistant entity domains, Google TV remote keys, TCL timings, or Windows' `Internal`/`External` topology names.

### Startup behavior

The setting is deliberately called **Start automatically when I sign in**, not “start on boot.” A tray application needs the interactive user session and should not be a Windows service.

The packaged app declares a `windows.startupTask` extension. The toggle uses `StartupTask.GetAsync` and `RequestEnableAsync`. It shows the real state:

- Off;
- On;
- Disabled by Windows or the user, with a button to open Windows Settings > Apps > Startup;
- unavailable/error.

Default is off. The setup wizard asks once whether to enable it. The application never tries to override a choice made in Task Manager or Windows Settings.

On automatic startup the app is tray-only. It reads current state and begins monitoring; it does not blindly switch displays or power the TV during startup reconciliation.

## 5. Architecture

### Process model

Use one ordinary, unelevated, per-user process. Do not use a Windows service: services run outside the interactive desktop session and are the wrong boundary for display, window, tray, and user settings work. Ship exactly one SteamStation executable; do not add helper executables or invoke prototype PowerShell commands.

Use Windows App SDK `AppInstance` redirection for single-instance behavior. A second activation sends its arguments to the primary instance, which opens Settings or performs the requested manual action.

### Extensibility model

The product is an automation coordinator, not a TCL utility. Steam Big Picture, Windows display switching, Home Assistant, Google TV, and TCL describe the first working combination; none except the Windows 11 application shell is a permanent assumption in the core state machine.

Providers are **selectable implementations**. The settings UI lists only providers actually shipped and available in the installed build. The first release therefore presents only the currently supported choices described below; it must not show speculative disabled entries for integrations that do not exist. The architecture makes later additions possible without pretending they are already supported.

Model integrations as providers with declared capabilities:

- **Trigger provider:** observes the event that enters or leaves play mode. Initial provider: Steam Big Picture.
- **Display provider:** activates/restores a display target and reports supported quality settings. Initial provider: native Windows two-display switching.
- **Control transport:** connects to an external control system. Initial provider: Home Assistant REST API.
- **Power provider:** turns a selected device on/off and verifies settled state. Initial providers are composed from available Home Assistant entities.
- **Input provider:** selects an input. Initial providers: HA source, HA script, generic Google/Android TV keys, and TCL Google TV navigation.
- **Pointer provider:** optionally parks the cursor. Initial provider: native Windows cursor positioning.

### Initially supported provider set

Version 1 exposes only this implemented set:

| Role | Selectable implementation(s) in version 1 |
|---|---|
| Trigger | Steam Big Picture window detection |
| Display | Native Windows switching between the calibrated desktop monitor and TV |
| Control transport | Home Assistant REST API |
| Power/state | Compatible Home Assistant `remote` and/or `media_player` entity discovered for the selected device |
| Input | Leave unchanged; HA media-player source; HA script; generic Google/Android TV remote keys; TCL Google TV navigation |
| Pointer | Do nothing; park at the active display's bottom-right corner |

The working PowerShell prototype demonstrates the initial Steam + Windows display + Home Assistant + Google TV + TCL combination end to end. Its observed command order, waits, fallbacks, and verification rules are the behavioral example for these providers. A provider is added to the UI only when its implementation and tests ship; “extensible” does not mean that other brands or transports are supported in version 1.

Providers expose stable identifiers, display names, versioned configuration, validation results, capabilities, and optional setup/test actions. The coordinator consumes capabilities such as `CanPowerOff`, `CanVerifyPower`, `CanSelectSource`, or `CanNavigateInputs`; it does not branch on brand names or Home Assistant entity domains.

TCL-specific code lives only in a `TclGoogleTvInputProvider`. Google TV-specific code lives only in Google TV providers. Home Assistant entity and authentication types live only in the Home Assistant integration. Adding another TV brand should require a new provider and its tests, not edits to the transition coordinator.

Initially providers are first-party modules compiled with the application and registered through dependency injection. This gives a clean extension boundary without accepting arbitrary DLLs into the process. A public third-party plug-in loader is a later decision requiring API compatibility, isolation, signing, update, and security design; the internal provider contracts must not falsely promise binary compatibility before then.

### Capability-driven UI

The setup UI obtains page sections and options from provider descriptors/view models. The shell owns consistent controls for selection, validation, test, save, error display, and accessibility. Providers supply typed settings definitions or dedicated WinUI views only when a generic field is insufficient.

Rules:

- show only compatible choices and relevant fields;
- explain why an option is recommended;
- preserve unknown provider configuration during schema upgrades but never activate it silently;
- identify configuration by provider ID plus schema version, not by UI text;
- allow each provider to validate and test itself before setup is completed;
- keep orchestration order in the core workflow rather than letting UI pages define execution logic.

### Components

```text
WinUI settings + tray commands
              |
       Application coordinator
              |
       Serialized state machine
       /       |        |       \
 Triggers   Displays  Device    Storage
                      providers + logging
```

Define behavior behind testable interfaces:

```csharp
public interface IAutomationTriggerProvider { IAsyncEnumerable<TriggerEvent> WatchAsync(CancellationToken ct); }
public interface IDisplayProvider { Task<DisplayResult> EnterTargetAsync(DisplayPolicy policy, CancellationToken ct); Task RestoreAsync(CancellationToken ct); }
public interface IControlTransport { Task<ConnectionTestResult> TestAsync(CancellationToken ct); }
public interface IPowerProvider { ProviderCapabilities Capabilities { get; } Task<PowerResult> TurnOnAsync(CancellationToken ct); Task<PowerResult> TurnOffAsync(CancellationToken ct); }
public interface IInputProvider { ProviderCapabilities Capabilities { get; } Task<InputResult> SelectAsync(CancellationToken ct); }
public interface IProviderDescriptor { string Id { get; } int SettingsSchemaVersion { get; } ProviderCapabilities Capabilities { get; } }
public interface ISettingsStore { Task<AppSettings> LoadAsync(CancellationToken ct); Task SaveAsync(AppSettings value, CancellationToken ct); }
```

The UI depends on application services and provider descriptors, not PowerShell processes or concrete Home Assistant/TCL types. Windows, Steam, Home Assistant, Google TV, and TCL details remain in separate integration projects.

### Proposed source layout

The new implementation is a sibling of the working PowerShell prototype, not a child of it. It must be self-contained so its directory can later become the root of a standalone Git repository by moving it unchanged. The current repository layout is:

```text
tv-mode/                             Existing PowerShell prototype; read-only behavioral reference
steamstation/                         Self-contained new application/repository root
  .editorconfig
  .github/
    workflows/
  .gitignore
  Directory.Build.props
  Directory.Packages.props
  global.json
  LICENSE
  README.md
  SteamStation.sln
  docs/
    architecture.md
    providers.md
    migration-from-powershell.md
  assets/
  build/
  scripts/
  src/
    SteamStation.App/                 WinUI shell, tray, activation, view models
    SteamStation.Core/                state machine, provider contracts, policies
    SteamStation.Windows/             display and pointer providers
    SteamStation.Triggers.Steam/      Steam Big Picture trigger provider
    SteamStation.HomeAssistant/       HA transport, discovery, power/source providers
    SteamStation.GoogleTv/            generic Google/Android TV providers
    SteamStation.Tcl/                 TCL Google TV input provider
  tests/
    SteamStation.Core.Tests/
    SteamStation.Windows.Tests/
    SteamStation.Triggers.Steam.Tests/
    SteamStation.HomeAssistant.Tests/
    SteamStation.GoogleTv.Tests/
    SteamStation.Tcl.Tests/
  packaging/
    Package.appxmanifest
    SteamStation.appinstaller
    Install.ps1                       private/development signing helper only
```

Use `SteamStation` consistently for the directory, solution, namespaces, executable, package identity, and user-data directory.

Standalone-repository rules:

- no project reference, build import, script, asset, test fixture, or runtime path may point outside `steamstation/`;
- no code may assume the parent directory name or the presence of `tv-mode/`;
- CI workflows, dependency versions, formatting, packaging, documentation, licenses, and developer setup live inside the application directory;
- `SteamStation.Core` references no UI, Windows, Steam, Home Assistant, Google TV, or TCL project; integrations depend inward on contracts, and only the app composition root selects concrete providers;
- generated outputs and user configuration never write into the source tree;
- migration from the working prototype is an optional one-time importer that receives an explicitly selected file/directory and converts a snapshot; it is not a runtime dependency;
- acceptance fixtures derived from the prototype are copied in redacted form and documented inside the new project;
- SteamStation ships exactly one executable. It never executes or depends on prototype PowerShell commands. The app provides Return to desktop while running; standard Windows `Win+P` is the documented recovery outside the app.

The layout block describes the incubation period in the current repository. After extraction, `steamstation/` simply becomes the standalone repository root and the sibling `tv-mode/` directory is absent; builds, tests, packaging, migration, and runtime behavior remain unchanged.

The existing `tv-mode` folder remains untouched during migration and may be read only as a behavioral reference. SteamStation never invokes its commands. Archiving the prototype remains a separate explicit user decision after cutover.

### Steam detection

Primary detection uses `SetWinEventHook` for window creation, destruction, show/hide, and relevant name changes. A low-frequency `EnumWindows` reconciliation pass repairs missed events and establishes initial state.

Big Picture is identified from Steam's visible top-level window using multiple signals already proven by the scripts: Steam process ancestry/name, `steamwebhelper`, `SDL_app` class, and a Big Picture title. Detection produces observations; debounce logic in the coordinator decides when the state really changed.

Do not depend on undocumented Steam files or inject code into Steam.

### Display control

Port the proven native Windows behavior to C# P/Invoke:

- `QueryDisplayConfig` and display-device identity APIs for calibration and validation;
- `SetDisplayConfig` for desktop-only and TV-only topology;
- DisplayConfig advanced-color APIs for HDR capability/state;
- supported mode enumeration and mode application for TV resolution/refresh;
- `SetCursorPos` using the TV work area's bottom-right corner.

The saved configuration is tied to stable monitor identities, not connector labels such as HDMI or DisplayPort. Version 1 supports exactly two connected screens. If more are active, the app refuses an ambiguous automatic switch and explains that explicit per-monitor layout support is not yet implemented.

Quality settings are minimum expectations:

- never lower a resolution that is already better under the selected comparison policy;
- never lower refresh rate;
- never turn HDR off;
- enable or increase only when supported;
- verify the applied result after Windows settles;
- on failure, report what remained different without blindly cycling modes.

### Home Assistant and TV strategies

Use `HttpClient` with bearer-token authentication and cancellation/timeouts. Discover candidate entities and their capabilities from Home Assistant. Store both the selected operational entity and any supporting entity only when the device exposes them.

Strategies are composed by capability:

- power: Android TV remote preferred for Google TV when present, otherwise the selected capable entity;
- wake/state: may use a different entity if it is demonstrably more reliable;
- input: `media_player.select_source`, Home Assistant script, Android remote keys, TCL Google TV navigation, or none.

The TCL navigation strategy is explicitly vendor-specific. It waits after Home, waits after F3 for the input overlay to appear, then sends `3 + (HDMI number - 1)` right presses and OK because HDMI 1 is three positions to the right of Google TV Home. All waits are configurable because TV firmware timing varies.

### Configuration and secrets

- Non-secret settings: `%LOCALAPPDATA%\SteamStation\settings.json`.
- Home Assistant token: `%LOCALAPPDATA%\SteamStation\secrets\home-assistant-token.dpapi`.
- Logs: `%LOCALAPPDATA%\SteamStation\logs` with size/age rotation.
- Transition journal: `%LOCALAPPDATA%\SteamStation\state\last-operation.json`.

The token file contains ciphertext produced with Windows DPAPI `CurrentUser`. It is useful only when decrypted by the same Windows user profile on this machine. The token is decrypted in memory just before requests, is never written to settings or logs, and is replaced atomically. DPAPI protects local storage; it does not reduce the Home Assistant permissions represented by the token. Setup should recommend a dedicated non-administrator Home Assistant user with access limited as far as the Home Assistant installation permits.

Logs redact authorization headers, tokens, URLs containing credentials, and sensitive response fields.

### Reliability and recovery

- Every external operation has a timeout and cancellation token.
- Retries are bounded, use backoff, and apply only to safe/idempotent operations.
- The transition journal records intent and completed stages, never secrets.
- Desktop restoration has priority over TV shutdown.
- An app crash on TV mode does not cause a blind action at next login; recovery is offered from the tray/settings.
- SteamStation ships one executable and never invokes prototype PowerShell. Its Return to desktop action does not depend on Home Assistant; Windows `Win+P` is documented for recovery when the app is not running.
- Unexpected exceptions are logged and surfaced as a tray notification; the background monitor remains alive when safe.

## 6. Packaging, installation, and updates

### Decision: MSIX, not MSI

Use the Windows App SDK single-project MSIX model and produce a signed, framework-dependent `SteamStation.msixbundle`.

Why:

- MSIX is the native packaging path for WinUI 3;
- clean per-user install/uninstall and Start menu registration;
- package identity required for the clean `StartupTask` integration;
- prerequisites and Windows App SDK framework dependencies are handled through package deployment;
- optional update checks can be added with an `.appinstaller` file;
- no custom elevated MSI actions are needed.

Framework-dependent packaging is preferred so the shared Windows App SDK runtime can receive servicing independently. The target .NET LTS and Windows App SDK versions are pinned centrally for reproducible builds and reviewed as a normal dependency-maintenance task.

### Distribution stages

1. **Developer build:** unpackaged/debug launch from Visual Studio or `dotnet` tooling.
2. **Private test package:** x64 MSIX signed with a development certificate. `Install.ps1` explains the certificate and asks before trusting it, then opens the package installer. It never silently changes certificate trust.
3. **Normal release:** MSIX signed by a trusted code-signing certificate. The user double-clicks the package or `.appinstaller`; no certificate setup is required.
4. **Optional updates:** publish `SteamStation.appinstaller` and versioned packages in GitHub Releases, with update-on-launch or periodic checks configured in the App Installer manifest.

Do not build an MSI unless a future enterprise deployment environment specifically requires it. MSI would add a second installer technology without improving this per-user application.

### Build outputs

- `SteamStation_<version>_x64.msixbundle`
- `SteamStation.appinstaller` when automatic update hosting is enabled
- checksums and release notes
- symbols retained as a separate CI artifact, not installed

## 7. Testing strategy

### Automated tests

- State-machine transition tables, cancellation, event races, and idempotency.
- Steam observations and debounce using synthetic window snapshots/events.
- Display policy tests proving that better resolution/refresh/HDR is never reduced.
- Monitor identity/configuration migration and invalid three-display handling.
- Home Assistant client tests against a local fake HTTP server.
- Delayed and stale HA sequences, including `on -> off -> on -> stable off`.
- Entity recommendation when only `media_player`, only `remote`, or both exist.
- TCL input sequence timing and `3 + (N - 1)` navigation.
- DPAPI round-trip for the current user and log-redaction tests.
- Settings schema migration tests.

### Integration and manual tests

- Explorer restart restores the tray icon.
- Second launch activates the first instance.
- Startup toggle matches Task Manager/Windows Settings state.
- Install, upgrade, repair, and uninstall leave the expected user data policy.
- Steam launch, direct Big Picture entry/exit, Steam exit, Steam crash, and rapid re-entry.
- TV initially off/on/booting/no-signal and Home Assistant temporarily unavailable.
- Desktop restoration still works when all network calls fail.
- Repeated TV cycles preserve at least the selected resolution, 120 Hz expectation, and HDR.
- TCL input menu appears slowly; navigation begins only after the configured overlay delay.
- Sleep/resume, display disconnect/reconnect, Explorer restart, and user sign-out.

Live hardware tests are required before replacing the scripts because display topology, HDR, TV firmware, and Steam windows cannot be fully represented by unit tests. These tests validate the new SteamStation implementation. The user has confirmed the PowerShell prototype is fully functional; do not repeat prototype live tests in later milestones unless a newly observed discrepancy requires comparison.

### Project definition of done

A milestone exit is an internal progress checkpoint, not completion of SteamStation. The project is complete only when:

- every milestone in this design is implemented and every exit criterion passes;
- the complete workflow is installed and repeatedly verified on the target Windows 11 PC with the real Steam, displays, TV, Home Assistant connection, and configured providers;
- entering and leaving Big Picture works across normal operation, delays, retries, failures, rapid reversals, sleep/resume, Explorer restart, and application restart;
- standard Windows `Win+P` recovery is documented for use without SteamStation, Home Assistant, or network access; SteamStation itself ships one executable;
- Debug and Release builds, all automated tests, analyzers, packaging checks, install/upgrade/uninstall checks, and repository checks pass;
- the app directory builds and tests independently of the parent repository and working PowerShell prototype;
- no known critical, correctness, security, reliability, accessibility, or meaningful test gaps remain open unless the user explicitly accepts a narrowly documented exception;
- no required verification is described merely as “should work”; each result has recorded evidence;
- user-facing setup, settings, errors, recovery, installation, startup behavior, and documentation are complete and understandable;
- the working prototype remains available until the installed application passes final live acceptance and cutover.

Do not present a partial milestone, scaffold, mock UI, or unverified package to the user as an application ready to try. Intermediate progress may be reported, but a test handoff occurs only when all implementation work and agent-run verification are complete and the remaining step is the final real-hardware acceptance procedure. Findings from that procedure return to implementation and review; they are not treated as post-completion suggestions.

### Verification evidence

For each milestone, maintain a concise evidence record containing:

- acceptance criteria evaluated;
- relevant changed files;
- exact restore, build, test, analyzer, packaging, and diagnostic commands;
- exit codes and summarized results;
- manual checks performed and observed results;
- defects found during verification and their resolution;
- risks or checks that remain blocked, including the precise blocker.

A skipped, unavailable, or visually inferred check is not a pass. Automated tests do not replace real notification-area, activation, display, HDR, Steam, Home Assistant, TV power, input-navigation, installer, startup, and recovery tests.

The final automated gate includes, as applicable:

1. dependency restore;
2. Debug x64 build;
3. Release x64 build;
4. all tests in Release configuration;
5. formatting and analyzer verification;
6. `git diff --check`;
7. scans for developer-specific absolute paths, credentials, tokens, private URLs, hard-coded entity IDs, and unintended dependencies outside the application root;
8. project-boundary verification proving that Core remains independent;
9. an isolation restore/build/test from a verified temporary copy of the application directory outside the parent repository;
10. MSIX creation, signature validation, clean install, upgrade, uninstall, and installed-launch verification.

## 8. Implementation plan and milestones

Each milestone ends in a runnable, testable increment verified against its exit criteria. It is not a user handoff or project completion. Continue through all milestones and the project definition of done. Do not start by rewriting every device action at once.

### Milestone 0 — Baseline and decisions

Steps:

1. Record the working PowerShell prototype's configuration schema and successful live sequences as migration and acceptance fixtures.
2. Capture redacted examples of Home Assistant entity/state/source responses.
3. Record privacy-safe aliases for the two connected display identities and the current topology behavior from the proven prototype. An explicit user confirmation that the prototype is fully functional satisfies this baseline step; do not repeat live prototype transitions solely to re-prove it. Live hardware verification remains mandatory for the new SteamStation implementation before cutover.
4. Create an acceptance checklist from the current proven behavior.
5. Pin the initial supported Windows build, .NET LTS, Windows App SDK, and x64 target in `Directory.Build.props`.
6. Fix the `SteamStation` directory, namespaces, package identity, publisher identity, and development-signing approach together.
7. Verify restore, build, and test from an isolated copy containing only the application directory; do not rename, run, or otherwise disturb the proven prototype for this check.

Exit criteria:

- No existing proven prototype behavior is implicit or known only from memory.
- Build/runtime/package decisions are recorded and reproducible.
- Nothing in the application directory depends on its parent repository.

### Milestone 1 — Solution, tray shell, and single instance

Steps:

1. Create the self-contained solution, core/application projects, initial provider projects, and test projects. SteamStation ships exactly one executable.
2. Add dependency injection, structured logging, cancellation ownership, and global exception handling.
3. Implement `AppInstance` single-instance redirection.
4. Add `Shell_NotifyIconW`, menu commands, icon-state updates, and `TaskbarCreated` recovery.
5. Create an on-demand WinUI Settings window with capability-driven placeholder pages.
6. Implement Exit so it cancels monitoring and waits briefly for safe shutdown.

Tests:

- Unit-test command routing and application lifetime.
- Manually verify tray restoration and second-launch activation.

Exit criteria:

- One tray process runs without a console window.
- Settings opens reliably and no automation occurs yet.

### Milestone 2 — Settings, secrets, and diagnostics foundation

Steps:

1. Define a versioned strongly typed settings schema with validation and migrations.
2. Implement atomic JSON load/save under LocalAppData.
3. Implement DPAPI CurrentUser token storage, replacement, deletion, and redaction.
4. Add rolling logs and the transition journal.
5. Build General and Diagnostics pages and a redacted export command.
6. Import a snapshot of the working PowerShell prototype configuration once through an explicitly selected path, with confirmation; never depend on or delete the source automatically.

Tests:

- Corrupt/partial settings recovery, migration, DPAPI, and redaction tests.

Exit criteria:

- Restart preserves settings safely; secrets never appear in settings or logs.

### Milestone 3 — Provider framework and initial Home Assistant providers

Steps:

1. Implement provider descriptors, capability matching, versioned provider settings, validation, and test actions.
2. Implement the configured-host Home Assistant transport with TLS policy, bearer auth, timeouts, and cancellation.
3. Implement API health testing and entity/capability discovery.
4. Rank entity suggestions based on platform and capabilities; allow override.
5. Implement Home Assistant power-on/off providers and settled-state verification policies.
6. Add Home Assistant source-selection and script input providers.
7. Build the capability-driven Device control page with Home Assistant as the only initial transport choice.

Tests:

- Provider contract/selection tests plus fake-server tests for success, timeout, authentication failure, untrusted TLS policy boundaries, stale states, retries, and missing entity types.

Exit criteria:

- The app can discover and test the user's TV through the selected Home Assistant provider without changing displays.
- Power verification does not accept transient state.
- The UI lists only implemented, compatible providers.

### Milestone 4 — Steam detection

Steps:

1. Port the current proven Steam window matching into a pure classifier.
2. Add `SetWinEventHook` observation and lifecycle-safe unhooking.
3. Add periodic `EnumWindows` reconciliation.
4. Implement configurable enter/exit debounce.
5. Show raw observation and stable state in Diagnostics.

Tests:

- Synthetic window cases, reordered events, missed events, rapid close/reopen, Steam crash, and cancellation.

Exit criteria:

- The tray status follows Big Picture accurately for repeated live cycles but performs no TV/display actions.

### Milestone 5 — Display subsystem

Steps:

1. Port display enumeration and stable identity mapping.
2. Implement guided two-screen calibration without exposing `Internal`/`External` terminology as user concepts.
3. Port topology switching and post-switch verification.
4. Enumerate TV display modes and HDR capability for settings choices.
5. Implement the minimum-quality policy and post-settle validation.
6. Implement bottom-right cursor positioning.
7. Document standard Windows `Win+P` recovery. Do not create a second SteamStation executable or invoke prototype PowerShell.

Tests:

- Pure policy/unit tests plus live repeated desktop/TV cycles.
- Verify that current better values are unchanged.

Exit criteria:

- Manual tray commands switch and restore displays reliably with networking disabled.
- Repeated cycles retain the configured minimum quality.

### Milestone 6 — Initial Google TV and TCL input providers

Steps:

1. Register the implemented no-change, Home Assistant source, and Home Assistant script choices through the provider catalog.
2. Implement the selectable generic Google/Android TV remote-key provider.
3. Implement the selectable, explicitly named TCL Google TV provider with configurable waits.
4. Add capability filtering, input testing, and “reuse tested setting” to setup.
5. Persist only a provider after its test succeeds or the user explicitly accepts it untested.
6. Verify that removing the TCL provider registration removes its UI and configuration choices without affecting the coordinator or other providers.

Tests:

- Command-order/timing tests and live HDMI 1/2 selection where available.

Exit criteria:

- The proven TCL sequence waits for the overlay before navigation and selects HDMI `N` with exactly `3 + (N - 1)` right presses.

### Milestone 7 — End-to-end coordinator

Steps:

1. Implement the serialized state machine and transition priority rules.
2. Compose power, input, display, cursor, and Steam services.
3. Add cancellation and compensation behavior for mid-transition reversals.
4. Ensure leaving TV restores the desktop before network-dependent shutdown.
5. Add bounded TV-off retries with settled-state verification.
6. Add notifications and actionable errors.
7. Run long-duration repeated-cycle testing.

Tests:

- Full fake-service transition matrix and live scenarios from the acceptance checklist.

Exit criteria:

- Entering/exiting Big Picture drives the complete workflow.
- No overlapping transitions occur.
- The TV is verified off, or the app clearly reports that it could not verify shutdown after bounded attempts.

### Milestone 8 — Setup polish and automatic start

Steps:

1. Complete the guided first-run flow with back/continue/test behavior.
2. Declare the packaged `windows.startupTask` manifest extension.
3. Implement the sign-in-start toggle and all `StartupTaskState` cases.
4. Handle startup activation without opening the settings window.
5. Add validation summaries so setup cannot finish with unexplained missing information.
6. Run accessibility, keyboard, scaling, dark/light theme, and plain-language review.

Tests:

- Toggle from app, disable from Task Manager, restart, sign out/in, and second activation.

Exit criteria:

- A new user can install and configure the app without the README or knowledge of entity domains, display topology names, tokens, or certificate terminology beyond the explanations shown.

### Milestone 9 — MSIX, upgrade, and release candidate

Steps:

1. Configure single-project MSIX and x64 release publishing.
2. Add icons, package metadata, capabilities, StartupTask declaration, and versioning.
3. Sign a private test package and create the consent-based development install helper.
4. Test clean install, upgrade over an older version, uninstall, and retained user-data behavior.
5. Add CI for restore/build/test/package/checksum and artifact retention.
6. Optionally add `.appinstaller` generation for GitHub Releases.
7. Perform a multi-day live soak test and deliberately exercise failure recovery.
8. Produce concise installation, migration, recovery, and release notes.

Exit criteria:

- A double-clickable signed MSIX installs on a clean Windows 11 user account.
- Startup, tray behavior, upgrades, and uninstall are verified.
- The live acceptance checklist passes repeatedly.

### Milestone 10 — Cutover

Steps:

1. Test only SteamStation. Never execute prototype PowerShell commands as part of implementation, verification, packaging, installation, or runtime.
2. Disable script-based automatic launching and enable the app's sign-in setting.
3. Observe normal use and inspect redacted logs for at least one stable release period.
4. Move superseded scripts to `internal/legacy-powershell` only after explicit approval.
5. Document standard Windows `Win+P` recovery. SteamStation ships no second executable and invokes no prototype script.

Exit criteria:

- The app is the sole automatic coordinator.
- Recovery remains possible without the app, Home Assistant, or network.

## 9. Explicit non-goals for version 1

- More than two simultaneously connected displays or arbitrary saved multi-monitor layouts.
- A Windows service or automation before user sign-in.
- Universal proprietary input navigation for every TV brand.
- Home Assistant server administration or creation of least-privilege roles.
- Steam injection, modification, or unsupported internal APIs.
- Cloud accounts, telemetry, or remote control.
- Automatic lowering of TV resolution, refresh rate, or HDR quality.

## 10. Main risks and mitigations

| Risk | Mitigation |
|---|---|
| Steam changes its Big Picture window details | Multiple detection signals, reconciler, diagnostics, classifier tests |
| Windows/driver changes display timing | Settle/verify loops, stable identities, Return to desktop, and documented Windows `Win+P` recovery |
| HA reports transient or misleading state | Capability-based entity choice and stability-window verification |
| TV firmware changes remote-key timing | Named vendor strategy and configurable waits |
| A self-signed certificate expires or changes | Explicit host-scoped validation bypass; no certificate pinning |
| Package signing makes private installation confusing | Consent-based development helper, then trusted release signing |
| App and old scripts race | Single coordinator rule and staged cutover |
| Dependency versions age | Central version pinning, automated tests, scheduled supported-version review |

## 11. Technical references

- [Windows App SDK and WinUI overview](https://learn.microsoft.com/en-us/windows/apps/)
- [Windows development platform options](https://learn.microsoft.com/en-us/windows/apps/develop/platform/)
- [Windows App SDK deployment overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/deploy-overview)
- [Single-project MSIX packaging](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/single-project-msix)
- [Startup task manifest extension](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-extensions)
- [`StartupTask.RequestEnableAsync`](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.startuptask.requestenableasync)
- [`Shell_NotifyIconW`](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shell_notifyiconw)
- [`SetWinEventHook`](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook)
- [Why interactive UI should not run as a Windows service](https://learn.microsoft.com/en-us/windows/win32/services/interactive-services)
