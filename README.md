# Relay

A Windows desktop hub for peripherals, battery monitoring and PC utilities.

## Features

- Battery levels in the taskbar and tray, with a dedicated popup and local day/week/month history.
- Device details, supported mouse and keyboard settings, lighting and macros.
- PC specifications, process memory usage, temporary-file cleanup and power controls.
- Customizable taskbar, media controls and lock-key, volume and device flyouts.

## Download

[Latest release](https://github.com/hylostudio/Relay/releases/latest) · [Nightly builds](https://github.com/hylostudio/Relay/releases)

## Screenshots

<!-- Replace these placeholders with your own screenshots.
![Main window](docs/images/main.png)
![Battery popup](docs/images/battery-popup.png)
![Battery history](docs/images/battery-history.png)
![PC specifications](docs/images/hardware.png)
-->

## Usage

Windows x64 is required; Windows 11 is recommended. Download the installer or portable package from [Releases](https://github.com/hylostudio/Relay/releases). Start Relay from the Start menu. Closing the window keeps the monitor running in the tray.

Not every device exposes battery data or writable settings. See [supported devices](docs/devices.md) before using native configuration. Close other device utilities when troubleshooting HID access.

Updates are checked on startup by default. Disable this in Settings → Updates, or check manually. Nightly builds are prereleases and are not offered by the stable updater.

## Build from source

Install Python 3.10+, Visual Studio Build Tools with Desktop development with C++ and a Windows SDK, the .NET 10 SDK, and NSIS 3 (for Setup.exe). The builder can download the optional HeadsetControl helper.

```powershell
python build.py
```

Packages are written to `dist/`. Extract the portable ZIP and run `Relay.exe` or `Relay.Tray.exe` directly. Use `Install.bat` to install for the current user with startup enabled, and `Uninstall.bat` to remove that installation. No PowerShell scripts are required. Use `--no-installer` for a portable-only build or `--no-package` for executables only. Detailed logs are in `build/build.log`.

## Documentation

- [Supported devices](docs/devices.md)
- [Localization](docs/localization.md)
- [Protocol credits](docs/credits.md)
- [Contributing](CONTRIBUTING.md)

## License

[GPL-3.0-or-later](LICENSE). Third-party notices are in [installer/THIRD_PARTY_NOTICES.txt](installer/THIRD_PARTY_NOTICES.txt). Preserve applicable attribution and source distribution obligations.
