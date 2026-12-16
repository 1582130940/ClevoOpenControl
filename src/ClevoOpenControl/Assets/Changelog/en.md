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
