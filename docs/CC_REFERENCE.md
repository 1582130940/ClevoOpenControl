# Control Center 3.0 v7.102 reference

Decompilation and resource review of `Control Center 3.0 Package v7.102` (x64) for
feature parity and safe absorption. This file is a reference inventory, not an
implementation plan. Hardware writes remain gated by capability probes and local validation.

## Package contents

| Package | Display name | Version | Notes |
|---|---|---|---|
| `CC30.appxbundle` | Control Center 3.0 | 7.68.1.0 | Dashboard, power modes, quick controls, app launcher |
| `FanSpeedSetting.appxbundle` | Fan Speed Setting | 7.87.0.0 | Fan curves, fan modes, offset, anti-dust, battery thresholds (SKU variants) |
| `BatteryUtility.appxbundle` | BatteryPackUtility | 7.68.0.0 | Diagnostics, refresh, cycle/health evaluation, `powerlife.dll` |
| `Keyboard.appxbundle` | LED Keyboard Setting | 7.68.0.0 | Per-key/zone keyboard, light bar, logo LED, sleep timer |
| `Flexikey.appxbundle` | Flexikey | 7.68.0.0 | Macro keys, profiles, FlexiAccess, headphone impedance, GPU switch |
| `EnergySave.appxbundle` | Energy Save | 7.68.0.0 | Schedules, power-plan switching, AC/DC consumption, charge limits |
| `GPUOverclocking.appxbundle` | GPU Overclocking | 7.68.0.0 | NVIDIA core/memory OC and monitoring via `NVGPU_DLL.dll` |
| `CPU_OC.appxbundle` | CPU Overclocking | 6.52.2.0 | Intel Overclocking SDK, per-core ratios, voltage, power limits, profiles |
| `FnKey.appxbundle` | Fn hot keys and OSD | 7.102.7.0 | Fn handling, OSD and helper binaries; separate Store bundle is 7.103.2.0 |

Shared native payloads: `InsydeDCHU.dll`, `GetProductdll.dll` (`GetProductID_PCI`),
`perkey_api.dll`, `LineLEDAPI.dll`, `DataAddress.dll`, `HKFltrLib.dll`,
`HKKbdFltr.sys`, `HKMouFltr.sys`, `NVGPU_DLL.dll`, `powerlife.dll`,
`IntelOverclockingSDK.dll`, `XtuCommon.dll`, `ProfileHelperModel.dll`,
`System.Data.SQLite.dll`, `AuxSwitchCC30.dll`, `SunplusCamera_x64.dll`,
`audio10ec.dll`, `InsydeAirplanemodehid.dll`, `PCFapi.dll`, `devcon.exe`,
`CPUOC_Loading`, `CC40`, `WKRECLAIM`, `WKEVENT`, `WKGPU`, `ME_PG_DISABLED`.

## Feature inventory

| Module | Functions observed | Backend / protocol | Feasibility and COC status |
|---|---|---|---|
| CC30 dashboard | 4 power modes (Performance, Entertainment, Power Saving, Quiet), Fn+3 cycling, quick power/fan/keyboard/Flexikey/GPU switch controls, 8 app tiles, system monitor | DCHU `121/25` power mode payload (Turbo bit 6, DTT bit 7), `121/1` fan mode, `Clevo` app launch, PowerShell sensors, GDI gamma ramp, `GetProductdll` | Implemented: 4-mode power modes, fan mode, GPU switch, lighting launch, telemetry, gamma blue-light filter |
| CC30 system settings | Stop Charger, Enable dynamic boost for CPU, panel low refresh rate, Turbo fan, Noiseless mode, Auto/Manual mode, PgUp/PgDn enable, Fn lock F1~F12, Fn/Win swap, Win key disable | AppSettings page 4/9, page 4/8, `121/25`, `121/45`, `121/1`, `118`, `103` | Implemented: Fn lock/swap/Win lock, Turbo/Noiseless, charge modes. Panel refresh-rate switch and CPU dynamic boost are not enabled without model validation |
| CPU Overclocking | CPU ratio override per P/E core (up to 10 P / 15 E), cache ratio override, PL1/PL2/time, CPU VR limit, voltage override/adaptive/offset, core/cache and graphics offsets, memory clock, Turbo max/min, DIMM profile, profiles | Intel Overclocking SDK, `XtuCommon`, SQLite, DCHU AppSettings page 6 (PL1/PL2 at 33/37/41, voltage/ratio fields 49–92), WMI16 bit6/WMI122 bit23 gates | High risk; not implemented. Only existing PL1/PL2/EPP/P-state via safe Windows and DCHU paths |
| GPU Overclocking | Core base/boost, core increment, VRAM/memory clock, memory increment, temperature/fan/utilization, multi-GPU selection, manual/linear VF modes, core/memory OC | `NVGPU_DLL.dll` exports (P-state, clocks, voltage/temp limits, OC ranges, VF points, `Set_CoreOC`, `Set_MEMOC`), DCHU status | High risk and NVIDIA-only; not implemented |
| Fan Speed Setting | 10-point curves for CPU/GPU1/GPU2/Case fans, fan modes Automatic/Noiseless/Maximum/MAX-Q/Silent/Custom, offset 0–100%, adaptive actions (Idle/Bursty/Semi-Active/Sustained), anti-dust manual and weekly scheduler, quiet-mode NVIDIA app close prompt, battery threshold presets | `13` read / `14` write fan curves; `121/1` mode; `121/14` + page 4/7 offset; page 4/5 mode; package 55 + page 4/9 Noiseless; page 4/8 + `121/25` bit6 Turbo; `121/34` anti-dust now; `121/40`, `121/41`, page 4/80, 4/81, `118/1` scheduler | Implemented: curves, Auto/Noiseless/Max/MaxQ/Silent/Custom, offset, mode interlocks. Not implemented: anti-dust, adaptive actions, weekly scheduler, quiet-mode GPU app prompt |
| Battery Utility | Instant diagnostics, battery refresh (24 h+, AC required, cancels power timers), health states Healthy/Deteriorated/Needs replacing/Permanent Failure, cycle count, capacity, manufacture date, last refresh time | `battery.ini` thresholds (capacity/cycles/age), DCHU `121/28`, `121/29`, `118/7`, `118` `0x05000000`/`0x05000001`, AppSettings 493 flags, `powerlife.dll`, WMI battery classes | Implemented read-only health percent and cycle count. Battery refresh and permanent failure classification are not enabled |
| LED Keyboard Setting | Whole/partial keyboard, Left/Mid/Right zones, effects Static/Breathe/Wave/Scan/Blink/Random/Ripple/Snake/Fade/Fn/Per-key, brightness 0–4, speed 1–3, sleep timer, palettes, per-key 120-LED matrix, light bar, logo LED | Legacy DCHU `103` packed effect/color packets; `121` effect/brightness commands; AppSettings; `perkey_api.dll` (`SetLEDStatus`, `GetLedData`), `LineLEDAPI.dll` (`SetLightBarData62`) | Implemented: keyboard effects, zones/perpkey, light bar, sleep timer, palette, previews. Logo LED is not implemented |
| Flexikey | Express Key/Text, Launch APP, Send Key, delay time, keyboard/mouse macro recording, profiles (max 12), import/export, Fn+Backspace toggle, FlexiAccess 2.0 mobile app QR/IP/port, headphone impedance (49/96/240/630 Ω), GPU switch, skin color | Low-level keyboard/mouse filter (`HKFltrLib`, `HKKbdFltr.sys`, `HKMouFltr.sys`, `HKClipSvc`), `hp.dll`, `Audiodll.dll`, DCHU `GetProductdll` | Not implemented except GPU switch; macro/filter driver and audio impedance require dedicated validation |
| Energy Save | Two weekday/time schedules (min 1 h gap), AC/DC power consumption monitor, power-plan switching, discharge/charge limits (e.g. 20%/80%), auto/manual battery setting, lock/rename/save | `PowrProf PowerSetActiveScheme`, `GetSystemPowerStatus`, DCHU `121/28`, `121/29`, `118/7`, `118 0x05000000/1`, registry profiles | Not implemented. Scheduling and automatic power-plan switching are application-layer feasible |
| Fn hot keys and OSD | Fn brightness/volume/mute/touchpad/camera/airplane/sleep/projection, mic mute, power mode, keyboard backlight, Fn lock, Win lock, display switching, panel refresh, dynamic boost CPU, CPU frequency/voltage limit, Turbo, auto/manual, OSD | `ACPI\CLV0001`/`ACPI\CLV0002` events, `OutLog`, `InsydeAirplanemodehid.dll`, `SunplusCamera_x64.dll`, `audio10ec.dll`, `AuxSwitchCC30.dll`, `PCFapi.dll`, `ryzen.dll` | Implemented: Fn events, native volume/brightness OSD, display/touchpad/camera/airplane/lock/power mode/backlight. OSD is native Windows OSD to avoid duplicate rendering |
| Capability / DCHU parsing | Page 7 V0/V1 capability parsing; WMI feature flags; product ID gating; EC version read (package 4 cmd 222 batches) | Page 7 bytes 16–23; WMI 16/82/96/122; `GetDCHU_Data_Integer`, `GetDCHU_Data_Buffer`, `ReadAppSettings`, `WriteAppSettings`, `SetDCHU_DataEx` | Implemented and stricter: live capability packet, CPU/GPU/firmware gates, EC write fences, read-back checks |
| OSD/branding assets | Brand skins (Bangho, Medion, Gigabyte, Aorus, Epson etc.), custom OSD hints, notification icons, keyboard/mouse illustrations | Embedded resources | Not applicable; COC uses its own Fluent UI |

## DCHU protocol facts observed in CC 7.102

| Area | Observed layout / command | Use |
|---|---|---|
| Capability page 7 | Big-endian version `0x0000` (V0) or `0x0100` (V1); byte 17 low nibble = power-mode mask, high nibble = UI mode id; byte 16 bit 4 = Turbo fan; byte 18 bit 0 = MSHybrid switch; byte 19 bit 6 = NVIDIA PowerOff; byte 20 bit 0 = slow/Noiseless fan; bytes 20–21 additional SKU feature bits | Feature gating |
| WMI flags | 16 bits: power mode, Flexikey, FlexiAccess, per-key KB, RGB KB, GPU OC, CPU OC, fan setting; 122 bit15 FanLess and bit20/23 OC/MSHybrid; 96 bit7 anti-dust, bit10 fan-offset disable, bit12 DTT | Capability checks |
| Fan | `121/1` set fan mode; `121/14` offset; page 4/5 mode; page 4/7 offset; page 4/8 Turbo; page 4/9 Noiseless; page 4/70–73 per-power-mode fan slot; page 4/80–81 anti-dust state/schedule; `121/34` run anti-dust; `121/40/41` schedule; `118/1` time; package 55 Noiseless; curves `13`/`14` | Cooling controls |
| Power / CPU | `121/25` power mode with bit 6 Turbo and bit 7 DTT; AppSettings page 6 offsets 33/37/41 PL1/PL2/time, 49–92 CPU OC fields; page 1 offsets 1/16 mode; `121/45` panel refresh; `118` charge/battery commands | Power and CPU controls |
| Keyboard / lighting | `103` packed effect/color commands for legacy keyboards; `121` LED effect/brightness; AppSettings keyboard slots; `perkey_api.dll`; `LineLEDAPI.dll` | RGB and light bar |
| Battery | `121/28`, `121/29`, `118/7`, `118 0x05000000/1`, AppSettings 493 diagnostic flags, `powerlife.dll` | Battery utility and refresh |
| EC version | Package 4 command 222 with sub-index 0–3, 5 ASCII bytes per batch, `$` terminator | Firmware readout |

## Absorption priorities

1. Safe application-layer additions: Energy Save-style schedules and charge/power-preset rules,
   anti-dust capability detection (read-only first), GPU usage/management refinements,
   diagnostics export, battery health and cycle reporting, per-app GPU rules.
2. Validate per model before adding writes: anti-dust execution and scheduler, panel
   refresh-rate switch, dynamic boost CPU toggle, logo LED, light bar variants, battery
   refresh, legacy FlexiCharger/EC fallback paths.
3. Do not implement: CPU/GPU overclocking, voltage/frequency offsets, direct EC/MSR/SMU
   writes, Windows hypervisor disable, anti-cheat or benchmark manipulation, or any write
   without capability, range, rate, duplicate and read-back checks.
