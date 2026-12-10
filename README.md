# Relay — Rust rewrite

Experimental independent Windows implementation for `rewrite/rust-build`. Rust application code with egui/eframe, HIDAPI and sysinfo; no WPF or legacy C++ application code. HIDAPI and graphics dependencies may use native libraries internally.

## Build

Install stable Rust and Visual Studio C++ Build Tools (MSVC linker), then run `cargo test` and `cargo build --release`. Launch `target/release/relay.exe`. CI uploads an executable artifact, not a stable release.

## Current scope

- AULA F75 receiver 3554:FA09 and VXE R1 family receiver IDs, vendor collection FF02:0002. Protocols ported from Relay's existing GPL source; hardware validation pending.
- Battery polling on a worker thread, persistent history, reorder buttons, dark/light theme, basic CPU and memory information.
- No taskbar overlay, tray lifecycle, drag ordering, updater, installer, full device support, RGB, macros, advanced PC inventory or quick panel yet. Not a replacement for stable Relay.

Protocol provenance: existing Relay `src/drivers/aula.cpp`, `aula_battery.h`, and `kysona.cpp`; retain their attribution in `docs/protocol-credits.md`.
