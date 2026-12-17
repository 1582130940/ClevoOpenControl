<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control Logo">

  # Clevo Open Control

  [![Latest Release](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&logoColor=white&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![Release Date](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?logo=github&logoColor=white&label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![Downloads](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![License](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&logoColor=white&label=license)](LICENSE)
  <br>
  [![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![Target](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![Architecture](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  English | [简体中文](README.zh-CN.md)
</div>

> [!IMPORTANT]
> Clevo Open Control (COC) is an independent community project. It is **not affiliated with, endorsed by, sponsored by, or
> associated with Clevo, Insyde, Intel, NVIDIA, or any notebook OEM**. All product names, trademarks, drivers and binary
> payloads belong to their respective owners. Use at your own risk.

Clevo Open Control (known in Chinese as 蓝天开放控制中心) is an open-source Windows control panel for Clevo laptops.
Built with .NET 11 and WPF UI, it controls the same EC/ACPI/DCHU interfaces as Clevo Control Center while
capability-gating every hardware feature.

## Screenshots

| Dashboard | Cooling |
| :---: | :---: |
| <img src="docs/screenshots/dashboard.png" width="100%" alt="Dashboard" /> | <img src="docs/screenshots/cooling.png" width="100%" alt="Cooling" /> |
| **Performance** | **Lighting** |
| <img src="docs/screenshots/power.png" width="100%" alt="Performance" /> | <img src="docs/screenshots/lighting.png" width="100%" alt="Lighting" /> |
| **Temperature** | **Fn keys** |
| <img src="docs/screenshots/temperature.png" width="100%" alt="Temperature" /> | <img src="docs/screenshots/fn.png" width="100%" alt="Fn keys" /> |
| **Light theme** | **OSD** |
| <img src="docs/screenshots/theme.png" width="100%" alt="Light theme" /> | <img src="docs/screenshots/osd.png" width="100%" alt="OSD" /> |

## Table of Contents

- [Screenshots](#screenshots)
- [Installation](#installation)
- [Features](#features)
- [Page notes & cautions](#page-notes--cautions)
- [Compatibility & scope](#compatibility--scope)
- [Download](#download)
- [Build](#build)
- [Credits & acknowledgements](#credits--acknowledgements)
- [Third-party components & binary notice](#third-party-components--binary-notice)
- [Logs & cleanup](#logs--cleanup)
- [Warnings](#warnings)
- [Donation](#donation)
- [License](#license)

## Installation

> [!WARNING]
> **Uninstall the original Clevo Control Center and its companion Fn hotkeys and OSD (FnKeyPack) before installing
> Clevo Open Control (COC).** They drive the same EC/ACPI/DCHU interfaces and must not run at the same time. The
> original uninstaller can also remove AcpiBridge/DCHU driver components, so COC performs a component check on first
> install and repairs anything missing.

1. Uninstall **Control Center** (and its UWP components) and **Fn hotkeys and OSD** (package
   `CLEVOCO.FnhotkeysandOSD`, also known as FnKeyPack) from Windows Settings → Apps. COC replaces both Control Center
   and the Fn hotkey/OSD functionality. Restart Windows if the uninstaller or Windows asks. Keep `ClevoXxx`/BIOS
   firmware utilities you still need.
2. Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest)
   and run it. FluentSetup downloads the .NET 11 Desktop Runtime when missing and then launches the localized setup
   helper.
3. The setup helper checks the required components and restores missing ones from the bundled `drivers\` payload:
   - **ACPI bridge devices and drivers** — `ACPI\CLV0001` (AcpiBridge) and `ACPI\CLV0002` (AcpiBridge1), including
     `CCDCHUService` in the Windows driver store. Missing or older matching drivers are installed/updated and strictly
     older leftover packages are removed.
   - **DCHU interface** — the app-private `DCHU\InsydeDCHU.dll`, restored from the payload if missing.
   - **PawnIO** — installed when missing, updated when older, skipped when current (bundled signed `IntelMSR`,
     `IntelPCHThermal`, `IntelOOBMSM` and `SmbusI801` modules).
   Restart Windows if the helper reports that a restart is required.
4. On first launch the app shows a safety notice explaining the risks of direct ACPI/EC and hardware writes and
   offering a way to support the author. Check the confirmation box and click **Agree and continue** to enter the
   app; **Disagree and exit** or closing the window exits without starting the hardware controls.
5. If any required component is still missing, the Dashboard shows a warning banner and
   **Settings → Drivers** lists the missing items; click **Run Setup Helper** to repair them.

## Features

- **Dashboard & controls** — responsive CPU (with live voltage), GPU (with core and memory clocks), mainboard/battery
  and memory/disk telemetry combined with firmware-gated power modes, linked fan rule, Windows power mode, GPU
  switch with adapter status, Fn/Win swap, Win/Fn locks, a status-only Caps/Num/Scroll Lock row and display/audio
  controls. Everything unsupported is hidden, and the tray menu and power-mode selector share the firmware-declared
  mode list. Telemetry, power-mode and control cards reflow between one and four columns as the window width changes.
  A warning banner (and title-bar warning icon) appears when Control Center processes are still running and may
  override hardware settings.
- **Responsive layout** — every feature page shares the same responsive card grid: the column count follows the window
  width (up to four columns), main cards span two columns where useful, and other cards keep their natural height and
  pack into the shortest column. The Dashboard keeps its default layout at normal widths (four equal-height telemetry
  cards, three power-mode cards, GPU switch and Display & audio stacked on the left, System switches and Lock keys
  stacked on the right); when maximized, the GPU switch joins Power mode, Default fan rule and Windows power mode in a
  row of four, with Display & audio, System switches and Lock keys below as three equal columns. Page padding is 20/14,
  card spacing 12 px horizontally and vertically and card padding 14/12 through shared resources; the fixed 1000 px
  content width is gone, so maximized windows use the extra width instead of simply stretching cards.
- **Temperature** — dedicated sidebar page between Performance and Lighting: CPU package and per-physical-core
  temperatures, GPU core and VRAM temperatures, every installed memory module temperature, every internal disk
  temperature, and PCH temperature; unavailable sensors or reads show N/A. The page uses a responsive multi-column
  card layout: the column count follows the window width (up to four columns), the CPU card spans two columns, and
  the remaining cards pack into the shortest column at their natural height. Core pairs per row expand from 2 to 3
  or 4 as the card widens, with the package value aligned to the first core value column; maximized windows gain
  extra columns instead of stretching cards across the whole window. A toggleable temperature/fan trend card shows
  CPU/GPU temperatures and CPU/GPU fan RPM over the last 15 minutes, 1 hour or 3 hours.
- **Supplemental sensors (LibreHardwareMonitor)** — opens only the GPU sensor group to read the GPU memory junction
  temperature (VRAM, which nvidia-smi does not expose on many laptop GPUs) via NVAPI and to fill missing nvidia-smi
  fields; CPU, PCH, memory, disks and EC data stay on the project's own PawnIO / DCHU / native readers.
- **Cooling** — dedicated sidebar page: per-power-mode fan modes, Noiseless mode, Turbo fan switch,
  opt-in fan speed offset (off by default, 0%), optional low-latency active scheduler, and 10-point PCHIP fan curves
  (the EC fan table is fixed at 10 levels and cannot take more points). Curves are saved per power mode and per fan
  and are only editable in Custom fan mode; **Restore default loads the built-in smooth 10-point template**
  (35–90°C, 20–100%, based on the upstream Clevo fan curve). Maximum / MAX-Q modes force full duty
  through the PK04(1)/0xC1 duty channel when the EC ignores the mode bit, and restore firmware auto control on
  switching back, exit or resume from sleep. The page uses the same responsive card layout: the fan-curve card spans
  two columns, while the mode and switch cards flow into the remaining columns (or into two columns underneath on
  narrower windows) and maximized windows gain extra columns instead of stretching every card.
- **Performance** — dedicated sidebar page with a responsive card layout (two columns at the default width, three to
  four columns on wider and maximized windows): live power, CC saved values, CPU power features, PL settings, Windows
  features and GPU power limit each keep their natural height and pack into the shortest column, so there are no
  stretched neighbours or large blank areas: active MSR 0x610/RAPL limits, separate PL1/PL2 time windows,
  live CPU package power, GPU power and CPU + GPU total, Control Center saved values (DCHU) and BIOS defaults with PL
  times split into PL1/PL2 and N/A for unconfigured values; PL1/PL2 and PL1 time inputs with valid range (1–330 W,
  PL1 time 1–128 s); CPU SpeedStep, Speed Shift EPP (0–100), NVIDIA GPU board power limit with live ceiling, default
  and Dynamic Boost headroom. The Windows features card groups system-level switches: hardware-accelerated GPU
  scheduling (HAGS, `HwSchMode`, restart required) and CPU core unparking (sets Windows' "minimum unparked cores" to
  100% on AC power), each shown only when supported. Valid ranges are shown inline in each card description, and a
  toggleable power trend card plots CPU/GPU power with hover readouts, drag-to-zoom and a Reset zoom button.
- **PawnIO-first telemetry** — CPU temperature and RAPL package power via the signed PawnIO `IntelMSR` module, PCH
  temperature via `IntelPCHThermal` with an `IntelOOBMSM` PMT fallback, disk temperature via native NVMe SMART
  (WMI/SMART fallback), DDR5 DIMM temperature via SPD5118 over the signed PawnIO `SmbusI801` module, and EC only
  where firmware requires it. The sampling interval is selectable (1 / 2 / 3 / 5 s, default 2 s). When a hybrid discrete GPU is in
  D3 sleep or disabled, CfgMgr32 `DEVPKEY_Device_PowerData` is queried without waking it and nvidia-smi, NVAPI and
  fan-scheduler GPU temperature polling are paused; the Dashboard GPU card is labelled "D3 sleep".
- **Lighting** — per-key RGB (HID PID 8910), multi-zone RGB (3/4/6 zones), and legacy DCHU command-103 RGB/15-color
  keyboards (single-zone KB types 1/6/22/38 and 3-zone type 2) with optional `CLEVO_GET` WMI `SetKBLED` fallback.
  Changes apply immediately; keyboard and light bar speed/brightness default to 2 and random-capable effects
  default to random colors. Per-key RGB supports per-key Blink (custom matrix or random per-LED colors), with
  Key ripple and FadeInOut driven through a low-level keyboard hook. Previews mirror the hardware blink frames and
  pause while the keyboard/light bar is asleep or the window is minimized; the light bar follows the keyboard
  sleep timer. Effect buttons use semantic icons that match their labels; keyboard and light bar have **Restore
  defaults**. The keyboard color picker is embedded directly in the page (HSV spectrum, hue strip, 16-color preset
  palette and R/G/B/HEX inputs); selecting a zone swatch edits that zone in the same inline picker without opening a
  dialog. The inline picker is disabled and dimmed when the current effect does not support custom colors (Wave,
  Random, Scan, Snake, the random-color variant of Breathe/Blink/Key ripple/FadeInOut, and fixed legacy effects).
  A live configuration summary below each preview lists the current effect, brightness, speed and color or zone
  count. The light bar has a 12-segment preview and 7 firmware preset colors. Previews and OSD follow Windows
  animation settings.
- **Keyboard hardware** — replaces the Fn hotkey and OSD features of the original Fn hotkeys and OSD app; Fn lock,
  Win lock, Fn/Win swap, Caps/Num/Scroll Lock status, and an Fn page that reads the EC version and Fn-lock state from
  firmware and shows the firmware Fn shortcut definitions (Fn keys cannot be remapped).
  Firmware Fn hotkey events are observed and mirrored in the OSD (performance mode, touchpad, Fn lock and keyboard
  backlight); brightness, volume, mute and airplane mode use the native Windows OSD instead of a duplicate overlay.
- **Display & audio** — blue-light filter (off by default), brightness, volume, mute and OSD with opacity (default
  50%) and duration (1–5 s, default 2 s); every OSD notification has a centered icon badge.
- **Battery** — large battery gauge, capacity details, charge/discharge power, voltage and charging modes with
  read-back; a toggleable battery trend card plots battery level and charge/discharge power.
- **Memory & NPU** — installed/total slots (for example 2/4), type (DDR4/DDR5), speed (MT/s) and Intel NPU usage;
  memory and disk temperatures are shown on the Temperature page.
- **System information** — click the model badge in the title bar for BIOS, EC, serial, UUID, board and ACPI bridge
  details.
- **Settings** — three languages, theme (the title-bar theme button cycles System → Dark → Light on click), telemetry sampling interval (1 / 2 / 3
  / 5 s, default 2 s), startup behavior, minimize-to-tray-on-close, elevated auto-start for any user logon with localized task
  metadata, OSD, CC shield, import-and-clean of old Control Center configs and log folder shortcut; the setup helper
  follows the theme saved by COC.
- **Drivers & installer** — localized GUI setup helper, portable toolchain scripts, bundled OEM driver payloads.
- **Low footprint** — no background services, no telemetry, native tray host without WinForms, cached render brushes,
  paused polling while hidden or minimized, Windows EcoQoS throttling while in the tray, automatic working-set trimming
  and automatic log rotation.

## Page notes & cautions

> These notes follow the documentation style of community tools such as ColorfulToolkit, p15-control and Lenovo Legion
> Toolkit. Behaviour matches this implementation; high-risk ideas (process-triggered PL/GPU power rules, disabling the
> Windows hypervisor, NVAPI frame-rate caps) are intentionally not implemented.

- **Dashboard & telemetry** — Live cards show only rows backed by the machine's capabilities and currently readable
  values; hidden rows take no space. When a hybrid discrete GPU is in D3 sleep, telemetry never wakes it to read
  sensors and the GPU card shows "D3 sleep"; normal data resumes once the system or an app wakes the GPU. GPU switch
  modes require a restart and ask for confirmation first. Closing the window hides to the tray by default; this can be
  changed in Settings.
- **Performance & temperature** — PL1 / PL2 / PL1 time are written through DCHU; PL2 time has no separate DCHU field and is
  shown as N/A. Live MSR 0x610 values depend on firmware RAPL availability and BIOS lock bits; unavailable or
  unconfigured fields show N/A. SpeedStep, EPP and "Unpark CPU cores" only edit Windows power-plan settings and never
  write MSRs; core unparking changes the AC value only (100%, restored to 4%) and leaves DC untouched. EC firmware may
  override low custom fan curves at high temperature as a hardware safety guard; switching to Automatic restores the
  stock fan strategy.
- **Lighting & battery** — The inline keyboard color picker and configuration summary update immediately. The blue-light
  filter uses display gamma ramps and is re-applied after display setting changes, resolution/refresh changes or system
  resume. Battery charge thresholds appear only when firmware exposes them and are verified by read-back.
- **Trends & Windows features** — Hovering a trend chart shows an opaque readout card (time, series names and
  values) without blur or translucent backgrounds to save resources; drag on the chart to zoom to a selected time
  range, then use the Reset zoom button in the trend card header (or double-click the chart) to return to the full
  range. Trend history is rolled and trimmed to the selected range (15 minutes / 1 hour / 3 hours); expired samples
  are removed from memory and from `%LOCALAPPDATA%\ClevoOpenControl\trend-history.bin`, and uninstall removes the
  file with the rest of the user data; it is never uploaded. After a restart, minimize or resume from sleep, a sampling
  gap longer than 35 seconds drops the stale earlier segment, so the chart only shows the latest continuous curve
  instead of disconnected chunks. The history file uses an append-only record stream: new samples are batched in
  memory and appended backstage as ~81-byte records every 15 samples or 60 seconds, never on the telemetry or UI
  thread; the whole file is atomically compacted through a temporary file only when appended records exceed about
  twice the current retention window, when switching to a shorter range or when repair is needed, avoiding
  periodic whole-file rewrites and excessive disk writes. Hardware-accelerated GPU scheduling (HAGS) and CPU core unparking
  live together in the Performance page's Windows features card; HAGS is toggled through `HwSchMode` and takes effect after
  a restart, while core unparking only edits the AC value of Windows power plans; the Hypervisor boot setting is never modified. Safe mode
  writes no hardware or system settings.
- **Drivers & uninstall** — Keep the original `AcpiBridge` (`ACPI\CLV0001`, `ACPI\CLV0002`) and `CCDCHUService`
  components; the setup helper repairs them if the Control Center uninstaller removed them. Never run Control Center or
  Fn hotkeys and OSD alongside COC.

## Compatibility & scope

Clevo Open Control targets Clevo laptops and, in theory, any notebook exposing the `ACPI\CLV0001` (AcpiBridge) and
`ACPI\CLV0002` (AcpiBridge1) ACPI bridge devices. Older models with the `CLEVO_GET` ACPI WMI interface are detected as
a fallback where present. Capability probing decides which pages, switches, fan modes, performance controls and lighting
backends are shown; anything unconfirmed is hidden. Flexikey macros and overclocking (voltage/ratio tuning) are
intentionally not implemented.

## Download

[![Download](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

Download the latest installer from GitHub Releases. Uninstall the original Control Center and Fn hotkeys and OSD
first, then run the installer. FluentSetup downloads the .NET 11 Desktop Runtime when missing, runs the setup helper (component check plus
PawnIO and AcpiBridge install/update/skip), and registers the elevated logon task. In-place updates keep the settings
and the trend history for the selected range under `%LOCALAPPDATA%\ClevoOpenControl`; uninstall removes them together.

## Build

All build tools are portable and placed inside `.tools\` in the workspace; nothing is installed system-wide. The
driver payloads are included in `drivers\`, so no manual downloads are required.

```text
ClevoOpenControl.slnx         solution (Core, UI, Views, WPF app, SetupHelper, Probe)
ClevoOpenControl.Core\        models, hardware protocols, telemetry and OS services (no UI dependencies)
ClevoOpenControl.UI\          shared WPF theme resources, controls, dialog chrome, OSD, tray and composition services
ClevoOpenControl.Views\       feature pages and dialogs (dashboard, cooling, performance, lighting, temperature, battery, Fn, settings, about)
ClevoOpenControl\             WPF application shell (startup entry, main window, runtime assets, manifest)
ClevoOpenControl.SetupHelper\ localized GUI setup helper
ClevoOpenControl.Probe\       read-only capability and telemetry probe CLI (--json supported)
drivers\                      PawnIO installer, AcpiBridge/AcpiBridge1 packages, private InsydeDCHU.dll
installer\                    FluentSetup project
scripts\                      one-click environment and build scripts
```

One command to download the portable .NET 11 SDK and FluentSetup CLI into `.tools\`, build the app and generate the
installer:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

Or step by step:

```powershell
.\scripts\setup-env.ps1                 # portable SDK + FluentSetup CLI in .tools\ (safe to delete anytime)
.\scripts\build.ps1 -Installer          # publish + installer\dist\ClevoOpenControl-<version>-Setup.exe
```

For UI work only:

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Safe mode loads no hardware DLL and writes no hardware settings. Requirements: Windows 10 1809+ / Windows 11 x64,
PowerShell 5.1+; no system .NET SDK is needed.

## Credits & acknowledgements

Clevo Open Control would not be possible without the community projects that documented these interfaces:

- **[Lenovo Legion Toolkit (LLT)](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI structure,
  Fluent card rows, navigation, service/client split, status-dot style and README inspiration.
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — per-key 120-LED matrix layout and
  protocol facts.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — legacy DCHU command 103 keyboard
  protocol, KB type identification and WMI fallback reference.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15-color keyboard effect codes,
  fan offset/turbo flags and `CLEVO_GET` WMI fallback reference.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — direct per-fan PK04(1)/0xC1 duty protocol,
  firmware-auto restore and fan control safety research.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI interface and lighting reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — ideas for wake-free dGPU D3 detection,
  selectable telemetry cadence and Windows EcoQoS while hidden in the tray.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — ideas for Windows CPU core unparking, the HAGS toggle
  and re-applying the blue-light filter after display changes.
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — consumed as the NuGet
  package `LibreHardwareMonitorLib` for supplemental GPU sensors (MPL-2.0).
- **[THRM](https://github.com/TIANLI0/THRM)** — interaction reference for trend hover readouts, opaque tooltip cards,
  drag-selected time ranges and zoom reset, and persistence reference for the append-only history stream with periodic
  compaction in its `history.bin`.

## Third-party components & binary notice

Libraries are pinned to their current stable releases; full license texts are in [NOTICE.md](NOTICE.md).

| Component | Version | License | Use |
|---|---|---|---|
| [.NET SDK / .NET 11 Desktop Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | Runtime and build toolchain |
| [WPF UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | Fluent controls, themes and dialogs |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 22.0.0 | MIT | Windows audio endpoint volume/mute |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | Elevated logon auto-start task |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI hardware/driver queries and `CLEVO_GET` fallback |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | Installer builder and bootstrapper |
| [PawnIO](https://github.com/namazso/PawnIO) + [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) | 2.2.0 + signed modules | LGPL-2.1-or-later | MSR/PCH/SMBus telemetry and CPU power |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | Supplemental GPU sensors (VRAM junction temperature, etc.) |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) (via WPF UI) | — | MIT | Icon font for WPF UI `SymbolIcon` |
| [OEM AcpiBridge / AcpiBridge1 / DCHU packages](https://github.com/1582130940/ClevoOpenControl/tree/main/drivers) | 1.0.0.9 / 7.0.67.0 | OEM | ACPI bridge and DCHU driver payloads |

> [!NOTE]
> **Fonts.** The UI prefers the Windows 11 **Segoe Fluent Icons** system font and falls back to **Segoe MDL2 Assets**
> on Windows 10; no font file is redistributed with the application. **Fluent System Icons** ships with WPF UI under
> the MIT license and is used for `SymbolIcon` glyphs.

> [!NOTE]
> **Binary payload notice.** `drivers\AcpiBridge*`, `drivers\DCHU\InsydeDCHU.dll` and `drivers\PawnIO_setup.exe`
> contain unmodified vendor/upstream binaries redistributed for device compatibility and driver repair. They remain
> the property of their respective owners. They are not covered by this project's GPL license; see the PawnIO license
> for the PawnIO installer and the OEM terms for the AcpiBridge/DCHU drivers. No ownership is claimed over any vendor
> binary, driver, firmware or trademark.

## Logs & cleanup

Logs are written to `%LOCALAPPDATA%\ClevoOpenControl\logs\app.log` and `setup-helper.log`. Logs rotate automatically
(512 KB / 256 KB with one `.1` backup), duplicates within 5 seconds are dropped, and logs older than 30 days are
removed. Settings → **Open log folder** opens the directory.

Import-and-clean removes Control Center and Fn hotkeys and OSD through their own uninstall paths first: UWP/AppX
packages (`CLEVOCO.*`, including `CLEVOCO.FnhotkeysandOSD`), classic MSI/InstallShield packages, leftover services
such as `HKClipSvc` (keeping `CCDCHUService` in the driver
store), the installation folder, shortcuts, `%ProgramFiles(x86)%\Hotkey`, `clevomof.dll`, startup hooks and
unsupported Flexikey/CPU OC/GPU OC settings. Orphaned MSI registrations after exit codes 1605/1612 are removed, and
leftover CLEVOCO UWP data folders in the current user's `AppData\Local\Packages` are removed once no package
remains registered. Shared `ProgramData\Packages`, other users' profiles, `WindowsApps` and the AppRepository
database are ACL- or system-managed and intentionally left to Windows so cleanup never fails on access denied.

## Warnings

- EC/ACPI/MSR writes can destabilize a laptop. Use only features shown on hardware you own; fan curves, fan offset,
  power limits, GPU power limits, GPU switching, charging thresholds and driver updates are applied at your own risk.
- Uninstall the original Control Center and Fn hotkeys and OSD before installing COC and do not run them at the same time.
- Uninstalling Control Center may remove its AcpiBridge/DCHU driver components. The setup helper checks and restores
  them on first install and on demand; `CCDCHUService` belongs to the AcpiBridge driver package in the driver store.
- GPU switching, driver setup and cleanup may require a restart. Nothing restarts without confirmation.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl.Views/Assets/Donate/donate.png)

- Bug reports and hardware capability dumps via GitHub Issues are welcome.

## License

Clevo Open Control is licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and
[NOTICE.md](NOTICE.md). Vendored third-party binaries remain under their respective licenses.
