## 0.0.1.7
- Restored the Power page GPU power-limit card to half width with compact inline stats; the slider and input no longer stretch across the card.
- Removed repeated words from Power page labels (the duplicated "live MSR / live / default" prefixes/suffixes in the PL, live power and BIOS default rows) and corrected the DCHU tip to match the actual side-by-side layout.
- Rebuilt the Battery page rows as uniform rows; hidden entries collapse as whole rows so no blank gap remains between charge power and battery voltage; fixed cross-thread UI updates in the battery refresh.
- Dashboard telemetry cards now size to their visible rows instead of leaving blank space; unified the Mainboard/Memory card heading style with the CPU/GPU cards and aligned the GPU status row height with the other telemetry rows.
- Another full pass over typography, spacing, alignment and hidden-row behaviour across all pages.
- Changelog, color picker, system info and donation dialogs now use the same title bar as the main window (icon + title + close button), fixing the misaligned title and close button; the color field marker stays inside the field and presets use an aligned 4×4 grid.

## 0.0.1.6
- Fixed Maximum / MAX-Q fan modes not taking effect on some ECs: they now force full duty through the PK04(1)/0xC1 duty channel and restore firmware auto control when switching back, exiting or resuming from sleep.
- Fixed per-key RGB keyboards not responding: reports are sent as 64-byte HID packets, and the keyboard MCU sleep timer is woken and re-armed at startup and before every keyboard operation.
- Fixed light bar control: uses 64-byte reports and the X58 parameter order so effect, color, brightness and speed apply immediately.
- Lighting settings now apply immediately with the Apply buttons removed; keyboard and light bar speed and brightness default to 2, random-capable effects default to random colors, and the light bar Effect title position was adjusted.
- Added per-key Blink (custom matrix or random per-LED colors) and implemented Ripple and FadeInOut through a low-level keyboard hook.
- Previews mirror the hardware blink frames; preview animations pause while the keyboard/light bar is asleep or the window is minimized, and the light bar follows the keyboard sleep timer.
- All OSD notifications now have centered icons with a slightly larger badge.
- Reworked the Power page into a 2×2 layout (live power, CC saved values, CPU power features, PL settings) and added live GPU power, CPU + GPU total and BIOS default PL values; moved battery voltage to the Battery page.
- Fixed the NVIDIA power-limit card being hidden on newer drivers: when `power.limit` is N/A it reads `enforced.power.limit` with a `-q -d POWER` fallback, and shows the current limit, default limit and Dynamic Boost headroom.
- Unified heading, label and hint typography and spacing across pages; the Power page uses a compact layout with the GPU power-limit card back at half width instead of full-width value rows, Fn read results are arranged compactly, and hidden battery rows no longer leave blank gaps.

## 0.0.1.5
- Autostart task now starts at logon of any user with highest privileges, uses localized author/description metadata, and has no logon delay.
- Faster logon startup: hardware probing runs in parallel, Control Center processes are stopped first, and custom fan control engages as early as possible.
- Removed cleanup steps that failed on protected paths and fixed the Stop AddFn process-exit race.
- Added disk temperature (native NVMe SMART) and DDR5 DIMM temperature (SPD5118 via PawnIO SMBus).
- Fn page now shows the EC version and Fn-lock state read from firmware, with corrected wording.
- About page order: About, Updates, Donation; localized Chinese app name in the title bar; title-bar theme switch; Control Center still-running warning.
- Power page uses a two-column status/edit layout with compact input widths; refined OSD glyphs and icon badge.
- First published GitHub Release.

## 0.0.1.4
- Unified changelog typography with the app, removed the duplicated heading, and moved the scrollbar to the window edge.
- Split power readout and power input into separate cards with active MSR values shown before CC saved values.
- Removed the redundant page headings on Cooling and Power pages and matched PL input widths to their labels.
- Made fan curve smoothing a one-shot operation; the button stays disabled until a point is edited.
- Removed the unused Fn hotkey listener; the Fn page now documents the fixed firmware shortcuts.
- Import and clean removes leftover CLEVOCO UWP data in the current user profile after the packages are uninstalled.

## 0.0.1.3
- Split Cooling and Power into their own sidebar pages instead of side-by-side columns.
- Aligned the PL1/PL2/PL time input boxes to the width of their labels.
- Removed the duplicated memory row from System Information.
- Unified the dashboard memory slot format to "installed/total" (for example 2/4).

## 0.0.1.2
- Made all numeric inputs compact, centered and consistent; aligned PL inputs with their labels and moved the PL time unit into its label.
- Fan offset is now opt-in (off by default, 0%), has no step ticks, and can only be adjusted when enabled.
- Removed the manual fan duty fallback that overwrote the fan offset field.
- Fixed the fan table max-RPM field offset (bytes 10–11, not idle RPM) and removed stale captured defaults.
- Restore default now loads Control Center's built-in fan curve; the table can only be edited in Custom fan mode.
- Fixed missing On/Off OSD text and centered OSD content; restored the fan offset OSD icon.
- Launching after an install or update now shows the main window; second launches bring the existing window forward.
- Added a clean `--exit` handshake and installer close command so updates stop the app fully before replacing files.
- Fitted the OSD card width to its content so short messages no longer leave a wide empty area.
- Clarified DCHU saved PL values versus live MSR active values; unset saved entries now show "Not set" and inputs fall back to active/default values.
- Added a note that Control Center's built-in default fan curve is shared by all fans; aligned section headings with their cards.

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
