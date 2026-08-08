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

## Milestones 1–10

Status: not started. Execute in design order, implement in the coordinator, use
independent read-only reviewers, create one local commit after each accepted
milestone, and do not push unless explicitly requested.
