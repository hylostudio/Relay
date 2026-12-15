#!/usr/bin/env python3
"""Build, package and optionally create the NSIS installer for Relay.

Normal Windows workflow:
    double-click build.bat

The first build may download the private .NET 10 SDK and the optional HeadsetControl
helper. Later builds use source hashes, MSVC /MP and parallel native/WPF builds to avoid
recompiling unchanged code. No Visual Studio IDE window is opened.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys

# Keep Unicode diagnostics printable on Windows and redirected CI streams.
for _stream in (sys.stdout, sys.stderr):
    if hasattr(_stream, "reconfigure"):
        _stream.reconfigure(encoding="utf-8", errors="backslashreplace")
import threading
import time
import traceback
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import contextmanager
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parent
BUILD = ROOT / "build"
DIST = ROOT / "dist"
VERSION = "1.4.0"
HEADSETCONTROL_VERSION = "4.3.0"
HEADSETCONTROL_SHA256 = "e371da043710ddb8fc70af77f2ccad1cd03f8c6f49ba423e08764ad7a94a3c40"

LOG_FILE = BUILD / "build.log"
VERBOSE = True
CLEAN = False
FAST = False
_USE_COLOR = sys.stdout.isatty() and os.environ.get("NO_COLOR") is None
if _USE_COLOR and os.name == "nt":
    os.system("")

_COLORS = {"DEBUG": "\033[90m", "INFO": "\033[36m", "OK": "\033[32m", "WARN": "\033[33m",
           "ERROR": "\033[31;1m", "STEP": "\033[35;1m"}
_RESET = "\033[0m"
_log_handle = None
_LOCK = threading.RLock()
_TLS = threading.local()
STATS = {"errors": 0, "warnings": 0}
ERROR_LINES: list[str] = []
WARNING_LINES: list[str] = []
STEP_TIMES: list[tuple[str, float, bool]] = []

_ERROR_RE = re.compile(
    r"(\berror\b\s*[A-Za-z]*\d*\s*:|\bfatal error\b|: error |\bLNK\d+\b|"
    r"\bTraceback\b|\bFAILED\b|\bException\b|Error in (?:script|macro)|aborting creation process)",
    re.I,
)
_WARN_RE = re.compile(r"(\bwarning\b\s*[A-Za-z]*\d*\s*:|: warning |\bwarning [A-Z]+\d+)", re.I)
_SUMMARY_RE = re.compile(r"^\s*\d+ (error|warning)\(s\)|^\s*0 (error|warning)", re.I)


def _open_log() -> None:
    global _log_handle
    if _log_handle is None:
        BUILD.mkdir(parents=True, exist_ok=True)
        _log_handle = LOG_FILE.open("w", encoding="utf-8")


def log(level: str, message: str) -> None:
    """Write one serialised, timestamped line to the console and build/build.log."""
    label = getattr(_TLS, "label", "")
    if label:
        message = f"[{label}] {message}"
    with _LOCK:
        _open_log()
        stamp = datetime.now().strftime("%H:%M:%S")
        tag = f"{level:<5}"
        plain = f"[{stamp}] [{tag}] {message}"
        _log_handle.write(plain + "\n")
        _log_handle.flush()
        stream = sys.stderr if level == "ERROR" else sys.stdout
        if _USE_COLOR:
            print(f"\033[90m[{stamp}]{_RESET} {_COLORS.get(level, '')}[{tag}] {message}{_RESET}",
                  file=stream, flush=True)
        else:
            print(plain, file=stream, flush=True)


def classify(line: str) -> str:
    if re.search(r"\b\d+ passed, 0 failed\b", line, re.I) or _SUMMARY_RE.search(line):
        return "DEBUG"
    if _ERROR_RE.search(line):
        return "ERROR"
    if _WARN_RE.search(line):
        return "WARN"
    return "DEBUG"


@contextmanager
def step(name: str):
    log("STEP", "=" * 8 + f" {name} " + "=" * 8)
    started = time.perf_counter()
    ok = False
    try:
        yield
        ok = True
    finally:
        elapsed = time.perf_counter() - started
        with _LOCK:
            STEP_TIMES.append((name, elapsed, ok))
        log("OK" if ok else "ERROR", f"{name} {'finished' if ok else 'FAILED'} in {elapsed:.1f}s")


def _decode(raw: bytes) -> str:
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError:
        return raw.decode("mbcs" if os.name == "nt" else "latin-1", errors="replace")


def run(command: list[str], *, cwd: Path = ROOT, env: dict[str, str] | None = None) -> None:
    """Run a process while streaming and classifying its combined output."""
    log("INFO", "Running: " + subprocess.list2cmdline(command))
    log("DEBUG", f"Working directory: {cwd}")
    started = time.perf_counter()
    proc = subprocess.Popen(command, cwd=str(cwd), env=env, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT)
    assert proc.stdout is not None
    for raw in proc.stdout:
        line = _decode(raw).rstrip("\r\n")
        if not line.strip():
            continue
        level = classify(line)
        with _LOCK:
            if level == "ERROR":
                STATS["errors"] += 1
                ERROR_LINES.append(line.strip())
            elif level == "WARN":
                STATS["warnings"] += 1
                if line.strip() not in WARNING_LINES:
                    WARNING_LINES.append(line.strip())
            if level == "DEBUG" and not VERBOSE:
                _open_log()
                label = getattr(_TLS, "label", "")
                prefix = f"[{label}] " if label else ""
                _log_handle.write(f"[{datetime.now():%H:%M:%S}] [DEBUG] {prefix}{line}\n")
                _log_handle.flush()
                continue
        log(level, line)
    code = proc.wait()
    elapsed = time.perf_counter() - started
    if code != 0:
        log("ERROR", f"Command exited with code {code} after {elapsed:.1f}s")
        raise subprocess.CalledProcessError(code, command)
    log("INFO", f"Command completed (exit code 0) in {elapsed:.1f}s")


def find_vsdevcmd() -> Path:
    candidates: list[Path] = []
    program_files_x86 = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
    vswhere = Path(program_files_x86) / "Microsoft Visual Studio" / "Installer" / "vswhere.exe"
    if vswhere.is_file():
        try:
            result = subprocess.run(
                [str(vswhere), "-latest", "-products", "*", "-requires",
                 "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath"],
                capture_output=True, text=True, check=True,
            )
            installation = result.stdout.strip()
            if installation:
                candidates.append(Path(installation) / "Common7" / "Tools" / "VsDevCmd.bat")
        except (OSError, subprocess.CalledProcessError):
            pass

    for base in [Path(os.environ.get("ProgramFiles", r"C:\Program Files")), Path(program_files_x86)]:
        for year in ("18", "2026", "17", "2022", "2019"):
            for edition in ("Community", "Professional", "Enterprise", "BuildTools"):
                candidates.append(base / "Microsoft Visual Studio" / year / edition / "Common7" / "Tools" / "VsDevCmd.bat")
    for candidate in candidates:
        if candidate.is_file():
            return candidate
    raise RuntimeError(
        "Visual Studio's C++ x64 toolchain was not found. In Visual Studio Installer, "
        "make sure 'Desktop development with C++' and the MSVC x64/x86 build tools are installed."
    )


def run_msvc_batch(commands: list[str]) -> None:
    """Run MSVC environment commands via a temporary .cmd file to avoid cmd quote parsing issues."""
    BUILD.mkdir(parents=True, exist_ok=True)
    batch_file = BUILD / "run-msvc-command.cmd"
    batch_file.write_text("@echo off\r\n" + "\r\n".join(commands) + "\r\n", encoding="utf-8")
    log("DEBUG", f"Wrote MSVC batch file {batch_file}")
    run(["cmd.exe", "/d", "/c", str(batch_file)])


def _relative(path: Path) -> str:
    return path.relative_to(ROOT).as_posix().replace("/", os.sep)


def _hash_files(paths: list[Path], *, extra: str = "") -> str:
    digest = hashlib.sha256(extra.encode("utf-8"))
    for path in sorted(paths, key=lambda p: p.relative_to(ROOT).as_posix().lower()):
        digest.update(path.relative_to(ROOT).as_posix().encode("utf-8"))
        digest.update(path.read_bytes())
    return digest.hexdigest()


def _read_cache(name: str) -> dict:
    try:
        value = json.loads((BUILD / name).read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def _write_cache(name: str, data: dict) -> None:
    BUILD.mkdir(parents=True, exist_ok=True)
    temp = BUILD / (name + ".tmp")
    temp.write_text(json.dumps(data, indent=2), encoding="utf-8")
    temp.replace(BUILD / name)


def build_native() -> Path:
    """Incremental MSVC build; unchanged translation units are reused, changed ones compile with /MP."""
    vsdevcmd = find_vsdevcmd()
    obj_dir = BUILD / "obj"
    native_exe = ROOT / "Relay.Tray.exe"
    rc_out = BUILD / "app.res"
    sources = sorted((ROOT / "src").glob("*.cpp")) + sorted((ROOT / "src" / "drivers").glob("*.cpp"))
    if not sources:
        raise RuntimeError("No native C++ source files were found in src/.")
    stems = [source.stem.casefold() for source in sources]
    if len(stems) != len(set(stems)):
        raise RuntimeError("Two native C++ files share a basename; MSVC object output names would collide.")

    headers = sorted([* (ROOT / "src").rglob("*.h"), *(ROOT / "src").rglob("*.hpp")])
    resources = sorted([p for p in (ROOT / "res").rglob("*") if p.is_file()])
    source_hashes = {_relative(source): _hash_files([source]) for source in sources}
    header_hash = _hash_files(headers)
    resource_hash = _hash_files(resources)

    compile_flags = [
        "/nologo", "/std:c++17", "/utf-8", "/O2", "/MT", "/EHsc", "/W3", "/MP",
        "/DUNICODE", "/D_UNICODE", "/D_WIN32_WINNT=0x0A00", "/DWINVER=0x0A00", "/DNOMINMAX",
        "/D_CRT_SECURE_NO_WARNINGS", "/c", f"/Fo{_relative(obj_dir)}{os.sep}",
    ]
    link_flags = [
        "/nologo", "/SUBSYSTEM:WINDOWS", "/MACHINE:X64", '/OUT:"Relay.Tray.exe"',
        "user32.lib", "shell32.lib", "advapi32.lib", "setupapi.lib", "hid.lib", "cfgmgr32.lib",
        "ole32.lib", "oleaut32.lib", "comctl32.lib", "dwmapi.lib", "gdi32.lib", "runtimeobject.lib",
        "ws2_32.lib", "uiautomationcore.lib",
    ]
    compiler_signature = "|".join(compile_flags) + "|" + str(vsdevcmd)
    linker_signature = "|".join(link_flags) + "|" + str(vsdevcmd)
    cache = {} if CLEAN else _read_cache("native-cache.json")
    old_files = cache.get("files", {}) if isinstance(cache.get("files"), dict) else {}
    full_rebuild = (CLEAN or not obj_dir.is_dir() or cache.get("compiler") != compiler_signature
                    or cache.get("headers") != header_hash)
    if full_rebuild:
        reason = "--clean requested" if CLEAN else "first build or compiler/header inputs changed"
        log("INFO", f"Full native rebuild: {reason}")
        shutil.rmtree(obj_dir, ignore_errors=True)
    obj_dir.mkdir(parents=True, exist_ok=True)

    expected_names = {source.stem.casefold() + ".obj" for source in sources}
    for obj in obj_dir.glob("*.obj"):
        if obj.name.casefold() not in expected_names:
            obj.unlink()
    dirty_sources = [source for source in sources if full_rebuild
                     or old_files.get(_relative(source)) != source_hashes[_relative(source)]
                     or not (obj_dir / (source.stem + ".obj")).is_file()]
    removed_sources = set(old_files) != set(source_hashes)
    resource_dirty = full_rebuild or cache.get("resources") != resource_hash or not rc_out.is_file()
    links_dirty = (bool(dirty_sources) or removed_sources or resource_dirty or not native_exe.is_file()
                   or cache.get("linker") != linker_signature)

    log("INFO", f"Native sources: {len(dirty_sources)} changed, {len(sources) - len(dirty_sources)} cached; "
                 f"resources {'changed' if resource_dirty else 'cached'}")
    if not links_dirty:
        log("OK", f"Native monitor unchanged; reused {native_exe.name} and all {len(sources)} object files. "
                   "Use --clean to force a rebuild.")
        return native_exe

    compile_rsp = BUILD / "native-compile.rsp"
    link_rsp = BUILD / "native-link.rsp"
    compile_args = compile_flags + [f'"{_relative(source)}"' for source in dirty_sources]
    if dirty_sources:
        compile_rsp.write_text("\n".join(compile_args) + "\n", encoding="utf-8")

    objects = [obj_dir / (source.stem + ".obj") for source in sources]
    link_args = link_flags[:4] + [f'"{_relative(rc_out)}"']
    link_args.extend(f'"{_relative(obj)}"' for obj in objects)
    link_args.extend(link_flags[4:])
    link_rsp.write_text("\n".join(link_args) + "\n", encoding="utf-8")

    commands = [
        f'call "{vsdevcmd}" -no_logo -arch=amd64 -host_arch=amd64',
        "if errorlevel 1 exit /b %errorlevel%",
    ]
    if resource_dirty:
        commands.extend([
            f'rc.exe /nologo /fo"{_relative(rc_out)}" /I "res" "res\\app.rc"',
            "if errorlevel 1 exit /b %errorlevel%",
        ])
    if dirty_sources:
        commands.extend([
            f'cl.exe @"{_relative(compile_rsp)}"',
            "if errorlevel 1 exit /b %errorlevel%",
        ])
    commands.extend([
        f'link.exe @"{_relative(link_rsp)}"',
        "if errorlevel 1 exit /b %errorlevel%",
    ])
    log("INFO", f"Using MSVC: {vsdevcmd}")
    if dirty_sources:
        log("INFO", f"Compiling {len(dirty_sources)} changed C++ source(s) with /MP")
    else:
        log("INFO", "No C++ sources need recompiling; relinking cached objects")
    run_msvc_batch(commands)

    missing = [obj.name for obj in objects if not obj.is_file()]
    if missing:
        raise RuntimeError("MSVC did not produce expected object files: " + ", ".join(missing[:8]))
    if not native_exe.is_file():
        raise RuntimeError("The MSVC linker completed without creating Relay.Tray.exe.")
    _write_cache("native-cache.json", {
        "compiler": compiler_signature,
        "linker": linker_signature,
        "headers": header_hash,
        "resources": resource_hash,
        "files": source_hashes,
    })
    log("OK", f"Built {native_exe} ({native_exe.stat().st_size / 1024:.0f} KB)")
    return native_exe


def find_dotnet() -> Path:
    installed = shutil.which("dotnet")
    if installed:
        try:
            listed = subprocess.run([installed, "--list-sdks"], capture_output=True, text=True, check=True)
            if any(line.split() and line.split()[0].startswith("10.") for line in listed.stdout.splitlines()):
                log("INFO", f"Using system .NET SDK: {installed}")
                return Path(installed)
        except (OSError, subprocess.CalledProcessError):
            pass

    local_sdk = ROOT / ".tools" / "dotnet"
    local_exe = local_sdk / "dotnet.exe"
    has_local_sdk = False
    if local_exe.is_file():
        try:
            listed = subprocess.run([str(local_exe), "--list-sdks"], capture_output=True, text=True, check=True)
            has_local_sdk = any(line.split() and line.split()[0].startswith("10.") for line in listed.stdout.splitlines())
        except (OSError, subprocess.CalledProcessError):
            pass
    if not has_local_sdk:
        raise RuntimeError("Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0 and rerun build.py.")
    if not local_exe.is_file():
        raise RuntimeError("The .NET SDK bootstrap finished, but dotnet.exe was not created.")
    log("INFO", f"Using local .NET SDK: {local_exe}")
    return local_exe


def build_manager() -> Path:
    manager_dir = ROOT / "Manager"
    project = manager_dir / "Relay.Manager.csproj"
    # A TwoWay-by-default binding to a read-only property only fails at run time (in a loop); catch it here.
    sys.path.insert(0, str(ROOT / "scripts"))
    from check_xaml_bindings import check as check_xaml_bindings
    binding_problems = check_xaml_bindings(manager_dir)
    if binding_problems:
        raise RuntimeError("XAML bindings need an explicit Mode:\n  " + "\n  ".join(binding_problems))
    from check_translations import main as check_translations
    if check_translations() != 0:
        raise RuntimeError("Manager/Localization has translation problems (see above)")
    output = BUILD / "manager"
    manager = output / "Relay.exe"
    inputs = [path for path in manager_dir.rglob("*") if path.is_file()
              and not ({"obj", "bin"} & set(path.relative_to(manager_dir).parts))]
    icon = ROOT / "res" / "app.ico"
    if icon.is_file():
        inputs.append(icon)
    manager_hash = _hash_files(inputs, extra=f"fast={FAST}")
    cache = {} if CLEAN else _read_cache("manager-cache.json")
    if not CLEAN and cache.get("inputs") == manager_hash and manager.is_file():
        log("OK", f"Manager unchanged; reused {manager.name} ({manager.stat().st_size / (1024 * 1024):.1f} MB). "
                   "Use --clean to force a fresh publish.")
        return manager

    dotnet = find_dotnet()
    if CLEAN:
        shutil.rmtree(manager_dir / "obj", ignore_errors=True)
        shutil.rmtree(manager_dir / "bin", ignore_errors=True)
    assets = manager_dir / "obj" / "project.assets.json"
    cached_project_hash = cache.get("project")
    # ReadyToRun needs the crossgen pack in the restore, so a fast/full switch must restore again.
    project_hash = _hash_files([project], extra=f"r2r={not FAST}")
    no_restore = assets.is_file() and cached_project_hash == project_hash and not CLEAN
    shutil.rmtree(output, ignore_errors=True)
    output.mkdir(parents=True, exist_ok=True)

    env = os.environ.copy()
    env["DOTNET_ROOT"] = str(dotnet.parent)
    env["PATH"] = str(dotnet.parent) + os.pathsep + env.get("PATH", "")
    env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    env.setdefault("DOTNET_NOLOGO", "1")
    env.setdefault("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1")
    # Start-up speed over file size: ReadyToRun pre-compiles the app (far less JIT work when the quick
    # panel or the window opens) and an uncompressed bundle does not have to be unpacked on every start.
    ready_to_run = "false" if FAST else "true"
    command = [
        str(dotnet), "publish", str(project), "--configuration", "Release", "--runtime", "win-x64",
        "--self-contained", "true", "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=false",
        f"-p:Version={VERSION}", f"-p:AssemblyVersion={_numeric_version(VERSION)}", f"-p:FileVersion={_numeric_version(VERSION)}", f"-p:PublishReadyToRun={ready_to_run}", "-p:TieredPGO=true",
        "-p:PublishTrimmed=false", "-p:DebugType=None", "--output", str(output),
        "--verbosity", "minimal", "--nologo",
    ]
    if no_restore:
        command.append("--no-restore")
    log("INFO", "Publishing WPF manager" + (" (incremental, no restore)" if no_restore else " (restore may run)"))
    run(command, env=env)
    if not manager.is_file():
        raise RuntimeError("The WPF publish completed without Relay.exe.")
    _write_cache("manager-cache.json", {"inputs": manager_hash, "project": project_hash})
    log("OK", f"Built {manager} ({manager.stat().st_size / (1024 * 1024):.1f} MB)")
    return manager


def run_protocol_tests() -> None:
    """Hardware-free lighting protocol tests (eVision framing, simulated keyboards, OpenRGB SDK)."""
    project = ROOT / "tests" / "RgbProtocolTests" / "RgbProtocolTests.csproj"
    if not project.is_file():
        log("WARN", "Protocol tests not found; skipped")
        return
    dotnet = find_dotnet()
    env = os.environ.copy()
    env["DOTNET_ROOT"] = str(dotnet.parent)
    env["PATH"] = str(dotnet.parent) + os.pathsep + env.get("PATH", "")
    env.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    env.setdefault("DOTNET_NOLOGO", "1")
    run([str(dotnet), "run", "--project", str(project), "--configuration", "Release", "--nologo"], env=env)
    log("OK", "Lighting protocol tests passed")


def ensure_headsetcontrol() -> Path | None:
    """Download the optional pinned HeadsetControl helper and verify its SHA-256."""
    target = ROOT / "third_party" / "headsetcontrol" / "headsetcontrol.exe"
    if target.is_file():
        digest = hashlib.sha256(target.read_bytes()).hexdigest()
        if digest == HEADSETCONTROL_SHA256:
            log("INFO", "HeadsetControl already present with matching checksum")
            return target
        log("WARN", "Existing HeadsetControl binary has a different checksum; replacing it.")
        target.unlink(missing_ok=True)
    target.parent.mkdir(parents=True, exist_ok=True)
    url = (f"https://github.com/Sapd/HeadsetControl/releases/download/{HEADSETCONTROL_VERSION}/"
           "headsetcontrol-windows-x86_64.exe")
    temporary = target.with_suffix(".download")
    try:
        log("INFO", f"Downloading optional HeadsetControl {HEADSETCONTROL_VERSION}...")
        request = urllib.request.Request(url, headers={"User-Agent": "Relay-build"})
        with urllib.request.urlopen(request, timeout=90) as response, temporary.open("wb") as stream:
            shutil.copyfileobj(response, stream)
        digest = hashlib.sha256(temporary.read_bytes()).hexdigest()
        if digest != HEADSETCONTROL_SHA256:
            raise RuntimeError(f"HeadsetControl checksum mismatch: {digest}")
        temporary.replace(target)
        log("OK", "HeadsetControl downloaded and checksum verified")
        return target
    except Exception as exc:
        temporary.unlink(missing_ok=True)
        with _LOCK:
            STATS["warnings"] += 1
            WARNING_LINES.append(f"HeadsetControl not bundled: {exc}")
        log("WARN", f"HeadsetControl was not bundled ({exc}). Additional headset support will be unavailable.")
        return None


def make_portable_zip() -> Path:
    portable = BUILD / "portable"
    shutil.rmtree(portable, ignore_errors=True)
    portable.mkdir(parents=True)
    required = [ROOT / "Relay.Tray.exe", BUILD / "manager" / "Relay.exe"]
    for item in required:
        if not item.is_file():
            raise RuntimeError(f"Required build output is missing: {item}")
        shutil.copy2(item, portable / item.name)

    # Preserve any non-single-file publish assets produced by future SDK versions.
    for item in (BUILD / "manager").iterdir():
        if item.name == "Relay.exe":
            continue
        destination = portable / item.name
        if item.is_file():
            shutil.copy2(item, destination)
        elif item.is_dir():
            shutil.copytree(item, destination, dirs_exist_ok=True)

    for name in ("LICENSE", "Install.bat", "Uninstall.bat"):
        path = ROOT / name
        if path.is_file():
            shutil.copy2(path, portable / name)
    notices = ROOT / "installer" / "THIRD_PARTY_NOTICES.txt"
    if notices.is_file():
        shutil.copy2(notices, portable / "THIRD_PARTY_NOTICES.txt")

    # The native helper searches beside Relay.Tray.exe; don't bury it in a subdirectory.
    headset = ROOT / "third_party" / "headsetcontrol" / "headsetcontrol.exe"
    if headset.is_file():
        shutil.copy2(headset, portable / "headsetcontrol.exe")

    DIST.mkdir(exist_ok=True)
    archive = DIST / f"Relay-{VERSION}-portable.zip"
    archive.unlink(missing_ok=True)
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=3) as zf:
        for file in sorted(portable.rglob("*")):
            if file.is_file():
                zf.write(file, file.relative_to(portable).as_posix())
    log("OK", f"Created {archive} ({archive.stat().st_size / (1024 * 1024):.1f} MB)")
    return archive


def find_makensis() -> Path | None:
    candidates: list[Path] = []
    for base in (os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"),
                 os.environ.get("ProgramFiles", r"C:\Program Files"),
                 os.environ.get("LOCALAPPDATA", "")):
        if base:
            candidates.append(Path(base) / "NSIS" / "makensis.exe")
            candidates.append(Path(base) / "NSIS" / "Bin" / "makensis.exe")
            candidates.append(Path(base) / "Programs" / "NSIS" / "makensis.exe")
    nsis_home = os.environ.get("NSIS_HOME")
    if nsis_home:
        candidates.append(Path(nsis_home) / "makensis.exe")
    for candidate in candidates:
        if candidate.is_file():
            return candidate
    executable = shutil.which("makensis.exe") or shutil.which("makensis")
    return Path(executable) if executable else None


def _numeric_version(version: str) -> str:
    base = re.split(r"[-+]", version, maxsplit=1)[0]
    if not re.fullmatch(r"\d+(?:\.\d+){0,3}", base):
        raise ValueError(f"NSIS file version must start with numeric version components: {version}")
    parts = [int(part) for part in base.split(".")]
    parts = (parts + [0, 0, 0, 0])[:4]
    if any(part > 65535 for part in parts):
        raise ValueError("NSIS version components must be 65535 or lower.")
    return ".".join(str(part) for part in parts)


def build_installer(required: bool) -> Path | None:
    makensis = find_makensis()
    if makensis is None:
        message = ("NSIS (makensis.exe) was not found, so the Setup.exe step cannot finish. Install NSIS with "
                   "'choco install nsis -y' or from https://nsis.sourceforge.io/Download. "
                   "Use --no-installer only if you intentionally want the portable ZIP without Setup.exe.")
        if required:
            raise RuntimeError(message)
        with _LOCK:
            STATS["warnings"] += 1
            WARNING_LINES.append(message)
        log("WARN", message)
        return None

    tray = ROOT / "Relay.Tray.exe"
    manager = BUILD / "manager" / "Relay.exe"
    for needed in (tray, manager, ROOT / "LICENSE", ROOT / "installer" / "Relay.nsi"):
        if not needed.is_file():
            raise RuntimeError(f"Cannot create installer; required build input is missing: {needed}")

    DIST.mkdir(exist_ok=True)
    setup = DIST / f"Relay-Setup-{VERSION}.exe"
    setup.unlink(missing_ok=True)
    helper = ROOT / "third_party" / "headsetcontrol" / "headsetcontrol.exe"
    command = [
        str(makensis), "/V2", f"/DAPP_VERSION={VERSION}",
        f"/DAPP_VERSION_NUM={_numeric_version(VERSION)}", f"/DROOT={ROOT}",
        f"/DINCLUDE_HEADSETCONTROL={1 if helper.is_file() else 0}",
        str(ROOT / "installer" / "Relay.nsi"),
    ]
    log("INFO", f"Using NSIS compiler: {makensis}")
    run(command, cwd=ROOT)
    if not setup.is_file() or setup.stat().st_size == 0:
        raise RuntimeError(f"NSIS completed but did not create the expected installer: {setup}")
    log("OK", f"Created {setup} ({setup.stat().st_size / (1024 * 1024):.1f} MB)")
    return setup


def _timed_job(label: str, name: str, function):
    previous = getattr(_TLS, "label", "")
    _TLS.label = label
    try:
        with step(name):
            return function()
    finally:
        _TLS.label = previous


def _run_parallel(jobs: dict[str, tuple[str, object]]) -> dict[str, object]:
    """Run independent build steps together, but wait for all and report every failure."""
    results: dict[str, object] = {}
    failures: list[tuple[str, BaseException]] = []
    with ThreadPoolExecutor(max_workers=max(1, len(jobs))) as pool:
        futures = {pool.submit(_timed_job, key, name, fn): key for key, (name, fn) in jobs.items()}
        for future in as_completed(futures):
            key = futures[future]
            try:
                results[key] = future.result()
            except BaseException as exc:  # report all independent step failures
                failures.append((key, exc))
    if failures:
        for key, exc in failures:
            log("ERROR", f"Build task '{key}' failed: {exc}")
        raise failures[0][1]
    return results


def main() -> int:
    global VERSION, VERBOSE, CLEAN, FAST
    parser = argparse.ArgumentParser(description="Build and package Relay without opening Visual Studio.")
    parser.add_argument("--no-package", action="store_true", help="Build executables only; do not create ZIP or Setup.exe")
    parser.add_argument("--installer", action="store_true", help="Compatibility flag; Setup.exe is included by default")
    parser.add_argument("--no-installer", action="store_true", help="Skip the NSIS Setup.exe (portable ZIP is still created)")
    parser.add_argument("--fast", action="store_true", help="Faster WPF publishing without single-file compression (larger manager executable)")
    parser.add_argument("--clean", action="store_true", help="Force a clean C++ and WPF rebuild, ignoring caches")
    parser.add_argument("--quiet", action="store_true", help="Show build steps and warnings only; full output remains in build/build.log")
    parser.add_argument("--test", action="store_true", help="Also run the hardware-free lighting protocol tests")
    parser.add_argument("--version", default=VERSION, help=f"Version used in package filenames (default: {VERSION})")
    args = parser.parse_args()
    if args.no_installer and args.installer:
        parser.error("--installer and --no-installer cannot be used together")

    VERSION = args.version.strip().lstrip("v")
    if not VERSION or any(not (char.isalnum() or char in ".-+") for char in VERSION):
        parser.error("--version may contain only letters, numbers, dots, hyphens or plus signs")
    try:
        _numeric_version(VERSION)
    except ValueError as exc:
        parser.error(str(exc))

    VERBOSE = not args.quiet
    CLEAN = args.clean
    FAST = args.fast
    started = time.perf_counter()
    exit_code = 0
    try:
        BUILD.mkdir(exist_ok=True)
        DIST.mkdir(exist_ok=True)
        log("INFO", f"Relay build {VERSION} starting (Python {sys.version.split()[0]}, root {ROOT})")
        log("INFO", f"Log file: {LOG_FILE}; build mode: {'clean' if CLEAN else 'incremental'}"
                     f"{' / fast publish' if FAST else ''}")
        if not args.no_package and not args.no_installer and find_makensis() is None:
            raise RuntimeError(
                "NSIS (makensis.exe) is required for the standard packaged build. "
                "Install it with 'choco install nsis -y' or from https://nsis.sourceforge.io/Download. "
                "Use --no-installer only when you intentionally want the portable ZIP without Setup.exe."
            )
        if args.test:
            _run_parallel({"tests": ("Lighting protocol tests", run_protocol_tests)})
        if args.no_package:
            jobs = {
                "native": ("Native monitor (C++)", build_native),
                "manager": ("Manager (WPF / .NET)", build_manager),
            }
            _run_parallel(jobs)
            log("INFO", "Packaging skipped (--no-package)")
        else:
            jobs = {
                "native": ("Native monitor (C++)", build_native),
                "manager": ("Manager (WPF / .NET)", build_manager),
                "headset": ("Optional HeadsetControl helper", ensure_headsetcontrol),
            }
            _run_parallel(jobs)
            package_jobs: dict[str, tuple[str, object]] = {
                "portable": ("Portable ZIP", make_portable_zip),
            }
            if not args.no_installer:
                # Setup.exe is part of the normal packaged build. --no-installer is
                # the explicit opt-out for users who only want the portable ZIP.
                package_jobs["installer"] = ("NSIS Setup installer", lambda: build_installer(required=True))
            _run_parallel(package_jobs)
    except subprocess.CalledProcessError as exc:
        log("ERROR", f"Build command failed with exit code {exc.returncode}.")
        exit_code = exc.returncode or 1
    except Exception as exc:
        log("ERROR", str(exc))
        log("DEBUG", traceback.format_exc().strip())
        exit_code = 1
    finally:
        print_summary(time.perf_counter() - started, exit_code)
        if _log_handle is not None:
            _log_handle.close()
    return exit_code


def print_summary(total: float, exit_code: int) -> None:
    log("STEP", "=" * 8 + " Build summary " + "=" * 8)
    for name, elapsed, ok in sorted(STEP_TIMES, key=lambda item: item[0]):
        log("OK" if ok else "ERROR", f"{'PASS' if ok else 'FAIL'}  {name}  ({elapsed:.1f}s)")
    unique_errors = list(dict.fromkeys(ERROR_LINES))
    if unique_errors:
        log("ERROR", f"{len(unique_errors)} distinct error line(s):")
        for line in unique_errors[:50]:
            log("ERROR", "  " + line)
        if len(unique_errors) > 50:
            log("ERROR", f"  ... and {len(unique_errors) - 50} more (see {LOG_FILE})")
    unique_warnings = list(dict.fromkeys(WARNING_LINES))
    if unique_warnings:
        log("WARN", f"{len(unique_warnings)} distinct warning(s):")
        for line in unique_warnings[:20]:
            log("WARN", "  " + line)
    log("OK" if exit_code == 0 else "ERROR",
        f"Build {'SUCCEEDED' if exit_code == 0 else 'FAILED'} in {total:.1f}s "
        f"({len(unique_errors)} error(s), {len(unique_warnings)} warning(s)). Full log: {LOG_FILE}")
    if exit_code == 0:
        log("OK", f"Output folder: {DIST}")


if __name__ == "__main__":
    raise SystemExit(main())
