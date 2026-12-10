#!/usr/bin/env python3
"""Checks Manager/Localization/*.json: valid JSON, every key is an English text used in the UI, the
placeholders ({0}, {1:0.#}) match, and reports how much of the UI each language covers."""
import glob
import json
import os
import re
import sys

# Keep Unicode diagnostics printable on Windows and redirected CI streams.
for _stream in (sys.stdout, sys.stderr):
    if hasattr(_stream, "reconfigure"):
        _stream.reconfigure(encoding="utf-8", errors="backslashreplace")

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Manager")


def english_texts():
    found = set()
    for path in glob.glob(os.path.join(ROOT, "**", "*.xaml"), recursive=True):
        if os.sep + "obj" + os.sep in path or os.sep + "bin" + os.sep in path:
            continue
        s = open(path, encoding="utf-8").read()
        for m in re.finditer(r'\b(Text|Content|Title|ToolTip|Header|Message|PlaceholderText)="([^"{][^"]*)"', s):
            found.add(m.group(2).replace("&amp;", "&").replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", '"'))
    for path in glob.glob(os.path.join(ROOT, "**", "*.cs"), recursive=True):
        if os.sep + "obj" + os.sep in path or os.sep + "bin" + os.sep in path:
            continue
        s = open(path, encoding="utf-8").read()
        for m in re.finditer(r'Loc\.[TF]\(\s*"((?:[^"\\]|\\.)*)"', s):
            found.add(m.group(1))
        for m in re.finditer(r'\b(Header|Content|Title|Text|ToolTip|PrimaryButtonText|CloseButtonText|Message)\s*=\s*"([^"]{2,})"', s):
            found.add(m.group(2))
        for m in re.finditer(r'Item\("([^"]+)"', s):
            found.add(m.group(1))
    return found


def main() -> int:
    used = english_texts()
    errors = 0
    for path in sorted(glob.glob(os.path.join(ROOT, "Localization", "*.json"))):
        code = os.path.splitext(os.path.basename(path))[0]
        try:
            data = json.load(open(path, encoding="utf-8"))
        except ValueError as e:
            print(f"{code}: invalid JSON: {e}")
            errors += 1
            continue
        for en, tr in data.items():
            if re.findall(r"\{\d[^}]*\}", en) != re.findall(r"\{\d[^}]*\}", tr) and \
               sorted(re.findall(r"\{\d[^}]*\}", en)) != sorted(re.findall(r"\{\d[^}]*\}", tr)):
                print(f"{code}: placeholders differ: {en!r} -> {tr!r}")
                errors += 1
        stale = [k for k in data if k not in used]
        print(f"{code}: {len(data)} texts, {len(stale)} no longer used"
              + (f" (e.g. {stale[0]!r})" if stale else ""))
    print("Translation check:", "OK" if not errors else f"{errors} problem(s)")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
