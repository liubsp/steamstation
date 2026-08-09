# Acceptance checklist

- [x] One self-contained SteamStation binary; no PowerShell runtime or recovery executable.
- [x] Conventional per-user `SteamStation-Setup.exe`; no MSIX, certificate trust, or Developer Mode.
- [x] General, Displays, and Play screen control navigation with immediate persistence and entered-token protection.
- [x] One automatic-monitoring setting shared by the General checkbox and checked tray item; icon unaffected.
- [x] Targeted Steam window events, equal internal stabilization delay, and low-frequency reconciliation.
- [x] Explicit Play-screen selection retained across disconnect/reconnect; no automatic selection.
- [x] Play-only and all-other-desktop topology supports two or more connected screens.
- [x] Automatic current-mode detection and supported optional resolution, refresh-rate, and HDR pins.
- [x] Big Picture is re-located, maximized, focused, and verified after the Play-screen topology change.
- [x] Home Assistant URL/token guidance, automatic API verification, persistent friendly entity labels, refresh/status controls, and DPAPI token storage.
- [x] Only the verified TCL Google TV HDMI strategy is exposed.
- [x] User-selected settings snapshot and redacted diagnostics destinations.
- [x] Debug build: 0 warnings and 0 errors; automated suite: 116 passed.
