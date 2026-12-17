## 0.0.2.8
- Replaced the hand-drawn "C" tile in the tray menu header with the actual blue power-symbol app logo used by the title bar and About page.
- Corrected the Fn page note: the table lists the current device EC's Fn shortcut definitions instead of calling them fixed Clevo EC definitions.
- The project is written in C# (.NET 11 / WPF), not C; `LangVersion` is explicitly pinned from `latest` to C# 15.0, the newest stable language version supported by the .NET 11 SDK.
- Every feature page (Dashboard, Cooling, Performance, Temperature, Lighting, Battery, Fn keys, Settings, About) now uses the same responsive card layout: the column count follows the window width, cards keep their natural height and pack into the shortest column, main cards span columns where useful, and maximized windows gain extra columns instead of stretched cards. Temperature core pairs per row adapt from 2 to 3 or 4 with card width.
- Unified spacing across all pages: 20/14 page padding, 12 px horizontal and vertical card gaps, 14/12 card padding and 12 px gap after info bars; removed scattered per-page margins and the fixed 1000 px content width in favour of shared resources and the adaptive card panel.
- Trend zoom reset is now a standard "Reset zoom" button in each trend card's header, enabled only while a drag-selected range is active and restoring the full range on click; removed the tiny in-chart hint while keeping drag-to-zoom and double-click reset.
- Fixed trend charts showing disconnected chunks: history is now rolled and trimmed to the currently selected range (15 minutes / 1 hour / 3 hours) with expired backup samples and the persisted file deleted on expiry; after a restart, window minimize or resume from sleep, a sampling gap longer than 35 seconds discards the stale earlier segment instead of stitching multiple runs into separate blocks.
- Reduced trend history disk writes: following THRM's history.bin persistence strategy, whole-file rewrites were replaced by an append-only record stream (new samples are batched in memory and appended backstage as 81-byte records every 15 samples or 60 seconds, never on the telemetry or UI thread). The full file is compacted atomically through a temporary file only when appended records exceed about twice the current retention window, when switching to a shorter range, after a sampling-gap reset, legacy migration or tail repair, with CRC32 validation and torn-tail recovery.
- Fixed stutter and dropped frames when maximizing, restoring or minimizing the window: hardware telemetry polling, blocking GC and working-set trimming no longer run inline on the UI thread during StateChanged; they run in the background and trimming waits for the minimize animation to finish. Maximize/restore no longer triggers redundant telemetry polls.
- Corrected the Dashboard card arrangement: the default window layout is unchanged again (four equal-height telemetry cards in one row, three power-mode cards in one row, GPU switch and Display & audio stacked on the left, System switches and Lock keys stacked on the right); only on wide/maximized windows the GPU switch moves up next to Power mode, Default fan rule and Windows power mode to form a row of four, while Display & audio, System switches and Lock keys sit below in three equal columns at their natural height.

## 0.0.2.6
- Temperature page CPU card: the package value is right-aligned to the card edge; cores stay in balanced columns (odd counts and hybrid topologies such as 1P+4E place the extra core in the left column) with fixed-width, right-aligned value columns.
- Fn page: renamed the mapping title to "Firmware Fn shortcut definitions" and switched the shortcut list to a horizontal 5-column grid.
- Settings sampling interval: the default 2 s entry is labelled "2 s (default)".
- Power modes: Quiet (the base EC mode) is always listed in the tray menu, dashboard selector and F3 cycle while optional modes still follow the firmware capability mask, fixing the shrinking tray mode list.
- Faster "Registering the app" installer stage: the setup helper now reads the bound AcpiBridge driver version and INF name directly from the device registry keys instead of running multiple slow WMI `Win32_PnPSignedDriver` queries, cutting component checks from about 8 seconds to under 1 second.
- Autostart task: registers the any-user logon task with the proper Task Scheduler group principal (GroupId + Group logon type) and recognizes the current-user fallback task, so installs and startups no longer retry a failing registration and log errors each time.
- Local trend history persistence: automatically saved to `%LOCALAPPDATA%\ClevoOpenControl\trend-history.bin` and restored after restart, install, update or in-place upgrade with up to three hours of data; uninstall removes it with the user data and it is never uploaded.
- Documentation cleanup: removed the redundant "no source reused" disclaimers from README / NOTICE and documented Segoe Fluent Icons (Windows system font, not redistributed) and Fluent System Icons (MIT, shipped with WPF UI).

## 0.0.2.5
- Temperature page CPU card: the package value now aligns with the left core value column instead of sitting alone at the card's right edge; cores are split into balanced columns (odd counts and hybrid topologies such as 1P+4E place the extra core in the left column instead of leaving an empty trailing cell) with fixed-width, right-aligned value columns.
- Reworked the Performance page into two independent card columns so every card keeps its natural height instead of being stretched by a neighbour and leaving large blank areas.
- Moved CPU core unparking into the Windows features card next to hardware-accelerated GPU scheduling (HAGS); each switch appears only when its capability is available, and the CPU power features card now holds only SpeedStep and Speed Shift EPP.
- The title-bar theme button now cycles System → Dark → Light on click and the popup menu was removed; the tooltip explains the click action and the Settings theme dropdown stays in sync.

## 0.0.2.4
- Lighting page: the inline RGB palette and picker are now disabled and dimmed with a tooltip when the selected effect does not support custom colors (Wave, Random, Scan, Snake, the random-color variant of Breathe/Blink/Key ripple/FadeInOut, and fixed legacy effects).
- Restored the full 16-color legacy preset palette (4×4) in the inline color picker instead of only 8 colors.
- Distinguished Wave (continuous wave) from Key ripple (key-press triggered) and updated the Simplified/Traditional Chinese and English labels; redrew every keyboard and light bar effect icon (Wave, Breathe, Scan, Blink, Random, Key ripple, Snake, Fn, FadeInOut, per-key RGB, light bar Static and Color cycle, etc.) so icons match their labels.
- Added THRM-style trend hover readouts: crosshair, data point markers and an opaque tooltip card (time, series names, color dots and values) without blur or translucent backgrounds to save resources; drag on the chart to select a time range and zoom, double-click to reset, with the operation hint shown in each trend card.
- Made in-card section dividers visible in dark mode by adding a shared divider style and applying it to the Dashboard, Performance and Lighting pages.
- Fixed non-modal dialogs (System information, Changelog, Donation, etc.) showing mismatched content and title bar colors when switching light/dark themes while open: theme changes now refresh the Mica backdrop and dark window attribute of every open FluentWindow.
- Reworked the Temperature page CPU core rows into a two-column aligned grid (labels left-aligned, values right-aligned and the rightmost values aligned with package/memory/mainboard/GPU edges) and unified row heights, row spacing and margins across all temperature cards.
- Renamed the sidebar "Power" module to "Performance" (效能 in Traditional Chinese); moved the Hardware-accelerated GPU scheduling (HAGS) switch from Settings to a card on the Performance page (spanning the row when no GPU power-limit card exists); the Performance page capability gate now also considers HAGS availability, and the Settings page no longer shows that card.

## 0.0.2.3
- Fixed vertical alignment of toggle rows that have a subtitle (Minimize to tray on close, Start with Windows): the toggle now centers on the title and description block instead of sitting too high, matching the other toggle rows with descriptions.
- Absorbed and implemented: wake-free discrete GPU D3 sleep/disabled detection through CfgMgr32; while the GPU is asleep or disabled, nvidia-smi, LibreHardwareMonitor and the fan scheduler skip discrete GPU temperature polling, and the Dashboard and Temperature pages show "D3 sleep" / "disabled"; added a telemetry sampling interval setting (1 / 2 / 3 / 5 s); introduced LibreHardwareMonitorLib with only the GPU sensor group enabled for supplemental readings such as GPU memory junction (VRAM) temperature; added a CPU core unparking switch on the Power page (sets the AC minimum unparked cores value to 100% in every Windows power scheme and restores 4%, leaving DC untouched); added a Hardware-accelerated GPU scheduling (HAGS) switch in Settings (takes effect after restart); enabled process EcoQoS while the window is hidden or minimized; made the OSD click-through; added a Minimize to tray on close switch in Settings; re-applied the saved blue-light filter after display changes and resume.
- Full audit and fixes: the Power page capability gate now includes core unparking; LibreHardwareMonitor selects a single GPU on hybrid laptops (NVIDIA first, then AMD, then Intel) so integrated GPU sensors never mix into discrete GPU data, opens and closes its session on demand for every sample so its background refresh task cannot keep polling NVAPI, and backs off after a sampling failure; the telemetry timer skips overlapping ticks when a poll takes longer than the interval and disposal no longer races with an in-flight poll; stale D3 device nodes clear the cached device ID and re-probe; the core unparking write path has exception protection; Windows shutdown/logoff now closes the window instead of hiding to the tray; every exit path unsubscribes the SystemEvents handlers.

## 0.0.2.2
- Merged the valid-range text for the GPU power limit and PL limits into each card's description instead of showing a separate range line below the controls.
- Embedded the keyboard color picker directly in the Lighting page (HSV spectrum, hue strip, preset palette, R/G/B and HEX inputs) so no separate color dialog is needed; multi-zone and legacy zone keyboards now select a swatch and edit that zone in the same inline picker.
- Added a live current-configuration summary below the keyboard and light bar previews (effect, brightness, speed and color or zone count).
- Added toggleable trend cards to Power, Temperature and Battery: power trend (CPU/GPU power), temperature and fan trend (CPU/GPU temperatures and CPU/GPU fan RPM), and battery trend (level and charge/discharge power), with 15 minute / 1 hour / 3 hour range selection. The choice is saved, and history stays in memory for at most three hours.
- Confirmed the companion package to Control Center is Fn hotkeys and OSD (package CLEVOCO.FnhotkeysandOSD, FnKeyPack); README installation, uninstall and cleanup notes now state that COC replaces both Control Center and Fn hotkeys and OSD, and cleanup matches the related uninstall entries and shortcuts.

## 0.0.2.1
- Redrew the Temperature navigation icon as a standard Fluent line thermometer so its stroke weight and visual size match the other navigation icons.
- Reworked the Temperature page into two independent vertical stacks so every card sizes to its actual readable rows instead of stretching to match a neighbour; GPU and CPU card heights are no longer forced to align.
- The mainboard card on the Temperature page now shows only "PCH temperature" and no longer displays the sensor source line.
- Moved the Temperature page between Power and Lighting in the sidebar, giving the order Cooling → Power → Temperature → Lighting.

## 0.0.2.0
- Fixed UI elements that stayed stale after switching between light and dark themes without changing pages: dashboard system switches and lock indicators, Fn mappings, lighting zone colors, system information, tray menu, theme menu, battery progress bar, fan curve canvas, changelog document and color picker now use dynamic resource references or subscribe to theme changes.
- The setup helper now follows the theme saved by Clevo Open Control (falling back to Windows only when unset), so it no longer opens in a light theme while COC is dark.
- Unified the shared button template and fixed horizontal/vertical button text centering; adjusted the icon position in the main window and dialog title bars so the icon and title share one horizontal center line.
- Unified card gutters and padding across all pages: horizontal/vertical card gaps are 12, card padding is 14×12 and page margins are consistent; shortened the Fn shortcut page note.
- Split PL time into PL1 time and PL2 time on the Power page: live values read the two independent MSR 0x610 time windows; Control Center saved values and BIOS defaults show their stored PL1 time, while PL2 time and every unconfigured field show N/A; the editor distinguishes the DCHU-written PL1 time from the read-only N/A PL2 time.
- Added CPU voltage (IA32_PERF_STATUS) to the dashboard CPU card and GPU memory clock (nvidia-smi) to the GPU card; removed memory and disk temperature rows from the dashboard.
- Added a Temperature sidebar page between Lighting and Battery: CPU package and per-physical-core temperatures, GPU core and VRAM temperatures, all installed memory module temperatures, all internal disk temperatures, and mainboard/PCH temperature with source; unavailable sensors or reads show N/A and the page is capability-gated.
- The tray menu, dashboard power-mode selector and F3 cycling now share the firmware capability packet's power mode list instead of hardcoding Quiet/Power saving entries.

## 0.0.1.9
- Disabled Smooth curve after Restore default so the built-in template is never smoothed again; the PL time row shows two values only when both PL1 and PL2 windows are valid and differ, otherwise the single readable value; fixed the changelog justification gaps and inline-code colour.
- Custom fan curves are now stored per power mode and per fan (matching Control Center's profile_Fan.xml layout; each mode starts from the same default template). Selecting the Custom fan mode applies the saved curve for the current mode and writes its power-mode profile ID, and the Cooling page refreshes when the power mode changes.
- Replaced the default custom fan curve with a built-in smooth 10-point template (35–90°C, 20→100%): a 20% floor keeps quiet continuous airflow, the middle ramp climbs gently and reaches 100% at 90°C; Restore default now loads this template (the firmware 10-level table is fixed and cannot take more points).
- Split the WPF application further into `ClevoOpenControl.UI` (shared theme resources, controls, dialog chrome, OSD, tray and composition services) and `ClevoOpenControl.Views` (feature pages and dialogs), leaving `ClevoOpenControl` as the startup entry, main window and runtime assets; shared styles, resource dictionaries, icons and `DialogTitleBar` stay single-sourced and are reused by the setup helper too.
- Fixed the rectangular focus ring WPF-UI drew around a toggle switch when it received keyboard focus; the pill track outline and fill stay visible.
- Restored the compact vertical sidebar (icon above label) and removed the pane background and divider border that were too visible, correcting the previous horizontal layout change.
- Fixed F3 performance mode cycling: modes now cycle in the firmware-declared order from capability page 7[17] (Quiet, Performance, Entertainment, Power Saving, skipping undeclared modes); the mode is written and read back before switching, and switching a mode now also sets the fan mode back to Auto and releases the custom fan scheduler and manual duty override so each EC power mode's fan profile actually takes effect, keeping the UI and OSD in sync.
- Fixed F9 touchpad toggling showing no feedback: when the system status key is unreadable the accepted system hotkey now counts as applied, keeps the OSD and refreshes the UI state.
- Unified airplane mode on the Windows system OSD: removed the custom OSD from both F11 and the Dashboard airplane switch.
- Strengthened Fn hotkey delivery: listen directly on the ACPI event device first and fall back to the OutLog observer when the OEM DCHUService holds the device.

## 0.0.1.8
- Unified parentheses in the Simplified and Traditional Chinese UI strings to full-width forms without extra spaces and fixed one inconsistent Chinese quote style.
- Restored native Fn hotkey monitoring (OutLog Arg001): F3 performance mode, F6 mute, F9 touchpad, F11 airplane mode and Fn lock, each with its OSD and icon; F1/F2 brightness and volume use the Windows native OSD instead of a duplicate overlay.
- Dashboard brightness and volume sliders now follow system values in real time after Fn keys or system changes.
- Fn page shortcut descriptions now match the actual definitions (F6 mute etc.).
- Sidebar redesigned as an expanded navigation pane; unified description punctuation: card subtitles and hints have no trailing period, multi-sentence English hints use semicolons, and full-sentence info bars and dialogs keep their periods.
- Main window height is now calculated from the features actually supported by the machine and the Dashboard content instead of a fixed 900 height, so machines with fewer supported features get a shorter window; width stays 1080 with a 1020 minimum and height is clamped to the work area. Cooling, Lighting and Settings spacing was tightened further so every page still fits without scrollbars at the default height.
- Added a first-run safety notice: on first launch it explains the risks of direct ACPI/EC and hardware writes, the lack of affiliation with vendors and the GPL-3.0 disclaimer, and offers a way to support the author; confirmation must be checked before Agree and continue is enabled, while Disagree and exit or closing the window exits the app without touching hardware.
- Fixed the OSD appearance when a feature is turned off: the icon badge turns gray with a slash overlay, and the touchpad now uses a vector touchpad outline (including the bottom button divider) instead of the font touch-pointer glyph.
- Improved animation and interaction smoothness: keyboard lighting previews now sync to compositor frames with time-based phase updates and cached key geometry and theme state; Control Center process polling and the Power page GPU power-limit read run on background threads to avoid periodic dropped frames and page-switch stalls.
- The main window now restores its default size and centres itself on the first open after each launch or update instead of keeping the previous position or maximized state.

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
