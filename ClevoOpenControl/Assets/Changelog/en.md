## 0.0.0.14
- Split the codebase like Lenovo Legion Toolkit: `ClevoOpenControl.Core` holds models, hardware protocols, telemetry and OS services with no WPF references; the WPF app contains only UI, controls, dialogs, tray and OSD; added a read-only `ClevoOpenControl.Probe` CLI and `ClevoOpenControl.slnx`. Services receive settings via constructors.
- Added LLT-style `CardControl` rows (icon, title, description, right-side control) for fan mode, Noiseless mode and active fan control; combo boxes, toggles and long-running buttons disable while applying and revert/reload on failure.
- Added Control Center's Noiseless mode (寂静模式) toggle when the firmware capability bit is present; it is enabled only in Automatic fan mode and writes package 4/55 plus AppSettings 4/9 like CC.
- Fixed clipped labels in the equal-width Windows power mode card.
- Aligned GPU mode names with Control Center: Integrated GPU only (仅核显), MSHybrid (混合输出), Dynamic switching (动态切换), Discrete GPU only (独显直连).
- Added "Open log folder" in Settings; logs live in %LOCALAPPDATA%\ClevoOpenControl\logs.
- Control Center cleanup now removes orphaned MSI registrations after msiexec 1605/1612, Start Menu/Desktop shortcuts, leftover Hotkey folder and clevomof.dll.

## 0.0.0.13
- Power mode is now a drop-down menu; power mode, default fan rule and Windows power mode sit in one row of three equal-width cards.
- Default fan rule is separated from the power mode card and shows only when fan control is supported.
- Fan modes keep the original Control Center set: Auto, Max, Silent (under Entertainment), Custom and Turbo/MaxQ (under Performance when supported).

## 0.0.0.12
- README third-party table no longer includes check-date annotations.
- First launch after a fresh installation shows the main window; later launches follow the configured minimized-to-tray startup.
- Build script cleans old publish outputs and previous installer versions before building.
- Battery page uses semantic colors (green while charging, red when low, neutral otherwise) instead of accent blue.
- GPU switch Apply button is disabled with a tooltip when the selected mode is already active.
- Telemetry card dividers use fixed section heights so the Mainboard/Battery and Memory/Disk cards align.

## 0.0.0.11
- Moved the driver payload into the tracked `drivers\` directory, added `scripts\setup-env.ps1` and `scripts\uild.ps1 -Installer` for one-click portable toolchain setup and installer builds, and removed GitHub Sponsors from the README.
- First-install component check in the setup helper now repairs missing `DCHU\InsydeDCHU.dll`, ACPI bridge devices/drivers and `CCDCHUService`, and the Dashboard/Settings show missing components.
- README now documents uninstalling the original Control Center before installing Clevo Open Control and the full installation tutorial.
- Renamed "Updates & About" to "About" and removed app-internal update/about bullet from the README.
- Unified corner radii with WPF UI resources (4 px controls, 8 px cards, dialogs, popups and OSD); fixed low-contrast slider and progress tracks; standardized sidebar icons on a uniform 24 px Fluent grid.
- Replaced Win32 message boxes and the WinForms color dialog with WPF UI Fluent dialogs and a WPF UI HSV color picker; unified System information, changelog, donation and color picker window layout.
- Control Center cleanup now uninstalls UWP/AppX packages and classic installer/MSI entries before removing leftover services (such as HKClipSvc) and retrying folder cleanup; results are summarized instead of showing raw errors.
- Setup helper treats pnputil exit code 3010 and restart-required output as success, reports "Restart required" directly, and collapses detailed logs by default.
- Added a large battery gauge to the Battery page; made keyboard and light bar previews transparent and theme-aware instead of black boxes.
- Fixed OSD opacity slider writing a 1000x value to settings.

## 0.0.0.10
- Removed redundant page titles and tightened card padding, gaps and alignment across all pages, including telemetry card right margins, switch column alignment and the Windows power mode card.
- Replaced sidebar glyph icons with uniform-height Fluent vector icons and switched the title bar logo to a high-resolution PNG to remove jagged edges.
- OSD display duration is now set in whole seconds (1–5 s, default 2 s); existing 1.2 s defaults migrate to 2 s.
- Fixed the keyboard sleep timer input boxes clipping their text; the default 0 h / 0 min / 30 s is shown correctly.
- Tuned the default window height so the dashboard fits without a large empty area at the bottom; added the FluentSetup CLI workflow to produce the installer.

## 0.0.0.9
- Localized Fluent GUI setup helper (PawnIO / AcpiBridge status, progress, log copy, re-check) with English, Simplified and Traditional Chinese UI.
- Added memory module count/slots, type (DDR4/DDR5) and speed (MT/s), plus Intel NPU usage from the NPU device LUID and Windows GPU Engine counters.
- Fixed keyboard sleep timer units: CC stores hours/minutes/seconds, default 30 seconds; applying now also sends cmd121/sub24.
- Implemented per-key RGB static color editing: click/drag blank keycaps on a 6x20 Clevo layout, apply via HID (PID 8910) and persist the 120-LED matrix.
- Keyboard color picker now supports arbitrary RGB colors; light bar shows its 7 firmware preset colors only and uses the shared Apply effect label.
- Fn hotkey monitoring is opt-in (default off); Fn Keys page now shows firmware key map and recent events side by side with friendly event names.
- System information dialog trimmed to non-duplicated fields; DMI model badge opens it.
- Added OSD display duration setting (default 1.2 s) alongside opacity (default 50%).
- App keeps its own DCHU\InsydeDCHU.dll payload so Control Center folder can be fully removed; reset fan curve defaults to CC's default table with an explicit tooltip.
- Centered the main window on its monitor with a slightly narrower/taller default size, unified sidebar icon sizes, simplified Control Center card to one switch and one import-and-clean action.
- Rewrote README files with a centered logo header, badges and Chinese translation.

## 0.0.0.8
- Relicensed the project under GNU GPL v3.0 or later, flattened the repository layout, and rewrote the README with a Chinese translation and generic build instructions.
- Fixed Clevo protocol details: Win/Fn lock via DCHU cmd4 sub24/sub25, touchpad via Windows Ctrl+Win+F24, camera via command 34 and saved state, and airplane mode via Windows Radio Management COM.
- Added native Fn hotkey monitoring (OutLog Arg001): F3 mode cycle, F6 mic mute, F9 touchpad, F10 internal display off with wake, F11 airplane, brightness and keyboard backlight events, plus an Fn Keys page explaining firmware-defined mappings.
- CPU temperature and RAPL package power now use the signed PawnIO IntelMSR module; the active fan scheduler and telemetry no longer poll EC temperatures repeatedly.
- Added a system information dialog (BIOS, EC firmware, serial number, UUID, board, ACPI bridges) accessible from the title-bar model badge.
- Added continuous blue-light, brightness, volume and OSD opacity controls; stepped sliders show tick marks; OSD opacity defaults to 50%.
- Redesigned the icon (transparent full-size glyph), LLT-style vertical sidebar, blank-keycap keyboard preview and 12-segment light bar preview.
- Added import-and-clean for old Control Center configs; auto-start now always uses an elevated Task Scheduler task without a non-elevated fallback.

## 0.0.0.7
- Made drop-down menus opaque, redesigned the app icon, and switched update checks to GitHub Releases web/Atom endpoints to avoid API rate limits.
- Gated dashboard rows by hardware: single-fan systems hide the GPU fan, and integrated-only GPUs omit discrete-only clock, power, fan and VRAM rows.
- Added an animated keyboard lighting preview and a segmented Control Center-style light bar preview.
- GPU switch now shows the current mode and integrated/discrete adapter status; system switches show On/Off state text.
- Fixed mute/volume behavior to match Windows (moving the slider unmutes), and prevented safe mode from writing system volume, brightness, lock keys or autostart.
- Strengthened the default Control Center shield with process path scanning, startup shortcut/RunOnce cleanup, scheduled-task action checks and more frequent re-checks.

## 0.0.0.6
- Fixed unclickable drop-downs and settings switches; replaced title bar buttons with custom WPF controls.
- Reworked dashboard layout to match upstream: merged memory/disk and mainboard/battery cards, GPU switch as a drop-down, and added PawnIO IntelOOBMSM PMT fallback for PCH temperature on non-zero PCI bus platforms such as Arrow Lake-HX.
- Added value descriptions (100% / 70–80% / custom thresholds) to battery charging modes.
- Merged conflicting startup options into a single startup behavior drop-down; moved Updates and About to their own page with a donation QR popup and README donation section.
- Simplified the tray menu to a theme-aware Fluent menu with mode switching, show window and exit.

## 0.0.0.5
- Unified Fluent typography, spacing and input controls across all pages.
- Responsive window sizing and telemetry cards; compact dashboard and battery layouts.
- Fan curve and PL1/PL2 always editable; applying a curve switches to Custom fan mode.
- Improved OSD animation and localized lock-key and volume feedback.

## 0.0.0.4
- Fixed DCHU loading and package checks; restored GPU switching and battery charge control.
- Added PCH temperature via PawnIO and restored light bar control.
- Linked power modes with per-mode fan settings; moved fan control and power limits to Cooling & Power.
- Showed memory/disk capacity, merged system and lock-key switches, and made telemetry cards responsive.
- Unified Fluent inputs and spacing, optimized OSD animation and localization, added tray menu and changelog dialog.

## 0.0.0.3
- Merged overview and controls into one page.
- Added Windows 11 power mode (AC/DC) control.
- Updated application icon.

## 0.0.0.2
- Added ACPI\CLV0002 support.
- Added smooth fan curves and active fan control.
- Enabled Control Center shield by default at startup.

## 0.0.0.1
- Initial release.
