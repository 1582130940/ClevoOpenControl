# Changelog

## 0.0.1.1
- Fixed blue-light filter defaulting to 1% instead of 0% by filtering neutral gamma readout noise.
- Renamed GPU clock labels to Core clock and PKG Power to CPU package power.
- Added live PL time windows from MSR 0x610; made EPP, fan offset and GPU power limit fields directly editable.
- Removed the unverifiable C1E toggle; the signed MSR module cannot read its register.
- Gave Caps/Num/Scroll Lock distinct OSD indicators, equalized lighting effect buttons, fixed the light-bar Wave label.
- Rebalanced dashboard power cards, moved component links into the README, and audited docs and scope wording.

## 0.0.1.0
- Split Cooling and Power into side-by-side modules. Power limits now show DCHU current values, live MSR 0x610/RAPL values, PKG power, PL time, and valid ranges (1–330 W).
- Added CPU SpeedStep, Speed Shift EPP (0–100), C1E/idle-state switches and NVIDIA GPU power limit with range/default.
- Added Control Center Power Saving mode, fan speed offset, Turbo fan switch, and per-fan Restore Default (captures each fan's own EC/CC default).
- Added keyboard and light bar Restore Default, icon effect buttons, multi-zone (3/4/6) editing, and legacy DCHU 103 / 15-color RGB keyboard support with WMI fallback.
- Restored Fn/Win swap; renamed Win/Fn locks; moved Caps/Num/Scroll Lock to a status-only row.
- Lighting previews and OSD now follow the Windows animation setting; expanded compatibility and low-memory optimizations (native tray host, cached rendering, paused hidden polling, working-set trim).
- Added automatic log rotation/cleanup, component hyperlinks, README credits/notices, and simplified changelog.

## 0.0.0.14
- Split Core library and read-only Probe CLI; LLT-style card rows, guarded selectors, Noiseless mode, CC cleanup improvements.

## 0.0.0.13
- Power mode and linked fan rule as equal-width drop-down cards.

## 0.0.0.12
- First-run main window, aligned telemetry card dividers, GPU apply state, battery colors, clean build outputs.

## 0.0.0.11
- Unified Fluent dialogs/radii, CC UWP/MSI cleanup, component checks, portable build scripts, driver payload in repo.

## 0.0.0.10
- UI spacing/icons cleanup, whole-second OSD duration, sleep timer fix, default window sizing.

## 0.0.0.9
- Localized GUI setup helper, memory/NPU telemetry, per-key RGB, custom color picker, Fn hotkey page, system info, OSD options.

## 0.0.0.8
- GPLv3, Core protocol fixes (Fn/Win lock, touchpad, camera, airplane), PawnIO CPU telemetry, system info, Fn hotkeys, import-and-clean, icon/sidebar redesign.

## 0.0.0.7
- Opaque drop-downs, capability-gated telemetry rows, keyboard/light bar previews, GPU status, stronger CC shield.

## 0.0.0.6
- Dashboard rewrite, GPU switch drop-down, PawnIO PMT PCH fallback, battery descriptions, tray menu, About page.

## 0.0.0.5
- Unified typography/spacing/inputs, responsive layout, fan/PL controls, OSD tweaks.

## 0.0.0.4
- DCHU fixes, GPU switch/battery control restored, PCH temperature, power/fan linkage, system switches.

## 0.0.0.3
- Merged overview and controls, Windows power mode, new icon.

## 0.0.0.2
- ACPI\CLV0002 support, smooth fan curves, active fan control, CC shield.

## 0.0.0.1
- Initial release.
