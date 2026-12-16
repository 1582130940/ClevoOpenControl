<div align="center">
  <img height="128" src="assets/logo.png" alt="Clevo Open Control Logo">

  # Clevo Open Control

  [![Latest Release](https://img.shields.io/github/v/release/1582130940/ClevoOpenControl?logo=github&color=blue&label=version)](https://github.com/1582130940/ClevoOpenControl/releases/latest)
  [![Release Date](https://img.shields.io/github/release-date/1582130940/ClevoOpenControl?label=updated)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![Downloads](https://img.shields.io/github/downloads/1582130940/ClevoOpenControl/total?color=brightgreen)](https://github.com/1582130940/ClevoOpenControl/releases)
  [![License](https://img.shields.io/github/license/1582130940/ClevoOpenControl?color=informational&logo=gnu&label=license)](LICENSE)
  <br>
  [![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  [![Target](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![Architecture](https://img.shields.io/badge/Arch-x64-informational?logo=intel&logoColor=white)](https://github.com/1582130940/ClevoOpenControl)
  <br>
  English | [简体中文](README.zh-CN.md)
</div>

> [!IMPORTANT]
> Clevo Open Control is an independent community project. It is **not affiliated with, endorsed by, sponsored by, or
> associated with Clevo, Insyde, Intel, NVIDIA, or any notebook OEM**. All product names and trademarks belong to their
> respective owners. Use at your own risk.

Clevo Open Control is an open-source Windows control panel for Clevo laptops with an Insyde ACPI bridge. Built with
.NET 11 and WPF UI, it controls the same EC/ACPI interfaces as Clevo Control Center while capability-gating every
hardware feature.

## Features

- **Dashboard & controls** — responsive CPU, GPU, mainboard/battery and memory/disk telemetry combined with power
  modes, linked fan rule, Windows power mode, GPU switch with adapter status, system switches and display/audio
  controls. Rows are hidden when the hardware cannot provide them.
- **Memory & NPU** — installed module count, memory type (DDR4/DDR5), speed (MT/s), and Intel NPU utilization read
  from the NPU device LUID + Windows GPU Engine counters.
- **PawnIO-first telemetry** — CPU temperature and RAPL package power via the signed PawnIO `IntelMSR` module, PCH
  temperature via `IntelPCHThermal` with an `IntelOOBMSM` PMT fallback, and EC only where firmware requires it.
- **Cooling & power** — per-power-mode fan modes, optional active fan scheduler using PawnIO/OS temperatures,
  10-point PCHIP fan curves (reset restores the CC default table) and PL1/PL2 limits when exposed.
- **GPU switch** — firmware-reported modes (Integrated, MSHybrid, Dynamic, Discrete) with Apply & restart.
- **System switches** — touchpad (Windows Precision Touchpad, Ctrl+Win+F24), camera (DCHU command 34 + saved state),
  Windows airplane mode (Radio Management COM), Windows/Fn key lock and Caps/Num/Scroll Lock switches.
- **Display & audio** — continuous blue-light filter, brightness, volume, mute and OSD with configurable opacity
  (default 50%) and display duration in whole seconds (1–5 s, default 2 s).
- **Fn hotkeys** — opt-in native `OutLog` (`PowerBIOSServer_Out`, `Arg001^`) monitoring for F3 mode cycle, F6
  microphone mute, F9 touchpad, F10 internal display off/wake, F11 airplane mode, brightness and keyboard backlight
  events. The Fn Keys page shows the firmware key map and recent events side by side. Remapping is EC-defined; Control
  Center exposes no generic Fn remapping API.
- **Lighting** — per-key or multi-zone RGB effects with a blank-keycap full keyboard preview; per-key keyboards
  support painting custom colors per keycap (120-LED matrix over HID). The light bar has a 12-segment preview and
  supports 7 firmware preset colors. Keyboard sleep timer follows CC semantics (default 30 seconds, H/M/S). The light
  bar has no separate firmware sleep timer.
- **Battery** — capacity details, charge/discharge power and charging modes (100%, Recommended 70–80%, Custom) with
  read-back verification.
- **System information** — click the model badge in the title bar for BIOS, EC firmware, serial number, UUID and
  ACPI bridge details.
- **Settings** — three languages, theme, startup behavior, elevated-only auto-start, OSD options, CC shield and
  import-and-clean of old Control Center configuration.
- **Drivers & installer** — localized GUI setup helper for PawnIO and AcpiBridge; the app keeps its own
  `DCHU\InsydeDCHU.dll`, so Control Center can be removed completely.
- **Updates & About** — GitHub Releases checks, built-in changelog, project link and donation QR popup.

## Compatibility & scope

Targets Clevo laptops with an Insyde ACPI Bridge (`ACPI\CLV0001`, `ACPI\CLV0002` and `InsydeDCHU.dll`). Capability
probing decides which pages, switches, fan modes and lighting features are shown; anything unconfirmed is hidden.
Flexikey macros and CPU/GPU overclocking are intentionally not implemented.

## Download

Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest).
The FluentSetup installer downloads the .NET 11 Desktop Runtime when missing and runs the setup helper to install, update
or skip PawnIO, update matching AcpiBridge drivers, remove strictly older matching packages, and register the elevated
logon task.

## Build

Tools can live in the working directory (ignored by git) or use any installed .NET 11 SDK.

```text
ClevoOpenControl\             application
ClevoOpenControl.SetupHelper\ localized GUI setup helper
installer\                    FluentSetup project
scripts\                      build and dependency scripts
```

```powershell
# Optional: fetch PawnIO installer, copy AcpiBridge driver payload and InsydeDCHU.dll into installer\payload\drivers
.\scripts\fetch-deps.ps1

# Publish app + setup helper into publish\app (uses .tools\dotnet if present, otherwise `dotnet` from PATH)
.\scripts\build.ps1

# Build the installer (requires the FluentSetup CLI)
fsetup build .\installer\fluentsetup.json -D Version=0.0.0.10 -D PawnIOVersion=2.2.0.0
```

Requirements: Windows 10 1809+ / Windows 11 x64 and the .NET 11 SDK. For UI work only:

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Safe mode loads no hardware DLL and writes no hardware settings. Version format: `0.0.0.10 <8-char commit id>`.

## Warnings

- EC/ACPI writes can destabilize a laptop. Only use features shown on hardware you own; fan curves, GPU switching,
  charging thresholds and driver updates are applied at your own risk.
- Do not run Clevo Open Control and Control Center simultaneously; enable the CC shield or use import-and-clean.
- `CCDCHUService` belongs to the AcpiBridge driver package in the Windows driver store and is kept for the ACPI bridge;
  Control Center files and AppX packages are not needed after cleanup.
- GPU switching and cleanup may require a restart. Nothing restarts without confirmation.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl/Assets/Donate/donate.png)

- GitHub Sponsors: <https://github.com/sponsors/1582130940>
- Bug reports and hardware capability dumps via GitHub Issues are welcome.

## License

Licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).
