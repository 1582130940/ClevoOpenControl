# Platform and Dependencies

Clevo Open Control (COC) uses native Windows APIs wherever possible and falls back to OEM/vendor
interfaces only where Windows exposes no equivalent. Features are gated by probed hardware
capabilities; unavailable controls stay hidden, disabled or read-only.

## Process Model

COC runs as two processes: `ClevoOpenControl.exe` (WinUI UI, tray, OSD and Fn hotkey actions)
launches `coc-core-service.exe` (resident Rust core service) as a child process. The core service
owns the authenticated per-session named pipe (protocol v3, base64 tab-delimited UTF-8 lines plus
a dedicated event stream), settings persistence, runtime policy, serialized DCHU/PawnIO transports,
fan telemetry and scheduler, background tray telemetry, system events and the DCHU Fn hotkey
listener (legacy `CLEVO_GET` `CLEVO_EVENT` listening and `SetFanDuty` scheduling run in-process).
Safe mode and offline tests use the in-process fallback without starting the core service.

Closing to the tray releases the main window while both processes stay resident, applying
Efficiency mode, working-set trimming and paused full telemetry while hidden. Explicit exit shuts
down the core service unless fan control handoff is active; if the UI disconnects unexpectedly,
the core service exits after a five-minute idle timeout and releases firmware fan control on
suspend, session end or shutdown.

## Bundled Payloads

| Payload | License | Purpose |
|---|---|---|
| AcpiBridge (`ACPI\CLV0001`) | OEM Insyde/Clevo, unmodified | EC/DCHU bridge and Fn event device |
| AcpiBridge1 + `DCHUService.exe` (`ACPI\CLV0002`) | OEM Insyde/Clevo, unmodified | `CCDCHUService` driver package (its bundled DLL is for the service only) |
| `DCHU\InsydeDCHU.dll` | OEM Insyde, unmodified | App-private package-capable DCHU library (`SetDCHU_DataEx`) |
| PawnIO 2.2.0 + signed modules | LGPL-2.1-or-later | Intel MSR/PCH/SMBus telemetry, read-only AMD Zen CPU telemetry and legacy Clevo EC access |
| LibreHardwareMonitorLib 0.9.6 | MPL-2.0 | Background fallback sensors for missing CPU/GPU/memory/motherboard/storage fields |
| .NET 11 Runtime & Windows App SDK 2.7.2 | MIT | Self-contained runtime and WinUI 3 framework |
| `windows-sys` 0.101.0 | MIT / Apache-2.0 | Win32 bindings compiled into `coc_native.dll` and `coc-core-service.exe` |
| Source Han Sans 2.005R (`CN-VF` / `TW-VF`) | SIL OFL 1.1, unmodified | UI variable typefaces (`ClevoOpenControl.UI/Assets/Fonts`, license retained alongside) |

Vendor OEM binaries are not covered by this project's GPL-3.0-or-later license. GPU driver libraries
(`nvml.dll`, `nvapi64.dll`, `atiadlxx.dll`, `ControlLib.dll`) are loaded from installed drivers and
never bundled. PawnIO 2.2.0 is SHA-256 pinned in `scripts/fetch-deps.ps1`; bundled signed modules
are `IntelMSR.bin`, `IntelPCHThermal.bin`, `IntelOOBMSM.bin`, `SmbusI801.bin`, `AMDFamily17.bin`
and `LpcACPIEC.bin` (EC ports `0x62`/`0x66` only).

## Platform Backends

Hardware code under `ClevoOpenControl.Core/Services/Hardware/Platforms/` is separated by transport,
compatibility path and device backend. All EC/ACPI/WMI write features require a Clevo platform
signature (`ACPI\CLV0001`/`CLV0002`, `CLEVO_GET` WMI or PCI subsystem vendor `0x1558`) plus each
feature's own capability check; no model name unlocks controls and no non-Clevo ODM IDs are used.

| Transport | Platform Detection | Supported Scope | Notes |
|---|---|---|---|
| DCHU (modern) | `ACPI\CLV0001` or `ACPI\CLV0002` + `DCHU\InsydeDCHU.dll` | Full probed set: power modes, 10-point or classic 4-point fan curves, active software curves, anti-dust, PL1/PL2, GPU switch, charge limits, keyboard/light-bar lighting, Fn hotkeys | Prefers package 8 capabilities with cached page 7 fallback; falls back to integer fan channel (`0x63`/`0x64`/`0x68`/`0x69`) when package 12/13 are absent |
| Legacy `CLEVO_GET` WMI | Pre-DCHU `root\WMI` `CLEVO_GET` (`ACPI\PNP0C14\0_0`) | Power modes, fan telemetry/modes/manual duty, classic 4-point curves, touchpad/camera toggles, charge limits, Fn hotkeys (`CLEVO_EVENT`), legacy white/RGB lighting | No AcpiBridge/DCHU required; uses in-process software fan scheduling when only `SetFanDuty`/`SetFanAutoDuty` are present |
| Legacy Clevo EC | Older Clevo PCI subsystem `0x1558` without DCHU or `CLEVO_GET` | CPU/GPU temperatures, up to 3 fan channels, Auto/Max fan control via PawnIO `LpcACPIEC` under `Global\Access_EC` | Curves, power modes and GPU switching stay hidden |

Protocol packet layouts, command IDs and register offsets are documented in
[CC_REFERENCE.md](CC_REFERENCE.md). Key runtime invariants:

- **DCHU transport**: Serialized through a single 4096-byte scratch buffer; buffer 12 telemetry is
  shared for under 75 ms and invalidated before writes or power transitions.
- **Cooling & safety**: Firmware table writes require live Custom mode; incomplete tables preserve
  saved curves and block editing/active control. Active software curves require fresh temperatures
  and per-slot duty feedback, fall back to CPU temperature when all dGPUs are asleep/disabled, and
  release control to firmware on sensor expiry, suspend or exit. Updates retain manual fan control
  only with a verified recovery task.
- **Hardware migration**: Profile and capability identity are saved atomically; edited 10-point
  curves are archived when projecting to a classic 4-point controller and restored if returning.
  Missing reads never overwrite saved curves or thresholds.

## Feature Dependencies

| Feature | Dependency | Fallback When Missing |
|---|---|---|
| DCHU hardware controls | `ACPI\CLV0001`/`CLV0002`, `CCDCHUService` (CLV0002), `DCHU\InsydeDCHU.dll` | Controls hidden; Setup Helper repairs drivers |
| Legacy WMI / EC controls | `CLEVO_GET` WMI or PawnIO `LpcACPIEC` | Unsupported controls stay hidden; Setup Helper checks PawnIO only |
| Intel CPU/PCH/DDR5 sensors | PawnIO + `IntelMSR` / `IntelPCHThermal` / `IntelOOBMSM` / `SmbusI801` | CPU temp falls back to ACPI/EC; MSR domains hidden |
| AMD 17h–1Ah CPU sensors | PawnIO + `AMDFamily17` (read-only MSR/SMN) | CPU temp falls back to ACPI/EC; power/voltage hidden |
| NVIDIA telemetry & power limit | NVIDIA driver (`nvml.dll`, `nvidia-smi.exe`, `nvapi64.dll`) | Windows GPU counters remain; power card hidden |
| AMD GPU sensors | AMD driver (`atiadlxx.dll` via LibreHardwareMonitor) | Windows counters for usage/VRAM; other sensors hidden |
| NPU usage | Windows 11 + `ComputeAccelerator` driver counters | Row hidden |
| Windows power mode / ASPM | `powrprof.dll` overlay export / active power plan | Control hidden |
| HAGS / discrete GPU restart | Windows 10 2004+, WDDM 2.7 (restart also needs Hybrid/Dynamic mode and no display on dGPU) | Hidden or disabled with reason |
| Keyboard / light bar | Detected Clevo keyboard type; per-key requires HID `048D:8910`, light bar uses HID `048D:8911` or DCHU `103/0xF6` | Missing devices stay hidden |
| Internal display & EDID | `QueryDisplayConfig`, `EnumDisplaySettingsEx`, registry `Device Parameters` | Read-only or hidden when unavailable |
| Intel ME firmware | WMI `root\Intel_ME` `ME_System.FWVersion` | Row hidden |
| Airplane / Brightness / Blue-light | `wlanapi.dll` + DCHU 19 / `WmiMonitorBrightness` / GDI gamma ramps | Disabled or hidden cleanly |
| Fn hotkeys | ACPI bridge + DCHU (`0x46` wake) or `CLEVO_EVENT`/`GetEvent` | Falls back to `PowerBIOSServer_Out` in `OutLog` |

## Windows Requirements

Installer minimum is Windows 10 1809 (build 17763, x64). Newer OS features are version-gated and
degrade cleanly when absent.

| Capability | Minimum |
|---|---|
| Application & installer | Windows 10 1809+ or Windows 11 23H2+ (x64); `requireAdministrator` for App, SetupHelper and Probe |
| GPU Engine / Adapter Memory counters | Windows 10 1709+ |
| HAGS, `pnputil /restart-device`, `pnputil /scan-devices` | Windows 10 2004 (build 19041) |
| `pnputil /add-driver` | Windows 10 1607+ |
| NPU usage | Windows 11 with `ComputeAccelerator` neural counters |

No extra drivers are installed for WMI/CIM, PDH, CoreAudio, SetupAPI/CfgMgr32, `powrprof`,
D3DKMT, QueryDisplayConfig, Task Scheduler, HID, SCM or inbox `pnputil`.

## CPU, GPU and NPU Notes

- **PawnIO**: Shared system driver (`ROOT\PawnIO`); Setup installs or updates it only when missing
  or strictly older and never uninstalls the shared service. Setup can also remove verified, unused
  older AcpiBridge/PawnIO driver packages without modifying Windows Update policies.
- **Intel**: `IntelMSR` reads temperature, package/IA/GT/DRAM RAPL power, voltage and read-only
  MSR `0x610`/`0x601` limits; `IntelPCHThermal`/`IntelOOBMSM` read PCH; `SmbusI801` reads DDR5 SPD.
- **AMD 17h–1Ah**: `AMDFamily17` reads Tctl/Tdie, package power and SVI2 voltage via read-only
  MSR/SMN (`Global\Access_PCI`). No SMU mailbox, PM-table or MSR writes are performed. Zen 4/5
  models (`0x61`/`0x44`) typically omit SVI2 voltage.
- **Processor & power policies**: EPP (`PERFEPP`), frequency cap (`PROCFREQMAX`, gated on detected
  turbo ceiling), dynamic state (`PROCTHROTTLEMIN`/`MAX`) and core parking (`CPMINCORES`/`CPMINCORES1`)
  are applied through Windows power plans—never direct MSR writes. PL1/PL2 accepts 1–330 W
  (PL1 ≤ PL2) and PL1 time 1–128 s via DCHU page 6; buffer 18 and MSR `0x610`/`0x601` are read-only
  references.
- **NVIDIA (GTX 10–RTX 50)**: Telemetry uses `nvml.dll` with `nvidia-smi` fallback; power-limit
  queries use `nvidia-smi` (distinguishing requested vs. enforced limits) while writes try NVML
  first. `nvidia-smi.exe` is resolved from System32/NVSMI first (PATH fallback requires Authenticode
  verification). Memory clocks are normalized from NVML's half-data-rate value to chip/effective
  frequencies. Sleeping (D3) or disabled dGPUs are never woken for polling or startup probes.
- **AMD / Intel GPUs**: Usage and VRAM use LUID-filtered Windows counters; LibreHardwareMonitor
  fills missing temperature/clock/power fields in the background. AMD board power limits have no
  public API and stay hidden.
- **NPU**: Matches neural GPU Engine counters by LUID for `ComputeAccelerator` devices (Intel AI
  Boost, AMD NPU); legacy Intel GNA (`System` class) is excluded.
