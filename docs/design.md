# SteamStation product design

SteamStation makes a Windows gaming PC behave like a console when Steam Big Picture is visible, while preserving a normal multi-monitor desktop the rest of the time.

## Product behavior

- Automatic monitoring is one persisted on/off choice, available as the same labeled checkbox in General and the tray menu.
- A short, equal stabilization delay in both directions is internal and intentionally not user-configurable.
- Play mode powers the configured screen, selects the known-working TCL Google TV HDMI input, shows only the explicitly selected Play screen, applies optional exact pins, then maximizes and focuses Steam Big Picture after the display change.
- Desktop mode shows every connected screen except the Play screen, then verifies Play-screen power-off.
- The tray and General page expose the same quick actions: Enter Play mode, and Enter Desktop mode. With monitoring on, opening or closing Big Picture lets detection perform the transition. With monitoring off, the same action performs the transition explicitly.
- The tray icon represents operating state, not whether automatic monitoring is enabled.
- Once Play mode setup is complete, the app polls Home Assistant every 60 seconds (each request times out after 10 seconds) without changing any device. It checks that the API answers, the token is accepted, and each configured entity exists; an entity whose state is `unavailable` is a problem (a TV that is off reports `off`), while `unknown` is fine. Two consecutive failures show the Error icon with the reason in the tooltip and as a disabled tray menu line: "Home Assistant is unreachable", "Home Assistant rejected the saved token", "TV remote X is unavailable in Home Assistant", "Entity X was not found" or "Entity X returned no state". The first success clears it. Checks pause during a transition. A failed transition keeps its own short reason (for example "Play mode failed: the TV did not become ready (Home Assistant reports the TV as unavailable).") in the tooltip and as the first tray menu line until the next successful transition; a request replaced by a newer one is not a failure and changes nothing. The Play state returns when a health issue clears.
- Sign-in launches use the persisted "Start minimized to tray" preference, checked by default. Manual launches open settings. Explicit `--tray` and action commands keep their behavior, regardless of this preference.

## Settings experience

The compact settings window opens at 1000 x 900 and uses General, Displays, and Play screen control in that order.

General contains the automatic-monitoring checkbox, sign-in startup, notifications, portable settings snapshots, and redacted diagnostics export. Displays requires an explicit Play-screen selection and never auto-selects one. A disconnected saved screen remains visible as unavailable. Current display settings and supported choices are discovered automatically; optional Resolution, Refresh rate, and HDR selectors default to the detected current values and can each be set to Not pinned. Unsupported or unavailable choices are disabled. Desktop screens require no selector.

While the Play screen is off or disconnected its settings cannot be read, so each time it is readable SteamStation saves its supported resolutions, refresh rates, and HDR support. When it is not readable, the pin selectors are filled from that saved snapshot and stay enabled, so pins can be set while the TV is off; the status text says the options come from the last time the screen was readable. A pin saved offline is applied as usual on the next Play entry. With no snapshot yet, the selectors behave as before: disabled until the screen can be read. Enable Play screen and detect settings remains available.

Audio output is an ordered priority list on the Displays page. Add offers connected devices together with remembered ones, marked "not connected", with a Forget button for a selected not-connected one; entries can be moved up or down and removed, and adding a connected device also remembers it. A remembered device that is not connected can be forgotten from the add picker. If audio devices cannot be listed, the page shows an inline message and keeps the saved list. When Play mode starts, the default output is set to the first connected device in the list and the previous default is remembered; with no connected entry the output is left alone. Devices that belong to a display (HDMI or DisplayPort audio) can appear a few seconds after the display switch, so for up to 30 seconds after Play mode is ready SteamStation re-checks every second and switches to a connected entry that ranks above the one in use, keeping the original previous output as the restore point. Returning to the desktop restores the remembered output, and if that was interrupted the restore is retried on the next return. Windows has no documented interface for changing the default output device, so SteamStation uses an undocumented one; a Windows update could change its behavior, in which case the output stays unchanged and the failure is reported.

"Start minimized to tray" sits beside "Start when I sign in" and saves automatically. It affects sign-in window visibility only, without changing whether Windows starts SteamStation. Settings schema 6 adds the preference while preserving the existing setup.

Play screen control clearly separates generic Home Assistant connection settings from a selectable control method. The only current method, Google TV (TCL), uses one discovered `remote.*` entity for power, readiness, and HDMI navigation, followed by the HDMI number and a focused test button. Future verified methods can expose different options below the selector.

Required inputs are marked. A compact Status list at the top-right remains visible across pages with one coloured line per check: Home Assistant (Connected, Unreachable, Token rejected), TV remote (the live state: Off, On, Unavailable, Not found), Play screen (Selected, connected or not; not connected is normal while the TV is off), Last switch (the last result, or the failure reason until the next success; after a restart the persisted transition journal with its age, shown as Interrupted when a run never finished, without turning the tray icon red). It reads the latest health result when the window opens and runs one check if that result is older than 30 seconds; it adds no polling. The saved verified flags only gate setup completion. Status appears beside the controls it describes, with successful checks in green and failures in red. Ordinary settings save immediately. The Home Assistant token requires an explicit Store or Replace action, and navigating away or closing with an entered-but-unstored token prompts Store, Discard, or Keep editing.

## Persistence and privacy

Settings use atomic JSON in Local AppData. Stable device and entity identifiers are configuration, not hard-coded assumptions. The Home Assistant token uses current-user DPAPI. Settings snapshots omit it; diagnostic ZIPs redact it and ask where to save.

## Reliability

Steam detection is driven by targeted Windows window events with a five-second reconciliation fallback, avoiding continuous high-frequency scanning. Home Assistant readiness and shutdown tolerate delayed state through polling and consecutive confirmations. Display mode pins are exact and are applied only when configured. Failures are reported clearly, and failed Play entry attempts Desktop recovery in the same binary.
