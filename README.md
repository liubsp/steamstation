# SteamStation

Turns a Windows gaming PC into a console when Steam Big Picture opens: it
switches the TV on, selects the PC's HDMI input, moves the picture and the
sound to the TV, and puts the desktop back when Big Picture closes.

| | Light | Dark |
| --- | --- | --- |
| Tray popup | ![Tray popup, light theme](docs/images/popup-light.png) | ![Tray popup, dark theme](docs/images/popup-dark.png) |
| Overview | ![Overview page, light theme](docs/images/overview-light.png) | ![Overview page, dark theme](docs/images/overview-dark.png) |
| Play screen | ![Play screen page, light theme](docs/images/play-screen-light.png) | ![Play screen page, dark theme](docs/images/play-screen-dark.png) |
| Sound | ![Sound page, light theme](docs/images/sound-light.png) | ![Sound page, dark theme](docs/images/sound-dark.png) |
| TV control | ![TV control page, light theme](docs/images/tv-control-light.png) | ![TV control page, dark theme](docs/images/tv-control-dark.png) |

The screenshots show a made-up setup.

## What it needs

- Windows 11, build 26100 or later, on x64.
- A TCL TV with Google TV, connected to the PC by HDMI.
- Home Assistant with that TV's remote in it, and a long-lived access token.

## Quick start

Download `SteamStation-<version>-windows-x64-setup.exe` from the
[latest release](https://github.com/liubsp/steamstation/releases/latest) and run
it. It installs for your account only, needs no administrator rights and
updates an earlier version. It isn't signed, so Windows SmartScreen may warn
about an unknown publisher; choose **More info**, then **Run anyway**.

SteamStation opens its Settings, which list what is left to set up. After
that it stays in the tray. Click its icon to change the mode, to turn
automatic switching on or off, and to see how the TV and Home Assistant are.

## Documentation

- [Using SteamStation](docs/using.md): setup, modes, command line, recovery
- [Architecture](docs/architecture.md)
- [Supported integrations](docs/providers.md)
- [Development](docs/development.md): building, testing, releasing
- [Importing settings](docs/importing.md)

SteamStation is not affiliated with or endorsed by Valve, Microsoft, Google,
TCL or Home Assistant.

## License

MIT. See [LICENSE](LICENSE).
