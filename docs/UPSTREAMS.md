# Upstream references

Community and vendor projects referenced by Clevo Open Control.

## Scope

Reviewed areas: DCHU/ACPI/WMI protocol, fan control, keyboard lighting, battery charging,
GPU switching, CPU/GPU power policies, telemetry and trends, UI structure, diagnostics.

## Main absorbed references

| Reference | License | Used for |
|---|---|---|
| [ClevoControlPanel](https://github.com/xukuncai-hub/ClevoControlPanel) | MIT | DCHU AppSettings and capability bits, fan offset and turbo flags, `CLEVO_GET` WMI fallback, 15-color keyboard routing, KB 0x06/0x16 lighting, 121/24 idle sleep |
| [ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl) | Apache-2.0 | PK04(1)/0xC1 per-fan duty protocol, firmware auto restore, write safety rules |
| [Colorful Control Center](https://github.com/y4Nkk/colorful-control-center) | GPL-3.0-or-later | Per-key keycap geometry and 120-LED layout facts, keyboard protocol notes |
| [CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour) | No license file | Legacy DCHU command 103 keyboard protocol and keyboard type identification facts |
| [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) | GPL-3.0 | Card rows, navigation rail, service structure, status-dot styling |
| [THRM](https://github.com/TIANLI0/THRM) | MIT | Trend hover readout, drag range, zoom reset, append-only history persistence |
| [ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit) | MIT | Wake-free GPU D3 detection, sampling interval, EcoQoS while hidden in tray, CPU voltage MSR 0x198, PROCFREQMAX maximum-frequency cap, NVML clock/power reset, DCHU-preserving CC GUI cleanup |
| [p15-control](https://github.com/yctfjsdjb/p15-control) | MIT | CPU core unparking, HAGS toggle, blue-light filter reapply after display changes |
| [clevo-light](https://github.com/ChuTTy32/clevo-light) | MIT | Clevo ACPI/WMI interface and lighting reference |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | MPL-2.0 | Unmodified NuGet dependency for optional GPU sensor enhancement |
| [clevo-cc-linux](https://github.com/aipno/clevo-cc-linux) | MIT | Page 7 V0/V1 capability layout, read-only GCMD fallback, Rust workspace structure |
| [Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux) | No license file | Clevo Control Center 3.0 Linux protocol and capability reference, GCMD capability fallback, 4-point fan curve commands 13/14, FlexiCharger 4/30-31, RGB15 and Mode 4/H2RAM notes |
| [custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app) | No license file | Page 7 capability bit map used to cross-check turbo fan and fan offset gating |
| [ClevoThermal](https://github.com/ren85688/ClevoThermal) | GPL-3.0 | WMI fan backend reference and PCIe ASPM cooling idea; not enabled |
| [Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper) | MIT | White-only keyboard type 1 classification, 4096-byte DCHU native scratch buffer safety, capability/telemetry and FlexiCharger cross-check |
| [CHelper](https://github.com/th4rv4/CHelper) | GPL-3.0 | DCHU `0x46` Fn-event enable at startup and after resume, `0x67`/`0x68`/`0x69`/`0x79` and package 21/22/34 protocol cross-checks |
| [fcuk-control-center](https://github.com/kuheylanstudio/fcuk-control-center) | MIT | Fn-event enable renewal after wake and DCHU buffer-overrun safety reference |
| [HaseeTX9-ControlCenter](https://github.com/Duchkoff/HaseeTX9-ControlCenter) | MIT (driver headers GPL-2.0+) | White-only keyboard `0x27`/`0x3D` protocol, keyboard type map and fan telemetry cross-check |
| [klavye-isik-studyosu](https://github.com/yysalih/klavye-isik-studyosu) | MIT | Keyboard type classification (0/1/2/6/0xF3) and direct ACPI/WMI reference |
| [colorful-control-center](https://github.com/yuwensikuong-netizen/colorful-control-center) | GPL-2.0 | FlexiCharger command 118 and battery calibration notes; pending validation |
| [Dudes-Control-Center](https://github.com/dudewayne/Dudes-Control-Center) | GPL-2.0 | Clevo X58xWNx EC/WMI fan registers, Clevo WMI fan/power methods, fan watchdog/fail-safe and resume state replay reference, ITE 829x keyboard notes |
| [Laptop-Control-Center](https://github.com/Yassine-JEDID/Laptop-Control-Center) | No license file | DCHU 103 keyboard packets, 3-point fan curve command 14, battery threshold payload, host-driven RGB effects |
| [N-Glow7](https://github.com/NOVA2528/N-Glow7) | MIT | Single-zone DCHU 103 keyboard colour/brightness/mode packets and GRB colour order |
| [machenike-clevo-keyboard-rgb](https://github.com/Leoabenezer/machenike-clevo-keyboard-rgb) | MIT | Legacy DCHU 103 1-/3-zone keyboard routing, KB type gating and 7-bit EC colour range |
| [Monster Control](https://github.com/Alperen12211/monster-abra-a5-17.2-control-center-upgrade) | No license file | Clevo Abra A5 fan telemetry/curve packet layout and power-mode DTT/Turbo bit gating |
| [prisma-clevo-rgb](https://github.com/LukystarWar/prisma-clevo-rgb) | No license file | CC `RGBKB`/`KBModule` IL reference for 103 zone/colour encoding, blue scaling and DCHU command 70 read priming and return-value behavior |

## Absorption timeline

| Date | Commit | Absorbed or applied |
|---|---|---|
| 2026-12-16 | `89f3348` | Initial DCHU/ACPI probing, fan, power, keyboard lighting and dashboard shell |
| 2026-12-16 | `feb7c32` | DCHU capability table and fan controls, Clevo WMI fallback, fan offset/turbo, CPU policies, lighting and tray workflows |
| 2026-12-16 | `951ee33` | Per-key RGB layout and HID transport, keyboard type and light-bar protocol, NPU telemetry |
| 2026-12-17 | `10119f6` | Wake-free GPU D3 state, LibreHardwareMonitor GPU sensors, core unpark, HAGS, telemetry and trend foundation |
| 2026-12-17 | `3fc31b7` | Trend hover, drag range and zoom reset, lighting trends, power page refinements |
| 2026-12-17 | `28948a8` | Adaptive card layouts, append-only trend history cleanup and lower disk writes |
| 2026-12-18 | `74f0d5e` | ACPI bridge checks, EC/DCHU write allow-lists, range checks, duplicate suppression, rate limits and read-back verification |
| 2026-12-18 | `079d853` | Platform gating by CPU/GPU/firmware, GPU activity management for all adapters, localization and slider unification |
| 2026-12-18 | `555de3a` | Turbo fan capability gate, fan mode interlocks with warning glyphs, UI and input sizing fixes |
| 2026-12-18 | `fd26df4` | Visible disable reasons, unified spacing, per-app GPU app closing |

## Repository groups

- **Protocol and control centers:** ClevoControlPanel, Clevo-Helper, Clevo-cc30-linux,
  clevo-cc-linux, colorful-control-center (y4Nkk), colorful-control-center
  (yuwensikuong-netizen), ClevoControl, Dudes-Control-Center, Laptop-Control-Center,
  Monster Control, CHelper, fcuk-control-center, Clevo-X370-Control-Center,
  Monster-Clevo-ControlCenter-4, vaio-center, clevo-ec-mode4-switcher,
  custom-clevo-laptop-controller-windows-app, HaseeTX9-ControlCenter.
- **Thermal, fan and battery:** ClevoThermal, clevo-thermald, firebat-t5g-thermal,
  colorful-jiangxing-fan, FrostCore, clevo-fan-keyboard-fix, gigactl.
- **Keyboard lighting:** ClevoRGBControl, ClevoLEDKeyboardControl, LapRGB,
  G6-KF-RGB-Control-Centre, KlavyeRGB, clevo-rgb, PrismSync, clevo-wmi-rgb,
  gigabyte-clevo-rgb-linux, thunderobot-911s-linux-rgb,
  acer-keyboard-blacklight-animation, clevo-tongfang-rgb-keyboard-backlight-linux,
  clevo-kbd-linux, MusicCatRGB, g5-kf5-linux, acer-shadow-console, N-Glow7,
  machenike-clevo-keyboard-rgb, prisma-clevo-rgb, klavye-isik-studyosu.
- **Early references:** ColorfulToolkit, clevo-light, CppKeyboardColour,
  Lenovo Legion Toolkit, L-Mechrevo, LibreHardwareMonitor, THRM, ClevoFanControl,
  Q-Control, open-revo, PreySense, L-Mechrevo-Next, Colorful Control Center, p15-control.

## TUXEDO review

TUXEDO publishes its Linux support stack as open source, not as closed vendor code:
[`tuxedocomputers/tuxedo-drivers`](https://github.com/tuxedocomputers/tuxedo-drivers)
is GPL-2.0-or-later (DKMS kernel modules such as `clevo_acpi`, `clevo_wmi`,
`tuxedo_keyboard`, `tuxedo_nb05_fan_control` and `tuxedo_nb02_nvidia_power_ctrl`) and
[`tuxedocomputers/tuxedo-control-center`](https://github.com/tuxedocomputers/tuxedo-control-center)
(TCC) is GPL-3.0 (the desktop control panel and its profiles/settings UI). TUXEDO
laptops are OEM rebrands of Clevo, Uniwill/Tongfang and similar barebones, so its drivers
combine generic Clevo ACPI/WMI helpers with model-family quirks. Upstream community
control panels for TUXEDO on GitHub are therefore usually TCC forks or GUIs layered on
`tuxedo-drivers`, plus independent projects that reverse-engineered Clevo/Uniwill EC,
ACPI and WMI interfaces; they are not evidence that TUXEDO code is proprietary.

What applies to Clevo hardware in COC:

- Generic Clevo WMI GUIDs, ACPI method names and `_DSM` UUIDs already match the
  interfaces COC probes, confirming the current capability boundary.
- Legacy FlexiCharger command `0x76` with explicit start/end threshold pairs is a
  candidate fallback for older Clevo ECs after read-only validation; it is not called by
  COC because the DCHU package channel already supplies validated charge thresholds.
- TCC fan profiles, hysteresis thresholds and battery/charge worker structure are useful
  UX and safety references; COC implements its own curve hysteresis and validation.
- Do not reuse TUXEDO-only identifiers or family logic (`NB05`/`NB02`, TUXEDO-specific
  device IDs, Uniwill/Tongfang assumptions) as if they were universal Clevo behavior.
- The driver README asks integrators to contact TUXEDO first and include a
  `Codeveloped-by` trailer when reusing code snippets. No TUXEDO code was copied into
  COC; only public protocol facts and design concepts were cross-checked.

## Control Center 3.0 v7.102

The full decompilation inventory of the bundled Control Center 3.0 v7.102 package,
including per-module features, observed DCHU layout and absorption priorities, is in
[CC_REFERENCE.md](CC_REFERENCE.md).

## Periodic review

Review these repositories quarterly and before releases that change hardware code. Check
commits since the last review date, watch protocol tables, capability bits, write commands
and license terms, validate only through read-only probes on the local X58xWNx, then update
this file with the date and commit. Duplicate forks stay grouped under one row.
