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

Clevo Open Control is an open-source control panel for Clevo laptops, built with .NET 11, WinUI 3 (Windows App SDK 2.7.2)
and a Rust native core. It uses the same EC, ACPI and DCHU interfaces as the original Control Center; unavailable
controls are automatically hidden, disabled or read-only based on detected hardware capabilities.

## Screenshots

Previews below use simulated devices and readings in Safe mode. Available controls vary by model. Except for the
language-specific tray and OSD previews, screenshots are shared and shown in Simplified Chinese.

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
- [Compatibility](#compatibility)
- [Download](#download)
- [Build](#build)
- [Translations](#translations)
- [Credits](#credits)
- [Third-party components and binaries](#third-party-components-and-binaries)
- [Notes and cautions](#notes-and-cautions)
- [Donation](#donation)
- [License](#license)

## Installation

> [!WARNING]
> **Uninstall the original Clevo Control Center and Fn hotkeys and OSD before installing COC.** They share the same
> EC, ACPI and DCHU interfaces and must not run together. COC automatically checks and repairs missing AcpiBridge or
> DCHU components during installation.

1. Uninstall **Control Center** (including its UWP components) and **Fn hotkeys and OSD** (`CLEVOCO.FnhotkeysandOSD`)
   from Windows **Settings → Apps**, then restart Windows if prompted. BIOS and `ClevoXxx` firmware utilities can stay.
2. Download and run the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest).
   The installer bundles the self-contained .NET 11 runtime and verifies a supported Clevo platform before modifying drivers.
   For unattended installation, run with `/quiet` or `/silent` from an elevated prompt.
3. Setup checks and installs or repairs only the missing/outdated driver components needed for your hardware (AcpiBridge,
   `CCDCHUService` where required, and PawnIO on supported Intel and AMD family 17h–1Ah CPUs). Restart if prompted.
4. Confirm the first-run safety notice to enter the app. Driver status and repair remain available anytime in
   **Settings → Drivers**.

## Features

- **Dashboard** — Live CPU, GPU, mainboard, battery, memory, NPU and disk telemetry alongside power modes, default fan
  rule, Windows power mode, GPU switching, internal display modes, lock-key status, brightness, volume and blue-light
  filter. Multi-GPU systems can switch adapters inline; sleeping (D3) hybrid GPUs are never woken for polling.
- **Cooling** — Fan modes (Auto, Max, MAX-Q, Silent, Custom), fan offset, Turbo, Noiseless and one-shot dust cleaning
  (about 60 s) where supported. Edit 10-point (per mode and fan) or classic 4-point fan curves with JSON import/export,
  optional software active control and live RPM/duty readouts for up to four fans.
- **Performance** — Live CPU/GPU power tiles (including Intel RAPL domains and 12VHPWR when reported), CPU PL1/PL2/PL1
  time configuration alongside firmware and register readouts, NVIDIA board power limits, and Windows processor policies
  (HAGS, dynamic processor state, per-class AC/DC EPP and maximum frequency, core unparking, PCIe ASPM).
- **Temperature & trends** — CPU package, max-core and per-core temperatures, PCH temperature, GPU core/hotspot/VRAM,
  Intel SMBus DDR5 memory and dual NVMe SMART temperatures. Interactive trend charts (15 min / 1 h / 3 h) support hover
  readouts, drag zoom, hidden-window recording and suspend/resume/power-mode markers.
- **GPU activity** — Inspect apps using each integrated or discrete GPU, close selected apps, or briefly restart the
  discrete GPU in Hybrid/Dynamic mode (when no display is attached) to let it enter low power.
- **Lighting** — Supports white backlights, legacy 1-/3-zone RGB, modern 4–6 zone RGB, per-key 120-LED RGB (with drag
  painting and row fill/clear) and light bars, plus power-on backlight toggle, optional RGB idle timer, inline color
  picker, presets, Turn off / Restore last and live animated previews.
- **Misc, Fn hotkeys & OSD** — Replaces the original Fn hotkeys and OSD app with Fn lock, Win lock, Fn/Win swap,
  lock-key indicators, firmware EC/Fn shortcut readout, native Windows OSD for brightness/volume/airplane mode and a
  customizable app OSD (opacity and duration) for hardware toggles.
- **Battery** — Charge status, power/voltage trends, capacity, battery health (values above 100% preserved), condition
  classification, cycle count, wear, firmware identity details and charging protection thresholds.
- **System information** — Click the title-bar model badge for BIOS, EC, Intel ME, serial, UUID, mainboard and ACPI
  bridge info; click the display model pill for full EDID details.
- **Settings, tray & background operation** — Three UI languages, light/dark/system themes, configurable sampling
  interval (1/2/3/5 s), VRAM chip/effective clock display, Efficiency mode (EcoQoS and memory trimming while hidden),
  update checks, Control Center shield/import/cleanup tools, diagnostic ZIP export and a keyboard-navigable tray menu.
  Closing to the tray releases the main window while tray, OSD, Fn hotkeys and active cooling stay resident.

## Compatibility

COC requires administrator privileges (`requireAdministrator`) and runs on **Windows 10 1809+** or **Windows 11 23H2+ (x64)**.

| Platform | Detection | Supported Scope |
|---|---|---|
| Modern Clevo (DCHU) | `ACPI\CLV0001` or `ACPI\CLV0002` | Full probed feature set (power, cooling, lighting, charge limits, GPU switch, Fn hotkeys) |
| Pre-DCHU AMI/Insyde | Legacy `CLEVO_GET` WMI (`ACPI\PNP0C14\0_0`) | Power modes, fan telemetry/modes, 4-point curves, charge limits, Fn hotkeys, legacy keyboard lighting |
| Older Clevo EC | Clevo PCI subsystem `0x1558` (no DCHU/WMI) | CPU/GPU temperatures, up to 3 fan channels, Auto/Max fan control via PawnIO |

A matching hardware ID does not guarantee every feature works; capability probing hides unsupported controls. Flexikey
macros and CPU/GPU overclocking are not implemented.

- **Telemetry & drivers**: Intel and AMD family 17h–1Ah CPU telemetry use the bundled signed PawnIO modules (AMD is
  read-only); NVIDIA telemetry and power limits use installed NVIDIA drivers (`nvml.dll` / `nvidia-smi`); AMD GPU
  sensors use installed AMD drivers; NPU usage requires Windows 11 with a ComputeAccelerator driver; HAGS and discrete
  GPU restart require Windows 10 2004+.
- Detailed architecture, driver fallbacks and protocol notes are in [docs/PLATFORM.md](docs/PLATFORM.md) and
  [docs/CC_REFERENCE.md](docs/CC_REFERENCE.md).

## Download

[![Download](https://img.shields.io/badge/Download-Latest%20Installer-success?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl/releases/latest)

**Always use the latest release.** Older releases are not supported. COC checks GitHub Releases every 24 hours by
default (configurable or manual in **Settings → Updates** and **About**).

Installed builds store settings, trend history and logs in `%LOCALAPPDATA%\ClevoOpenControl`; portable/local builds keep
them beside the executable. In-place updates preserve user data and remove obsolete program files; uninstall removes
installed files, scheduled tasks and LocalAppData data.

## Build

All build tools are portable under `.tools\` (nothing is installed system-wide); driver payloads live in `drivers\`.
Requires Windows 10 1809+ or Windows 11 23H2+ (x64) with PowerShell 5.1 or PowerShell 7.

```text
ClevoOpenControl.slnx         Solution
ClevoOpenControl.Core\        Models, hardware protocols, telemetry and OS services
ClevoOpenControl.UI\          Shared styles, controls, OSD and tray
ClevoOpenControl.Views\       Feature pages and dialogs
ClevoOpenControl\             Application entry and main window
ClevoOpenControl.SetupHelper\ Localized driver setup and repair helper
ClevoOpenControl.Probe\       Read-only capability and telemetry probe
ClevoOpenControl.Tests\       Offline regression tests (not installed)
native\                       Rust workspace (coc_native.dll, coc-core-service.exe)
drivers\                      PawnIO, AcpiBridge packages and DCHU library
installer\                    FluentSetup project
scripts\                      Environment, build, test and cleanup scripts
```

```powershell
# First-time setup: download portable toolchains into .tools\, build and package installer
.\scripts\setup-env.ps1 -Build -Installer

# Rebuild installer with existing toolchains
.\scripts\build.ps1 -Installer

# Run offline language, C# and Rust checks without starting the app
.\scripts\test.ps1

# Remove build outputs and stale package caches (add -All to also clear NuGet/Cargo caches)
.\scripts\clean.ps1

# Preview UI locally in Safe mode (requires administrator; uses simulated hardware)
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

## Translations

UI, setup helper and changelog translations live under `ClevoOpenControl/Assets/Lang/` and
`ClevoOpenControl/Assets/Changelog/`. See [docs/TRANSLATION.md](docs/TRANSLATION.md) for format rules and steps to add
a language. README translations: [English](README.md) · [简体中文](README.zh-Hans.md) · [繁體中文](README.zh-Hant.md).

## Credits

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI structure, card
  layout, navigation and status-dot styling.
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — Per-key 120-LED matrix layout and
  protocol reference.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — Legacy DCHU 103 keyboard protocol and
  keyboard type identification.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU lighting, fan offset and turbo
  flag reference.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — Manual fan duty protocol and safety reference.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI interface reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — Wake-free GPU D3 detection, sampling interval
  and EcoQoS ideas.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — Core unparking, HAGS toggle and blue-light filter ideas.
- **[THRM](https://github.com/TIANLI0/THRM)** — Trend history/timeline, IPC hardening and sensor supervision reference.
- **[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** — Background fallback sensors.
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — Monochrome and color UI icons.
- **[Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** — Bundled UI variable fonts (2.005R CN/TW,
  SIL OFL 1.1, © 2014–2025 Adobe).

Full upstream references, protocol documentation and native Rust architecture are in
[docs/UPSTREAMS.md](docs/UPSTREAMS.md), [docs/CC_REFERENCE.md](docs/CC_REFERENCE.md) and
[docs/RUST_PLAN.md](docs/RUST_PLAN.md).

## Third-party components and binaries

License notices and full texts are in [NOTICE.md](NOTICE.md).

| Component | Version | License | Use |
|---|---|---|---|
| [.NET SDK / .NET 11 Runtime](https://dotnet.microsoft.com/) | 11.0.101 / 11.0.x | MIT | Runtime and build toolchain |
| [Rust](https://www.rust-lang.org/) | 1.100.1 | MIT / Apache-2.0 | Native core build toolchain |
| [GNU binutils](https://www.gnu.org/software/binutils/) | 2.47 | GPL-3.0-or-later | Portable assembler and dlltool for Rust builds |
| [windows-rs (`windows-sys`)](https://github.com/microsoft/windows-rs) | 0.101.0 | MIT / Apache-2.0 | Win32 bindings in native core |
| [Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/) | 2.7.2 | MIT | WinUI 3 framework and controls |
| [NAudio.Wasapi](https://github.com/naudio/NAudio) | 3.4.0 | MIT | Volume and mute control |
| [TaskScheduler](https://github.com/dahall/TaskScheduler) | 2.12.2 | MIT | Auto-start task |
| [System.Management](https://learn.microsoft.com/dotnet/api/system.management) | 11.0.1 | MIT | WMI queries |
| [FluentSetup](https://github.com/TIANLI0/FluentSetup) | 1.6.1 | MIT | Installer builder |
| [PawnIO](https://github.com/namazso/PawnIO) | 2.2.0 | LGPL-2.1-or-later | Intel, read-only AMD 17h–1Ah and legacy Clevo EC telemetry |
| [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | 0.9.6 | MPL-2.0 | Fallback sensors |
| [Lucide](https://github.com/lucide-icons/lucide) | 1.94.0 | ISC / MIT | Retained GPU, fan and wind icons |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | — | MIT | UI icons |
| [Source Han Sans](https://github.com/adobe-fonts/source-han-sans) | 2.005R | SIL OFL 1.1 | Bundled UI variable fonts (CN/TW) |
| AcpiBridge / AcpiBridge1 / DCHU | 1.0.0.9 / 7.0.67.0 | OEM | ACPI bridge and DCHU components |

`drivers\AcpiBridge*`, `drivers\DCHU\InsydeDCHU.dll` and `drivers\PawnIO_setup.exe` are unmodified third-party binaries
that remain under their own licenses and are not covered by this project's GPL license.

## Notes and cautions

- **Hardware risk**: EC/ACPI writes, fan curves, power limits, GPU switching, charge thresholds and driver updates can
  destabilize a laptop; use at your own risk on hardware you own.
- **No co-running**: Never run the original Control Center or Fn hotkeys and OSD alongside COC.
- **Control Center tools**: **Shield**, **Import CC settings** and **Clean up CC** are independent actions. Import old
  settings before running cleanup; cleanup preserves `CCDCHUService` and the driver store.
- **GPU management**: Closing GPU apps or restarting the discrete GPU closes apps using that GPU—save your work first.
  GPU switching, driver changes and cleanup may prompt for a restart.
- **Privacy & logs**: No telemetry is uploaded (update checks and About use public GitHub metadata only). Logs record
  startup context and errors/warnings with automatic rotation and retention (default 3 days). Review exported diagnostic
  ZIPs for serial numbers and local paths before sharing.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl.Views/Assets/Donate/donate_qr.png)

Bug reports and hardware capability info are welcome via GitHub Issues.

## License

Clevo Open Control is licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and
[NOTICE.md](NOTICE.md). Bundled third-party binaries remain under their respective licenses.
