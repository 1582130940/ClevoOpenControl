<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control Logo">

  # Clevo Open Control

  [![Latest Release](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&logoColor=white&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![Release Date](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?logo=github&label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![Downloads](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![License](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&logoColor=white&label=license)](LICENSE)
  <br>
  [![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![Target](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![Architecture](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  English | [简体中文](README.zh-Hans.md) | [繁體中文](README.zh-Hant.md)
</div>

> [!IMPORTANT]
> Clevo Open Control (COC) is an independent community project. It is **not affiliated with, endorsed by, sponsored by, or
> associated with Clevo, Insyde, Intel, NVIDIA, or any notebook OEM**. All product names, trademarks, drivers and binary
> payloads belong to their respective owners. Use at your own risk.

Clevo Open Control is an open-source control panel for Clevo laptops, built with .NET 11 and WinUI 3 (Windows App SDK 2.7.2). It drives the same
EC, ACPI and DCHU interfaces as the original Control Center. Depending on the capabilities detected, unavailable
controls are hidden, disabled or read-only.

## Screenshots

These previews use simulated devices and readings from Safe mode. Available controls vary by model. Except for the
language-specific tray and OSD previews, these screenshots are shared and shown in Simplified Chinese.

| Dashboard | Cooling |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="Dashboard" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="Cooling" /> |
| **Performance** | **Lighting** |
| <img src="docs/screenshots/power.png" width="100%" alt="Performance" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="Lighting" /> |
| **Temperature** | **Misc** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="Temperature" /> | <img src="docs/screenshots/misc.png" width="100%" alt="Misc" /> |
| **Battery** | **Settings** |
| <img src="docs/screenshots/battery.png" width="100%" alt="Battery" /> | <img src="docs/screenshots/settings.png" width="100%" alt="Settings" /> |
| **Light theme** | **Tray menu · OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="Light theme" /> | <img src="docs/screenshots/tray-en.png" width="48%" alt="Tray menu" /> <img src="docs/screenshots/osd-en.png" width="48%" alt="OSD" /> |

## Table of Contents

- [Screenshots](#screenshots)
- [Installation](#installation)
- [Features](#features)
- [Usage notes](#usage-notes)
- [Compatibility](#compatibility)
- [Download](#download)
- [Build](#build)
- [Translations](#translations)
- [Credits](#credits)
- [Third-party components and binaries](#third-party-components-and-binaries)
- [Logs and cleanup](#logs-and-cleanup)
- [Cautions](#cautions)
- [Donation](#donation)
- [License](#license)

## Installation

> [!WARNING]
> **Uninstall the original Clevo Control Center and Fn hotkeys and OSD before installing COC.** They share the same
> EC, ACPI and DCHU interfaces and must not run together. The original uninstaller may remove AcpiBridge or DCHU
> components; COC checks for missing components during installation and repairs them.

1. Uninstall **Control Center** with its UWP components and **Fn hotkeys and OSD** (package
   `CLEVOCO.FnhotkeysandOSD`) from Windows Settings → Apps. COC takes over both the hardware controls and the Fn
   hotkey functions. Restart Windows when prompted; BIOS and `ClevoXxx` firmware utilities can stay installed.
2. Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest)
   and run it. Setup requires `ACPI\CLV0001` or `ACPI\CLV0002`; pre-DCHU AMI/Insyde models may instead expose
   the legacy `CLEVO_GET` WMI interface (`ACPI\PNP0C14\0_0`), and older Clevo models without those interfaces are
   recognized by the Clevo PCI subsystem vendor ID (`0x1558`) when no bridge device exists. If none is detected or
   device enumeration fails, setup stops and rolls back the copied files. The installer includes the
   self-contained .NET 11 runtime, so no separate .NET installation is required. For unattended
   installation, run the installer with `/quiet` or `/silent` from an elevated prompt.
3. Setup installs a missing driver or updates an older one for each detected bridge. It skips healthy bindings
   at the same or a higher version. Only AcpiBridge1 (`ACPI\CLV0002`) requires `CCDCHUService`.
   The service uses the original driver package; COC and Probe use their own
   `DCHU\InsydeDCHU.dll` with `SetDCHU_DataEx`. On legacy `CLEVO_GET` and older legacy EC platforms setup skips
   AcpiBridge and DCHU steps and only checks PawnIO.
   Intel and AMD family 17h–1Ah systems use a shared PawnIO driver. Setup runs the full `PawnIO_setup.exe`
   only for a missing or confirmed older driver. An accessible device without a reliable version record is reused.
   COC loads its own signed modules from `PawnIO\`. Other CPUs use ACPI, EC or Windows fallbacks.
   Restart Windows if prompted, then check the driver status again.
4. On first launch a notice explains the risks of direct ACPI, EC and hardware writes. Confirm it to enter the app.
   If COC cannot save the first-run confirmation, it shows an error and exits before hardware initialization.
   Startup checks the ACPI bridge devices and model identity and warns when the hardware has changed or an ACPI device
   has disappeared. If any component is still missing, the Dashboard shows a warning and **Settings → Drivers**
   offers the setup helper to repair it.

## Features

- **Dashboard** — CPU, GPU, mainboard, battery, memory and disk telemetry together with power modes, the default fan
  rule, Windows power mode, GPU switching, internal-display model and display modes, Fn and Win locks,
  Caps/Num/Scroll status, and display and audio controls. Unsupported items are hidden automatically; when no
  wireless adapter is present, the airplane hotkey and toggle are disabled. VRAM clock can be shown as the memory
  frequency or effective data rate. The tray menu and UI share the detected power modes. The Dashboard warns when
  Control Center processes are still running or COC cannot verify the scan.
- **Responsive layout** — every page uses the same card layout. Cards keep their natural height, and wider or
  maximized windows gain extra columns instead of stretching single cards. The Dashboard stays compact at the default
  width and moves GPU switching into the upper row when maximized.
- **Temperature** — CPU package, max-core and readable per-core temperatures plus PCH temperature, GPU core, hotspot
  and VRAM temperatures when reported, memory module temperatures on Intel SMBus systems, and one or two NVMe
  temperatures; unavailable cards and GPU rows are hidden and unreadable sensors show N/A. Core columns adjust to the card width and the package value
  aligns with the value column. The PCH card shows the board model as reported by firmware, including nonempty OEM placeholders.
  The trend chart switches between 15 minutes, 1 hour and 3 hours.
- **GPU activity** — the GPU switch card shows GPU activity in every graphics mode and opens a GPU management
  dialog. It lists apps using each present GPU (integrated or discrete) from Windows GPU Engine counters plus
  NVIDIA's process list when available, and can close them; in Hybrid or Dynamic mode the discrete GPU device can
  also be briefly restarted so Windows moves clients to the integrated GPU and the discrete GPU can power down.
  System shell processes are left alone and the device is never left disabled. Power state detection and management
  cover NVIDIA, AMD and Intel adapters; restarting requires Windows 10 2004 or later, administrator rights, Hybrid
  or Dynamic mode and no display attached to the discrete GPU. The process list refreshes on demand or automatically
  every 8 seconds (off by default).
- **Cooling** — in Custom mode, select a detected fan to edit its curve or import and export JSON. Ten-point curves
  are stored per fan and power mode. Classic four-point curves are global; only the two middle points are editable.
  Their duty range is 0–100%, but active control never requests less than 20%. On machines with manual control but
  no writable table, software curves run only with active control in Custom mode. An incomplete table is different:
  COC keeps saved curves and blocks editing and active control until it can read the table. Fan offset, Turbo,
  Noiseless and one-shot dust cleaning depend on firmware support; dust cleaning runs for about 60 seconds and
  restores the previous fan mode. If Max or MAX-Q cannot be confirmed, COC can request full duty via `0xC1`.
  Selecting a fan mode sends the request immediately. If a mode is shown only as saved, select it again to retry.
  Turning on active control or fan offset switches to **Custom**. The active control switch shows whether the
  scheduler is running. Where the firmware consistently returns a zero mode bitmap, active control can
  run a software curve instead of writing the firmware table. **Software curve running** appears only after
  duty feedback matches on every controlled fan. After launch, reboot or resume, the saved active software curve
  resumes automatically when the Custom profile and controller state still agree. The curve is followed by RPM
  and duty for up to four fans, then the controls.
  A successful command is not a measured RPM. If release fails, check the fans and retry Auto in Cooling.
  If a saved channel is missing or invalid, select **Recover from firmware** in Cooling. Software-only devices
  offer **Use built-in curves** instead. Confirming repairs only the listed local entries; it does not write a
  fan table or start active control. Review the curves before applying them.
- **Performance** — live power appears above **Current power limits** with available CPU package, IA, GT, DRAM, GPU
  and 12VHPWR tiles, four per row; the total uses CPU package + GPU. Compare three sources: DCHU AppSettings page 6 caches PL1, PL2 and PL1 time.
  Buffer 18 reports platform values, not BIOS defaults. On supported Intel CPUs, MSR `0x610` and `0x601` show
  register limits. Verifying the saved profile does not confirm a register change or actual power draw. COC accepts
  1–330 W with PL1 ≤ PL2. Enter a supported PL1 time in seconds (for example, `96`) or leave it blank to keep
  the saved time. Hover over the input for accepted values. Gray hints are not saved. PL2 time and the PL4
  peak limit in watts are read-only. The GPU power-limit card shows the active current limit, the maximum
  writable limit and the default limit; the NVIDIA software request appears only when it differs from the current
  limit. It is hidden when the driver does not expose a software-writable power-limit interface or range.
  Windows settings include HAGS, processor state range, EPP, maximum frequency, core parking and PCIe ASPM
  where available.
- **Telemetry sources** — CPU frequency is estimated from Windows PDH counters. Missing samples are not zero.
  On Intel CPUs, CPU temperature, package power, voltage and live limits come from the signed
  PawnIO `IntelMSR` module, including RAPL package/IA/GT/DRAM energy counters; PCH temperature uses `IntelPCHThermal`
  with `IntelOOBMSM` PMT as fallback; DDR5 memory
  temperature reads SPD5118 through PawnIO `SmbusI801`. On AMD family 17h–1Ah CPUs, the signed PawnIO `AMDFamily17`
  module is used read-only for Tctl/Tdie temperature, package power and SVI2 voltage; no SMU/PM-table writes are
  performed. Other CPUs and unavailable AMD sensors fall back to ACPI thermal zones or the EC telemetry package and
  unsupported readings stay hidden. Disk temperature prefers native NVMe SMART, including its second sensor when
  reported. GPU telemetry reads the NVIDIA driver's
  `nvml.dll` directly and falls back to `nvidia-smi` with older-driver field fallbacks, and all vendors fall back to
  Windows GPU counters filtered by adapter LUID. LibreHardwareMonitor is queried in the background only for missing
  CPU, GPU, memory, motherboard and storage fields. NPU usage is read from the Windows neural GPU Engine
  counter for Intel AI Boost or AMD NPU devices when the installed driver exposes it; otherwise the row is hidden.
  When a hybrid GPU is in D3 sleep or disabled it is not woken for polling or startup probing, and the Dashboard marks
  the state. Its name is kept from PnP and deferred NVIDIA capabilities are confirmed when it wakes. NVIDIA VRAM
  clocks are normalized from the driver's half-data-rate value using the maximum memory clock and bus width, matching
  HWiNFO-style chip frequency and effective data rate. The sampling interval is 1, 2, 3 or 5 seconds, default 2 s.
- **Lighting** — white backlights offer brightness only (0–2 or 0–5). Legacy single- and three-zone RGB keyboards
  use DCHU command 103 with a `CLEVO_GET` WMI fallback. Modern four- to six-zone keyboards use package 44.
  Per-key RGB and the light bar each require a matching HID device and can be reset separately. The RGB idle timer
  appears only with a valid cached switch and duration. This indicates compatibility, not a live timer reading.
  Per-key effects include Blink, Key ripple and FadeInOut. Previews use a flat keycap and segment style and animate
  dynamic effects while the lighting page is visible in an active window; static effects, lighting sleep and Windows
  reduced-motion settings show a still frame. Previews never send HID commands. The inline color picker provides a color field, hue strip, 16-color palette
  and R/G/B/HEX inputs. It stays visible but disabled when the effect does not support color editing.
  Switching back to Custom restores the previous color. Per-key row
  fill/clear, fill-all-zone color, four light-bar presets, per-effect light-bar color memory and immediate Turn off /
  Restore last are included. A summary below each preview shows the current effect, brightness, speed and color or
  zone count.
  The light bar palette stays visible. Only Static accepts manual color changes. The Breathe preview animates the
  seven-color pulse while visible and pauses when the window is inactive or lighting is asleep; it never sends
  periodic HID commands.
- **Misc** — the Misc page gathers secondary device information in one place and replaces the original Fn
  hotkeys and OSD app. Supports Fn lock, Win lock, Fn/Win swap and Caps/Num/Scroll status. Its single panel
  combines the firmware readout (EC version and Fn-lock state) with the current device's firmware-defined Fn
  shortcut list; Fn keys cannot be remapped. Power mode, fan mode, touchpad, camera, Fn lock and keyboard
  backlight use the app OSD, while brightness, volume, mute and airplane mode use the native Windows OSD.
- **Display and audio** — blue-light filter off by default, brightness, volume and mute controls. OSD opacity ranges
  from 0% to 100% with a 50% default; duration ranges from 1 to 5 seconds with a 2-second default. The OSD follows the
  active display work area and repositions after resolution or DPI changes. Every prompt has a centered icon badge.
- **Battery** — battery gauge, capacity details, battery health percentage (values above 100% are preserved), condition classification
  (Healthy, Deteriorated or Replace from Control Center BatteryUtility thresholds), wear, cycle count, manufacture
  date, manufacturer, device name, serial number, unique ID and chemistry when reported by the battery firmware, charge
  and discharge power, voltage and trends. Charging protection uses FlexiCharger 30/31 or verified legacy 119/118.
  Thresholds from buffer 17 alone are read-only. COC checks changes and recovery on the original channel. If it
  confirms only that FlexiCharger is back off, the original thresholds remain unverified. Refresh to check them.
- **Memory and NPU** — memory slot usage, type and speed, and NPU usage when a supported compute accelerator is
  detected and readable.
- **System information** — click the model badge in the title bar for BIOS, EC/ME firmware, serial number, UUID,
  mainboard and ACPI bridge information; click the display model pill for EDID details such as model, size,
  manufacture date, resolution, pixel density, gamma, DPMS and input. The Windows edition follows the interface language.
- **Settings** — choose one of three languages, a theme, the sampling interval, VRAM clock display, efficiency mode and OSD options.
  Configure startup, minimize to tray on close, the tray status tooltip and the auto-start task. Control Center shielding,
  settings import and cleanup are separate actions. The driver and dependency card shows component status;
  **Open driver folder** opens the bundled `drivers` directory, not the Windows driver store.
  Update checks run every 24 hours by default and show a non-modal banner and tray notice. You can change the
  interval or turn off automatic checks without disabling **Check now** or **Open release page**. You can also
  set log retention and open the log folder.
- **About** — app information, version, FAQ, repository, Issues, sponsor and changelog links, a developer card
  with GitHub avatar and profile refreshed daily, and open-source links. The sponsor button opens a scannable QR dialog.
- **Setup helper** — localized interface for component checks, driver installation and repair.
- **Tray menu** — Right-click the tray icon to switch power modes, show the window or exit. Use ↑/↓ or Home/End to
  move, Enter or Space to activate, and Esc to close. No check mark appears if the mode cannot be read.
- **Background operation** — hiding the window pauses full telemetry. The tray tooltip uses a smaller sensor set.
  Efficiency mode (on by default) lowers priority, enables EcoQoS and trims idle memory without a blocking GC only
  while hidden or minimized; a visible window and active cooling keep normal scheduling. No telemetry is uploaded.
  Update checks and the About page use public GitHub metadata.

## Usage notes

- **Start with Windows** — each install or upgrade applies the final checkbox choice once. You can change it later
  in Settings. COC checks ownership of the elevated logon task and reports failures.
- **Saving settings** — if saving fails, COC keeps the previous profile. Check free space and write permissions.
  If a change was applied but the preference was not saved, check the current device setting before retrying.
- **Active cooling** — every controlled slot needs its own curve. If a classic table omits a detected SYS fan,
  the table remains editable but active control is unavailable. When all discrete GPUs are asleep or disabled,
  GPU fans use CPU temperature. If any such GPU coexists with an active GPU or one of unknown status, or if
  temperature samples expire, COC stops active control and tries to return control to firmware.
- **Updates and resume** — COC retains manual fan control across an update only after verifying a recovery task.
  If startup fails, the task tries to release control unless a later takeover succeeds, including a manual one.
  Only a fresh profile without an existing fan selection initializes **Automatic**. An upgrade or repair keeps
  your fan selections and curves. An active software curve resumes automatically on launch, reboot and resume
  after the hardware and profile checks. On resume COC checks the live fan mode or resumes that software curve.
  The cached power profile alone cannot trigger a power-mode change.
- **Dashboard and telemetry** — only supported and readable metrics are shown; hidden rows take no space. When a
  hybrid GPU is in D3 sleep it is not woken to read sensors, and the GPU card shows "D3 sleep" until the system or an
  app wakes it normally. GPU switching requires a restart and asks for confirmation first. The internal-display card
  retains any verified model, resolution and refresh rate when the controls are disabled. If Windows reports only
  a preferred mode, COC labels it as such rather than treating it as a live reading. Closing
  the window hides to the tray by default, which can be changed in Settings; restoring it keeps the previous
  normal or maximized state.
- **Processor policies** — use the sliders or numeric inputs for each core class to set EPP and maximum frequency
  separately on AC and battery in the active Windows plan. Lower EPP favors performance. Where offered, 0 MHz means
  no plan limit. **Apply** saves only the edited core classes in that section. Each class keeps its own values,
  limits and step. No MSRs are written. If no battery is detected, these editors preserve the hidden battery values.
  A single core class appears as **Processor**. Physical core counts come from Windows. The maximum shown is
  a detected turbo ceiling, not a live clock. If the ceiling is unknown, the frequency editor for that class
  is hidden; EPP can still be available.
  If dynamic processor state or core unparking differs by power source, **Mixed** shows both values.
  A dash means mixed or custom settings. The first click selects On. Dynamic state sets the active plan to
  5–100% or 100–100% on both power sources. **Unpark CPU cores** changes both sources in all plans for the
  selected class. On keeps 100% of logical processors unparked. Off sets the minimum to 0%, letting Windows
  park processors as needed. On supported hybrid CPUs the two classes have independent switches. Existing
  intermediate percentages are preserved until you change them. COC remembers each verified switch choice
  separately. On the same hardware, the first eligible startup after an update or repair restores changed
  values for those classes only. Ordinary launches and page refreshes do not override Windows settings.
- **Lighting and battery** — the color picker and configuration summary update immediately; Turn off remembers the
  last lit state for Restore. At zero brightness, **Turn off** is disabled separately for the keyboard and light bar.
  If a lighting edit fails, COC tries to restore the affected cache fields and replay
  previous commands. Check the lights themselves: a matching cache does not confirm the physical effect. The blue-light filter
  uses display gamma ramps and is reapplied after display changes, resolution or refresh-rate changes, and system
  resume. Missing battery readings are shown as unavailable, not zero. Design capacity is independent of the full
  charge reading. A cycle count or battery age can establish a replacement warning even without a health percentage.
- **Trends** — hovering shows time, series names and values. Drag on the chart to zoom to a selected range; use
  **Reset zoom** or double-click to return to the full range. History is stored locally for the selected range,
  expired samples are removed automatically, and uninstall deletes it with user data; nothing is uploaded. After a
  restart, minimize or resume from sleep, a sampling gap leaves only the latest continuous curve.
- **Hardware changes** — COC adapts settings only for confirmed capabilities. On a classic four-point controller it
  keeps a copy of edited ten-point curves for each power mode. Returning to a ten-point controller restores those
  curves. Edits to the four-point projection update the mode it came from. A missing reading does not erase the
  previous thresholds or table. The adapted settings and hardware identity are saved together.
- **Drivers and uninstall** — the Dashboard and Settings report missing components for detected hardware.
  Run Setup Helper again after a required restart. It keeps the verified current driver and asks Windows to
  remove only older matching packages that are not in use. This does not block future Windows Update downloads.
  Never run Control Center or Fn hotkeys and OSD alongside COC.

## Compatibility

Clevo Open Control requires administrator privileges: the app, setup helper and probe tool use a `requireAdministrator`
manifest and refuse to run with a filtered token. Setup requires at least one Clevo Insyde bridge
(`ACPI\CLV0001` or `ACPI\CLV0002`), the legacy `CLEVO_GET` WMI interface on pre-DCHU
AMI/Insyde models, or a Clevo PCI subsystem signature (`0x1558`) on older models without either interface.
A matching ID does not guarantee that every feature works.
Capability probing gates each feature by CPU vendor, GPU vendor, firmware flags and OS
policies, so Intel-only sensors, NVIDIA-only power controls and unavailable processor settings are hidden instead
of failing. Flexikey macros and overclocking are not implemented.

Legacy `CLEVO_GET` WMI platforms support power modes, fan telemetry, modes and four-point curves
plus legacy keyboard lighting. Older models without DCHU or `CLEVO_GET` use signed PawnIO
`LpcACPIEC` for CPU/GPU temperatures, fan telemetry (up to three fans) and Auto/Max control.
DCHU-only features stay hidden on both legacy transports.

> [!NOTE]
> 0.0.7.x legacy support is based on protocol references and offline tests only and has not been
> verified on physical older Clevo hardware. Report model, firmware behavior and logs if issues occur.

Some features depend on installed drivers and the Windows build: Intel telemetry and AMD family 17h–1Ah CPU telemetry
need the bundled PawnIO driver; NVIDIA telemetry uses the driver's `nvml.dll` with `nvidia-smi` fallback, and power limits are probed and set through `nvml.dll` with `nvidia-smi` queries and fallback; AMD GPU
sensors depend on the AMD display driver; NPU usage needs Windows 11 and an NPU driver exposing ComputeAccelerator
counters; HAGS and GPU device restart need Windows 10 2004 or later. The blue-light filter uses standard Windows GDI
gamma ramps and is vendor-neutral across Intel, AMD and NVIDIA adapters. Bundled payload licensing, driver fallbacks
and per-vendor notes are in [docs/PLATFORM.md](docs/PLATFORM.md).

## Download

[![Download](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**Always use the latest release.** Older versions may miss hardware-gating fixes, driver compatibility updates and
security fixes, and are not supported. COC checks GitHub Releases automatically by default (every 24 hours); you can
change the interval or check manually in **Settings → Updates**. The About page also has a manual check and opens the
release page.

Download the latest installer from GitHub Releases. Uninstall the original Control Center and Fn hotkeys and OSD
first, then run the installer. Setup includes the self-contained .NET 11 runtime, verifies the Clevo Insyde ACPI
bridge hardware before installing drivers, then launches the setup helper for component checks and driver repair.
Settings, trend history and logs
are kept under `%LOCALAPPDATA%\ClevoOpenControl` for installed builds, while local build runs keep them beside the
executable; in-place updates preserve installed data and remove obsolete program files, while uninstall
removes installed files, installation markers and the LocalAppData data.

## Build

Build tools are portable and live under `.tools\`; nothing is installed system-wide. Driver payloads are already
included in `drivers\`.

```text
ClevoOpenControl.slnx         solution
ClevoOpenControl.Core\        models, hardware protocols, telemetry and OS services
ClevoOpenControl.UI\          shared styles, controls, OSD, tray and composition services
ClevoOpenControl.Views\       feature pages and dialogs
ClevoOpenControl\             application entry and main window
ClevoOpenControl.SetupHelper\ localized setup helper
ClevoOpenControl.Probe\       read-only capability and telemetry probe (requires administrator)
ClevoOpenControl.Tests\       offline regression executable (not installed)
native\                       Rust workspace for portable logic and Win32 system helpers (coc_native.dll)
drivers\                      PawnIO, AcpiBridge packages and DCHU files
installer\                    FluentSetup project
scripts\                      environment and build scripts
```

From the repository root, run:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

This downloads the portable .NET 11 SDK, Rust toolchain, GNU binutils and FluentSetup CLI into `.tools\`, fetches the
locked Rust crates into the portable cargo cache, builds the native core, app and generates the installer. With the
toolchain already available, rebuild the installer with:

```powershell
.\scripts\build.ps1 -Installer
```

Run the offline checks, without starting the app:

```powershell
.\.tools\dotnet\dotnet.exe build ClevoOpenControl.slnx -c Release
.\.tools\dotnet\dotnet.exe .\ClevoOpenControl.Tests\bin\Release\net11.0-windows\ClevoOpenControl.Tests.dll
```

To preview the UI locally, use the `publish\app` output from `scripts\build.ps1` (a solution build alone does not publish it):

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Safe mode uses simulated devices and a temporary in-memory profile. It does not load the normal profile or DCHU.
For the command above, logs go to `publish\app\data\preview\logs`; installed copies use
`%LOCALAPPDATA%\ClevoOpenControl\preview\logs`. Safe mode still requires administrator privileges.
Use Windows 10 1809+ (LTSC/Enterprise) or Windows 11 23H2+ (x64) with Windows PowerShell 5.1 or PowerShell 7.

## Translations

The interface and setup helper share the language files in `ClevoOpenControl/Assets/Lang/`, declared by `languages.json`.
See [docs/TRANSLATION.md](docs/TRANSLATION.md) for the resource format, localization interface and steps to add a
language. README translations: [English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md).

## Credits

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI structure, card
  layout, navigation and status-dot styling reference.
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — per-key 120-LED matrix layout and
  protocol reference.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — legacy DCHU command 103 protocol
  and keyboard type identification reference.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15-color effects, fan offset
  and turbo flag reference.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/0xC1 duty protocol and fan control
  safety research reference.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI and WMI interface reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — wake-free GPU D3 detection, sampling interval
  and EcoQoS ideas.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — core unparking, HAGS toggle and blue-light filter
  reapplication ideas.
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — fallback sensors for CPU,
  GPU, memory, motherboard and storage readings.
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — official monochrome Regular outlines
  and fills for the single `VectorIcon` renderer used by the sidebar, tray, title bar, cards, OSD and Setup Helper;
  color SVG assets render through Microsoft's `SvgImageSource`.
- **[Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — application UI variable typefaces
  (2.005R, China and Taiwan subsets), bundled unmodified under the SIL Open Font License 1.1
  (© 2014–2025 Adobe).
- **[THRM](https://github.com/TIANLI0/THRM)** — trend chart interaction and history persistence reference.

The complete upstream review list, attribution timeline, Control Center 3.0 reference and Rust migration plan are in [docs/UPSTREAMS.md](docs/UPSTREAMS.md), [docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) and [docs/RUST_PLAN.md](docs/RUST_PLAN.md).

## Third-party components and binaries

Full license texts are in [NOTICE.md](NOTICE.md).

| Component | Version | License | Use |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | Runtime and build toolchain |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | Native core build toolchain |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Portable assembler and dlltool for the Rust GNU target |
| [windows-rs (windows-sys)](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | Win32 process and system bindings in the native core |
| [Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 controls, windows and theming |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | Volume and mute control |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | Auto-start task |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI queries and fallback |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | Installer builder |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel MSR/PCH/SMBus, read-only AMD family 17h–1Ah and legacy Clevo EC telemetry |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | Fallback CPU/GPU/memory/motherboard/storage sensors |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | Retained line icons (GPU, fan and wind) |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | Monochrome icon outlines and fills in the unified `VectorIcon` table |
| [Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | Application UI variable typefaces (CN and TW subsets; bundled unmodified) |
| AcpiBridge, AcpiBridge1 and DCHU packages | 1.0.0.9 / 7.0.67.0 | OEM | ACPI bridge and DCHU components |

`drivers\AcpiBridge*`, `drivers\DCHU\InsydeDCHU.dll` and `drivers\PawnIO_setup.exe` are unmodified vendor or
upstream binaries. Their copyright remains with their respective owners and they are not covered by this project's
GPL license. No ownership is claimed over any vendor binary, driver, firmware or trademark. LibreHardwareMonitor
loads vendor libraries supplied by the installed GPU driver (`nvapi64.dll`/`nvml.dll`, `atiadlxx.dll`,
`ControlLib.dll`) and does not bundle them. See [docs/PLATFORM.md](docs/PLATFORM.md).

## Logs and cleanup

Installed builds store settings, trend history and logs under `%LOCALAPPDATA%\ClevoOpenControl` (`settings.json`,
`trend-history.bin`, `logs\app.log` and `logs\setup-helper.log`). Local source or build-output runs are not installed
copies: they keep `data\` and `logs\` beside the executable so test logs never mix with installed logs. The log
records the startup context plus failures and incomplete or partial operations; routine successful actions stay
silent. Identical messages are suppressed for five minutes, logs rotate at a size limit with one backup, and entries
older than the configured retention period are removed; the default is 3 days. **Open log folder** in Settings opens
the active log folder.

**Settings → Export diagnostic package** saves a local ZIP with `report.txt`, `capabilities.json`, `telemetry.json`,
`settings.json` and available logs. Review identifiers such as serial numbers and paths before sharing. Safe mode
exports only the first three files, using simulated hardware and telemetry, without a settings file or logs.

**Control Center shield** checks executable paths against registered installations or Windows packages, not just
process or task names. It stops verified processes and temporarily disables their startup entries. Turning it off
restores only entries COC backed up and can still verify, without overwriting replacements or relaunching processes.
COC retries outstanding restores at normal startup with the shield off and attempts restoration before uninstall.

**Import CC settings** copies supported settings into COC after confirmation. It does not uninstall anything.
**Clean up CC** is independent. If you need old settings, import them first. Confirming cleanup can uninstall
verified Control Center and Fn hotkey components for all users and permanently remove their associated data.
If no installation is registered, COC only removes broken shortcuts to verified, absent Control Center
packages. Uncertain matches, startup backups and settings are retained in that case. COC preserves
`CCDCHUService` and the driver store. Restarting Windows requires a separate confirmation.

## Cautions

- EC and ACPI firmware writes, GPU controls and driver changes can destabilize a laptop. Use only features on
  hardware you own; fan curves, fan offset, power limits, GPU power limits, GPU switching, charging thresholds and
  driver updates are applied at your own risk.
- Uninstall the original Control Center and Fn hotkeys and OSD before installing COC and never run them alongside it.
- Uninstalling the original Control Center may remove AcpiBridge or DCHU driver components. The setup helper checks
  the app-private DCHU file and repairs the drivers on first install, on every update and on demand.
- GPU switching, driver setup and cleanup may require a restart; confirmation is requested first.
- Closing apps in GPU management and briefly restarting the GPU device can close apps using that GPU; save your work
  first. Restarting the device is only offered for a discrete GPU in Hybrid or Dynamic mode with no display attached.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

Bug reports and hardware capability information are welcome via GitHub Issues.

## License

Clevo Open Control is licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and
[NOTICE.md](NOTICE.md). Bundled third-party binaries remain under their respective licenses.
