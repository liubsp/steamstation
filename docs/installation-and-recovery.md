# Installation and recovery

SteamStation supports Windows 11 x64 and stores settings per Windows user. Install a trusted release by double-clicking its `.msix`. Private development packages require explicit trust in the development signing certificate before installation; never trust a certificate you did not obtain from the same trusted source as the package.

Open SteamStation from Start, complete Device control, Displays, and Input selection, test the choices, then enable automatic Steam monitoring. The sign-in option is off by default and Windows always controls its final state; if Task Manager disables it, re-enable it there.

The tray menu provides **Return to desktop** even when Home Assistant or the network is unavailable: the desktop display is restored before TV shutdown is attempted. If display recovery is ever needed without SteamStation, press **Win+P**, use the arrow keys to choose the normal desktop screen, and press Enter.

Uninstall from Settings > Apps > Installed apps > SteamStation. Windows leaves the per-user settings and encrypted token under the app's local package data for upgrade/repair continuity. Remove that app data from Windows storage settings when a complete data reset is desired.

SteamStation ships one application executable. It does not invoke or depend on the former prototype scripts.
