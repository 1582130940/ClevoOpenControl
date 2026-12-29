# Upstream References

Community, vendor and Control Center references for Clevo Open Control.

## References

| Reference | License | Used For |
|---|---|---|
| [ClevoControlPanel](https://github.com/xukuncai-hub/ClevoControlPanel) | MIT | DCHU AppSettings and capability bits, fan offset/turbo flags, `CLEVO_GET` WMI fallback, 15-color keyboard routing, idle sleep |
| [ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl) | Apache-2.0 | PK04(1)/`0xC1` per-fan duty protocol, firmware auto restore, write safety rules |
| [Colorful Control Center](https://github.com/y4Nkk/colorful-control-center) | GPL-3.0-or-later | Per-key keycap geometry and 120-LED layout facts, keyboard protocol notes |
| [CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour) | No license file | Legacy DCHU command 103 keyboard protocol and keyboard type identification |
| [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) | GPL-3.0 | Card layout, navigation rail, service structure, status-dot styling |
| [THRM](https://github.com/TIANLI0/THRM) | MIT | Trend charts/persistence/timeline markers, GPU power plausibility guard, IPC timeouts/bounded queues, LibreHardwareMonitor supervision |
| [ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit) | MIT | Wake-free GPU D3 detection, sampling interval, EcoQoS, CPU voltage MSR `0x198`, `PROCFREQMAX`, NVML reset, DCHU-preserving CC cleanup |
| [p15-control](https://github.com/yctfjsdjb/p15-control) | MIT | CPU core unparking, HAGS toggle, blue-light filter reapplication |
| [clevo-light](https://github.com/ChuTTy32/clevo-light) | MIT | Clevo ACPI/WMI interface and lighting reference |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | MPL-2.0 | Unmodified NuGet dependency for fallback sensors |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | MIT | Official monochrome Regular glyphs and color SVG assets |
| [Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | SIL OFL 1.1 | Bundled unmodified UI variable typefaces (2.005R CN/TW subsets) |
| [clevo-cc-linux](https://github.com/aipno/clevo-cc-linux) | MIT | Page 7 V0/V1 capability layout, read-only GCMD fallback, Rust workspace structure |
| [Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux) | MIT OR Apache-2.0 | CC 3.0 Linux protocol/capability reference, 4-point fan curves `13`/`14`, FlexiCharger `30`/`31` |
| [clevo-control-center-linux](https://github.com/sawongam/clevo-control-center-linux) | GPL-2.0 | FnKey capability flags, PCIe ASPM mapping and airplane hotkey reference |
| [custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app) | No license file | Page 7 capability bit map cross-check |
| [ClevoThermal](https://github.com/ren85688/ClevoThermal) | GPL-3.0 | WMI fan backend, `0x63`/`0x64`/`0x68`/`0x69` legacy integer fan channel and PCIe ASPM |
| [Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper) | MIT | White-only keyboard type 1, 4096-byte DCHU scratch buffer safety, anti-dust timing, FlexiCharger cross-check |
| [OpenControlCenter](https://github.com/AlberttFrgk/OpenControlCenter) | MIT | DCHU anti-dust (`121/41`, WMI 96 bit 7) cross-check |
| [CHelper](https://github.com/th4rv4/CHelper) | GPL-3.0 | DCHU `0x46` Fn-event enable, `0x67`–`0x69`/`0x79` and package 21/22/34 cross-checks |
| [fcuk-control-center](https://github.com/kuheylanstudio/fcuk-control-center) | MIT | Fn-event renewal after wake and DCHU buffer-overrun safety |
| [HaseeTX9-ControlCenter](https://github.com/Duchkoff/HaseeTX9-ControlCenter) | MIT (driver headers GPL-2.0+) | White-only keyboard `0x27`/`0x3D`, keyboard type map, fan telemetry |
| [klavye-isik-studyosu](https://github.com/yysalih/klavye-isik-studyosu) | MIT | Keyboard type classification (`0`/`1`/`2`/`6`/`0xF3`) and ACPI/WMI reference |
| [colorful-control-center](https://github.com/yuwensikuong-netizen/colorful-control-center) | GPL-2.0 | Legacy FlexiCharger command `0x76` (118) reference |
| [Dudes-Control-Center](https://github.com/dudewayne/Dudes-Control-Center) | GPL-2.0 | X58xWNx EC/WMI fan registers, watchdog/fail-safe, resume replay, ITE 829x notes |
| [Laptop-Control-Center](https://github.com/Yassine-JEDID/Laptop-Control-Center) | No license file | DCHU `103/0xF7` boot backlight, 3-point curve `14`, battery threshold, `121/26` airplane sequence |
| [N-Glow7](https://github.com/NOVA2528/N-Glow7) | MIT | Single-zone DCHU 103 packets and GRB color order |
| [machenike-clevo-keyboard-rgb](https://github.com/Leoabenezer/machenike-clevo-keyboard-rgb) | MIT | Legacy DCHU 103 1-/3-zone routing and 7-bit EC color range |
| [Monster Control](https://github.com/Alperen12211/monster-abra-a5-17.2-control-center-upgrade) | No license file | Fan telemetry/curve layout and power-mode DTT/Turbo cross-check |
| [prisma-clevo-rgb](https://github.com/LukystarWar/prisma-clevo-rgb) | No license file | Command 103 encoding, blue scaling and DCHU command 70 read priming |
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) | GPL-2.0-or-later | Clevo ITE 829x per-key Fn highlight LED set and keyboard/light-bar HID protocol |
| [Unic-Center](https://github.com/F3LIP3X/Unic-Center) | No license file | Fn event codes (camera, fan, panel, airplane), touchpad state-following, periodic `0x46` renewal |
| [clevo-xsm-wmi](https://github.com/rafaelgieschke/clevo-xsm-wmi) / [clevo-indicator](https://github.com/SkyLandTW/clevo-indicator) | GPL-2.0 / Unlicense | Legacy Clevo EC register map (`0x07`, `0xCD`–`0xD3`, `0xE0`/`0xE1`) and `0x99` fan duty/auto packet (no code included) |
| [tuxedo-drivers](https://github.com/tuxedocomputers/tuxedo-drivers) / [tuxedo-control-center](https://github.com/tuxedocomputers/tuxedo-control-center) | GPL-2.0-or-later / GPL-3.0 | Clevo WMI GUIDs, ACPI `_DSM` IDs, BIOS keyboard flags, Fn event codes, fan hysteresis reference |
| Control Center 2.0 v1.0.79 & OBSIDIAN-PC | Proprietary | Legacy `CLEVO_GET` WMI transport, packages 12/13/14, `SystemControlFunction`, legacy lighting |
| Control Center 3.0 v7.102 | Proprietary | Component versions, DCHU AppSettings, capability packets and protocol layouts; see [CC_REFERENCE.md](CC_REFERENCE.md) |

## Absorption Timeline

| Version | Key Upstream Additions |
|---|---|
| 0.0.0.1–0.0.1.0 | Initial DCHU/ACPI probing, per-key 120-LED layout, light bar, WMI fallback, fan offset/turbo and CPU policies |
| 0.0.2.3–0.0.2.18 | GPU D3 detection, LibreHardwareMonitor fallback, core unparking, HAGS, trends, adaptive card layout and GPU app management |
| 0.0.7.0–0.0.7.2 | Legacy `CLEVO_GET` WMI backend, legacy EC backend via PawnIO `LpcACPIEC`, one-shot anti-dust and PCIe ASPM |
| 0.0.7.5–0.0.7.7 | Per-key Fn highlight, periodic `0x46` Fn renewal, GPU power plausibility guard, EDID details, RAPL domains and ME firmware |
| 0.0.8.0–0.0.8.1 | Unified Fluent UI System Icons (monochrome + color SVG) and bundled Source Han Sans 2.005R CN/TW variable fonts |
| 0.0.9.3–0.0.9.4 | Resident Rust core service (`coc-core-service.exe`), IPC timeouts/bounded queues, hidden-window trend markers and LHM supervision |
