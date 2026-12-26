# Using SteamStation

## Set up

Settings open on the first start. The Overview page lists what is left:

1. **Play screen**: choose the display that is the TV. SteamStation never
   guesses it. Under *Picture in Play mode* you can fix the resolution, the
   refresh rate and HDR; what you leave as it is, Windows decides. The choices
   of a display that is off are those it had when it was last on.
2. **TV control**: enter the address of Home Assistant and a long-lived access
   token, choose the TV's remote and the HDMI port, then run both tests. A
   successful switch counts as a test, too. The power test turns the TV off
   again, so it doesn't run while the TV is the only screen in use.
3. **Sound** is optional: Play mode uses the first device of the list that is
   connected, and Desktop goes back to the one used before. HDMI devices can
   appear some seconds after the picture; SteamStation looks for them for 30
   seconds after a switch. A device you choose in Windows meanwhile stays; if it
   had only just been connected, choose it again. With an empty list SteamStation
   leaves the sound alone, in Play mode and on the way back.

   Windows may list a TV or monitor under several ids. SteamStation takes
   devices of the same name for one, unless they are connected at the same time.

Everything is saved as you change it, except the access token, which waits
for **Store**. It is encrypted for your Windows account and appears in no
exported file.

## Modes

**Play mode** turns the TV on, selects its input, shows only the play screen
and brings Big Picture to the front. **Desktop** shows every other connected
display and turns the TV off. With *Automatic switching* on, the mode follows
Big Picture. With it off, a Play mode you started from the tray still ends when
Big Picture closes. While SteamStation returns to the desktop because you chose
it, and for 5 seconds after, it takes no notice of Big Picture opening: close
and open it again, or choose Play mode.

Choosing the other mode during a switch turns it back. If the TV is still
turning off then, Play mode waits for that. When Play mode can't be
reached, SteamStation returns to the desktop and says why. Exiting while it
enters Play mode brings the desktop back too; once in Play mode, it stays.

The tray icon shows the desktop, Play mode, a switch in progress or a problem.
SteamStation checks Home Assistant every minute without changing anything on
the TV.

## Command line

`SteamStation.exe` hands these to the running app, or starts it with them:

| Option | |
| --- | --- |
| none | Open Settings |
| `--enter-tv` | Enter Play mode |
| `--desktop` | Return to the desktop |
| `--toggle-monitoring` | Turn automatic switching on or off |
| `--diagnostics` | Open the page that saves diagnostics |
| `--tray` | Start without opening Settings |
| `--exit` | Exit, and wait until it has |

## Export and import

General, *Export* saves the settings to a file, without the access token.
*Import* reads such a file, shows what it does, and replaces the settings only
once you confirm. Then choose the play screen and run the TV tests again.

## When something goes wrong

- **No usable picture**: press Win+P and choose a layout. If SteamStation still
  runs, choose Desktop in its popup.
- **The sound stayed on the TV**: choose Desktop again, or pick the device in
  Windows. Windows has no documented way for a program to change the device, so
  an update of Windows may stop SteamStation from doing it.
- **"SteamStation can't switch now"**: exit SteamStation and start it again. If
  the screens are wrong then, choose Desktop.
- **Something else**: General, *Diagnostics* saves the logs and settings
  without tokens.

## Update and uninstall

Run a newer installer over the old one. Settings and the token stay. Uninstall
in the Windows settings under Installed apps; `%LOCALAPPDATA%\SteamStation`
stays until you delete it.
