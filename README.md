# Clevo Open Control

English | [简体中文](README.zh-CN.md)

An independent, open-source control panel for Clevo laptops with an Insyde ACPI bridge. Built with .NET 11 and
WPF UI, it controls the same EC/ACPI interfaces as Clevo Control Center while capability-gating every feature.

> **Disclaimer** — Clevo Open Control is not affiliated with, endorsed by, sponsored by, or associated with Clevo,
> Insyde, Intel, NVIDIA, or any notebook OEM. All product names and trademarks belong to their respective owners.
> This community project was developed by analyzing locally installed Control Center components. Use at your own risk.

## Features

- **Dashboard & controls** — responsive CPU, GPU, mainboard/battery and memory/disk telemetry combined with power
  modes, linked fan rule, Windows power mode, GPU switch with current adapter status, system switches and
  display/audio controls. Rows are hidden when the hardware cannot provide them.
- **PawnIO-first telemetry** — CPU temperature and RAPL package power via the signed PawnIO `IntelMSR` module,
  PCH temperature via `IntelPCHThermal` with an `IntelOOBMSM` PMT fallback, and EC only where firmware requires it.
- **Cooling & power** — per-power-mode fan modes (Automatic, Maximum, Silent, Turbo, Custom), an optional active fan
  scheduler using PawnIO/OS temperatures, 10-point PCHIP fan curves and PL1/PL2 limits when exposed by firmware.
- **GPU switch** — firmware-reported modes (Integrated, MSHybrid, Dynamic, Discrete) with an explicit
  Apply & restart action.
- **System switches** — touchpad (Windows Precision Touchpad, Ctrl+Win+F24 without registry edits), camera
  (DCHU command 34 + saved state), Windows airplane mode (Radio Management COM), Windows key lock, Fn key lock,
  and Caps/Num/Scroll Lock switches.
- **Display & audio** — continuous blue-light filter, brightness, volume and mute controls; OSD with configurable
  opacity (50% by default).
- **Fn hotkeys** — reads Clevo `OutLog` hotkey events natively: F3 mode cycle, F6 microphone mute, F9 touchpad,
  F10 internal display off with wake handling, F11 airplane mode, plus brightness and keyboard backlight events.
  The Fn Keys page shows the firmware-defined mapping and live events. Remapping is firmware/EC-defined; Control
  Center exposes no generic Fn remapping API.
- **Lighting** — per-key or multi-zone RGB keyboard control with an animated blank-keycap keyboard preview, and a
  12-segment Control Center-style light bar preview when supported.
- **Battery** — capacity details, charge/discharge power and charging modes (100%, Recommended 70–80%, Custom)
  with read-back verification.
- **System information** — click the model badge in the title bar for BIOS, EC firmware, SMBIOS serial number,
  UUID, board, CPU/GPU, ACPI bridges and driver details.
- **Settings** — three languages, theme, startup behavior, elevated-only auto-start, OSD opacity, CC shield,
  import-and-clean of old Control Center configuration, and driver setup status.
- **Updates & About** — GitHub Releases checks, built-in changelog, project link and donation QR popup.

## Compatibility & scope

Targets Clevo laptops with an Insyde ACPI Bridge (`ACPI\CLV0001`, `ACPI\CLV0002` and `InsydeDCHU.dll`). Both
bridges are detected and shown in Settings. Model, firmware and EC differences are handled by capability probing;
anything that cannot be confirmed is hidden. Non-Insyde Clevo models are not supported.

`InsydeDCHU.dll` is resolved at runtime from the installed `CCDCHUService` package or the Control Center DCHU
folder instead of being bundled. Flexikey macros and CPU/GPU overclocking are intentionally not implemented.

## Download

Download the latest installer from [GitHub Releases](https://github.com/1582130940/ClevoOpenControl/releases/latest).

The FluentSetup installer bundles the .NET 11 Desktop Runtime when needed and installs the setup helper, which
installs/updates/skips PawnIO, updates matching AcpiBridge drivers, removes strictly older matching packages, and
registers the elevated logon task.

## Build

All build tools are kept in the working directory and ignored by git (or use any installed .NET 11 SDK).
The repository layout is:

```text
ClevoOpenControl\             application
ClevoOpenControl.SetupHelper\ setup helper
installer\                    FluentSetup project
scripts\                      build and dependency scripts
```

```powershell
# Optional: fetch PawnIO installer + copy local AcpiBridge driver payload into installer\payload\drivers
.\scripts\fetch-deps.ps1

# Build app + setup helper into publish\app (uses .tools\dotnet if present, otherwise `dotnet` from PATH)
.\scripts\build.ps1

# Build the installer (requires the FluentSetup CLI)
fsetup build .\installer\fluentsetup.json -D Version=0.0.0.8 -D PawnIOVersion=2.2.0.0
```

Requirements: Windows 10 1809+ / Windows 11 x64 and the .NET 11 SDK. For UI work only:

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Safe mode loads no hardware DLL and writes no hardware settings. Version format: `0.0.0.8 <8-char commit id>`.

## Warnings

- EC/ACPI writes can destabilize a laptop. Only use features shown on hardware you own; fan curves, GPU switching,
  charging thresholds and driver updates are applied at your own risk.
- Do not run Clevo Open Control and Control Center simultaneously; enable the CC shield or use import-and-clean.
- `CCDCHUService` belongs to the AcpiBridge driver package and is intentionally kept so `InsydeDCHU.dll` works.
- GPU switching and cleanup may require a restart. Nothing restarts without confirmation.

## Donation

If Clevo Open Control has been helpful, scan the QR code below to support the author:

![Donation QR code](ClevoOpenControl/Assets/Donate/donate.png)

- GitHub Sponsors: <https://github.com/sponsors/1582130940>
- Bug reports and capability dumps via GitHub Issues are welcome.

## License

This project is licensed under the GNU General Public License v3.0 or later. See [LICENSE](LICENSE) and
[NOTICE.md](NOTICE.md) for third-party components.
