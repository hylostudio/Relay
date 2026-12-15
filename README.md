# Relay

Battery levels, peripheral settings and PC utilities for Windows 10 and 11.

[![Release](https://img.shields.io/github/v/release/hylostudio/Relay)](https://github.com/hylostudio/Relay/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/hylostudio/Relay/total)](https://github.com/hylostudio/Relay/releases)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows)](https://github.com/hylostudio/Relay/releases/latest)
[![License](https://img.shields.io/github/license/hylostudio/Relay)](LICENSE)
[![Build](https://github.com/hylostudio/Relay/actions/workflows/build.yml/badge.svg)](https://github.com/hylostudio/Relay/actions/workflows/build.yml)

**Download:** [Latest release](https://github.com/hylostudio/Relay/releases/latest) — choose the setup executable or portable ZIP. [Nightly builds](https://github.com/hylostudio/Relay/releases) are also available.

Checksums and available verification results are included with each release. Unsigned installers may trigger SmartScreen.

## Getting started

Open Relay.exe, choose the features you want and click the tray icon for the quick panel. Double-click to open the main window.

| Where | What you can change |
| --- | --- |
| Home | Check low batteries, open a history chart, control audio and see PC usage |
| Devices | Rename or forget a device, edit its warning level and open supported keyboard or mouse controls |
| Quick panel | Choose tiles, columns, microphone and output. Assign global shortcuts including mute and mixer |
| Taskbar | Choose a battery style, mirror the strip across monitors and adjust sleeping or disconnected devices |
| Flyouts | Set the default warning level, follow-up alerts, full-charge alerts and notification position |
| Settings | Pause recording, clear local readings, restore forgotten devices and set an update schedule |

See [supported devices](docs/devices.md) and Report problems or request device support in [Issues](https://github.com/hylostudio/Relay/issues).

## Build

Requires Python 3.10+, Visual Studio C++ Build Tools, a Windows SDK, .NET 10 SDK and NSIS (installer only).

```cmd
python build.py
```

Output is in `dist/`. Use `--fast` for faster publishing or `--no-installer` for portable builds.

## Documentation

[Devices](docs/devices.md) · [Localization](docs/localization.md) · [Credits](docs/credits.md) · [Contributing](CONTRIBUTING.md)

## License

[GPL-3.0-or-later](LICENSE). See [third-party notices](installer/THIRD_PARTY_NOTICES.txt).
