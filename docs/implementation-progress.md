# Implementation progress

This ledger contains no credentials, private endpoints, entity IDs, machine names,
or personal paths.

Overall status: repository implementation, automated verification, conventional installer build, and the exercised Windows/display lifecycle are complete. The unchecked installed end-to-end hardware scenarios in docs/acceptance-checklist.md remain release/cutover evidence and are not claimed as passes.

## Milestone 0 — Baseline and decisions

Status: complete; corrected automated gates pass and the user-confirmed prototype
baseline is recorded once. Later milestones test SteamStation, not the prototype.

Acceptance evidence:

- Faithful redacted fixtures preserve the prototype's safe configuration values,
  transition order, Home Assistant response shapes, TCL timing, retry/stability
  rules, Steam debounce, and desktop-first recovery.
- Two connected displays have privacy-safe aliases. The user explicitly confirms
  that the prototype enters TV mode and returns without issues.
- Windows 11 build 26100+, .NET SDK 10.0.302, Windows App SDK 2.3.1, x64,
  stable installer identity/version and per-user installation are pinned.
- The isolated application directory restores, builds, and tests with no parent
  repository or prototype sibling.

Key decisions:

- The prototype is authoritative where earlier prose conflicted with tested
  behavior. TCL uses `3 + (HDMI N - 1)` rights after HOME and F3.
- Settled-off accepts only continuously stable `off` or `standby`; unavailable,
  unknown, empty state, and request errors are not success.
- Prototype topology labels import only as hints. SteamStation will calibrate
  stable display identities before enabling its own automatic switching.
- The current import fixture preserves observed non-secret policy/timing values;
  absent legacy keys are distinct from migration defaults.
- Windows App SDK validation resolves the central package without adding a
  Windows App SDK dependency to Core.
- User-confirmed prototype behavior is accepted as baseline evidence. Live
  hardware gates in later milestones validate newly implemented SteamStation
  behavior only; the prototype is not rerun merely to re-prove the oracle.

Commands and outcomes:

- `dotnet --info`: exit 0; SDK 10.0.302, MSBuild 18.6.11, x64 host.
- `dotnet new list winui`: exit 0; official WinUI templates available.
- Initial builds exposed a missing xUnit import, analyzer violations, stale test
  execution, and formatting defects. Each was corrected without weakening gates.
- `scripts\Verify-Repository.ps1`: exit 0; 50 text files checked, including
  untracked files.
- `dotnet restore .\SteamStation.sln`: exit 0; all four projects restored,
  including Microsoft.WindowsAppSDK 2.3.1.
- Debug x64: 0 warnings/errors; Core 33/33 and toolchain 1/1 tests passed.
- Release x64: 0 warnings/errors; Core 33/33 and toolchain 1/1 tests passed.
- `dotnet format .\SteamStation.sln --verify-no-changes --no-restore`: exit 0.
- The earlier `git diff --check` result was ineffective while all files were
  untracked and is not counted. The repository verifier covers untracked files;
  a staged diff check is required before the milestone commit.
- Boundary, developer-path, credential, private-identifier, and prototype-integrity
  scans passed with no prohibited finding and no prototype change.
- Temporary standalone copy: verifier, restore, Release build, and all 34 tests
  passed; the verified copy was removed.
- One authorized baseline observation reported target 3840x2160@120 with HDR,
  restored desktop 3840x2160@240 with HDR, and settled TV-off. The user confirmed
  TV mode entered and returned without issues. This check will not be repeated.

Independent review findings:

- P1 TCL and settled-off design conflicts: resolved against the working oracle.
- P1 stale/unresolved Windows App SDK: updated to 2.3.1 and resolved/tested.
- P1 synthetic timing values: replaced with faithful redacted observed values and
  complete behavior-bearing sequence tests.
- P1 display baseline: resolved by explicit user acceptance plus the recorded
  one-time observation; design now scopes future live checks to SteamStation.
- P2 untracked whitespace gap: fixed with `scripts/Verify-Repository.ps1` and the
  prior ineffective result disclosed.

## Milestone 1 - Solution, tray shell, and single instance

Status: complete; all implementation, acceptance, and independent-review gates pass.

Acceptance evidence:

- The self-contained solution contains Core, the WinUI app, five initial provider libraries, and tests. Only `SteamStation.App` is executable.
- Dependency injection, JSON-line logging, cancellation ownership, enforced shutdown timeout, and global exception boundaries are implemented.
- `AppInstance` redirects later activations to the captured UI dispatcher.
- `Shell_NotifyIconW` provides state-specific icons/tooltips, native menu commands, pause/resume state restoration, and `TaskbarCreated` recovery.
- The compact Settings window is created on demand with implemented Device control, Displays, Input selection, General, and Diagnostics pages.
- Exit cancels application lifetime, performs bounded cleanup, removes the tray icon, closes the window, unregisters the instance key, and exits.
- Repository verification enforces exactly one executable project and prohibits prototype PowerShell references in runtime source.

Commands and outcomes:

- Debug x64: build succeeded with 0 warnings/errors; Core 47/47 and toolchain 1/1 tests passed.
- Release x64: Core 47/47 and toolchain 1/1 tests passed.
- `dotnet format SteamStation.sln --verify-no-changes --no-restore`: exit 0.
- `scripts\Verify-Repository.ps1`: exit 0; 74 text files checked, including untracked files.
- Earlier packaged-debug verification used temporary Developer Mode; it was removed. The supported unpackaged application and conventional installer do not use it.
- Packaged app acceptance: tray-only launch passed; a second activation redirected to the original PID; a `TaskbarCreated` broadcast left the process healthy; `--exit` closed it cleanly. The compact Settings window also launched responsively and exited cleanly.
- Runtime acceptance exposed and corrected two XAML-only failures: missing WinUI control resources and unsupported placeholder icon names.

Independent review:

- Enforced an outer cleanup deadline and added an ignoring-cancellation test.
- Added reversible pause/resume state with tests.
- Added state-specific native icon selection.
- Contained and logged exceptions at the native window-procedure boundary.
- Corrected one stale enum reference found on re-review.

## Milestone 2 - Settings, secrets, and diagnostics foundation

Status: complete; implementation, packaged runtime, automated gates, and independent review pass.

Acceptance evidence:

- Versioned strongly typed settings include General, displays, control, input, timings, preserved extension data, validation, and an explicit v0-to-v1 migration that is persisted.
- Settings save atomically under LocalAppData; corrupt or invalid documents are moved aside and safe defaults are returned with a visible recovery message.
- The Home Assistant token is replaced/deleted atomically in a separate DPAPI CurrentUser file and is never stored in settings. UI token status does not decrypt it.
- Structured JSON-line logs rotate by size/age/count and redact bearer headers, sensitive JSON fields, and credential-bearing URLs.
- The last-operation journal is atomic and redacted. Diagnostic export produces a redacted ZIP containing settings, journal, logs, and non-sensitive system summary, never the DPAPI file.
- Compact General, Device control, and Diagnostics pages save settings, manage the protected token, show recovery/last-operation state, and export diagnostics.
- Import reads only an explicitly selected JSON snapshot, shows a redacted confirmation preview, preserves unknown non-secret data, drops/redacts secret fields, requires display recalibration, and never modifies or executes the source.

Verification evidence:

- Focused Windows integration suite: 21/21 tests pass for round-trip, corruption recovery, persisted migration, DPAPI replacement/deletion, URL validation, redaction, rolling logs, journal/export, and import behavior.
- Packaged M2 Diagnostics page launched responsively without new runtime errors and exited cleanly.
- Independent review findings on actual prototype input names, nested/query secret redaction, structural corruption recovery, and complete timing bounds were fixed with regression tests.

## Milestone 3 - Provider framework and initial Home Assistant providers

Status: complete; implementation, all gates, and independent review pass.

Acceptance evidence:

- Provider descriptors, versioned settings, capability matching, validation/test results, and an implemented-only catalog are in Core.
- The Home Assistant transport scopes optional untrusted TLS to the configured host, obtains the DPAPI token per request, sends bearer auth, and enforces cancellation-aware timeouts.
- API health, state/entity discovery, capability inference, deterministic recommendation ranking, and user override-ready results are implemented without assuming both remote and media-player entities.
- Home Assistant power on/off and continuously settled off/standby verification are implemented; unavailable/transient states never count as success.
- Home Assistant source selection and script input providers send typed service calls.
- The compact Device control page exposes only Home Assistant, supports connection test/discovery, and shows only installed compatible input choices.

Verification evidence:

- Home Assistant focused suite: 15/15 tests pass for auth, failure, timeout, TLS host boundary, missing entity types, ranking/catalog, transient and unavailable states, and source/script calls.
- No display action is connected to provider test or discovery.
- Review corrections add verified power-on stability, advertised-feature filtering, discovered non-editable entity selectors with refresh and tested persistence, read-only entity testing, and descriptor-service UI boundaries.

## Milestone 4 - Steam detection

Status: complete. Pure multi-signal classification, lifecycle-safe WinEvent observation, periodic reconciliation, configurable debounce, Diagnostics state, runtime enable/disable, pause preservation, missed-event/crash/cancellation tests, and clean hook disposal are implemented. Focused suite: 10/10.

## Milestone 5 - Display subsystem

Status: complete. QueryDisplayConfig enumerates stable monitor paths, calibration accepts exactly two connected screens, and switching activates one exact calibrated path. Current mode/HDR are queried; reported modes drive the UI. The minimum floor and independent preserve-width, preserve-height, preserve-refresh, and preserve-HDR safeguards select only compatible modes and verify settled results. Every topology change snapshots and restores exact per-screen resolution, refresh, and HDR. Pointer parking is target-relative and Win+P recovery is documented.

Live evidence: a SteamStation-only target/desktop cycle passed. The strengthened regression compared desktop width, height, refresh, and HDR before/after and restored them exactly. An initial test exposed Windows restoring 60 Hz; the user corrected it manually, snapshot restoration was implemented, and the repeated test passed without recurrence.

## Milestone 6 - Input providers

Status: complete. No-change, Home Assistant source/script, generic Google/Android remote keys, and named TCL Google TV providers are capability-registered. Invalid/empty settings cannot test successfully; persistence follows successful testing or explicit untested acceptance. TCL sends HOME, waits, sends F3, waits for the overlay, sends exactly `3 + (HDMI N - 1)` rights, then confirm. Provider/order/formula tests pass.

## Milestone 7 - End-to-end coordinator

Status: complete. Automated verification and a full unpackaged external-hardware cycle pass. New intent cancels older intent while a semaphore prevents overlap. Every request builds an immutable provider graph from current settings. Enter composes verified power, input, exact display, granular quality, and pointer stages; attempted power is compensated on failure. Leave restores the desktop before three bounded settled-off attempts. Return to desktop works without Home Assistant configuration. Transition journal, tray state, errors, compensation, reversal, retry, and ordering tests pass.

## Milestone 8 - Setup and startup

Status: implementation and unpackaged UI verification complete; target-account sign-in observation remains listed in `docs/acceptance-checklist.md`. Compact navigation follows Device control, Displays, Input selection, General, and Diagnostics. First-run Back/Next controls use a visually separated footer; only the last step says Finish setup. General provides the completion summary. Automatic monitoring is blocked until required setup is complete. Conventional current-user startup registration, General-page enable/disable, Windows Startup apps access, `--startup` tray-only activation, keyboard-native controls, compact scaling, and theme-aware WinUI resources are implemented.

## Milestone 9 - Package and release candidate

Status: complete. Self-contained unpackaged x64 publishing, stable version/assets, conventional per-user Inno Setup wizard, current-user startup registration, CI restore/format/test/installer/checksum flow, separate PDB symbols, fast no-install development launch, installation/recovery guidance, and release notes are present. `createdump.exe` and the unused Windows App SDK `RestartAgent.exe` are excluded and the installer build requires exactly `SteamStation.exe` in the application payload. No certificate, Developer Mode, package identity, or administrator access is required.

## Milestone 10 - Cutover

Status: repository cutover implementation complete; final live cutover is not claimed until the unchecked acceptance evidence is observed. Runtime source has no prototype script/process/reference, repository verification enforces one executable project, and SteamStation invokes direct Windows APIs. No prototype command was executed. Script-launch cutover and movement of superseded scripts remain intentionally outside the SteamStation directory and require explicit separate user action; no parent-repository file was changed.

## Consolidated verification and review

- Release suites: 116/116 pass (Core 66, Windows 24, Home Assistant 15, Steam 10, toolchain 1).
- Format verification and repository one-executable/no-prototype invariant pass.
- `scripts/Build-Installer.ps1` produces the self-contained conventional `SteamStation-Setup.exe`, verifies exactly one application executable, and emits SHA-256. CI publishes Setup.exe and retains PDBs separately.
- The earlier MSIX install/repair/uninstall experiment was removed from the release design. Conventional setup install, installed launch, and uninstall are verified separately; it creates no certificate or Developer Mode state.
- Live display inventory found exactly two connected stable monitor identities; a bounded target/desktop cycle and exact quality restore passed.
- Initial independent final review reported display identity/quality/HDR, recovery, freshness, timing, validation, pause, formatting, and packaging gaps. The implementation was corrected; later review findings on tested-device persistence, signing reproducibility, responsive layout, symbols, and evidence wording were also corrected.
- Prototype functionality remains accepted from the user as baseline; prototype commands were not repeated.
- Live app cycle (2026-08-09): imported the legacy configuration and re-protected its token with SteamStation DPAPI; no prototype command ran. Big Picture entry completed TV power, TCL HDMI 1, calibrated TV display, quality policy, and pointer stages. Big Picture exit automatically restored the desktop and verified TV-off.
- The live cycle exposed and corrected three integration defects: publish output omitted generated WinUI resources/assets, generic `Steam` windows prevented exit detection, and TCL setups needed the user-configured remote entity for power-off/verification. No entity ID is hard-coded.
- Read-only post-cycle inventory: XG32UCWMG active at 3840x2160 @ 240 Hz with HDR; Beyond TV inactive.
- Final compact-settings polish replaced free-text Home Assistant entity fields with refreshed discovery selectors and split minimum play quality into independent width, height, refresh-rate, and HDR controls.
