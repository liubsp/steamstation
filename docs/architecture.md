# Architecture

SteamStation is one Rust program with two parts. The tray app shows the state
and passes on what the user asks for. The engine owns the settings and does
the switching, on a thread of its own.

```text
tray app                          engine
  tray icon,    ── commands ──▶     settings,         ──▶ Windows displays and sound
  popup,                            Steam watcher,    ──▶ Home Assistant ──▶ TV
  Settings      ◀─── state ────     switches
```

`src/protocol.rs` holds the commands and the state. After each change the
engine sends its whole state, so the app keeps nothing that could disagree
with it.

To stop the engine, the app closes the channel of the commands. Entering Play
mode is then given up and the desktop brought back; a return to the desktop is
finished. The app waits up to 25 seconds for that. If the engine fails, it
brings the desktop back too, and the app asks the user to start it again.

## The tray app

[CPUI](https://crates.io/crates/cpui) draws the windows.

- `station`: the engine's state as the tray shows it: icon, tooltip, and which
  problems are worth a notification.
- `ui`: the event loop, the popup and the pages of Settings. The views take a
  state and return actions, so tests and screenshots draw them without a
  window.
- `windows`: the native side: tray icon, hidden window, single instance,
  startup entry.

One app runs per sign-in session. A second launch posts its request to the
first one's hidden window and ends.

## The engine (`src/engine/`)

- `station` runs the tasks and holds what they share, `commands` carries out
  what the app asks for, and `view` and `status` make the state out of it.
- `switching` runs one switch at a time, step by step. A newer request replaces
  the running one, and what that left half way is brought back first.
  `tv_power` and `play_sound` are steps with more to them, and `tv_tests` are
  the tests in Settings.
- `sound_devices` holds which saved sound device is which connected one.
- `steam_watch` decides what Big Picture's opening and closing mean; `steam`
  finds its window from window events, with a slow check behind them. A change
  counts once it has held two seconds.
- `displays` and `sound` change what Windows shows and plays.
  `displays/layout` holds the decisions, apart from the calls, so that tests
  reach them.
- `home_assistant` is the REST client, `tv` turns the TV on and off and selects
  the input of a TCL TV, and `health` checks both every minute.
- `settings`, `settings_store`, `token`, `journal`, `log` and `diagnostics` keep
  the data.

The tasks share one thread, so no two change the state at once. Calls into
Windows that block run on other threads, and a change of the displays that was
given up ends before the next begins (`blocking`).

The tests in `src/engine/tests/` send commands and check states, against a
made-up PC and a fake Home Assistant.

## Entering and leaving Play mode

1. Home Assistant turns the TV on and confirms that it is ready.
2. The key sequence selects the HDMI input. It waits two seconds after the TV
   is ready, presses Home twice (the first may only wake the TV or leave another
   input), then opens the input list with F3.
3. Windows shows the play screen alone, with the resolution, refresh rate and
   HDR that Settings fix.
4. The sound goes to the first connected device of the list, and the pointer
   to the corner.
5. Big Picture is found again, maximized and brought to the front.

Leaving shows every connected display but the play screen, restores the sound,
and then turns the TV off. A failed entry leaves the same way, but keeps the TV
on if no other display could be turned on.

A TV that was told to turn off may still say that it is on, and ignore being
turned on. So turning it off always runs to its end, and entering Play mode
waits for that.

HDMI sound devices come and go for some seconds after a change of the screens,
and Windows plays through others meanwhile. So in both directions a task beside
the switch looks for the wanted device four times a second, for 30 seconds, and
no switch or exit waits for more than its first look. It ends when the user seems
to have chosen another device. Windows doesn't tell who moved the default, so
that is a guess: a move counts as the user's if both devices were there for two
seconds and it lasts for one. In doubt it was Windows, and the task goes on.
Windows also gives one device several ids, and uses now this one and now that. A
saved id that is not connected therefore stands for a connected device of the
same name.

The device to go back to is saved when Play mode begins, and read again right
before the screens change, as a sleeping monitor may have woken meanwhile. It is
forgotten once it is in use again or did not come back in time. If the engine
ends before that, the next start on the desktop looks for it again.

The play screen is known by the path of its monitor device, which is kept while
it is disconnected. All other displays are the desktop, so they need no setting.

## Data

`%LOCALAPPDATA%\SteamStation` holds the settings as JSON, replaced atomically,
the logs, the journal of switches, and the Home Assistant token, encrypted with
DPAPI for the user.

Version 2.0.0 can still read the settings: their schema is the same, and
properties that this version doesn't know are kept.
