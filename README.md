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

Clevo Open Control (COC) is an open-source Windows control panel for Clevo laptops with an Insyde ACPI bridge. Built
with .NET 11 and WPF UI, it controls the same EC/ACPI interfaces as Clevo Control Center while capability-gating every
hardware feature.

## Installation

> [!WARNING]
> **Uninstall the original Clevo Control Center before installing Clevo Open Control (COC).** Both programs drive the
> same EC/ACPI/DCHU interfaces and must not run at the same time. The Control Center uninstaller can also remove its
> AcpiBridge/DCHU driver components, so COC performs a component check on first install and repairs anything missing.

1. Uninstall **Control Center** (and its UWP components) from Windows Settings → Apps. Restart Windows if the
   uninstaller or Windows asks. Keep `ClevoXxx`/BIOS firmware utilities you still need.
2. Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest)
   and run it. FluentSetup downloads the .NET 11 Desktop Runtime when missing and then launches the localized setup
   helper.
3. The setup helper checks the required components and restores them from the bundled `drivers\` payload:
   - **ACPI bridge devices and drivers** — `ACPI\CLV0001` (AcpiBridge) and `ACPI\CLV0002` (AcpiBridge1), including
     `CCDCHUService` in the Windows driver store. Missing or older matching drivers are installed/updated and strictly
     older leftover packages are removed.
   - **DCHU interface** — the app's private `DCHU\InsydeDCHU.dll`, restored from the payload if missing.
   - **PawnIO** — installed when missing, updated when older, skipped when current (the `IntelMSR`,
     `IntelPCHThermal` and `IntelOOBMSM` modules are bundled with the app).
   Restart Windows if the helper reports that a restart is required.
4. After installation, open the app. If any required component is still missing, the Dashboard shows a warning banner
   and **Settings → Drivers** lists the missing items; click **Run Setup Helper** to repair them.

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
- **Battery** — large battery gauge, capacity details, charge/discharge power and charging modes (100%, Recommended
  70–80%, Custom) with read-back verification.
- **System information** — click the model badge in the title bar for BIOS, EC firmware, serial number, UUID and
  ACPI bridge details.
- **Settings** — three languages, theme, startup behavior, elevated-only auto-start, OSD options, CC shield and
  import-and-clean of old Control Center configuration.
- **Drivers & installer** — localized GUI setup helper for PawnIO, AcpiBridge/CCDCHUService and DCHU component checks;
  driver payloads are stored in `drivers\` in this repository, and the app keeps its own `DCHU\InsydeDCHU.dll`.

## Compatibility & scope

Targets Clevo laptops with an Insyde ACPI Bridge (`ACPI\CLV0001`, `ACPI\CLV0002` and `InsydeDCHU.dll`). Capability
probing decides which pages, switches, fan modes and lighting features are shown; anything unconfirmed is hidden.
Flexikey macros and CPU/GPU overclocking are intentionally not implemented.

## Download

Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest).
Uninstall the original Control Center first, then run the installer. The FluentSetup installer downloads the .NET 11
Desktop Runtime when missing, runs the setup helper (component check plus PawnIO and AcpiBridge install/update/skip),
and registers the elevated logon task.

## Build

All build tools are portable and placed inside `.tools\` in the working directory; nothing is installed system-wide.
The driver payloads are already included in the repository under `drivers\`, so no manual downloads are required.

```text
ClevoOpenControl.slnx         solution (Core, WPF app, SetupHelper, Probe)
ClevoOpenControl.Core\        models, hardware protocols, telemetry and OS services (no UI dependencies)
ClevoOpenControl\             WPF application (views, controls, dialogs, tray, OSD)
ClevoOpenControl.SetupHelper\ localized GUI setup helper
ClevoOpenControl.Probe\       read-only capability and telemetry probe CLI (--json supported)
drivers\                      PawnIO installer, AcpiBridge/AcpiBridge1 packages, private InsydeDCHU.dll
installer\                    FluentSetup project
scripts\                      one-click environment and build scripts
```

The code follows the Lenovo Legion Toolkit split: hardware/OS logic lives in `ClevoOpenControl.Core` with no WPF
references, and the WPF project only contains UI composition, controls and dialogs. Services such as `HardwareService`,
`FanController` and `CcShieldGuard` receive settings through constructors instead of touching the UI composition root.

One command to download the portable .NET 11 SDK and FluentSetup CLI into `.tools\`, build the app, and generate the
installer:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

Or step by step:

```powershell
# Download portable .NET 11 SDK and FluentSetup CLI into .tools\ (safe to delete at any time)
.\scripts\setup-env.ps1

# Publish app + setup helper and build installer\dist\ClevoOpenControl-<version>-Setup.exe
.\scripts\build.ps1 -Installer
```

`scripts\build.ps1 -Installer` automatically runs `setup-env.ps1` when the local toolchain is missing.
`scripts\fetch-deps.ps1` is only a maintenance helper that refreshes `drivers\` from local OEM packages when updating
driver versions. Requirements: Windows 10 1809+ / Windows 11 x64 and PowerShell 5.1+; no system .NET SDK is needed.

For UI work only:

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Safe mode loads no hardware DLL and writes no hardware settings. Version format: `0.0.0.14 <8-char commit id>`.

## Third-party components

All libraries are pinned to their latest stable releases; license details are in [NOTICE.md](NOTICE.md).

| Component | Version | License | Use |
|---|---|---|---|
| .NET SDK / .NET 11 Desktop Runtime | 11.0.101 / 11.0.x | MIT | Runtime and build toolchain |
| WPF UI | 4.3.0 | MIT | Fluent controls, themes and dialog windows |
| Octokit | 14.0.0 | MIT | GitHub Releases update checks |
| NAudio.Wasapi | 22.0.0 | MIT | Windows audio endpoint volume/mute |
| TaskScheduler | 2.12.2 | MIT | Elevated logon auto-start task |
| System.Management | 11.0.1 | MIT | WMI hardware and driver queries |
| FluentSetup | 1.6.1 | MIT | Installer builder and bootstrapper |
| PawnIO + PawnIO.Modules | 2.2.0 + signed modules | LGPL-2.1-or-later | MSR/PCH telemetry and CPU power |
| OEM AcpiBridge / AcpiBridge1 / DCHU packages | 1.0.0.9 / 7.0.67.0 | OEM | ACPI bridge and DCHU driver payloads |

## Logs & cleanup

Application logs are written to `%LOCALAPPDATA%\ClevoOpenControl\logs\app.log`; the setup helper log is
`%LOCALAPPDATA%\ClevoOpenControl\logs\setup-helper.log`. Settings → **Open log folder** opens this directory.

Import-and-clean removes Control Center through its own paths first: UWP/AppX packages (`CLEVOCO.*`), classic MSI /
InstallShield packages, leftover services such as `HKClipSvc` (keeping `CCDCHUService` in the driver store), the
installation folder, Start Menu/Desktop shortcuts, `%ProgramFiles(x86)%\Hotkey`, `clevomof.dll`, startup hooks and
unsupported Flexikey/CPU OC/GPU OC settings. If Control Center's cached MSI package was already deleted (msiexec exit
code 1605/1612), the orphaned Windows Installer registrations are removed directly.

## Warnings

- EC/ACPI writes can destabilize a laptop. Only use features shown on hardware you own; fan curves, GPU switching,
  charging thresholds and driver updates are applied at your own risk.
- Uninstall the original Control Center before installing COC and do not run both at the same time. The CC shield and
  import-and-clean action in Settings are additional safeguards.
- Uninstalling Control Center may remove its AcpiBridge/DCHU driver components. The setup helper checks and restores
  them on first install and on demand; `CCDCHUService` belongs to the AcpiBridge driver package in the Windows driver
  store and is kept for the ACPI bridge.
- GPU switching, driver setup and cleanup may require a restart. Nothing restarts without confirmation.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl/Assets/Donate/donate.png)

- Bug reports and hardware capability dumps via GitHub Issues are welcome.

## License

Licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).
