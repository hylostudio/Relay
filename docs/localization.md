# Languages

The manager (Relay.exe) is available in English, Magyar (hu), Deutsch (de), Polski (pl) and 日本語 (ja).
Choose it in Settings > Appearance > Language; it applies after **Restart now**. "Windows default" picks the
Windows display language when it is one of these, otherwise English.

## How it works

* `Manager/Localization/<code>.json` maps the English UI text (the key) to the translation. Missing keys fall back to
  English, so a partial file is safe.
* `Services/Loc.cs` translates every element's Text / Content / Header / ToolTip / Title / Message / PlaceholderText when
  it loads (editable text boxes are left alone). Strings built in code use `Loc.T("…")` and `Loc.F("… {0}", value)`.
* Device names, values read from devices and log files are never translated.
* The native taskbar widget and tray monitor (`Relay.Tray.exe`) stay English.

## Adding or fixing a translation

1. Copy an existing file to `Manager/Localization/<code>.json` and translate the values. Keep placeholders such as
   `{0}` and `{1:0.#}` exactly.
2. Add the code and native name to `Loc.Languages`.
3. Run `python scripts/check_translations.py` (build.py runs it too): it checks JSON validity and placeholders and
   reports keys that are no longer used in the UI.
