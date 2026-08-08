# Acceptance checklist

This checklist captures the proven baseline without retaining private machine
data. Automated fixture checks supplement, but never replace, the live items.

## Enter play mode

- [ ] Detect stable Big Picture without launching Steam repeatedly.
- [ ] Serialize one transition: power on, settle, select input, activate TV,
  enforce minimum quality, then park the pointer.
- [ ] TCL sequence sends `HOME`, `F3`, then exactly
  `3 + (HDMI number - 1)` right presses after the overlay delay, then OK.
- [ ] A current mode better than the minimum is never reduced; HDR is never
  turned off by policy.

## Return to desktop

- [ ] Restore the desktop display before any network-dependent shutdown.
- [ ] Confirm power-off only after `off` or `standby` remains stable.
- [ ] Reject `unavailable`, `unknown`, empty, and transient `off` as success.
- [ ] Bound retries and clearly report an unverified shutdown.
- [ ] SteamStation ships one executable and invokes no prototype PowerShell; Return to desktop works without network, and standard Windows `Win+P` recovery is documented.

## Reliability and lifecycle

- [ ] Rapid reversals never overlap transitions and compensation is ordered.
- [ ] Steam exit/crash, HA failure, sleep/resume, display reconnect, Explorer
  restart, app restart, and sign-out follow the design recovery rules.
- [ ] Tray restoration, second activation, startup state, accessibility, and
  keyboard/scaling/theme checks pass live.
- [ ] Clean install, upgrade, installed launch, startup, repair, uninstall, and
  retained-user-data policy are verified on Windows 11 x64.
- [ ] Repeated real TV cycles retain selected resolution, refresh, and HDR.
