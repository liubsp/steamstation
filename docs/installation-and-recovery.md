# Installation and recovery

Run `SteamStation-Setup.exe` and follow the per-user wizard. The default location is `%LocalAppData%\Programs\SteamStation`; no administrator access, Developer Mode, package registration, or certificate installation is required.

The wizard creates a Start-menu shortcut and an Installed apps entry. A desktop shortcut and Start with Windows are optional. Startup can also be changed on General.

General has a separate, default-checked "Start minimized to tray" option beside "Start when I sign in". It saves automatically and controls only sign-in launches. Uncheck it to open settings at sign-in. Manual launches still open settings, and `--tray` always stays in the tray. Explicit action commands keep their behavior. Upgrading preserves existing settings and enables this preference by default.

In SteamStation, configure General, explicitly select the Play screen under Displays, then configure Home Assistant power and TCL input under Play screen control. Required inputs are marked. Enable `Monitor Steam Big Picture automatically` from General or the identically named checked tray item.

Pins can be set while the Play screen is off, using the options saved the last time it was readable; enable the screen once to capture them. Under Audio output on Displays, list devices in priority order (the add picker also lists remembered devices that are not connected, and can forget them): Play mode switches to the first connected one and returning to the desktop restores the previous output. If the sound is on the wrong device after an interrupted run, return to desktop from the tray to retry the restore, or choose the device in Windows sound settings. SteamStation changes the output through an undocumented Windows interface.

Return to desktop remains available in the tray. It activates every connected screen except the saved Play screen before TV shutdown is attempted. If native recovery is needed while SteamStation is unavailable, press Win+P and select a usable Windows layout.

Uninstall from Settings > Apps > Installed apps > SteamStation. Settings and the encrypted token under `%LocalAppData%\SteamStation` are retained for reinstall/upgrade; delete that folder manually only for a full data reset.

For development, run `scripts\Run-Development.ps1`; installation is not needed.
