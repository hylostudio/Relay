# Relay 1.5.2

- **Taskbar** — The battery strip no longer covers app icons on Windows 11. When they fill the right side, it moves to the left end, or hides if neither end has room.

# Relay 1.5.1

- **Battery history** — Fixed a window initialization error when opening history from Battery hub or Devices. The window now supports the global material setting and has a Fluent title bar.

# Relay 1.5.0

- **Taskbar** — App volumes stays visible when battery levels are off. Its speaker icon follows volume and mute changes, with a separate hover highlight.
- **Battery hub** — Try Battery above icon, hide fully charged devices and adjust the widget background here.
- **Devices** — Filter by Low battery or Charging. Find Macros in the settings for keyboards and supported mice.
- **Appearance** — One window material applies to Relay, Quick panel and Battery history. Updated the sidebar selection indicator and the accent colour icon.
- **Experimental** — Expand the Now playing card to choose its position, width and playback controls.
- **Startup** — Relay.exe now includes the device monitor. One switch controls startup at sign-in.

# Relay 1.4.1

- **Navigation** — The menu button expands and collapses the sidebar. Top navigation uses the full window width.
- **App volumes** — The mixer has its own taskbar button. Choose its location and mute controls under Settings → Audio.
- **Appearance** — Set Quick panel and Battery history materials independently. Choose a widget background colour, opacity and corner radius.
- **Experimental** — Manage Smart Battery Alerts and additional battery detection in one place. Lighting permissions stay device-specific.
- **Updates** — Review the update, download progress and verification in a Fluent window.
- **About** — Read stable release notes back to 1.0.1 offline.

# Relay 1.4.0

- Move the sidebar toggle into the title bar. Switch to an icon row under Settings → Appearance.
- Keep the Devices list beside the details at typical desktop widths. Use a smaller selection marker and show long names on hover.
- Draw the drive icon as a vector in System tools and Quick panel.
- Open Battery hub to customize the taskbar strip. Mute the microphone or output, open App volumes, or right-click an audio icon for more options.
- Choose endpoints in Settings → Audio and assign global keys in Settings → Shortcuts. Quick panel now covers layout only.
- Show application icons and individual mute controls in App volumes. Remember app levels across launches if enabled.
- Hide taskbar overlays during task switching and check for fullscreen windows behind tray menus.

# Relay 1.3.0

- Pick a layout for the quick panel, choose audio devices and assign shortcuts. Open the volume mixer from the tray, Home or the panel.
- Rename devices and set individual battery alerts. The history chart covers a day, a week or 30 days. Pause recording or clear readings from Settings.
- Choose a taskbar style, show the strip on additional monitors and control how sleeping or disconnected devices appear.
- Added experimental Windows battery reports for 8BitDo, HORI, PDP and PowerA controllers, plus optional system battery and USB power device readings.
- Set an update schedule independently from automatic installation. The setup screen appears on new installations.
- Removed the model-specific 75% keyboard profile. Generic eVision detection remains available.
- Thanks to krisgfx9 for the mixer and battery design references. See [credits](docs/credits.md).

# Relay 1.2.0

- Compact solid battery popup with device icons.
- Drag to reorder taskbar battery devices; ordering is stored per user.
- Quick panel follows the configured window material.
- About loads release notes from GitHub.
- Exiting Relay requests shutdown of its native monitor.

# Relay 1.1.1

- Frameless automatic updater with download progress and checksum verification.
- Silent installed-app updates and relaunch after successful installation.

# Relay 1.1.0

- Compact notification flyouts and battery popup.
- Remove custom volume flyout.
- Group process memory usage; add French and Spanish interface translations (partial).
- Improve charging colors, runtime labels and CI dependency caching.

# Relay 1.0.1

- Fix battery popup backdrop initialization.
- Separate battery history window and charging colors.
- Improve hardware inventory and scrolling.
- Add optional update checks and stable/nightly release workflow.

# Changelog

## 1.0.0

Initial Relay release: peripheral monitoring and configuration, battery history, hardware inventory, system utilities and customizable flyouts.
