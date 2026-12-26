# Control Center 3.0 v7.102 and legacy Control Center 2.0 reference

Decompilation and resource review of `Control Center 3.0 Package v7.102` (x64) and the earlier
Control Center 2.0 / OBSIDIAN-PC generation for feature parity and safe absorption. This is a
reference inventory, not an implementation plan.
COC distinguishes saved AppSettings bytes, accepted device commands and live readings.
A cache match or a successful command does not establish the physical result.

## Package contents

| Package | Display name | Version | Main areas |
|---|---|---|---|
| `CC30.appxbundle` | Control Center 3.0 | 7.68.1.0 | Dashboard, 4 power modes, quick controls, app launcher, system monitor, system settings |
| `FanSpeedSetting.appxbundle` | Fan Speed Setting | 7.87.0.0 | Fan curves, modes, offset, adaptive actions, anti-dust, battery thresholds (SKU variants) |
| `BatteryUtility.appxbundle` | BatteryPackUtility | 7.68.0.0 | Diagnostics, refresh, cycle/health evaluation, manufacture date, `powerlife.dll` |
| `Keyboard.appxbundle` | LED Keyboard Setting | 7.68.0.0 | Per-key/zone keyboard, light bar, logo LED, sleep timer, palettes |
| `Flexikey.appxbundle` | Flexikey | 7.68.0.0 | Macro keys, profiles, FlexiAccess, headphone impedance, GPU switch |
| `EnergySave.appxbundle` | Energy Save | 7.68.0.0 | Schedules, power-plan switching, AC/DC consumption, charge limits |
| `GPUOverclocking.appxbundle` | GPU Overclocking | 7.68.0.0 | NVIDIA core/memory OC and monitoring via `NVGPU_DLL.dll` |
| `CPU_OC.appxbundle` | CPU Overclocking | 6.52.2.0 | Intel Overclocking SDK, per-core ratios, voltage, power limits, profiles |
| `FnKey.appxbundle` | Fn hot keys and OSD | 7.102.7.0 | Fn handling, OSD and helper binaries; separate Store bundle is 7.103.2.0 |

Shared native payloads and observed roles:

| Payload | Role / observed exports |
|---|---|
| `InsydeDCHU.dll` | `GetDCHU_Data_Integer`, `GetDCHU_Data_Buffer`, `ReadAppSettings`, `WriteAppSettings`, `SetDCHU_Data`, `SetDCHU_DataEx` |
| `GetProductdll.dll` | `GetProductID_PCI` product/SKU detection |
| `perkey_api.dll` | Per-key MCU access (`SetLEDStatus`, `GetLedData`) |
| `LineLEDAPI.dll` | Light bar HID access (`SetLightBarData62`) |
| `NVGPU_DLL.dll` | NVIDIA P-state, clocks, voltage/temperature limits, OC ranges, VF points, `Set_CoreOC`, `Set_MEMOC` |
| `powerlife.dll` | Battery health/life evaluation helpers |
| `DataAddress.dll` | AppSettings/address tables |
| `HKFltrLib.dll`, `HKKbdFltr.sys`, `HKMouFltr.sys` | Flexikey keyboard/mouse filter and macro injection |
| `IntelOverclockingSDK.dll`, `XtuCommon.dll`, `ProfileHelperModel.dll` | CPU tuning SDK and profile model |
| `System.Data.SQLite.dll` | Local profile/configuration storage |
| `AuxSwitchCC30.dll`, `SunplusCamera_x64.dll`, `audio10ec.dll`, `InsydeAirplanemodehid.dll`, `PCFapi.dll`, `ryzen.dll` | GPU switch, camera, audio/headphone, airplane-mode, platform helpers |
| `devcon.exe`, `CC40`, `WKRECLAIM`, `WKEVENT`, `WKGPU`, `ME_PG_DISABLED` | Device management, watchdog and helper markers |

## Feature inventory

| Module | Functions observed | Backend / protocol | COC status |
|---|---|---|---|
| CC30 dashboard | Performance/Entertainment/Power Saving/Quiet modes, Fn+3 cycling, quick power/fan/keyboard/Flexikey/GPU controls, 8 configurable app tiles, live CPU/GPU/battery/network monitor | DCHU `121/25` power payload (Turbo bit 6, DTT bit 7), `121/1` fan mode, `GetProductdll`, PowerShell/WMI sensors, GDI gamma ramp | Implemented: 4 power modes, fan rule, GPU switch, telemetry, blue-light filter, app launcher equivalent via Windows shortcuts; app tile editor not implemented |
| CC30 system settings | Stop Charger, CPU Dynamic Boost for CPU, panel low refresh rate, Turbo fan, Noiseless mode, Auto/Manual fan, PgUp/PgDn enable, Fn lock F1–F12, Fn/Win swap, Win key disable | AppSettings page 4/8/9, `121/25`, `121/45`, `121/1`, `118`, `103` | Implemented: Fn lock/swap/Win lock, Turbo/Noiseless, fan modes, charge limits; panel low-refresh toggle replaced by documented Windows display-mode control; CPU Dynamic Boost toggle not implemented (no validated capability bit) |
| CC30 system monitor | CPU/GPU frequencies, voltages, temperatures, fan RPM, battery, memory, disk, network throughput graphs | WMI/CIM, PDH counters, EC packages, PowerShell helpers | Implemented: live dashboard, trend charts, memory/disk/NPU/PCH telemetry and diagnostics |
| Fan Speed Setting | 10-point curves for CPU/GPU1/GPU2/Case fans; Automatic/Noiseless/Maximum/MAX-Q/Silent/Custom modes; offset 0–100%; adaptive actions (Idle/Bursty/Semi-Active/Sustained); anti-dust manual and weekly scheduler; quiet-mode NVIDIA app-close prompt; battery threshold presets | `40/42` read / `41/43` write ten-point tables; `13/14` classic tables; `121/1` mode; `121/14` + page 4/7 offset; page 4/5 mode; package 55 + page 4/9 Noiseless; page 4/8 + `121/25` bit 6 Turbo; `121/41` one-shot anti-dust start/stop (WMI 96 bit 7); `121/40`, page 4/80/81, `118/1` scheduler | Implemented: per-slot ten-point curves, global classic four-point curves, table read-back, supported fan modes, offset, Noiseless/Turbo, one-shot fan anti-dust, interlocks, active control with hysteresis/trend prediction and JSON import/export. Not implemented: adaptive actions, anti-dust weekly scheduler, quiet-mode GPU app prompt |
| Battery Utility | Instant diagnostics, battery refresh (24 h+, AC required, cancels power timers), health states Healthy/Deteriorated/Needs replacing/Permanent Failure, cycle count, capacities, manufacture date, last refresh time | `battery.ini` thresholds (capacity/cycles/age), DCHU `121/28`, `121/29`, `118/7`, `118` `0x05000000`/`0x05000001`, AppSettings 493 flags, `powerlife.dll`, WMI battery classes | Implemented read-only health (values above 100% preserved), condition labels (Healthy/Deteriorated/Replace) from BatteryUtility capacity/cycle/age thresholds, cycle count, capacities, voltage, manufacture date and charge limits. Not implemented: battery refresh, diagnostic worker, permanent-failure classification, last-refresh timestamp |
| LED Keyboard Setting | Whole/partial keyboard, Left/Mid/Right zones, effects Static/Breathe/Wave/Scan/Blink/Random/Ripple/Snake/Fade/Fn/Per-key, brightness 0–4, speed 1–3, sleep timer, palettes, per-key 120-LED matrix, light bar, logo LED | Legacy DCHU `103` packed packets; `121` LED effect/brightness; AppSettings keyboard slots; `perkey_api.dll` (`SetLEDStatus`, `GetLedData`); `LineLEDAPI.dll` (`SetLightBarData62`) | Implemented: white, legacy RGB, multi-zone and per-key keyboards, controller-specific effects, conditional sleep timer, palettes, presets, per-effect color memory, per-key row painting, light bar, off/restore, previews. Logo LED is not implemented |
| Flexikey | Express Key/Text, Launch APP, Send Key, delay time, keyboard/mouse macro recording, profiles (max 12), import/export, Fn+Backspace toggle, FlexiAccess 2.0 QR/IP/port, headphone impedance (49/96/240/630 Ω), GPU switch, skin color | `HKFltrLib`, `HKKbdFltr.sys`, `HKMouFltr.sys`, `HKClipSvc`; `hp.dll`, `Audiodll.dll`; `GetProductdll` | Not implemented except GPU switch; macro filter driver and audio impedance need dedicated validation |
| Energy Save | Two weekday/time schedules (minimum 1 h gap), AC/DC power-consumption monitor, power-plan switching, discharge/charge limits (e.g. 20%/80%), auto/manual battery setting, lock/rename/save | `PowrProf PowerSetActiveScheme`, `GetSystemPowerStatus`, DCHU `121/28`, `121/29`, `118/7`, `118` `0x05000000/1`, registry profiles | Scheduling and power-plan switching are not implemented; legacy charge thresholds are exposed on the Battery page as a compatibility fallback when FlexiCharger is unavailable |
| GPU Overclocking | Core base/boost, core increment, VRAM/memory clock, memory increment, temperature/fan/utilization, multi-GPU selection, manual/linear VF modes, core/memory OC | `NVGPU_DLL.dll` P-state/clocks/limits/OC ranges/VF/`Set_CoreOC`/`Set_MEMOC`, DCHU status | Not implemented (high-risk vendor OC); standard board power limit is implemented through NVML setters with `nvidia-smi -pl` fallback |
| CPU Overclocking | Per-core ratios (up to 10 P/15 E), cache ratio override, PL1/PL2/time, CPU VR limit, voltage override/adaptive/offset, core/cache/graphics offsets, memory clock, Turbo max/min, DIMM profiles, saved profiles | Intel Overclocking SDK, `XtuCommon`, SQLite, AppSettings page 6 (PL1/PL2/time at 33/37/41, voltage/ratio fields 49–92), WMI16 bit 6 / WMI122 bit 23 gates | Not implemented; COC exposes the saved PL1/PL2 profile, per-class EPP and maximum frequency, processor state and core unparking where supported |
| Fn hot keys and OSD | Fn brightness/volume/mute/touchpad/camera/airplane/sleep/projection, mic mute, power mode, keyboard backlight, Fn lock, Win lock, display switching, panel refresh, Dynamic Boost CPU, CPU frequency/voltage limit, Turbo, Auto/Manual fan, OSD | `ACPI\CLV0001`/`CLV0002` events, `OutLog`, `InsydeAirplanemodehid.dll`, `SunplusCamera_x64.dll`, `audio10ec.dll`, `AuxSwitchCC30.dll`, `PCFapi.dll`, `ryzen.dll` | Implemented: Fn events, native Windows volume/brightness OSD, display switch, touchpad, camera, airplane, locks, power mode, keyboard backlight, GPU mode switch; OSD skins and CPU OC hotkeys not implemented |
| Capability / DCHU parsing | Page 7 V0/V1 capability packet; WMI feature flags; product/SKU gating; EC version read (package 4 cmd 222 batches) | Page 7 bytes 16–23; WMI 16/82/96/122; `GetDCHU_Data_Integer`/`Buffer`, `ReadAppSettings`, `WriteAppSettings`, `SetDCHU_DataEx` | Implemented and stricter: live capability packet with cached AppSettings page 7 fallback, Clevo platform gate, CPU/GPU/firmware gates, EC write fences, read-back checks |
| OSD / branding assets | Brand skins (Bangho, Medion, Gigabyte, Aorus, Epson, etc.), custom OSD hints, notification icons, keyboard/mouse illustrations | Embedded resources | Not applicable; COC uses its own Fluent UI and native Windows OSD for volume/brightness |

## Lighting capability matrix

| Backend | Protocol | Observed CC effects | COC implementation |
|---|---|---|---|
| Per-key RGB (120 LEDs) | HID `048D:8910`, usage `FF89/CC`, report `0xCC`; AppSettings page 2/3 matrix | Static/Per-key, Breathe, Wave, Scan, Blink, Random, Ripple, Snake, FadeInOut, Fn | Firmware and host-driven effects, 120-LED paint canvas with drag painting, row fill/clear, click fill/clear, static matrix persistence, brightness/speed, optional sleep timer, off/restore |
| Multi-zone RGB (types 7/23, 4–6 zones) | DCHU package 44, 37-byte payload; zone colors in AppSettings | Wave, Breathe, Random, Scan, Ripple, Snake, Custom/static (payload values 1–7) | Requires the package channel. COC uses 4 zones by default, 5 with capability byte 23 bit 3 or 6 with bit 5. Supports per-zone colors, fill-all and off/restore; Blink/Fn/Fade are not exposed |
| Legacy DCHU RGB keyboard (single-zone types 6/22/38; 3-zone type 2) | DCHU command `103` packed packets (`0xE0/0xF0/0xF1/0xF2/0xF4/0x70/0x10/0x33/0xB0/0x80/0xA0`); AppSettings page 2 offsets 32/35/36–39/80/81/84+4i | Static/zones, Breathe, Wave, Random, Cycle (`FadeInOut`), Dance (`Scan`), Flash (`Blink`) | One or three zones, zone fill-all, brightness scaling per keyboard type (6/22 blue-range rule, type 38 levels), WMI `SetKBLED` fallback, off/restore |
| White-only backlight (KB type 1) | DCHU command `0x27` writes brightness `0..2` (or `0..5` when BIOS feature `0x7A` bit `0x4000` declares the older controller); DCHU integer `0x3D` reads it | Off / half / full (3-step) or off / five levels (6-step) | Implemented as a brightness-only backend; colour, effect, speed, sleep-timer and per-key controls are hidden |
| Light bar | HID `048D:8911`, usage `FF89/00CD`, report `0xCD` command `0xE2`, AppSettings linear 620 (19 bytes) | Static, Breathe, Wave, Random, Scan, Color cycle | All 6 firmware modes, 7 firmware palette colors, brightness/speed, per-effect color memory, four presets, off/restore, reset |
| Logo LED | CC Keyboard component exposes it as a separate toggle/branding control | Not enabled. No validated protocol/HID report was identified for the X58 light-bar/logo combination, so no Logo LED writes are attempted |

The RGB idle timer is offered only when AppSettings bytes 548–551 contain a switch (0/1)
and a valid H:M:S duration of 5–43,200 seconds. A blank record or switch alone is insufficient.
This is evidence of compatibility, not a live reading of the `121/24` timer. Lighting edits
verify the affected cache bytes. On failure COC attempts to replay previous commands where
known and restore the original bytes. HID, WMI and package 44 do not provide physical light
output verification here.

The X58 light-bar firmware exposes exactly the six modes above (`0..5` in its persisted
block); COC does not invent unsupported firmware modes. Color memory is kept per effect in
settings because the firmware block only persists static and scan palette slots.

## DCHU protocol facts observed in CC 7.102

| Area | Observed layout / command | Use |
|---|---|---|
| Capability page 7 | Big-endian version `0x0000` (V0) or `0x0100` (V1); byte 17 low nibble = power-mode mask, high nibble = UI mode id; byte 16 bit 4 = Turbo fan; byte 18 bit 0 = MSHybrid switch; byte 19 bit 6 = NVIDIA PowerOff; byte 20 bit 0 = slow/Noiseless fan; bytes 20–21 additional SKU feature bits | Feature gating |
| WMI flags | 16 bits: power mode, Flexikey, FlexiAccess, per-key KB, RGB KB, GPU OC, CPU OC, fan setting; 122 bit 6 airplane hotkey check, bit 15 FanLess, bits 20/23 OC/MSHybrid; 96 bit 7 anti-dust, bit 9 ASPM, bit 10 fan-offset disable, bit 12 DTT | Capability checks |
| Fan | `121/1` fan mode; `121/14` offset; page 4/5 mode; page 4/7 offset; page 4/8 Turbo; page 4/9 Noiseless; page 4/70–73 per-power-mode fan slot; page 4/80–81 anti-dust state/schedule; `121/41` anti-dust start (1) / stop (0), gated by WMI 96 bit 7; `121/40` scheduler; `118/1` time; package 55 Noiseless; curves `13`/`14` | Cooling controls |
| Fan curve table | 10 levels: rising/falling temperatures at 22..31 and 32..41, falling RPM at 42..61, rising RPM at 62..81 (u16 BE), max RPM at 10..11, edit markers at 82..111; table header byte 0 = `128 + fan*16 + powerMode` | Curve read/write |
| Power / CPU | `121/25` power mode with bit 6 Turbo and bit 7 DTT; AppSettings page 6 offsets 33/37/41 PL1/PL2/time, 49–92 CPU OC fields; page 1 offsets 1/16 mode; `121/45` panel refresh; `118` charge/battery commands | Power and CPU controls |
| Power reporting | DCHU buffer 18: u32 LE `[8..12]` PL1 and `[12..16]` PL2 auto-scaled from uW/mW/W, u16 LE `[219..221]` PL1 time. No separate PL2 time. | Firmware report, not BIOS defaults, page 6 saved limits, a direct MSR read or measured power |
| Keyboard / lighting | `103` packed effect/color commands for legacy keyboards; `121` LED effect/brightness; AppSettings keyboard slots; `perkey_api.dll`; `LineLEDAPI.dll`; per-key matrix at page 2 offset 128 + page 3 | RGB and light bar |
| Per-key HID | Feature report ID `0xCC`, 64 bytes: `[0,12]` static mode, `[1,(row<<5)|col,r,g,b]` 120 LEDs, `[9,level,speed,0,0]` brightness levels `0/2/4/6/10`, speed `0..2`, commands `7/8/10` for ripple/fade/breathe, command `0` effects `4` wave, `9` random, `10` scan, `11` snake, `12` Fn | Per-key keyboard |
| Light bar HID | Report ID `0xCD`, 64 bytes, command `0xE2`: `[1,speed]`, `[effect+5]` (effect 0..5), `[3,colorId]` for static/scan (palette 1..7), `[2,brightness+1]` | Light bar |
| Battery | `121/28`, `121/29`, `118/7`, `118` `0x05000000`/`0x05000001`, AppSettings 493 diagnostic flags, `powerlife.dll` | Battery utility and refresh |
| EC version | Package 4 command 222 with sub-index 0–3, 5 ASCII bytes per batch, `$` terminator | Firmware readout |

## Community protocol cross-checks

The following facts were verified against other Clevo, Colorful and Gigabyte DCHU
implementations and complement the CC 7.102 layouts above for other firmware
generations.

| Area | Confirmed detail |
|---|---|
| AppSettings | `ReadAppSettings`/`WriteAppSettings` access a 4096-byte driver-side cache (`AcpiBridge.sys` registry block), not live EC state; page values are saved settings or cached capabilities |
| Fan status (buffer 12) | `[2..3]` CPU fan period, `[4..5]` GPU1 and `[6..7]` GPU2 (u16 big-endian); RPM = `2156250 / period`; CPU temperature `[18]`, GPU1 `[21]`, GPU2 `[24]`; duty bytes `[16]/[19]/[22]/[38]` where present |
| Fan curves | Packages 40/42 read paired 112-byte tables at offsets 0 and 128; 41/43 write at 16 and 128. Classic command 13 holds three four-point tables at `[0x10..0x27]`. Command 14 carries T2/D2/T3/D3 at `[2..13]` and big-endian R2 slopes. COC preserves unchanged raw duties (0–255) and leaves both endpoints to firmware. |
| Legacy charge fallback | Integer 119 returns enabled/start/stop in bytes 0/1/2. Command 118 subcommand 5 toggles protection and subcommand 6 sets the pair. Buffer 17 bytes 208/209 give stop/start only. COC accepts a valid ordered pair for display, never substitutes 100/95 for zeros and requires integer 119 to verify a legacy change. |
| Fan mode | `121/1` requests a mode. The D7 bitmap in `cmd13[14]` uses Auto `0x02`, Max `0x10`, Silent `0x08`, MaxQ `0x01`, Custom `0x04`. Page 4 offset 5 is cached. Table writes require live Custom mode. With a stable zero bitmap, a fresh user request can use a [verified software curve](PLATFORM.md) without writing tables. An incomplete table blocks both paths. |
| Manual duty | `0xC1` output has a 20% floor. `0x69` requests release of the physical slot mask. A successful first group of duty writes is not an RPM measurement. Updates retain manual control only with a verified recovery task; a later successful manual takeover also acknowledges that handoff. |
| Power mode | Page 1 offsets 1 and 16 store the profile. `121/25` requests mode `0..3` in the low six bits with optional Turbo Fan (bit 6) and Intel DTT (bit 7); bare `4` is rejected. Resume requires a matching command accepted in this session before reapplying a changed mode. |
| FlexiCharger | Package 30 reports the enable flag and thresholds, with allowed starts at `[16..31]` and stops at `[32..47]`. Package 31 writes `[31, enabled, start, stop]`. COC verifies changes and recovery on the original channel. If it confirms only that protection is off again, it reports the original thresholds as unverified. |
| Legacy keyboard (103) | Zone colour in the low 24 bits `(B << 16) \| (R << 8) \| G` with sub-commands `0xF0`/`0xF1`/`0xF2` (wire bytes `[G, R, B, sub]`); `0xF3` power; `0xF4` brightness `47/95/143/191` (type 38 `47/102/155/212`); `0xE0` master power masks (`0xE007B007`, `0xE007B001`, `0xE0071007`; off `0xE0000007`); effect words `0x1002A000`, `0x33010000`, `0x70000000`, `0x80000000`, `0x90000000`, `0xA0000000`; `121/24` sleep timer `(seconds << 8) \| 0xFF`, `0` off |
| Keyboard types | KB type `0` = none, `1` = brightness-only white, `2` = legacy 3-zone RGB, `6/22/38` = legacy single-zone RGB, `7/23` = 4–6 zones with package support, `3/19/35/51/243` = per-key with matching HID. Read type by priming `GetDCHU_Data_Integer(70)` then reading `GetDCHU_Data_Buffer(13)` byte 15. |
| Legacy RGB types | KB type 6/22 use full blue range; other legacy RGB types scale blue by `200/255`; some ECs take 7-bit colour values; KB type 6 is a single physical channel on several models; type 2 is 3-zone |
| White-only keyboard | Command `0x27` writes brightness as a 32-bit value with no sub-command; `GetDCHU_Data_Integer(0x3D)` reads brightness. Maximum step is `2` (off / half / full), or `5` plus off when BIOS feature `0x7A` bit `0x4000` is set |
| Fn events | After registering the ACPI event interface or its `OutLog` fallback, the listener enables BIOS Fn events through `SetDCHU_Data(0x46)` with four zero bytes. While the ACPI listener stays attached the enable is renewed every 60 s because other EC commands can clear it; resume starts a fresh subscription. |
| DCHU output | A shared 4096-byte output block accommodates vendor DLL writes. COC resets the sentinel before each call, checks the mirrored byte for packets and copies only the requested range for AppSettings. |
| DCHU return values | COC treats positive `SetDCHU_Data` returns (often the command ID) as command acceptance, not proof of enforcement. `SetDCHU_DataEx` package calls require a return of 4 and a valid output packet. |
| Capability fallback | COC prefers package 8, then a valid cached AppSettings page 7. When live flag data is missing, it queries integers 16, 96 and 122 separately. A missing reply is not proof that a previously saved feature is unsupported. |
| Clevo WMI | The pre-DCHU `CLEVO_GET` interface (`root\WMI`, instance `ACPI\PNP0C14\0_0`) is documented below. It is separate from the older `ABBC0F6D-8EA1-11D1-00A0-C90629100000` WMI GUID used for cross-checks. |

## Legacy Control Center 2.0 and CLEVO_GET WMI

Reference review of `Control Center 2.0 v1.0.79` and the third-party `OBSIDIAN-PC`
(ControlStation 1.4.7, FanControl 2.4.9 and KeyboardLED 1.0.4) for pre-DCHU AMI/Insyde
platforms. These packages are proprietary references and are not redistributed.

| Item | Protocol / layout |
|---|---|
| WMI transport | `root\WMI` class `CLEVO_GET`, instance `ACPI\PNP0C14\0_0`; methods take `Data` (uint) or `Bytes` (byte[]) |
| Live telemetry | `GetECLiveInfo` (12), 255-byte buffer: tach counters `[2..3]` CPU, `[4..5]` GPU1, `[6..7]` GPU2; duty `[16]` CPU, `[19]` GPU1, `[22]` GPU2; temperature `[18]` CPU, `[21]` GPU1, `[24]` GPU2, `[40]` SYS; RPM = `2156250 / counter` |
| Static info | `PackageReadEC` (13), 255-byte buffer: fan count `[12]`; MAXQ available when `[14] == 5`; keyboard type at `[15]` uses the low nibble, or the full byte when the low nibble is 6 (types 6/22/38); three 4-point curves at `[16..39]` as fan-major `(temperature, duty)` pairs |
| Feature flags | `BiosSpecialFeature` (122) uint: bit 0 fan speed, bit 4 custom fan, bit 14 white-only keyboard has five brightness steps, bit 15 fanless, bit 16 fan absent; `BIOS_special_feature_list` (82): bit 22 three-zone RGB keyboard, bit 30 white-only keyboard (type fallback when package 13 has no type); `GetFANCount` (56) |
| Fan modes | `SystemControlFunction` (121), `Data = (sub << 24) \| value`; sub 1: 0 Auto, 1 Max, 2 OC, 3 Silent, 5 MaxQ, 6 Custom |
| Fan curves | `PackageWriteEC` (14), 255-byte payload: middle points T2/D2/T3/D3 at `[2..13]` (4 bytes per fan); big-endian slopes R12/R23/R34 at `[14..31]` (6 bytes per fan); T1/T4 stay EC-owned |
| Power modes | `SystemControlFunction` (121) sub 25: 0 Quiet, 1 Power Saving, 2 Performance, 3 Entertainment |
| Keyboard | `SetKBLED` (103) uses the same packed packets as DCHU 103; white-only `GetWhiteLedKB` (61) / `SetWhiteLedKB` (39) use brightness 0..5 with feature 122 bit 14, otherwise 0..2 |
| COC scope | Basic support when DCHU is unavailable: power modes, fan telemetry/modes/4-point curves, legacy white/RGB lighting. This transport has no C1 software scheduler or live fan-mode readback; DCHU-only features remain hidden |

## Feature parity summary

Implemented in COC: 4 power modes and firmware masks, fan modes/curves/offset/Turbo/Noiseless/one-shot anti-dust,
active scheduler/curve hysteresis/JSON import-export, basic legacy `CLEVO_GET` power/fan/keyboard support,
PL1/PL2/EPP/P-state/core-unpark/HAGS/PCIe ASPM, GPU mode switch, NVIDIA board power limit, GPU management
(per-app grouping/usage/close and guarded discrete-device restart), internal display resolution/refresh,
battery charge modes/health/cycles/capacities/manufacture date, all keyboard backends and light bar, keyboard
sleep timer, Fn keys, native Windows OSD, system monitor and trends, blue-light filter, diagnostics export.

Not implemented from CC 7.102:

- CPU/GPU overclocking, voltage/frequency offsets, memory/DIMM tuning and OC profiles.
- Flexikey macro recording/injection, FlexiAccess, headphone impedance and custom key profiles.
- Energy Save weekday schedules and automatic power-plan switching.
- Battery refresh cycle, permanent-failure classification and last-refresh timestamp.
- Adaptive fan actions, anti-dust weekly scheduler and quiet-mode GPU-close prompt.
- Logo LED and CC branding/OSD skin assets.
- Hardware panel-refresh command `121/45` and CPU Dynamic Boost toggle; display mode is instead
  controlled through documented Windows display APIs.

## Safety boundaries

1. Only capability-confirmed, allow-listed commands with payload/range validation are written.
2. Commands are serialized, rate-limited and duplicate-suppressed; fan/curve/charge writes use
   read-back verification and rollback where applicable.
3. CPU/GPU OC, direct EC/MSR/SMU writes, hypervisor disabling and benchmark/anti-cheat tricks are
   intentionally excluded.
4. Clevo-only DCHU/ACPI/WMI paths require a Clevo ACPI bridge, PCI subsystem signature or the
   Clevo `CLEVO_GET` WMI instance; no non-Clevo ODM (Tongfang/Uniwill/TUXEDO) device identifiers are used.
5. The power-mode selector accepts only modes 0–3. On supported firmware, `121/25` may also
   carry the saved Turbo Fan and DTT flags. Neither flag is a separate power mode.
