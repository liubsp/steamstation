# Installation and recovery

Run `SteamStation-Setup.exe` and follow the familiar per-user wizard. The default location is `%LocalAppData%\Programs\SteamStation`; no administrator access, Developer Mode, package registration, or certificate installation is required.

The wizard creates a Start-menu shortcut and an Installed apps entry. Desktop shortcut and Start with Windows are optional. The same startup setting remains available on the app's General page and uses the current user's standard Windows Run registration.

Open SteamStation, complete Device control, Displays, and Input selection, test the choices, then enable automatic Steam monitoring.

The tray menu provides Return to desktop even when Home Assistant or the network is unavailable: the desktop display is restored before TV shutdown is attempted. If display recovery is ever needed without SteamStation, press Win+P, choose the normal desktop screen with the arrow keys, and press Enter.

Uninstall from Settings > Apps > Installed apps > SteamStation. Application settings and the encrypted token under `%LocalAppData%\SteamStation` are retained so reinstall/upgrade keeps configuration; delete that folder manually only for a full data reset.

For development, run `scripts\Run-Development.ps1`; installation is not needed.