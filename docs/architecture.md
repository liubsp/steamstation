# Architecture

SteamStation is two programs. The tray app shows the state and passes on what
the user asks for. The engine is its child process without a window; it owns
the settings and does the switching.

```text
SteamStation.exe  ── commands ──▶  SteamStation.Engine.exe ──▶ Windows displays and sound
  tray, popup,                       settings, Steam watcher, ──▶ Home Assistant ──▶ TV
  Settings        ◀── state ─────    transitions
```

They talk in JSON lines over the engine's standard input and output. After
each change the engine sends its whole state, so the app keeps nothing that
could disagree with it. The end of its input tells the engine to finish. When
the engine ends on its own, the app says so and starts it again.

The protocol is `src/SteamStation.Engine/Protocol.cs` and
`app/src/protocol.rs`. The examples in `tests/fixtures/engine/` hold both to
the same shape.

## The tray app (`app/`)

Rust, with [CPUI](https://crates.io/crates/cpui) for the windows.

- `station`: the engine's state as the tray shows it: icon, tooltip, and which
  problems are worth a notification.
- `engine`: runs the engine and carries the lines.
- `ui`: the event loop, the popup and the pages of Settings. The views take a
  state and return actions, so tests and screenshots draw them without a
  window.
- `windows`: the native side: tray icon, hidden window, single instance,
  startup entry.

One app runs per sign-in session. A second launch posts its request to the
first one's hidden window and ends.

## The engine (`src/`)

- `SteamStation.Engine`: the protocol, the commands on settings, and when to
  switch.
- `SteamStation.Core`: settings, their validation, and the coordinator that runs
  a switch step by step, one at a time; a newer request cancels an older one.
- `SteamStation.Windows`: displays, sound, DPAPI token storage, settings file,
  logs, diagnostics, import.
- `SteamStation.Triggers.Steam`: finds the Big Picture window from window events,
  with a slow check behind them. A change counts once it has held two seconds.
- `SteamStation.HomeAssistant`, `SteamStation.GoogleTv`, `SteamStation.Tcl`: the
  REST client, the shared Google TV contracts, and the key sequence that selects
  an HDMI input on a TCL TV.

## Entering and leaving Play mode

1. Home Assistant turns the TV on and confirms that it is ready.
2. The key sequence selects the HDMI input. It waits two seconds after the TV
   is ready, presses Home twice (the first may only wake the TV or leave another
   input), then opens the input list with F3.
3. Windows shows the play screen alone, with the resolution, refresh rate and
   HDR that Settings fix.
4. Big Picture is found again, maximized and brought to the front.
5. The sound goes to the first connected device of the list.

Leaving shows every connected display but the play screen, restores the sound,
and then turns the TV off. A failed entry leaves the same way.

The play screen is known by the path of its monitor device, which is kept while
it is disconnected. All other displays are the desktop, so they need no setting.

## Data

`%LOCALAPPDATA%\SteamStation` holds the settings as JSON, replaced atomically,
the logs, the journal of switches, and the Home Assistant token, encrypted with
DPAPI for the user.
