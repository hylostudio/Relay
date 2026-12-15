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
| Quick panel | Choose sections, tiles and column count |
| Battery hub | Choose a style, mirror the strip, add audio controls and manage sleeping devices |
| Flyouts | Set the default warning level, follow-up alerts, full-charge alerts and notification position |
| Settings | Choose top or side navigation, audio devices, shortcuts, history and updates |

See [supported devices](docs/devices.md) and [the 1.4 guide](docs/relay-1.4.md). Report problems or request device support in [Issues](https://github.com/hylostudio/Relay/issues).

Thanks to **krisgfx9** for the [volume mixer](https://github.com/krisgfx9/krispy-taskbar-volume-mixer) and [battery monitor](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) design references. Relay uses its own WPF controls and Windows Core Audio integration.

## Build

Requires Python 3.10+, Visual Studio C++ Build Tools, a Windows SDK, .NET 10 SDK and NSIS (installer only).

```cmd
python build.py
```

Output is in `dist/`. Use `--fast` for faster publishing or `--no-installer` for portable builds. The portable package includes `Install.bat` and `Uninstall.bat` for optional per-user installation.

## Documentation

[Devices](docs/devices.md) · [Localization](docs/localization.md) · [Credits](docs/credits.md) · [Contributing](CONTRIBUTING.md)

## License

[GPL-3.0-or-later](LICENSE). See [third-party notices](installer/THIRD_PARTY_NOTICES.txt).
