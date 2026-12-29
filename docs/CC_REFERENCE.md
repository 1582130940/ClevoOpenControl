# Control Center 3.0 v7.102 and Legacy Control Center 2.0 Reference

Protocol and capability reference derived from `Control Center 3.0 Package v7.102` (x64),
Control Center 2.0 v1.0.79, OBSIDIAN-PC and community Clevo implementations.
Note: DCHU `AppSettings` is a driver-side cache (`AcpiBridge.sys`), not live EC telemetry, and an
accepted command does not guarantee physical enforcement.

## CC 3.0 Package Contents

| Package | Version | Main Areas |
|---|---|---|
| `CC30.appxbundle` | 7.68.1.0 | Dashboard, 4 power modes, quick controls, system monitor, system settings |
| `FanSpeedSetting.appxbundle` | 7.87.0.0 | Fan curves, modes, offset, adaptive actions, anti-dust, battery thresholds |
| `BatteryUtility.appxbundle` | 7.68.0.0 | Diagnostics, refresh, cycle/health evaluation, manufacture date (`powerlife.dll`) |
| `Keyboard.appxbundle` | 7.68.0.0 | Per-key/zone keyboard, light bar, logo LED, sleep timer, palettes |
| `Flexikey.appxbundle` | 7.68.0.0 | Macro keys, profiles, FlexiAccess, headphone impedance, GPU switch |
| `EnergySave.appxbundle` | 7.68.0.0 | Schedules, power-plan switching, charge limits |
| `GPUOverclocking.appxbundle` | 7.68.0.0 | NVIDIA core/memory OC via `NVGPU_DLL.dll` |
| `CPU_OC.appxbundle` | 6.52.2.0 | Intel Overclocking SDK, per-core ratios, voltage, power limits |
| `FnKey.appxbundle` | 7.102.7.0 | Fn handling, OSD and helper binaries (Store bundle: 7.103.2.0) |

Key native libraries observed in CC 3.0: `InsydeDCHU.dll` (`GetDCHU_Data_Integer`/`Buffer`,
`ReadAppSettings`/`WriteAppSettings`, `SetDCHU_Data`/`SetDCHU_DataEx`), `perkey_api.dll`,
`LineLEDAPI.dll`, `GetProductdll.dll`, `DataAddress.dll`, `powerlife.dll`, `NVGPU_DLL.dll`,
`IntelOverclockingSDK.dll`, `HKFltrLib.dll`/`HKKbdFltr.sys`/`HKMouFltr.sys`.

## Feature Inventory

| Module | Backend / Protocol | COC Status |
|---|---|---|
| CC30 dashboard | `121/25` power mode (Turbo bit 6, DTT bit 7), `121/1` fan mode, GDI gamma ramp | Implemented: 4 power modes, fan rule, GPU switch, telemetry, blue-light filter (no app launcher tiles) |
| CC30 system settings | AppSettings page 4/8/9, `121/25`, `121/45`, `121/1`, `118`, `103` | Implemented: Fn/Win lock & swap, Turbo/Noiseless, fan modes, charge limits; display mode uses Windows APIs; CPU Dynamic Boost not implemented |
| Fan Speed Setting | `40/42` & `41/43` 10-point tables; `13/14` classic tables; `121/1` mode; `121/14` offset; package 55 Noiseless; `121/41` anti-dust (WMI 96 bit 7) | Implemented: 10-point & 4-point curves, fan modes, offset, Noiseless/Turbo, one-shot anti-dust, active control, JSON import/export. Not implemented: adaptive actions, weekly anti-dust schedule, quiet-mode GPU-close prompt |
| Battery Utility | `battery.ini` thresholds, `121/28`, `121/29`, `118/7`, `powerlife.dll`, WMI battery classes | Implemented: read-only health (>100% preserved), Healthy/Deteriorated/Replace status, capacities, cycle count, manufacture date, charge limits. Not implemented: battery refresh, diagnostics, permanent-failure flag |
| LED Keyboard Setting | Legacy DCHU `103` (incl. `0xF6` ACPI light bar), package `44`, `121/24` idle timer, HID `048D:8910` (per-key), HID `048D:8911` (light bar) | Implemented: white, legacy RGB, multi-zone, per-key, HID and DCHU light bar, presets, off/restore, previews. Not implemented: A-cover logo LED |
| Flexikey | `HKFltrLib`, `HKKbdFltr.sys`, `HKMouFltr.sys`, `hp.dll` | Only GPU switch implemented; macro driver and headphone impedance excluded |
| Energy Save | `PowrProf`, `118` charge thresholds | Legacy charge thresholds exposed on Battery page; schedules and plan switching not implemented |
| GPU / CPU Overclocking | `NVGPU_DLL.dll`, Intel OC SDK, AppSettings page 6 | OC excluded; COC exposes standard NVIDIA board power limit (NVML/`nvidia-smi`), saved PL1/PL2 profile and Windows processor policies |
| Fn hot keys & OSD | `ACPI\CLV0001`/`CLV0002`, `OutLog` | Implemented: Fn events, native Windows OSD for volume/brightness/airplane, app OSD for hardware toggles (no OEM brand skins or OC hotkeys) |
| Capability parsing | Package 8 / page 7 V0/V1 (`bytes 16–23`), WMI 16/82/96/122, EC version (`pkg 4 cmd 222`) | Implemented with Clevo platform gate, read-back checks and EC write fences |

## Lighting Capability Matrix

| Backend | Protocol | Supported Effects & Scope |
|---|---|---|
| Per-key RGB (120 LEDs) | HID `048D:8910`, usage `FF89/CC`, report `0xCC` (64 B); AppSettings page 2/3 | Static/Per-key, Breathe, Wave, Scan, Blink, Random, Ripple, Snake, FadeInOut, Fn; 120-LED canvas, row fill/clear, brightness/speed, optional idle timer |
| Multi-zone RGB (types 7/23) | DCHU package `44` (37-byte payload); AppSettings zone colors | 4 zones default (5 if cap byte 23 bit 3, 6 if bit 5); Wave, Breathe, Random, Scan, Ripple, Snake, Custom |
| Legacy DCHU RGB (types 6/22/38 1-zone; type 2 3-zone) | DCHU `103` packed packets (`0xE0/0xF0..0xF4/0x70/0x10/0x33/0xB0/0x80/0xA0`); WMI `SetKBLED` fallback | Static/zones, Breathe, Wave, Random, FadeInOut, Scan, Blink; per-type brightness & blue-channel scaling |
| White-only backlight (type 1) | DCHU `0x27` write, `0x3D` read (`0..2`, or `0..5` when BIOS feature `0x7A` bit `0x4000` is set) | Brightness-only control |
| Light bar | HID `048D:8911` (usage `FF89/00CD`, report `0xCD` cmd `0xE2`, AppSettings linear 620, 19 B) or DCHU `103/0xF6` + `0xE0` (WMI 122 bit 12, AppSettings page 2 offsets 104–107) | HID: 6 firmware modes (`0..5`), 7 palette colors, brightness/speed, 4 presets, per-effect color memory. DCHU: static color and brightness |

The RGB idle timer (`121/24`) is enabled when WMI 122 bit 28 (`0x10000000`) is set or when
AppSettings linear bytes 548–551 hold a valid enable byte (`0`/`1`) and H:M:S duration (5–43,200 s).

## DCHU Protocol Reference

| Area | Layout / Command | Notes |
|---|---|---|
| Capability page 7 | BE version `0x0000` (V0) or `0x0100` (V1); `[17]` low nibble = power-mode mask, bit 7 = Quiet+ (`ByClevoDefaultNotSupportPowerSavingMode`); `[16]` bit 4 = Turbo fan; `[18]` bit 0 = MSHybrid; `[19]` bit 6 = NVIDIA PowerOff; `[20]` bit 0 = Noiseless; `[21]` bit 4 = FnLock default, bit 5 = Fn 0–9 hotkey disable; `[23]` bit 3/5 = 5/6-zone (CC40 also probes pkg `56` CCD switch on bit 3), bit 6 = A-cover logo, bit 7 = light bar | Preferred via package 8; falls back to cached page 7 and integers 16/96/122 |
| WMI flags | `16`: power/per-key/RGB/fan/OC; `122`: bit 6 airplane, bit 12 DCHU light bar, bit 14 white 5-step, bit 15 FanLess, bit 16 fan absent, bit 18 logo color, bits 20/23 OC/MSHybrid, bit 28 sleep timer; `96`: bit 7 anti-dust, bit 9 ASPM, bit 10 fan-offset disable, bit 11 X170 light bar, bit 12 DTT | Combined with page 7 for feature gating |
| Fan status (buf 12) | Tach periods `[2..3]` CPU, `[4..5]` GPU1, `[6..7]` GPU2 (u16 BE, `RPM = 2156250 / period`); temp `[18]/[21]/[24]`; duty `[16]/[19]/[22]/[38]` | Legacy integer fallback: `0x63`/`0x64` read, `0x68` duty write, `0x69`/`0x0F` auto restore |
| Fan mode & duty | `121/1` mode; `cmd13[14]` D7 bitmap (`0x02` Auto, `0x10` Max, `0x08` Silent, `0x01` MaxQ, `0x04` Custom); `121/14` offset; `121/41` anti-dust (1/0); `0xC1` manual duty (20% floor); `0x69` slot release | Page 4/5 mode, 4/7 offset, 4/8 Turbo, 4/9 Noiseless, 4/70–73 per-mode slot; package 55 Noiseless |
| Fan curves | 10-point: `40/42` read (112 B at offsets 0/128), `41/43` write (16/128); header `[0] = 128 + fan*16 + mode`, rising/falling temps `[22..41]`, RPM `[42..81]` (u16 BE). Classic 4-point: `13` read `[0x10..0x27]`, `14` write T2/D2/T3/D3 `[2..13]` + BE R2 slopes | Classic endpoints stay EC-owned |
| Power & PL | `121/25` mode `0..3` (low 6 bits) + Turbo (bit 6) + DTT (bit 7); page 1 offsets 1/16; page 6 offsets 32 (flag), 33/37/41 (PL1/PL2/time); buf 18 `[8..16]` PL1/PL2 (auto-scaled uW/mW/W) & `[219..221]` PL1 time | Bare mode `4` rejected; buf 18 is firmware report, not BIOS defaults |
| Charge limits | FlexiCharger: pkg `30` read (allowed starts `[16..31]`, stops `[32..47]`), pkg `31` write `[31, enabled, start, stop]`. Legacy: int `119` (`enabled/start/stop`), `118/5` toggle, `118/6` pair. Buf 17 `[208..209]` read-only | Verified on original channel with rollback on failure |
| Keyboard & boot light | Type at `buf13[15]` (primed with `int(70)`): `0` none, `1` white, `2` 3-zone, `6/22/38` 1-zone, `7/23` 4–6 zone, `3/19/35/51/243` per-key. Legacy `103` color `[G, R, B, sub]` (`0xF0..0xF2`, `0xF3` logo, `0xF6` light bar), `0xF4` brightness, `0xE0` master mask. Boot backlight: `121/0x1E` (modern) / `103/0xF7` (legacy) | Blue scaled `200/255` on legacy types other than 6/22 |
| Per-key / Light bar HID | Per-key `0xCC` (64 B): `[0,12]` static, `[1,(row<<5)\|col,r,g,b]`, `[9,lvl,spd,0,0]` (`0/2/4/6/10`), cmds `7/8/10` effects. Light bar `0xCD` cmd `0xE2`: `[1,spd]`, `[effect+5]`, `[3,colorId]`, `[2,brightness+1]` | — |
| Fn events & EC version | Wake with `GetDCHU_Data_Integer(0x46)` + `SetDCHU_Data(0x46)` (4 zero bytes), renewed every 60 s and on `dchu^110` OutLog claim / resume. EC version: pkg 4 cmd 222 sub-index 0–3 (`$` terminated) | DCHU calls use a 4096-byte scratch buffer; `SetDCHU_DataEx` requires return `4` |

## Legacy Control Center 2.0 and `CLEVO_GET` WMI

Pre-DCHU AMI/Insyde transport (`root\WMI`, class `CLEVO_GET`, instance `ACPI\PNP0C14\0_0`):

| Item | Protocol / Layout |
|---|---|
| Telemetry & static info | `GetECLiveInfo` (12): same 255-byte tach/duty/temp layout as DCHU buf 12 (plus SYS temp `[40]`). Fallback: `Fan1Info`..`Fan4Info` or `GetCPUFANDuty`/`GetVGA1FANDuty`/`GetVGA2FANDuty`/`GetCPUtemp`/`GetVGA1temp`/`GetVGA2temp` + `GetFan12RPM`/`GetFan34RPM`. `PackageReadEC` (13): fan count `[12]`, MAXQ `[14]==5`, KB type `[15]`, three 4-point curves `[16..39]` |
| Feature flags | `BiosSpecialFeature` (122): bit 0 fan speed, bit 4 custom fan, bit 14 white 5-step, bit 15 fanless, bit 16 fan absent; `BIOS_special_feature_list` (82): bit 22 3-zone RGB, bit 30 white fallback; `GetFANCount` (56) |
| Fan, power & toggles | `SystemControlFunction` (121), `Data = (sub << 24) \| value` — sub `1` fan mode (`0` Auto, `1` Max, `2` OC, `3` Silent, `5` MaxQ, `6` Custom), sub `25` power mode (`0` Quiet, `1` Power Saving, `2` Performance, `3` Entertainment). Fallbacks: `SetFanDuty`/`SetFanAutoDuty` manual/auto fan control, `GetCPUPerformance`/`SetCPUPerformance`, `GetTouchPadState`/`SetTP`, `GetPowerStateForCamera`/`SetCamera`. `PackageWriteEC` (14): T2/D2/T3/D3 `[2..13]` + BE slopes R12/R23/R34 `[14..31]` |
| Keyboard / Fn / Charge | `SetKBLED` (103, incl. `0xF7` boot light), `GetWhiteLedKB` (61) / `SetWhiteLedKB` (39); `CLEVO_EVENT` + `GetEvent` Fn hotkeys; `GetChargingStatus` (`enabled \| start<<8 \| stop<<16`) and `TalkECTime` (`0x06`/`0x05`, reply 118) |

## Safety Boundaries

1. Only capability-confirmed, allow-listed commands with payload and range validation are written.
2. Commands are serialized, rate-limited and verified on read-back where supported, with rollback on failure.
3. CPU/GPU overclocking, direct EC/MSR/SMU writes, hypervisor disabling and non-Clevo ODM paths are excluded.
4. Clevo DCHU/ACPI/WMI/EC paths require a verified Clevo platform signature (`ACPI\CLV0001`/`CLV0002`, `CLEVO_GET` or PCI subsystem `0x1558`).
5. Power mode selection accepts only `0..3` (Turbo Fan and DTT are flags on `121/25`, not separate modes).
