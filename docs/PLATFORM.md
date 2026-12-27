# Platform and dependencies

Clevo Open Control (COC) uses native Windows APIs wherever possible. Some controls require the
laptop's ACPI/EC firmware, an OEM driver or a vendor driver already installed by Windows.
Features depend on detected capabilities; unavailable controls are hidden, disabled or read-only.

## Bundled payloads

| Payload | License | Purpose |
|---|---|---|
| AcpiBridge (`ACPI\CLV0001`) | OEM Insyde/Clevo, unmodified | EC/DCHU bridge and Fn event device; used for driver repair |
| AcpiBridge1 + `DCHUService.exe` (`ACPI\CLV0002`) | OEM Insyde/Clevo, unmodified | `CCDCHUService` driver package; its bundled `InsydeDCHU.dll` is installed for the service only and never loaded by the app |
| `DCHU\InsydeDCHU.dll` | OEM Insyde, unmodified | Newer package-capable DCHU API (includes `SetDCHU_DataEx`) loaded privately by the app |
| PawnIO 2.2.0 + signed modules | LGPL-2.1-or-later | Intel MSR/PCH/SMBus telemetry, read-only AMD Zen CPU telemetry and legacy Clevo EC access |
| LibreHardwareMonitorLib 0.9.6 | MPL-2.0 | Fallback CPU/GPU/memory/motherboard/storage sensors (unmodified NuGet dependency) |
| .NET 11 Runtime | MIT | Self-contained runtime bundled in the application payload |
| Windows App SDK (WinUI) 2.7.2 | MIT | Self-contained WinUI 3 runtime and controls bundled with the app |
| windows-sys 0.101.0 (compiled into `coc_native.dll`) | MIT / Apache-2.0 | Win32 process power/priority, working-set trim, idle time and AC power status bindings |
| Source Han Sans 2.005R (`ClevoOpenControl.UI/Assets/Fonts/SourceHanSansCN-VF.ttf` and `SourceHanSansTW-VF.ttf`) | SIL Open Font License 1.1, unmodified | Application UI variable typefaces with CN-first selection for Simplified Chinese and TW-first selection for Traditional Chinese; license retained beside the fonts as `SourceHanSans_LICENSE.txt` |

The AcpiBridge and DCHU binaries remain under their OEM licenses and are not covered by the
project's GPL-3.0-or-later license. LibreHardwareMonitorLib loads vendor libraries supplied by the
installed display driver (`nvapi64.dll`/`nvml.dll`, `atiadlxx.dll`, `ControlLib.dll`) and does not
bundle them. PawnIO is pinned to 2.2.0 by SHA-256 in `scripts/fetch-deps.ps1`; bundled modules are
`IntelMSR.bin`, `IntelPCHThermal.bin`, `IntelOOBMSM.bin`, `SmbusI801.bin`, `AMDFamily17.bin` and
`LpcACPIEC.bin` (EC ports 0x62/0x66 only).

## Feature dependencies

| Feature | Dependency | When missing |
|---|---|---|
| Power modes, fan control, PL1/PL2, GPU switch, camera, touchpad, charge thresholds, keyboard/light-bar settings | Present ACPI bridge(s) + `CCDCHUService` for CLV0002 + app-private `DCHU\InsydeDCHU.dll` | Feature hidden; setup helper checks bundled components and repairs AcpiBridge/CCDCHUService |
| Legacy power modes, fan telemetry/modes, four-point fan curves, legacy RGB and white keyboard lighting | Pre-DCHU `CLEVO_GET` WMI (`root\WMI`, `ACPI\PNP0C14\0_0`) with the required methods; no AcpiBridge or DCHU needed | DCHU-only controls stay hidden; setup helper checks PawnIO and skips AcpiBridge/DCHU steps |
| Legacy EC temperatures, fan telemetry and Auto/Max fan control | Older Clevo platform without AcpiBridge devices, DCHU or `CLEVO_GET`; PawnIO signed `LpcACPIEC` module reading EC ports 0x62/0x66 under `Global\Access_EC` | Curves, power modes, GPU switching and other DCHU controls stay hidden; unsupported fan modes are rejected and setup helper checks PawnIO only |
| Intel CPU temperature, per-core temperatures, package/IA/GT/DRAM power, voltage, live RAPL limits, PCH temperature, DDR5 SPD temperature | PawnIO + signed Intel modules | CPU temperature falls back to ACPI/EC; unsupported MSR domains stay hidden |
| Legacy platform test status | Protocol references and offline tests only | The 0.0.7.x `CLEVO_GET` WMI and legacy EC paths have not been verified on physical older Clevo hardware; report any issue with model, firmware behavior and logs |
| AMD 17h–1Ah CPU temperature, package power, voltage | PawnIO + signed `AMDFamily17` (read-only MSR/SMN) | CPU temperature falls back to ACPI/EC; power and voltage stay hidden |
| NVIDIA telemetry, VRAM temperature, GPU power limit | NVIDIA driver (`nvml.dll` for telemetry and power-limit probing/setting, `nvidia-smi.exe` for limit queries and fallback, `nvapi64.dll`) | Windows GPU counters remain; unsupported fields and power controls stay hidden |
| AMD GPU temperature, clocks, power | AMD driver (`atiadlxx.dll` via LibreHardwareMonitor) | Usage/VRAM use Windows counters; other sensors stay hidden |
| NPU usage | Windows 11 + driver exposing `ComputeAccelerator` counters | NPU row hidden |
| Windows power mode | `powrprof.dll` `PowerSetActiveOverlayScheme` | Card hidden |
| PCIe ASPM | WMI 96 bit 9 or page 7 byte 16 bit 3; active Windows power plan via `powrprof.dll` | Row hidden; Auto maps Performance/Entertainment to 1 and Quiet/Power saving to 2, with Off (0) available |
| Airplane hotkey/OSD | WLAN detection via `wlanapi.dll`; DCHU 19 when WMI 122 bit 6 is present | Hotkey ignored and toggle disabled without a wireless adapter; firmware flag cleared only on capable platforms |
| HAGS | Windows 10 2004+ and WDDM 2.7 driver | Row hidden |
| Discrete GPU restart | Windows 10 2004+, administrator, Hybrid or Dynamic GPU mode, integrated GPU present, no display on dGPU, active GPU | Restart disabled with reason; closing GPU apps remains |
| Keyboard backlight / light bar | Clevo keyboard type and matching transport. Per-key RGB requires `048D:8910`; the light bar independently requires `048D:8911`. | Unknown keyboard types and missing HID collections expose no corresponding controls |
| Internal display mode | `QueryDisplayConfig` embedded target + `EnumDisplaySettingsEx` on an exclusive active source | Read-only values can come from the panel signal. Inactive targets may expose a labeled preferred mode, never a writable GDI source |
| Internal display details (EDID) | Read-only EDID under `Enum\DISPLAY\<id>\<instance>\Device Parameters` | Pill stays hidden when no panel identity is available; unavailable rows are omitted |
| Intel ME firmware | Intel ME WMI provider namespace `root\Intel_ME`, `ME_System.FWVersion` | Row hidden when the provider or value is absent |
| Blue-light filter | GDI gamma ramps on active display devices | Driver-neutral across Intel/AMD/NVIDIA; rejecting displays skipped |
| Brightness | `WmiMonitorBrightness` (WDDM display driver) | Control hidden |
| Fn hotkeys | ACPI bridge and DCHU. COC enumerates the event interface and checks registration before using it. | Falls back to `PowerBIOSServer_Out` notifications in `OutLog` when available |

All DCHU/ACPI/WMI/EC write features require a Clevo platform signature (`ACPI\CLV0001`/`CLV0002`,
PCI subsystem vendor `0x1558` or the Clevo `CLEVO_GET` WMI interface) in addition to each
feature's own capability bit. No Tongfang, Uniwill, TUXEDO or other ODM-only command IDs or
device paths are used.

DCHU AppSettings is a driver cache, not live EC telemetry. COC prefers capability package 8;
older firmware can use a valid page 7 cache as a compatibility hint. Page 1 selects the saved
power profile. Changing it checks the saved bytes at offsets 1 and 16 and sends `121/25`.
An accepted command is not a measurement. After resume, the cache alone cannot authorize
reapplying a changed power mode; it must match a command accepted in this session.

Buffer 13 byte 15 selects the keyboard type. Type 1 uses `0x27`/`0x3D` for brightness only;
on legacy `CLEVO_GET` platforms the same type uses `GetWhiteLedKB`/`SetWhiteLedKB` (0–5, or
0–2 when BIOS feature `0x7A` bit `0x4000` is clear; BIOS feature `0x52` supplies a keyboard
type fallback when package 13 has no type).
Legacy types 6/22/38 (one zone) and 2 (three zones) use command 103 with a Clevo WMI fallback
(`SetKBLED` 103 when only `CLEVO_GET` is available).
Types 7/23 require package 44 and use 4–6 zones. Per-key RGB and the light bar have separate
HID checks. On RGB keyboards, a cached enable byte of 0 or 1 **and** a valid H:M:S duration
of 5–43,200 seconds at linear offsets 548–551 are evidence of timer compatibility only.
There is no live timer getter for `121/24`. Lighting edits check affected cache fields and
attempt to restore their original bytes and replay prior commands on failure. Neither cache
read-back nor command acceptance verifies physical light output. Only Static permits manual light-bar
palette edits. Scan retains its separate protocol slot. Breathe is a firmware effect without a
color argument; its seven-color preview animates while the lighting page is visible and falls back
to a still frame when Windows animations are disabled. Previews never send periodic HID commands.

The Fn listener enables events with `0x46` after registration, including after resume. It keeps
the `OutLog` fallback until direct events are ready and limits retries on reconnection.

Charging protection prefers packages 30/31. With no package channel or two empty replies,
integer 119 can confirm the legacy enable flag and threshold pair for 118/5–6. Buffer 17
alone never authorizes a write. A malformed response or transport failure is not a reason to
switch protocols during a write. COC checks changes and recovery on the original channel.
If a previously disabled FlexiCharger reports off again but its original threshold pair cannot
be verified, COC reports switch-only recovery, not a full restore. Failure to save a local
preference does not undo a verified charge policy. Battery condition uses BatteryUtility
thresholds without running diagnostics or refresh cycles.

DCHU output uses one 4096-byte pinned buffer under the transport lock. Only the requested
settings bytes or validated packet are copied. Buffer 12 can be reused for less than 75 ms;
writes and suspend/resume invalidate it. Curve and charge verification reads are not cached.

COC checks fan slots separately from curve tables. Modern tables use package pairs 40/42
(read) and 41/43 (write). Classic tables use commands 13/14; only the two middle points and
the R2 slope are written. On legacy `CLEVO_GET` platforms fan count, MAXQ support, keyboard type
and the four-point curves come from `PackageReadEC` (13), live telemetry from `GetECLiveInfo`
(12), and curves are written with `PackageWriteEC` (14) using the Control Center 2.0 middle
points and all three slopes. Fan and power modes use `SystemControlFunction` (121) sub-commands
1 and 25; this transport has no C1 software scheduler or live fan-mode readback, so active
software control is disabled there. On older Clevo platforms with neither DCHU nor `CLEVO_GET`, COC
uses the signed PawnIO `LpcACPIEC` module under the shared `Global\Access_EC` mutex instead of the
obsolete NTPort driver. CPU/GPU temperatures come from EC registers 0x07/0xCD, fan counters from
0xD0..0xD3 and 0xE0/0xE1 and duties from 0xCE/0xCF; Auto and Max use EC command 0x99 with 100% duty
for Max. The fan count is the CPU fan plus one per detected discrete GPU, up to three channels.
Power modes, curves and GPU switching stay hidden because this platform has no DCHU or WMI
transport. An incomplete table preserves saved curves and blocks edits and
active control. It is not a software-only layout. With manual slots but no table protocol,
software curves run only under active control in Custom mode. Firmware table writes always
require live Custom mode on buffer 13 byte 14. Page 4 offset 5 alone cannot authorize control.
On DCHU platforms whose firmware declares WMI 96 bit 7, Cooling offers one-shot fan dust cleaning
(`121/41 = 1`, stop `0`). COC releases manual/software fan control first, stops the routine on demand
or after about 60 seconds, and restores the previous fan mode. The control stays hidden when the bit is
absent; legacy WMI/EC transports have no trigger.

On controllers that return a valid fan layout but consistently report zero for the mode,
an explicit Custom request can start a software curve via the independent manual channel.
The request must succeed, repeated packets must identify the same physical channels, and
both the selection and per-profile slot must match. Starting requires fresh temperatures
and matching duty feedback for every channel. No firmware table is written. A mode or
layout change, suspend, or loss of control invalidates the session. A saved active software
curve is resumed automatically on launch, after a reboot and on resume only when the
active-control preference, saved Custom mode, zero bitmap, matching selection and per-profile
slot, valid curves and absence of Noiseless/Turbo all still agree; it always sends a fresh
command and repeats the temperature and duty checks. The software offset is added once to the
target, capped at 100%.

Only a new profile without an existing fan selection initializes Auto, after consent and
capability checks. Updates and repairs do not select a mode or clear enhancements. During an
installer handoff, continuing active cooling additionally requires a pending, verified
recovery task for this installation and user. In every case the same hardware and power
profile, matching Custom slots, a fresh command and the usual per-channel temperature and
duty checks apply. No saved setting alone authorizes a takeover without matching hardware
state and feedback. A successful release and Auto request with a valid zero bitmap are
reported separately from live mode confirmation.

Max can fall back to a full-duty request. A partial transfer or persistent mismatch triggers
release; a complete transfer without a sample remains unverified. Duty and measured RPM
are separate readings. The tray does not display a saved mode as a verified current mode.

Active cooling requires a curve per controlled slot, fresh temperatures and a successful
first set of duty commands. A complete classic table can still omit a detected SYS fan: its
listed curves remain editable, but active control is unavailable. When all discrete adapters
are asleep or disabled, both GPU fan slots use CPU temperature. If any such adapter coexists
with an active or unknown one, or samples expire, COC stops the scheduler and attempts to
release manual control. A successful duty command is not RPM feedback. During an update
COC retains an override only with a verified recovery task. A successful later takeover,
including a manual one, publishes a live confirmation without opening Task Scheduler. The
recovery task verifies its own ticket before checking confirmation. The next verified
handoff clears the previous signal under the same mutex.

New settings start with templates. A missing or malformed saved channel is not a template:
automatic replay requires every slot in the current layout. Explicit recovery reads the
firmware table or, on a software-only layout, uses the built-in template for missing slots.
Recovery commits only local settings, leaving healthy slots and other modes intact.

On supported hardware, a missing or older capability signature triggers a compatibility pass.
A signature format change alone does not mean the board changed. The profile and hardware
identity are saved atomically. If saving fails, the previous profile stays in use and COC
retries migration on a later launch. Unconfirmed channels retain their previous settings. Edited
ten-point curves are archived by mode and physical slot before conversion to a global
four-point table. An unchanged projection restores the original curves without rounding.

No additional driver is installed for WMI/CIM, PDH counters, CoreAudio (NAudio), SetupAPI/CfgMgr32,
`powrprof` policies, D3DKMT, QueryDisplayConfig, Task Scheduler, HID lighting, the registry, the Service Control Manager API or the
inbox `pnputil` tool.

## Native compatibility

The installer minimum is Windows 10 1809 (build 17763) on x64. Availability of newer Windows
features and optional driver interfaces is checked separately.
Features that require a newer OS remain version-gated: HAGS and `pnputil /restart-device`
require Windows 10 2004 (build 19041). Optional interfaces degrade gracefully when absent:
NVML falls back to `nvidia-smi`, airplane control is disabled when no wireless adapter is present
or its COM service is unavailable, and the Windows power-mode overlay card hides when `powrprof`
lacks the export. Disk temperature prefers native NVMe SMART/health log pages and
falls back to WMI SMART classes.

## Windows requirements

| Capability | Minimum |
|---|---|
| Application runtime | Windows 10 1809 LTSC/Enterprise or Windows 11 23H2+ (x64); installer minimum build 17763 |
| Elevation | App, SetupHelper and Probe use `requireAdministrator`; non-elevated launches are refused |
| GPU Engine / Adapter Memory counters | Windows 10 1709+ |
| HAGS and `pnputil /restart-device` | Windows 10 2004 (build 19041) |
| `pnputil /add-driver` | Windows 10 1607+ |
| `pnputil /scan-devices` | Windows 10 2004+ (setup skips on older builds) |
| Windows power mode overlay | Builds whose `powrprof.dll` exports `PowerSetActiveOverlayScheme` |
| NPU usage | Windows 11 with ComputeAccelerator neural counters |
| P-state/EPP/core-unpark policies | Exposed by the active Windows power scheme |

## PawnIO and processor policies

PawnIO is a shared system driver. COC loads its own signed modules into separate device handles.
On supported CPUs the driver bound to the `ROOT\PawnIO` hardware ID takes precedence over an
uninstall entry. Setup compares normalized four-part versions, uses the full installer for a
missing or older driver, and checks device access. It never uninstalls the shared device or service.

Setup needs at least one present Clevo Insyde bridge, a Clevo `CLEVO_GET` WMI interface, or a Clevo
PCI subsystem signature (`0x1558`) with no bridge device present for legacy EC access. It checks only
the present bridges, and only CLV0002 needs `CCDCHUService`. A single bridge does not imply support
for every DCHU command. If a previously seen bridge disappears on unchanged hardware, COC preserves
the previous profile.

After verifying the current bindings, setup can retire strictly older matching ACPI and PawnIO
packages. It checks the original INF name, hardware ID, class, provider, service and catalog signer,
then rechecks the binding before requesting non-forced removal through SetupAPI. An uncertain
identity, pending restart or in-use package prevents removal. No Windows Update policy is changed.

- **Intel** — `IntelMSR` supplies temperature, package power, voltage and live RAPL limits;
  `IntelPCHThermal`/`IntelOOBMSM` supply PCH temperature; `SmbusI801` reads DDR5 SPD temperatures.
- **Legacy Clevo EC** — `LpcACPIEC` only permits port I/O on the ACPI EC data/status ports
  0x62/0x66 under the shared `Global\Access_EC` mutex; it replaces the obsolete NTPort/dpmemio
  drivers for older Clevo models without DCHU.
- **AMD family 17h–1Ah** — `AMDFamily17` is read-only: Tctl/Tdie, package energy/power and SVI2
  voltage via `ioctl_read_msr`/`ioctl_read_smn` only (SMN serialized by `Global\Access_PCI`). No SMU
  mailbox, PM-table or MSR writes are issued. Zen 4/5 models 0x61/0x44 commonly hide SVI2 voltage,
  so that sensor stays hidden. Per-core temperatures and RAPL envelope fields remain Intel-only.
- **Other CPUs** — no matching module; PawnIO is skipped and ACPI/EC/Windows fallbacks are used.

The active Windows plan supplies AC and battery values for EPP (`PERFEPP`) and maximum
frequency (`PROCFREQMAX`) by processor class. Both values and the setting range must be
readable to edit a class. Without a detected battery, these editors hide the DC inputs and
preserve the corresponding plan values. Windows processor-core records supply physical counts
and efficiency classes. A single class has a neutral processor label. Missing topology does
not turn logical processor counts into physical counts or disable the base EPP policy.
Each section validates all edited classes against their own ranges and steps before applying
the changes in one transaction. Unedited classes retain their values. EPP is a Windows
policy, not a direct HWP register value. A frequency cap requires a detected turbo ceiling for
that class; nominal frequency alone does not enable it. Where available, 0 means no plan limit.

If AC and battery ranges or core parking percentages differ, **Mixed** shows both readings
instead of selecting a preset. A dash on a switch indicates mixed or custom values. Its first
click selects On. Both switches change both power sources. Dynamic
processor state sets `PROCTHROTTLEMIN`/`PROCTHROTTLEMAX` to 5–100% or 100–100% in the active
plan. [Core parking](https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-core-parking-cpmincores)
uses `CPMINCORES` and, on heterogeneous processors with a readable class 1 policy,
`CPMINCORES1`. Each switch sets its class in all plans. The minimum unparked percentage of
logical processors per NUMA node is 100% for On and 0% for Off. Zero allows Windows to park
processors; it does not force them to park. Intermediate values remain valid. The switch
captures fresh indices on click, checks the active plan and each index before writing, and
verifies the result. Numeric EPP and frequency drafts retain their original baselines.

Only verified parking changes become per-class preferences. Setup records an installation
ID, not a fan command. After an update or repair, each user’s saved parking choices are
compared with the Windows plans on matching hardware and processor topology. Unchanged
indices are skipped. An ordinary startup or refresh does not enforce the preferences.

COC accepts PL1 ≤ PL2 in the software range 1–330 W. The PL1 time field accepts supported
integer seconds from 1 to 128. A blank time preserves the original four bytes. DCHU page 6 offsets 33, 37 and 41 hold saved values; offset 32 is the
saved flag. COC checks the original block before writing, then reads back the saved profile.
If only the local preference save fails, the verified DCHU change remains. Buffer 18 reports
platform values, not BIOS defaults. A placeholder never supplies a missing field or rollback
snapshot. Intel MSR `0x610` (PL1/PL2 and timing) and `0x601` (PL4)
are read-only register samples. None of these sources measures actual power consumption or
proves which limit the platform enforces.

## GPU and NPU notes

When the discrete adapter reports D3 sleep or is disabled, foreground and tray polling skip
vendor GPU queries and omit GPU temperatures and fan readings from the shared EC sample.
A tray sample does not replace the last full foreground snapshot. Windows PDH rate counters
need two samples. CPU frequency is an estimate based on processor performance and nominal
frequency; NPU sampling is independent of GPU sleep.

- **NVIDIA (GTX 10-series through RTX 50-series)** — telemetry reads `nvml.dll` directly from the driver
  locations and falls back to `nvidia-smi` (modern CSV, legacy CSV then `-q -d POWER`); power-limit queries use
  `nvidia-smi` because its CSV fields distinguish requested and enforced limits, while writes try the NVML setters first
  and fall back to `nvidia-smi -pl`. `N/A` fields stay hidden. LibreHardwareMonitor is queried in the
  background only for missing CPU/GPU/memory/motherboard/storage fields and never wakes a sleeping GPU.
  The GPU power-limit card is shown only when the driver reports a
  software-writable power-limit interface (NVML power management mode/limit query) and a writable range (`min < max`);
  it is hidden when the interface is unsupported, the range is unavailable or the GPU is asleep. App lists merge `nvidia-smi` with Windows GPU Engine counters;
  display attachment uses QueryDisplayConfig. `nvidia-smi.exe` is resolved from System32/NVSMI
  paths first; a PATH fallback requires a valid Authenticode signature and NVIDIA metadata.
  NVIDIA Dynamic Boost is managed by the GPU driver/firmware and is not exposed as a separate
  control. GPU management queries process details only for the selected adapter. NVML reports memory clocks at half the effective
  data rate; COC normalizes them using the maximum memory clock and bus width to the GPU-Z/HWiNFO
  chip-frequency convention (GDDR5 /4, GDDR5X/6 /8, GDDR6X/7 /16 of effective, HBM unchanged) and the
  Settings toggle switches between memory frequency and effective frequency.
- **AMD (integrated and discrete)** — Names are normalized (`Radeon(TM) RX`, `Radeon Pro`, `FirePro`
  are discrete; `Radeon Graphics` is integrated). Usage/VRAM use Windows counters filtered by adapter
  LUID; LibreHardwareMonitor/ADL adds temperature, clocks and power when exposed. AMD board power
  limits have no documented public API and stay hidden.
- **Intel (integrated and Arc discrete)** — Arc A/B adapters use the generic discrete management
  path; integrated graphics use Windows counters. LibreHardwareMonitor only fills missing fields.
- **NPU** — Intel AI Boost and AMD NPU drivers register under `ComputeAccelerator` (for example
  `PCI\VEN_1022&DEV_1502`/`17F0`); older Intel GNA devices use class `System` and are not NPUs. COC
  matches neural GPU Engine counters by adapter LUID/physical address and caches instances between
  polls. No vendor NPU SDK is needed.
