# Upstream references

This document tracks community and vendor sources reviewed for Clevo Open Control. Each
repository is counted once; forks and near-duplicates are grouped below.

## Totals

As of 2026-12-18, 51 distinct user-provided repositories have been reviewed: 14 early
references and 37 additional repositories added in the latest review. TUXEDO's official
repositories were reviewed separately and are not counted in the 51.

The reviewed code falls into nine areas: DCHU/ACPI/WMI protocol, fan control, keyboard
lighting, battery charging, GPU switching, CPU/GPU power policies, telemetry and trends,
UI architecture, and diagnostics.

## Main absorbed references

| Reference | License | Absorbed into COC |
|---|---|---|
| [ClevoControlPanel](https://github.com/xukuncai-hub/ClevoControlPanel) | MIT | DCHU AppSettings and capability bits, fan offset and turbo flags, CLEVO_GET WMI fallback, 15-color keyboard routing |
| [ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl) | Apache-2.0 | PK04(1)/0xC1 per-fan duty protocol, firmware auto restore, write safety rules |
| [Colorful Control Center](https://github.com/y4Nkk/colorful-control-center) | GPL-3.0-or-later | per-key keycap geometry and 120-LED layout facts, keyboard protocol notes, fan and charging research |
| [CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour) | unlicensed source reference | legacy DCHU command 103 keyboard protocol and keyboard type identification |
| [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) | GPL-3.0 | card rows, navigation, service/client structure, status-dot styling |
| [THRM](https://github.com/TIANLI0/THRM) | MIT | trend hover readout, drag-selected range, zoom reset, append-only history persistence |
| [ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit) | MIT | wake-free GPU D3 state detection, sampling interval, EcoQoS while hidden in tray |
| [p15-control](https://github.com/yctfjsdjb/p15-control) | MIT | CPU core unparking, HAGS toggle, blue-light filter reapply after display changes |
| [clevo-light](https://github.com/ChuTTy32/clevo-light) | MIT | Clevo ACPI/WMI interface and lighting reference |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | MPL-2.0 | unmodified NuGet package for supplemental GPU sensors |
| [clevo-cc-linux](https://github.com/aipno/clevo-cc-linux) | MIT | page 7 V0/V1 capability layout, read-only GCMD fallback, Rust workspace structure |
| [Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux) | source reference | duplicate clevo-cc-linux family; same capability and GCMD findings, not counted separately |
| [custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app) | source reference | page 7 capability bit map; confirmed turbo fan byte 16 bit 4 and fan offset gate |
| [ClevoThermal](https://github.com/ren85688/ClevoThermal) | GPL-3.0 | Clevo WMI fan backend reference and PCIe ASPM cooling idea; reviewed, not enabled |
| [Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper) | MIT | anti-dust fan, emergency thermal cutoff and FlexiCharger presets; reviewed, no unverified writes added |
| [colorful-control-center](https://github.com/yuwensikuong-netizen/colorful-control-center) | GPL-2.0 | FlexiCharger command 118 and battery calibration notes; reviewed, pending validation |

## Absorption timeline

| Date | Commit | Absorbed or applied |
|---|---|---|
| 2026-12-16 | `787adff` | DCHU capability table and fan controls, Clevo WMI fallback, fan offset/turbo, CPU policies, lighting and tray workflows |
| 2026-12-16 | `9685c2e` | Per-key RGB layout and HID transport, keyboard type and light-bar protocol, NPU telemetry |
| 2026-12-17 | `4d3f0c4` | Wake-free GPU D3 state, LibreHardwareMonitor GPU sensors, core unpark, HAGS, telemetry and trend foundation |
| 2026-12-17 | `370a0e4` | Trend hover, drag range and zoom reset, lighting trends, power page refinements |
| 2026-12-17 | `a1da58c` | Adaptive card layouts, append-only trend history cleanup and lower disk writes |
| 2026-12-18 | `ee2afd3` | ACPI bridge checks, EC/DCHU write allow-lists, range checks, duplicate suppression, rate limits and read-back verification |
| 2026-12-18 | `6c554dc` | Platform gating by CPU/GPU/firmware, GPU activity management for all adapters, localization and slider unification |
| 2026-12-18 | `0.0.2.17` | Turbo fan capability gate restricted to page 7 V1 bit, fan mode interlocks with warning glyphs, UI and input sizing fixes, upstream registry and Rust plan |

## Repository index

Early references: ColorfulToolkit, clevo-light, CppKeyboardColour, Lenovo Legion Toolkit,
L-Mechrevo, LibreHardwareMonitor, THRM, ClevoFanControl, Q-Control, open-revo, PreySense,
L-Mechrevo-Next, Colorful Control Center, p15-control.

Additional protocol and control centers: Monster-Clevo-ControlCenter-4, ClevoControl,
Clevo-Helper, Clevo-cc30-linux, clevo-cc-linux, colorful-control-center, Dudes-Control-Center,
CHelper, fcuk-control-center, Clevo-X370-Control-Center, vaio-center, clevo-ec-mode4-switcher,
custom-clevo-laptop-controller-windows-app.

Thermal, fan and battery: ClevoThermal, clevo-thermald, firebat-t5g-thermal,
colorful-jiangxing-fan, FrostCore, clevo-fan-keyboard-fix, gigactl.

Keyboard lighting: ClevoRGBControl, ClevoLEDKeyboardControl, LapRGB,
G6-KF-RGB-Control-Centre, KlavyeRGB, clevo-rgb, PrismSync, clevo-wmi-rgb,
gigabyte-clevo-rgb-linux, thunderobot-911s-linux-rgb, acer-keyboard-blacklight-animation,
clevo-tongfang-rgb-keyboard-backlight-linux, clevo-kbd-linux, MusicCatRGB, g5-kf5-linux,
acer-shadow-console.

## TUXEDO review

TUXEDO Computers maintains `tuxedo-drivers` under GPL-2.0-or-later and
`tuxedo-control-center` under GPL-3.0. Both target TUXEDO-branded Clevo and Uniwill
machines; firmware probing remains mandatory on other models.

Reviewed modules include `clevo_acpi`, `clevo_wmi`, `clevo_keyboard`,
`tuxedo_nb05_fan_control`, `tuxedo_nb02_nvidia_power_ctrl`, TCC fan profiles, charging
worker and EPP controls.

Findings:

- The Clevo WMI GUIDs, ACPI method names and `_DSM` UUID match the interfaces already
  supported, confirming the current probe boundary.
- Legacy FlexiCharger uses command `0x76` with explicit start and end threshold pairs.
  This is a candidate for a future charge-threshold fallback after read-only validation on
  supported models.
- TCC fan profiles, hysteresis and battery threshold validation are useful UX references;
  they do not justify new blind writes.
- The TUXEDO driver README asks for a `Codeveloped-by` trailer and prior contact before
  reusing code snippets. No TUXEDO code was copied; COC remains independent.

## Commit attribution

- `9685c2e` — per-key keycap layout and keyboard protocol facts from y4Nkk (Colorful Control
  Center) and DeviceIoControl (CppKeyboardColour).
- `787adff` — DCHU fan, keyboard and WMI protocol facts from xukuncai-hub (Clevo Control
  Panel), XiaoQing235 (ClevoFanControl) and ChuTTy32 (clevo-light).
- `4d3f0c4` — wake-free GPU state from 55openoi (ColorfulToolkit), core unpark and HAGS
  from yctfjsdjb (p15-control), GPU sensors through LibreHardwareMonitor.
- `370a0e4` and `a1da58c` — trend interactions and history persistence from TIANLI0
  (THRM), adaptive card layout from Lenovo Legion Toolkit.
- `ee2afd3` — EC and DCHU write fences informed by XiaoQing235 (ClevoFanControl) and
  xukuncai-hub (Clevo Control Panel).
- `6c554dc` — platform gating and UI refresh across the references above.
- `0.0.2.17` — page 7 capability layout checked against aipno (clevo-cc-linux) and Ömer
  Faruk BORAN (custom-clevo-laptop-controller-windows-app), fan mode interlocks informed
  by xukuncai-hub and xyg-xjzzqy (Clevo-Helper).

## Periodic review

Review tracked repositories quarterly and before any release that changes hardware code.
Check commits since the recorded review date, watch protocol tables, capability bits,
write commands and license terms, verify only read-only probes on the local X58xWNx, then
update this file with the new date and commit. Duplicate forks stay grouped under one row.
Attribution for reused protocol facts or code belongs in `NOTICE.md` and this document.
