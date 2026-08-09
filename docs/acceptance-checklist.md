# Acceptance evidence

This file separates verified results from live scenarios that have not been rerun. The working PowerShell prototype is accepted as the behavioral baseline and was not executed during SteamStation verification.

## Verified

- [x] Release automated suites pass: Core 66, Windows 24, Home Assistant 13, Steam 10, toolchain 1 (114 total).
- [x] Formatting, repository portability, one-executable-project, and no-prototype-runtime-reference gates pass.
- [x] Steam classification, debounce, crash/cancellation reconciliation, coordinator ordering, compensation, reversal, retry, HA failure, settled-off, provider input sequences, migration, and redaction are covered by automated tests.
- [x] Unpackaged tray launch, single-instance redirection, Explorer tray recreation, Settings activation, clean exit, and same-version repair/update were exercised.
- [x] Conventional per-user setup install and uninstall were exercised.
- [x] A SteamStation display target/desktop cycle restored desktop width, height, refresh rate, and HDR exactly after an initial 60 Hz regression was fixed.
- [x] The installer build enforces exactly one application executable, `SteamStation.exe`, and emits the Setup.exe SHA-256.
- [x] No package registration, Developer Mode, or certificate trust is used by the conventional installer. Earlier temporary MSIX state was removed.

## Not recorded as live SteamStation passes

The following design-matrix scenarios are implemented and automated but were not all exercised end to end against real external services/hardware in this run. They must not be inferred from the prototype baseline or automated results:

- [ ] Installed Steam detection through HA power/input, display activation, pointer parking, desktop restore, and settled TV-off as one complete app-driven cycle.
- [ ] Live TCL navigation timing and the configured real HDMI input.
- [ ] Rapid live reversal, Steam crash during transition, and Home Assistant outage during a real device cycle.
- [ ] Sleep/resume, display disconnect/reconnect, and conventional sign-in startup behavior on the target account.
- [ ] Repeated real-TV soak cycles and stable-release observation.

These unchecked observations are release/cutover evidence, not missing runtime components. Do not mark them complete without an observed result.