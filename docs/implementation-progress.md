# Implementation progress

This ledger contains no credentials, private endpoints, entity IDs, machine names,
or personal paths.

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
  package identity `org.steamstation.app`, and development publisher are pinned.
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

Remaining work:

- Milestones 1–10, packaging, installation lifecycle, and final repeated
  SteamStation real-hardware acceptance remain. Milestone 0 is not a handoff.

## Milestone 1 - Solution, tray shell, and single instance

Status: complete pending final independent review; all implementation and acceptance gates pass.

Acceptance evidence:

- The self-contained solution contains Core, the WinUI app, five initial provider libraries, and tests. Only `SteamStation.App` is executable.
- Dependency injection, JSON-line logging, cancellation ownership, enforced shutdown timeout, and global exception boundaries are implemented.
- `AppInstance` redirects later activations to the captured UI dispatcher.
- `Shell_NotifyIconW` provides state-specific icons/tooltips, native menu commands, pause/resume state restoration, and `TaskbarCreated` recovery.
- The compact, minimal Settings window is created on demand with narrow navigation and General, Displays, Device control, Input selection, and Diagnostics placeholders.
- Exit cancels application lifetime, performs bounded cleanup, removes the tray icon, closes the window, unregisters the instance key, and exits.
- Repository verification enforces exactly one executable project and prohibits prototype PowerShell references in runtime source.

Commands and outcomes:

- Debug x64: build succeeded with 0 warnings/errors; Core 47/47 and toolchain 1/1 tests passed.
- Release x64: Core 47/47 and toolchain 1/1 tests passed.
- `dotnet format SteamStation.sln --verify-no-changes --no-restore`: exit 0.
- `scripts\Verify-Repository.ps1`: exit 0; 74 text files checked, including untracked files.
- Windows Developer Mode was enabled with explicit user authorization for debug-package registration.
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

- Home Assistant focused suite: 13/13 tests pass for auth, failure, timeout, TLS host boundary, missing entity types, ranking/catalog, transient and unavailable states, and source/script calls.
- No display action is connected to provider test or discovery.
- Review corrections add verified power-on stability, advertised-feature filtering, selectable/manual entity override with persistence, read-only entity testing, and descriptor-service UI boundaries.

## Milestones 4-10

Status: not started. Continue batched implementation with one review/gate/commit cycle per milestone; do not push.