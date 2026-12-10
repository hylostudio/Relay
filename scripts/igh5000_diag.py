#!/usr/bin/env python3
"""Read-only HID diagnostics for the ISY IGH-5000 headset receiver (and any other HID device).

Usage (needs `pip install hidapi`; the `selftest` and `parse` commands need nothing):

    python igh5000_diag.py list                      # every HID interface of 4C4A:4155 (or --vid/--pid)
    python igh5000_diag.py inspect --interface 3     # strings, usages, report sizes, descriptor of MI_03
    python igh5000_diag.py capture --seconds 20      # passive input-report capture (press media keys)
    python igh5000_diag.py battery                   # battery-related usages in every report descriptor
    python igh5000_diag.py export out.json           # everything above in one JSON file
    python igh5000_diag.py report out.json           # readable report from an exported (or older) JSON
    python igh5000_diag.py parse "05 0c 09 01 ..."   # decode a report descriptor given as hex
    python igh5000_diag.py selftest                  # checks the parser against the captured IGH-5000 descriptor

Safety: this tool never sends output reports, feature writes, vendor commands or firmware data.
It only enumerates, reads string/report descriptors and listens for input reports the device
sends on its own. Serial numbers are reduced to a fingerprint unless --show-serial is given, and
device paths are never printed.

Integration with sky81_tool.py: `import igh5000_diag; igh5000_diag.register(subparsers)` adds the
commands above as `headset-list`, `headset-inspect`, `headset-capture`, `headset-battery`,
`headset-export` and `headset-report` without touching the keyboard commands.
"""
from __future__ import annotations

import argparse
import datetime as _dt
import hashlib
import json
import sys
import time
from typing import Any

VID = 0x4C4A
PID = 0x4155
MODEL = "IGH-5000"
FORMAT = "relay-hid-diagnostics/1"

# The descriptor of MI_03 as captured from the user's receiver on 2026-11-20.
CAPTURED_MI03 = ("05 0c 09 01 a1 01 09 e9 09 ea 09 e2 09 cd 09 b5 09 b6 09 b3 09 b7 09 ca 09 cb 09 cc 09 e0 "
                 "0a 50 01 0a 51 01 09 b0 09 b1 15 00 25 01 75 01 95 10 81 42 c0")

BATTERY_USAGES = {
    (0x06, 0x20): "Battery Strength (Generic Device Controls 06:20)",
    (0x85, 0x64): "Relative State Of Charge (Battery System 85:64)",
    (0x85, 0x65): "Absolute State Of Charge (Battery System 85:65)",
    (0x85, 0x66): "Remaining Capacity (Battery System 85:66)",
    (0x85, 0x44): "Charging (Battery System 85:44)",
    (0x85, 0x45): "Discharging (Battery System 85:45)",
    (0x84, 0x30): "Voltage (Power Device 84:30)",
}

CONSUMER_NAMES = {
    0xE9: "Volume Up", 0xEA: "Volume Down", 0xE2: "Mute", 0xCD: "Play/Pause", 0xB5: "Next Track", 0xB6: "Previous Track",
    0xB3: "Fast Forward", 0xB7: "Stop", 0xCA: "Tracking Normal", 0xCB: "Bass Boost", 0xCC: "Stop/Eject", 0xE0: "Volume",
    0x150: "Balance Right", 0x151: "Balance Left", 0xB0: "Play", 0xB1: "Pause",
}


# ---- report descriptor parser (same rules as src/drivers/igh5000_protocol.h) -------------------

def parse_descriptor(data: bytes) -> dict[str, Any]:
    page = 0
    lmin = lmax = lmax_u = 0
    size = count = 0
    report_id = 0
    usages: list[int] = []
    usage_min = None
    depth = 0
    fields: list[dict[str, Any]] = []
    bits: dict[tuple[str, int], int] = {}
    top = None
    uses_ids = False
    battery: list[str] = []
    i = 0
    while i < len(data):
        prefix = data[i]
        if prefix == 0xFE:
            if i + 2 >= len(data):
                return {"valid": False, "error": "truncated long item"}
            i += 3 + data[i + 1]
            continue
        n = prefix & 3
        n = 4 if n == 3 else n
        if i + 1 + n > len(data):
            return {"valid": False, "error": f"truncated item at byte {i}"}
        raw = int.from_bytes(data[i + 1:i + 1 + n], "little") if n else 0
        signed = raw - (1 << (8 * n)) if n and raw & (1 << (8 * n - 1)) else raw
        tag = prefix & 0xFC
        if tag == 0x04:
            page = raw
        elif tag == 0x14:
            lmin = signed
        elif tag == 0x24:
            lmax, lmax_u = signed, raw
        elif tag == 0x74:
            size = raw
        elif tag == 0x94:
            count = raw
        elif tag == 0x84:
            report_id, uses_ids = raw, True
        elif tag == 0x08:
            if n == 4:
                page, raw = raw >> 16, raw & 0xFFFF
            usages.append(raw)
            if depth == 0 and top is None:
                top = (page, raw)
        elif tag == 0x18:
            usage_min = raw
        elif tag == 0x28:
            if usage_min is not None:
                usages.extend(range(usage_min, min(raw, usage_min + 255) + 1))
            usage_min = None
        elif tag == 0xA0:
            depth += 1
            usages = []
        elif tag == 0xC0:
            depth -= 1
            usages = []
        elif tag in (0x80, 0x90, 0xB0):
            kind = {0x80: "input", 0x90: "output", 0xB0: "feature"}[tag]
            maxv = lmax_u if lmin >= 0 and lmax < 0 else lmax
            f = {
                "kind": kind, "report_id": report_id, "usage_page": f"0x{page:04X}",
                "usages": [f"0x{u:04X}" for u in usages], "bit_size": size, "count": count,
                "logical_min": lmin, "logical_max": maxv, "constant": bool(raw & 1),
            }
            if page == 0x0C:
                f["names"] = [CONSUMER_NAMES.get(u, f"Consumer 0x{u:04X}") for u in usages]
            for u in usages:
                name = BATTERY_USAGES.get((page, u))
                if name:
                    battery.append(f"{name} in {kind} report {report_id}")
            fields.append(f)
            bits[(kind, report_id)] = bits.get((kind, report_id), 0) + size * count
            usages = []
        i += 1 + n
    sizes: dict[str, int] = {"input": 0, "output": 0, "feature": 0}
    reports: list[dict[str, Any]] = []
    for (kind, rid), b in sorted(bits.items()):
        nbytes = (b + 7) // 8
        reports.append({"kind": kind, "report_id": rid, "data_bytes": nbytes, "windows_length": nbytes + 1})
        sizes[kind] = max(sizes[kind], nbytes + 1)
    return {
        "valid": depth == 0 and bool(fields),
        "top_level": f"0x{top[0]:04X}:0x{top[1]:04X}" if top else None,
        "uses_report_ids": uses_ids,
        "reports": reports,
        "windows_report_lengths": sizes,
        "fields": fields,
        "battery_usages": battery,
    }


def hexbytes(s: str) -> bytes:
    return bytes(int(x, 16) for x in s.replace(",", " ").split())


# ---- hidapi access (read-only) -------------------------------------------------------------------

def _hid():
    try:
        import hid  # type: ignore
    except ImportError:
        sys.exit("hidapi is not installed: pip install hidapi")
    return hid


def fingerprint(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8", "replace")).hexdigest()[:16] if text else ""


def enumerate_interfaces(vid: int, pid: int, show_serial: bool) -> list[dict[str, Any]]:
    hid = _hid()
    out = []
    for d in hid.enumerate(vid, pid):
        serial = d.get("serial_number") or ""
        out.append({
            "vid_pid": f"{d['vendor_id']:04X}:{d['product_id']:04X}",
            "interface_number": d.get("interface_number", -1),
            "usage_page": f"0x{d.get('usage_page', 0):04X}",
            "usage": f"0x{d.get('usage', 0):04X}",
            "manufacturer": d.get("manufacturer_string") or "",
            "product": d.get("product_string") or "",
            "serial_number": serial if show_serial else None,
            "serial_fingerprint": fingerprint(serial),
            "release_number": f"0x{d.get('release_number', 0):04X}",
            "bus_type": d.get("bus_type"),
            "path_fingerprint": fingerprint(d["path"].decode("utf-8", "replace") if isinstance(d["path"], bytes) else str(d["path"])),
            "_path": d["path"],
        })
    out.sort(key=lambda x: (x["interface_number"], x["usage_page"], x["usage"]))
    return out


def identify(interfaces: list[dict[str, Any]], vid: int, pid: int) -> dict[str, Any]:
    products = {i["product"] for i in interfaces}
    makers = {i["manufacturer"] for i in interfaces}
    is_model = vid == VID and pid == PID and any(MODEL.lower() in p.lower() for p in products)
    return {
        "vid_pid": f"{vid:04X}:{pid:04X}",
        "products": sorted(products),
        "manufacturers": sorted(makers),
        "is_igh5000": is_model,
        "rule": "IGH-5000 = 4C4A:4155 AND a product string containing 'IGH-5000' (Jieli's ids are reused by other products).",
    }


def read_descriptor(path) -> tuple[bytes | None, str | None]:
    hid = _hid()
    dev = hid.device()
    try:
        dev.open_path(path)
    except (OSError, IOError) as e:
        return None, f"open failed: {e} (another application may hold it exclusively, or Windows keeps it for the system)"
    try:
        getter = getattr(dev, "get_report_descriptor", None)
        if getter is None:
            return None, "this hidapi build has no get_report_descriptor (needs hidapi >= 0.14)"
        return bytes(getter()), None
    except (OSError, IOError, ValueError) as e:
        return None, f"descriptor read failed: {e}"
    finally:
        dev.close()


def capture(path, seconds: float) -> dict[str, Any]:
    hid = _hid()
    dev = hid.device()
    frames: list[dict[str, Any]] = []
    started = time.monotonic()
    try:
        dev.open_path(path)
    except (OSError, IOError) as e:
        return {"frames": [], "error": f"open failed: {e}", "hint": "Windows does not let applications read some "
                "consumer-control collections; media-key presses still reach Windows itself."}
    try:
        dev.set_nonblocking(False)
        while time.monotonic() - started < seconds:
            try:
                data = dev.read(64, 250)
            except (OSError, IOError) as e:
                return {"frames": frames, "error": f"read failed: {e}", "duration_seconds": round(time.monotonic() - started, 2)}
            if data:
                frames.append({"t": round(time.monotonic() - started, 3), "hex": " ".join(f"{b:02x}" for b in data)})
    finally:
        dev.close()
    return {"frames": frames, "error": None, "duration_seconds": round(time.monotonic() - started, 2)}


def collect(vid: int, pid: int, seconds: float, show_serial: bool) -> dict[str, Any]:
    ifaces = enumerate_interfaces(vid, pid, show_serial)
    result: dict[str, Any] = {
        "format": FORMAT,
        "tool": "igh5000_diag.py",
        "captured_utc": _dt.datetime.now(_dt.timezone.utc).isoformat(),
        "identification": identify(ifaces, vid, pid),
        "interfaces": [],
        "battery_sources_checked": [
            "HID battery usages in every report descriptor (06:20, 85:xx, 84:30)",
            "passive input reports (only what the device sends by itself)",
        ],
        "battery_sources_not_checked_here": [
            "Bluetooth LE Battery Service 0x180F / 0x2A19 and Windows' Bluetooth battery property: Relay's monitor reads "
            "these when the headset is paired over Bluetooth",
            "vendor-specific requests: never sent without a verified format",
        ],
        "safety": "Read-only. No output reports, feature writes, vendor commands or firmware data were sent.",
    }
    any_battery = False
    for i in ifaces:
        entry = {k: v for k, v in i.items() if not k.startswith("_")}
        desc, err = read_descriptor(i["_path"])
        entry["report_descriptor_hex"] = " ".join(f"{b:02x}" for b in desc) if desc else None
        entry["report_descriptor_error"] = err
        entry["report_descriptor"] = parse_descriptor(desc) if desc else None
        if entry["report_descriptor"] and entry["report_descriptor"]["battery_usages"]:
            any_battery = True
        if seconds > 0:
            entry["passive_capture"] = capture(i["_path"], seconds)
        result["interfaces"].append(entry)
    result["conclusion"] = (
        "No HID interface was found." if not ifaces else
        "A standard HID battery usage is declared: Relay's generic HID reader reads it." if any_battery else
        "No HID battery usage on any interface: the receiver does not report the battery over USB HID. "
        "Relay shows 'Not reported' (and Windows' Bluetooth level when paired over Bluetooth).")
    return result


def report_text(data: dict[str, Any]) -> str:
    lines = [f"HID diagnostics ({data.get('tool', '?')}, {data.get('captured_utc', '?')})"]
    ident = data.get("identification") or data.get("target") or {}
    if ident:
        lines.append(f"Target: {ident.get('vid_pid') or (ident.get('vid'), ident.get('pid'))} "
                     f"products {ident.get('products') or ident.get('name_user_supplied')} -> IGH-5000: {ident.get('is_igh5000', 'n/a')}")
    for i in data.get("interfaces", []):
        lines.append("")
        lines.append(f"Interface {i.get('interface_number')}  {i.get('usage_page')}:{i.get('usage')}  "
                     f"{i.get('manufacturer')} / {i.get('product')}")
        hexd = i.get("report_descriptor_hex")
        parsed = i.get("report_descriptor") or (parse_descriptor(hexbytes(hexd)) if hexd else None)
        if parsed:
            lines.append(f"  top level {parsed['top_level']}, report ids: {'yes' if parsed['uses_report_ids'] else 'no'}, "
                         f"Windows lengths {parsed['windows_report_lengths']}")
            for f in parsed["fields"]:
                names = ", ".join(f.get("names") or f["usages"])
                lines.append(f"  {f['kind']} report {f['report_id']}: {f['count']} x {f['bit_size']} bit, page {f['usage_page']}: {names}")
            lines.append("  battery usages: " + (", ".join(parsed["battery_usages"]) or "none"))
        elif i.get("report_descriptor_error"):
            lines.append("  descriptor: " + i["report_descriptor_error"])
        cap = i.get("passive_capture")
        if cap:
            lines.append(f"  passive capture: {len(cap.get('frames', []))} frame(s)" + (f", error: {cap['error']}" if cap.get("error") else ""))
    for cap in data.get("passive_input_capture", []):  # older sky81_tool.py format
        lines.append(f"Passive capture: {len(cap.get('frames', []))} frame(s), error: {cap.get('error')}")
    if data.get("conclusion"):
        lines += ["", "Conclusion: " + data["conclusion"]]
    return "\n".join(lines)


# ---- command line ---------------------------------------------------------------------------------

def _ids(a) -> tuple[int, int]:
    return int(a.vid, 16), int(a.pid, 16)


def cmd_list(a):
    vid, pid = _ids(a)
    ifaces = enumerate_interfaces(vid, pid, a.show_serial)
    print(json.dumps({"identification": identify(ifaces, vid, pid),
                      "interfaces": [{k: v for k, v in i.items() if not k.startswith("_")} for i in ifaces]}, indent=2))


def cmd_inspect(a):
    vid, pid = _ids(a)
    for i in enumerate_interfaces(vid, pid, a.show_serial):
        if a.interface is not None and i["interface_number"] != a.interface:
            continue
        desc, err = read_descriptor(i["_path"])
        out = {k: v for k, v in i.items() if not k.startswith("_")}
        out["report_descriptor_hex"] = " ".join(f"{b:02x}" for b in desc) if desc else None
        out["report_descriptor_error"] = err
        out["report_descriptor"] = parse_descriptor(desc) if desc else None
        print(json.dumps(out, indent=2))


def cmd_capture(a):
    vid, pid = _ids(a)
    for i in enumerate_interfaces(vid, pid, False):
        if a.interface is not None and i["interface_number"] != a.interface:
            continue
        print(f"Listening on interface {i['interface_number']} {i['usage_page']}:{i['usage']} for {a.seconds} s ...", file=sys.stderr)
        print(json.dumps(capture(i["_path"], a.seconds), indent=2))


def cmd_battery(a):
    vid, pid = _ids(a)
    data = collect(vid, pid, 0, False)
    for i in data["interfaces"]:
        b = (i["report_descriptor"] or {}).get("battery_usages") or []
        print(f"MI_{i['interface_number']:02X} {i['usage_page']}:{i['usage']}: " + (", ".join(b) if b else
              ("no battery usage" if i["report_descriptor"] else f"descriptor unavailable ({i['report_descriptor_error']})")))
    print(data["conclusion"])


def cmd_export(a):
    vid, pid = _ids(a)
    data = collect(vid, pid, a.seconds, a.show_serial)
    with open(a.output, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    print(f"Wrote {a.output}")
    print(report_text(data))


def cmd_report(a):
    with open(a.input, encoding="utf-8") as f:
        print(report_text(json.load(f)))


def cmd_parse(a):
    print(json.dumps(parse_descriptor(hexbytes(a.hex)), indent=2))


def cmd_selftest(_a):
    d = parse_descriptor(hexbytes(CAPTURED_MI03))
    assert d["valid"] and d["top_level"] == "0x000C:0x0001", d
    assert not d["uses_report_ids"] and d["windows_report_lengths"] == {"input": 3, "output": 0, "feature": 0}, d
    assert len(d["fields"]) == 1 and d["fields"][0]["count"] == 16 and d["fields"][0]["names"][0] == "Volume Up"
    assert d["battery_usages"] == []
    b = parse_descriptor(hexbytes("05 0c 09 01 a1 01 85 02 05 06 09 20 15 00 26 ff 00 75 08 95 01 b1 02 c0"))
    assert b["battery_usages"] == ["Battery Strength (Generic Device Controls 06:20) in feature report 2"], b
    assert b["fields"][0]["logical_max"] == 255
    assert not parse_descriptor(hexbytes(CAPTURED_MI03)[:10])["valid"]
    assert identify([{"product": "IGH-5000", "manufacturer": "Jieli Technology"}], VID, PID)["is_igh5000"]
    assert not identify([{"product": "USB Audio", "manufacturer": "Jieli Technology"}], VID, PID)["is_igh5000"]
    assert not identify([{"product": "IGH-5000", "manufacturer": ""}], 0x320F, 0x5123)["is_igh5000"]
    print("igh5000_diag selftest: all passed")


COMMANDS = [
    ("list", cmd_list, "list every HID interface of the device"),
    ("inspect", cmd_inspect, "strings, usages, report sizes and report descriptor"),
    ("capture", cmd_capture, "passively collect input reports"),
    ("battery", cmd_battery, "look for battery usages in every report descriptor"),
    ("export", cmd_export, "everything in one JSON file plus a readable report"),
    ("report", cmd_report, "readable report from an exported JSON"),
]


def _add_common(p):
    p.add_argument("--vid", default=f"{VID:04X}", help="vendor id in hex (default 4C4A)")
    p.add_argument("--pid", default=f"{PID:04X}", help="product id in hex (default 4155)")
    p.add_argument("--interface", type=int, help="only this USB interface number (3 = MI_03)")
    p.add_argument("--seconds", type=float, default=15, help="passive capture duration")
    p.add_argument("--show-serial", action="store_true", help="include the serial number (otherwise only a fingerprint)")


def register(subparsers, prefix: str = "headset-") -> None:
    """Adds the commands to another tool's argparse sub-parsers (e.g. sky81_tool.py)."""
    for name, func, help_text in COMMANDS:
        p = subparsers.add_parser(prefix + name, help=help_text)
        _add_common(p)
        if name == "export":
            p.add_argument("output")
        if name == "report":
            p.add_argument("input")
        p.set_defaults(func=func)


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    sub = ap.add_subparsers(dest="command", required=True)
    register(sub, prefix="")
    p = sub.add_parser("parse", help="decode a report descriptor given as hex")
    p.add_argument("hex")
    p.set_defaults(func=cmd_parse)
    p = sub.add_parser("selftest", help="check the descriptor parser")
    p.set_defaults(func=cmd_selftest)
    a = ap.parse_args(argv)
    a.func(a)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
