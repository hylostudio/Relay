"""Fails when a XAML binding on a TwoWay-by-default property does not state its Mode.

WPF binds ProgressBar.Value, ToggleButton.IsChecked, TextBox.Text, Selector.SelectedItem, ... TwoWay unless told
otherwise. Binding one of them to a read-only property throws on every layout pass (the 2.1 "ShownPercent" error),
so such bindings must say Mode=OneWay (or Mode=TwoWay when writing back is intended).
"""
from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from pathlib import Path

TWO_WAY = {
    "Value": {"ProgressBar", "Slider", "ScrollBar", "NumberBox"},
    "IsChecked": {"CheckBox", "ToggleButton", "RadioButton", "ToggleSwitch"},
    "Text": {"TextBox", "PasswordBox", "ComboBox", "AutoSuggestBox", "NumberBox"},
    "SelectedItem": {"ComboBox", "ListBox", "ListView", "TreeView"},
    "SelectedValue": {"ComboBox", "ListBox", "ListView"},
    "SelectedIndex": {"ComboBox", "ListBox", "ListView"},
    "IsExpanded": {"Expander", "CardExpander", "TreeViewItem"},
    "IsSelected": {"ListBoxItem", "ListViewItem", "TreeViewItem", "TabItem"},
    "SelectedDate": {"DatePicker", "Calendar"},
}


def check(root: Path) -> list[str]:
    problems: list[str] = []
    for path in sorted(root.rglob("*.xaml")):
        if {"obj", "bin"} & set(path.relative_to(root).parts):
            continue
        try:
            tree = ET.parse(path)
        except ET.ParseError as error:
            problems.append(f"{path.relative_to(root)}: XML error: {error}")
            continue
        for element in tree.iter():
            local = element.tag.split("}")[-1]
            for attribute, owners in TWO_WAY.items():
                value = element.get(attribute)
                if local in owners and value and value.startswith("{Binding") and "Mode=" not in value:
                    problems.append(f"{path.relative_to(root)}: {local}.{attribute}=\"{value}\" binds TwoWay by default; add Mode=OneWay")
    return problems


def main() -> int:
    root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / "Manager"
    problems = check(root)
    for problem in problems:
        print(problem)
    print(f"XAML binding check: {'OK' if not problems else f'{len(problems)} problem(s)'}")
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main())
