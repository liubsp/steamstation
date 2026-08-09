> Historical implementation-orchestration prompt. It records the constraints used to build SteamStation; use README.md and the linked current-state docs for development, release, installation, and acceptance status.

# SteamStation implementation kickoff prompt

Copy the prompt below into a new Codex task whose workspace is either the repository currently containing `steamstation/` or the future standalone SteamStation repository.

---

Implement **SteamStation** completely and to production quality. SteamStation is a free, unofficial, open-source Windows utility that makes console-like Steam gaming easy on a dual-purpose PC.

This is a persistent implementation task, not a request for a scaffold, prototype, partial milestone, design review, or progress-only handoff. Completion means satisfying the full project definition of done in the design, including every milestone, independent review, automated verification, packaging, installation, and final live functional acceptance. Continue working while safe in-scope progress remains.

## Locate the application root

- During incubation, if `./steamstation/docs/design.md` exists, use `./steamstation` as the application root.
- After extraction, if `./docs/design.md` exists, use the current repository root.
- If neither exists, stop and report the missing design rather than inventing a layout.

Refer to the resolved directory as `<APP_ROOT>`. Never hard-code a developer-specific absolute path, the parent repository name, or the presence of a sibling directory.

## Read before acting

1. Read `<APP_ROOT>/docs/design.md` completely. It is the source of truth for architecture, supported providers, behavior, security, packaging, testing, milestones, review procedure, verification evidence, and completion.
2. Locate and read every applicable `AGENTS.md` and repository instruction.
3. Inspect baseline Git status and preserve all unrelated changes.
4. During incubation, treat the sibling `tv-mode/` PowerShell source as a read-only behavioral reference and acceptance oracle. Never execute or modify its commands, depend on it at runtime/build/test/package time, expose its secrets, or assume it will exist in the standalone repository.

An explicit user confirmation that the existing prototype is fully functional is accepted as Milestone 0 baseline evidence. Do not spend implementation time repeating live prototype transitions solely to re-prove the oracle. Apply live hardware gates to the corresponding new SteamStation implementation and final cutover.
5. Verify time-sensitive toolchain and platform decisions against current official Microsoft documentation before pinning versions.

Do not repeat or replace the design with a different architecture. If implementation reveals a genuine design defect, update the design deliberately, explain the reason in the evidence record, and review that change before relying on it.

## Execution requirements

Create a working plan containing every design milestone. Execute the milestones in dependency order and keep at most one milestone step in progress at a time. A milestone is only an internal checkpoint; completing one does not authorize stopping or presenting the app to the user.

The lead/root coordinator implements each slice directly and owns scope, the integrated plan, cross-cutting decisions, and final verification. Use separate reviewer sub-agents for independent read-only review. Do not delegate implementation to an implementer sub-agent. The lead must read the design and inspect the actual files itself; it must not blindly accept a reviewer summary.

For every coherent implementation slice, use this loop:

1. The lead records baseline Git status, bounded scope, acceptance criteria, affected architecture, and relevant risks.
2. The lead makes the smallest coherent change, edits only SteamStation files, runs focused checks, and records changed files, decisions, exact commands/results, and residual risks. It does not push, modify the working prototype, or expand scope.
3. The lead inspects the actual diff for scope and basic readiness before review.
4. A separate reviewer reads the relevant design sections and actual diff. Its initial pass is read-only: it does not fix the implementation it is judging.
5. The reviewer independently runs appropriate checks and reports findings with priority, file/line, impact, required correction, acceptance criteria verified, and checks it could not perform.
6. Classify findings as:
   - **P0:** destructive behavior, serious security exposure, or fundamentally unusable implementation;
   - **P1:** correctness failure or unmet milestone/project acceptance criterion;
   - **P2:** meaningful reliability, maintainability, accessibility, portability, or test gap;
   - **P3:** optional polish with no material functional or quality impact.
7. The lead applies actionable P0-P2 corrections. P3 items may be fixed or recorded without blocking.
8. The lead reruns affected tests plus the full milestone gate after corrections.
9. The reviewer performs a focused re-review, verifies the fixes, and checks for regressions.
10. Repeat until no P0/P1 remains and every P2 is resolved or the user has explicitly accepted a narrow documented exception.
11. The lead independently reviews the resulting diff and runs the milestone gate. “Looks good” from either sub-agent is not verification evidence.

Reviewer sub-agents share the filesystem but remain read-only. Never allow a reviewer to fix or approve implementation it authored. If reviewer sub-agents are unavailable, the lead performs a clearly separated read-only review pass with the same standards and records that limitation.

The reviewer must examine, where relevant:

- compliance with the design and current milestone exit criteria;
- accidental dependencies on the parent repository or working prototype;
- Core/infrastructure dependency direction and concrete provider leakage into Core or UI;
- whether capability filtering exposes only implemented, compatible providers;
- asynchronous races, cancellation, re-entrancy, event ordering, and overlapping transitions;
- native handle/delegate lifetime, UI-thread dispatch, Explorer restart, and deterministic cleanup;
- false success caused by transient Steam, display, Home Assistant, TV, or input state;
- recovery ordering and behavior when network/device operations fail;
- hard-coded paths, URLs, credentials, entity IDs, devices, brands, timing assumptions, or secrets in logs;
- installer, upgrade, startup task, accessibility, and plain-language setup behavior;
- whether tests prove meaningful behavior and failure paths instead of mirroring implementation details;
- build reproducibility and standalone-directory portability.

Review findings come first. If there are none, the reviewer must say so explicitly and still list residual risks and unverified functional checks.

Maintain `<APP_ROOT>/docs/implementation-progress.md` as a concise evidence ledger. For each milestone record status, acceptance criteria, key decisions, exact commands and outcomes, manual observations, review findings and resolutions, and remaining blockers. Do not put credentials, private URLs, entity IDs, personal paths, or other secrets in it.

## Autonomy and user interaction

### Authorization for required live verification

For this implementation, the user explicitly authorizes SteamStation verification to
temporarily operate the connected Windows displays and HDR state and to use the
configured Home Assistant connection to change TV power and input. Before the first
state-changing check, verify the app's Return to desktop behavior and the documented standard Windows `Win+P` recovery.
Keep every operation bounded, preserve redacted evidence, restore the desktop/device
state after each check, and stop on any unsafe or ambiguous condition. This authority
does not include trusting certificates, enabling startup, installing packages, changing
unrelated machine state, or exposing credentials without separate authorization.

Work autonomously through all milestones. Do not stop after scaffolding, compilation, a mock UI, a successful unit-test run, or an individual milestone. Do not ask the user to “take a look,” “try the current build,” or evaluate an incomplete application.

User interaction is appropriate only when:

- a required action needs new authority, such as installing tooling, trusting a development certificate, enabling a startup task, or operating external hardware;
- a material product choice is not defined by the design and cannot safely be inferred;
- final real-hardware acceptance is ready: all implementation, review, packaging, installation preparation, and agent-run checks have passed, and only a precise physical observation/action by the user remains.

When user action is unavoidable, ask for the smallest concrete action, explain what has already passed, what the action verifies, the exact expected result, and how you will continue afterward. A request for user participation is not project completion. Incorporate failures, return to implementation/review, and repeat verification.

Do not claim success for unavailable or skipped tests. Do not substitute source inspection for functional behavior.

## Repository and safety rules

- Make implementation changes only inside `<APP_ROOT>` unless the user explicitly expands scope.
- Preserve the working PowerShell prototype unchanged.
- Keep SteamStation self-contained and movable as a standalone repository.
- Do not reset, overwrite, or clean unrelated user work.
- Do not install SDKs, trust certificates, alter startup configuration, operate the TV/display/Home Assistant, or change other machine state without the authority required for that action.
- Use redacted or synthetic fixtures; never commit local credentials or device-specific secrets.
- Do not commit or push unless the user explicitly requests it.
- Use **SteamStation** consistently and do not reintroduce alternative names.

## Required verification behavior

Apply the design's verification requirements continuously, not only at the end. In particular:

- add meaningful automated tests with behavior-bearing changes;
- verify failure, delay, cancellation, retry, re-entry, cleanup, and recovery paths;
- run focused checks before review and broader milestone gates after fixes;
- distinguish unit/integration evidence from real Windows/Steam/TV/Home Assistant observations;
- verify the application directory independently of the parent repository;
- validate the complete MSIX install, upgrade, launch, startup setting, and uninstall lifecycle;
- perform repeated live end-to-end transitions before cutover;
- ship exactly one SteamStation executable, invoke no prototype PowerShell commands, verify Return to desktop, and document standard Windows `Win+P` recovery;
- run the complete final gate in the design after the last fix, not merely before final review.

If a command or manual check fails, diagnose and fix the cause rather than weakening the test or changing the expected result to match the implementation.

## Completion and final response

Do not send a completion response until every milestone and the design's project definition of done are satisfied. In particular, all required automated, Windows UI, Steam, display, HDR, Home Assistant, TV power/input, recovery, startup, installer, upgrade, uninstall, portability, and live-cycle checks must have verified results, with no unaccepted P0-P2 findings.

When—and only when—that is true, report:

1. the completed outcome and installed/runnable artifact;
2. milestone-by-milestone completion evidence;
3. automated and live verification results;
4. the implementer/reviewer loops and resolved findings;
5. installation, startup, recovery, and uninstall instructions;
6. any explicitly user-accepted exceptions;
7. final Git status and whether anything was committed or pushed.

If genuinely blocked, do not disguise the blocker as a handoff. State the exact unmet completion criteria, evidence gathered, attempts made, and smallest user/external action required to resume. Otherwise, continue implementing.

---
