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
| [THRM](https://github.com/TIANLI0/THRM) | MIT | Trend hover readout, drag range, zoom reset, append-only history persistence, GPU power plausibility guard |
| [ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit) | MIT | Wake-free GPU D3 detection, sampling interval, EcoQoS while hidden in tray, CPU voltage MSR 0x198, PROCFREQMAX maximum-frequency cap, NVML clock/power reset, DCHU-preserving CC GUI cleanup |
| [p15-control](https://github.com/yctfjsdjb/p15-control) | MIT | CPU core unparking, HAGS toggle, blue-light filter reapply after display changes |
| [clevo-light](https://github.com/ChuTTy32/clevo-light) | MIT | Clevo ACPI/WMI interface and lighting reference |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | MPL-2.0 | Unmodified NuGet dependency for fallback CPU/GPU/memory/motherboard/storage sensors |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | MIT | Official monochrome Regular outlines and fills in the unified `VectorIcon` table; official color SVG assets via `SvgImageSource` |
| [Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | SIL Open Font License 1.1 | Bundled unmodified UI variable typefaces (2.005R China and Taiwan subsets) with language-based selection, retained license and in-app attribution |
| [clevo-cc-linux](https://github.com/aipno/clevo-cc-linux) | MIT | Page 7 V0/V1 capability layout, read-only GCMD fallback, Rust workspace structure |
| [Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux) | MIT OR Apache-2.0 | Clevo Control Center 3.0 Linux protocol and capability reference, GCMD capability fallback, 4-point fan curve commands 13/14, FlexiCharger 4/30-31, RGB15 and Mode 4/H2RAM notes |
| [clevo-control-center-linux](https://github.com/sawongam/clevo-control-center-linux) | GPL-2.0 | FnKey capability flags, PCIe ASPM mapping and airplane hotkey reference |
| [custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app) | No license file | Page 7 capability bit map used to cross-check turbo fan and fan offset gating |
| [ClevoThermal](https://github.com/ren85688/ClevoThermal) | GPL-3.0 | WMI fan backend reference and PCIe ASPM cooling idea; not enabled |
| [Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper) | MIT | White-only keyboard type 1 classification, 4096-byte DCHU native scratch buffer safety, fan anti-dust timing, capability/telemetry and FlexiCharger cross-check |
| [OpenControlCenter](https://github.com/AlberttFrgk/OpenControlCenter) | MIT | DCHU fan anti-dust (`121/41`, WMI 96 bit 7) cross-check |
| [CHelper](https://github.com/th4rv4/CHelper) | GPL-3.0 | DCHU `0x46` Fn-event enable at startup and after resume, `0x67`/`0x68`/`0x69`/`0x79` and package 21/22/34 protocol cross-checks |
| [fcuk-control-center](https://github.com/kuheylanstudio/fcuk-control-center) | MIT | Fn-event enable renewal after wake and DCHU buffer-overrun safety reference |
| [HaseeTX9-ControlCenter](https://github.com/Duchkoff/HaseeTX9-ControlCenter) | MIT (driver headers GPL-2.0+) | White-only keyboard `0x27`/`0x3D` protocol, keyboard type map, fan telemetry and NVIDIA clock-cap reference |
| [klavye-isik-studyosu](https://github.com/yysalih/klavye-isik-studyosu) | MIT | Keyboard type classification (0/1/2/6/0xF3) and direct ACPI/WMI reference |
| [colorful-control-center](https://github.com/yuwensikuong-netizen/colorful-control-center) | GPL-2.0 | Legacy FlexiCharger command `0x76` (118) protocol reference |
| [Dudes-Control-Center](https://github.com/dudewayne/Dudes-Control-Center) | GPL-2.0 | Clevo X58xWNx EC/WMI fan registers, Clevo WMI fan/power methods, fan watchdog/fail-safe and resume state replay reference, ITE 829x keyboard notes |
| [Laptop-Control-Center](https://github.com/Yassine-JEDID/Laptop-Control-Center) | No license file | DCHU 103 keyboard packets, 3-point fan curve command 14, battery threshold payload, host-driven RGB effects, `121/26` airplane sequence and camera/package 25 cross-checks |
| [N-Glow7](https://github.com/NOVA2528/N-Glow7) | MIT | Single-zone DCHU 103 keyboard colour/brightness/mode packets and GRB colour order |
| [machenike-clevo-keyboard-rgb](https://github.com/Leoabenezer/machenike-clevo-keyboard-rgb) | MIT | Legacy DCHU 103 1-/3-zone keyboard routing, KB type gating and 7-bit EC colour range |
| [Monster Control](https://github.com/Alperen12211/monster-abra-a5-17.2-control-center-upgrade) | No license file | Clevo Abra A5 fan telemetry/curve packet layout and power-mode DTT/Turbo setting cross-check |
| [prisma-clevo-rgb](https://github.com/LukystarWar/prisma-clevo-rgb) | No license file | CC `RGBKB`/`KBModule` IL reference for 103 zone/colour encoding, blue scaling and DCHU command 70 read priming and return-value behavior |
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) | GPL-2.0-or-later | Clevo ITE 829x per-key Fn highlight LED set and effect command ordering; Clevo keyboard/lightbar HID protocol cross-check |
| [Unic-Center](https://github.com/F3LIP3X/Unic-Center) | No license file | G5 KF Fn event codes (camera, fan maximum/automatic, panel key, older airplane alias), touchpad state-following, periodic `0x46` Fn-event renewal and `121/26` airplane sequence reference |
| [clevo-xsm-wmi](https://github.com/rafaelgieschke/clevo-xsm-wmi) / [clevo-indicator](https://github.com/SkyLandTW/clevo-indicator) | GPL-2.0 (clevo-xsm-wmi) / Unlicense (clevo-indicator) | Legacy Clevo EC register map (0x07/0xCD/0xCE/0xCF/0xD0..0xD3), third-fan counters and the 0x99 fan duty/auto packet reference; no code included |

Local proprietary references (reviewed for protocol compatibility; not redistributed):

| Reference | Used for |
|---|---|
| Control Center 2.0 v1.0.79 | Pre-DCHU AMI/Insyde `CLEVO_GET` WMI transport, package 12/13/14 layouts, `SystemControlFunction` fan/power modes, legacy keyboard and white-backlight methods |
| OBSIDIAN-PC (ControlStation 1.4.7, FanControl 2.4.9, KeyboardLED 1.0.4) | Third-party controller cross-check for the same legacy WMI methods and four-point fan curve format |

## Absorption timeline

| Version | Absorbed or applied |
|---|---|
| 0.0.0.1 | Initial DCHU/ACPI probing, fan, power, lighting and dashboard shell |
| 0.0.0.9 | Per-key RGB layout and HID transport, keyboard types, light bar and NPU telemetry |
| 0.0.1.0 | DCHU capability table, Clevo WMI fallback, fan offset and turbo, CPU policies and tray workflows |
| 0.0.2.3 | GPU D3 detection, LibreHardwareMonitor sensors, core unparking, HAGS and trends |
| 0.0.2.4 | Trend hover, drag range, zoom reset and power page refinements |
| 0.0.2.8 | Adaptive card layouts and append-only trend history |
| 0.0.2.10 | ACPI bridge checks and DCHU command validation |
| 0.0.2.16 | CPU, GPU and firmware capability gates and GPU activity management |
| 0.0.2.17 | Turbo fan detection, fan mode interlocks and input sizing |
| 0.0.2.18 | Visible disable reasons and per-app GPU closing |
| 0.0.7.0 | Basic legacy `CLEVO_GET` WMI support for Control Center 2.0-era platforms |
| 0.0.7.1 | Legacy Clevo EC support through PawnIO `LpcACPIEC` for platforms without DCHU or `CLEVO_GET` |
| 0.0.7.2 | One-shot fan dust cleaning, PCIe ASPM control and airplane hotkey handling |
| 0.0.7.5 | Per-key Fn highlight LED set, Fn camera/fan/airplane/touchpad events, periodic Fn-event renewal and legacy BIOS keyboard feature flags |
| 0.0.7.6 | Flat animated lighting previews, WinUI motion, Fluent light-theme polish and GPU power plausibility guard |
| 0.0.7.7 | Panel EDID details, extended CPU/GPU/disk temperatures, RAPL power domains, ME firmware and light-bar preview alignment |
| 0.0.8.0 | Unified Fluent icon table and alignment, shared UI timers/cadence/motion/ranges/layout limits, runtime efficiency and trim policy, JSON/log/atomic/ZIP storage, DCHU/Win32 constants, process capture and Rust power-rule parity, contextual hardware feature contracts, telemetry caching/background LHM fallback, profile migration, lock keys, OSD focus, Efficiency mode, content-fitted GPU management/dashboard windows, one-line English memory specs, single-stroke rounded input outlines with the stock ComboBox popup chain and a per-pixel-alpha layered OSD overlay |
| 0.0.8.1 | SvgImageSource-based SVG icon rendering support and bundled Source Han Sans 2.005R CN/TW variable UI typefaces with recalibrated heading, icon, button alignment and emphasis weight |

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

## Clevo interface references

[`tuxedo-drivers`](https://github.com/tuxedocomputers/tuxedo-drivers) (GPL-2.0-or-later)
provides cross-checks for the Clevo WMI GUIDs, ACPI `_DSM` identifiers, legacy Clevo BIOS
feature keyboard flags, Fn event codes and ITE keyboard/lightbar protocol references.
[`tuxedo-control-center`](https://github.com/tuxedocomputers/tuxedo-control-center) (GPL-3.0)
is a reference for fan profiles and hysteresis. The other TUXEDO repositories reviewed
(systeminfos, keyboard-layouts, corefix-clevo-nh5xax, tomte, touchpad-switch, dgpu-run,
keyboard, keyboard-ite, fan-control, cc-wmi, pulseeffects-presets) contain Linux-only
services, firmware patches, layouts or presets with no portable protocol rules.
Model-specific TUXEDO/Uniwill IDs and commands do not establish support for other laptops.
No driver code is included.

## Control Center 3.0 v7.102

See [CC_REFERENCE.md](CC_REFERENCE.md) for component versions, observed interfaces and
implemented features.
