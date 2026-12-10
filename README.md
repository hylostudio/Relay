# Relay

Battery levels, peripheral settings and PC utilities for Windows 10 and 11.

[![Release](https://img.shields.io/github/v/release/hylostudio/Relay)](https://github.com/hylostudio/Relay/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/hylostudio/Relay/total)](https://github.com/hylostudio/Relay/releases)
[![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows)](https://github.com/hylostudio/Relay/releases/latest)
[![License](https://img.shields.io/github/license/hylostudio/Relay)](LICENSE)
[![Build](https://github.com/hylostudio/Relay/actions/workflows/build.yml/badge.svg)](https://github.com/hylostudio/Relay/actions/workflows/build.yml)

**Download:** [Latest release](https://github.com/hylostudio/Relay/releases/latest) — choose the setup executable or portable ZIP. [Nightly builds](https://github.com/hylostudio/Relay/releases) are also available.

Checksums and available verification results are included with each release. Unsigned installers may trigger SmartScreen.

<!-- Add screenshots to docs/images, then uncomment:
![Taskbar battery widget](docs/images/taskbar.png)
![Battery popup](docs/images/battery-popup.png)
![Relay main window](docs/images/main.png)
![Battery history](docs/images/battery-history.png)
![Hardware information](docs/images/hardware.png)
-->

## Features

- Taskbar battery levels, charging status, estimated runtime and battery history.
- Supported keyboard and mouse settings, lighting and macros.
- Hardware information, process memory usage and system cleanup.
- Lock-key and device notifications, taskbar widgets and media controls.
- Optional automatic update checks.

## Usage

Install Relay or extract the portable ZIP and open `Relay.exe`. Closing the main window keeps monitoring active in the tray. Click the battery widget for device status and click a device to see its history. Estimates require sufficient readings or a configured runtime; not every device reports battery data.

See [supported devices](docs/devices.md). Close other peripheral utilities if device access fails. Report problems or request device support in [Issues](https://github.com/hylostudio/Relay/issues).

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
