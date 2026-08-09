# Installation and recovery

SteamStation supports Windows 11 x64 and stores settings per Windows user. SteamStation is independently distributed. Install its `.msix` only after explicitly trusting the accompanying public signing certificate for the current user; verify that both files came from the same trusted source. It is not Microsoft Store signed.

Open SteamStation from Start, complete Device control, Displays, and Input selection, test the choices, then enable automatic Steam monitoring. The sign-in option is off by default and Windows always controls its final state; if Task Manager disables it, re-enable it there.

The tray menu provides **Return to desktop** even when Home Assistant or the network is unavailable: the desktop display is restored before TV shutdown is attempted. If display recovery is ever needed without SteamStation, press **Win+P**, use the arrow keys to choose the normal desktop screen, and press Enter.

Uninstall from Settings > Apps > Installed apps > SteamStation. Upgrade and repair preserve the app's per-user package data. A normal uninstall removes the package and its package-managed app data; export diagnostics or settings first if they are needed later.

SteamStation ships one application executable. It does not invoke or depend on the former prototype scripts.
