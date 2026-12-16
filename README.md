# Clevo Open Control

An independent, open-source control panel for Clevo laptops with an Insyde ACPI bridge.
Built with .NET 11 and WPF UI, it reads and controls the same EC/ACPI interfaces used by
Clevo Control Center while keeping every hardware feature capability-gated.

> **Disclaimer** — Clevo Open Control is **not affiliated with, endorsed by, sponsored by, or
> associated with Clevo, Insyde, Intel, NVIDIA, or any notebook OEM**. All product names and
> trademarks belong to their respective owners. This is a community project developed by
> reverse-engineering the locally installed Control Center components. Use it at your own risk.

## Features

- **Unified Dashboard** — live CPU/GPU/NPU telemetry, fan RPM, temperatures (when readable),
  power, VRAM, PCH/battery status, memory usage and C: drive usage/temperature are combined
  with the basic controls on one page, inspired by Lenovo Legion Toolkit's dashboard layout.
- **Performance modes** — Quiet, Entertainment and Performance written through the EC/DCHU
  interface and controllable from the tray menu.
- **Windows power mode** — AC and battery Windows 11 power modes (Best power efficiency /
  Balanced / Best performance) synced with Windows Settings using the same overlay API and
  registry values as Lenovo Legion Toolkit.
- **Fan control** — per-power-mode fan modes (Automatic / Maximum / Silent / Turbo / Custom),
  plus a 10-point custom fan curve editor per fan using the Clevo fan-table layout. The curve
  view uses monotone cubic (PCHIP) interpolation, and an optional low-latency scheduler polls
  temperatures every 0.5 s with rate-limited transitions to avoid the original Control Center
  fan lag while keeping speed changes smooth.
- **GPU switch** — Integrated / MSHybrid-Dynamic / Discrete when the device reports the
  capability, with an explicit restart prompt.
- **System switches** — touchpad, camera, airplane mode, Windows-key lock, Fn-key lock and
  read-only Caps/Num/Scroll Lock status.
- **Display & audio** — blue-light filter (0–10), brightness (0–100), volume and mute.
- **Lighting** — per-key or multi-zone RGB control: brightness (0–4), speed (1–3), effects
  (Wave, Breathe, Blink, Random, Scan, Ripple, Snake, Fn, Fade in/out, Custom), random/custom
  variants, sleep timer, default color and palette. Light bar controls appear only when the
  device reports a light bar.
- **Battery** — charge level, status, capacities, charge/discharge power, and FlexiCharger
  modes (Maximum / Recommended / Custom) written through EC to BIOS.
- **Settings** — English / Simplified Chinese / Traditional Chinese (follows Windows by
  default), dark/light/system theme, OSD (lock keys, volume keys, mode changes), start
  minimized, show-on-startup, elevated auto-start, CC shield / deep clean, update checks
  against GitHub Releases. The CC shield is enabled by default: it terminates Control Center
  on startup, disables its launch hooks, and keeps a lightweight guard running to prevent
  CC from respawning while Clevo Open Control is active.
- **Compatibility** — imports existing Control Center registry settings and
  `C:\ComboKey\profile_Fan.xml`. Flexikey macros and CPU/GPU overclocking are intentionally
  **not** implemented; their old configs can be removed with one click.
- **Safety** — hardware access is read-only during capability probing; every mutating
  operation is an explicit user action, guarded by `InsydeDCHU.dll` availability and
  capability flags.

## Compatibility & scope

This project targets **Clevo laptops with an Insyde ACPI Bridge** (`ACPI\CLV0001`,
`ACPI\CLV0002` and `InsydeDCHU.dll`). Both ACPI bridge devices are detected at runtime and
shown with their driver versions in Settings; the setup helper supports both matching OEM
INF packages (`AcpiBridge.Inf` for `CLV0001`, `AcpiBridge1.Inf` for `CLV0002`). It was developed by analysing the interface of
the Clevo X58xWNx Control Center packages (CC 3.0 / CC 4.0), but every machine differs:
capability detection decides which pages, switches, fan modes and lighting effects are shown.
Anything that cannot be confirmed is hidden rather than guessed. Other EC-only or non-Insyde
Clevo models are not supported.

The app runs as administrator (required for EC/ACPI and driver access) and defaults to
starting minimized to tray with auto-start enabled; both are configurable in Settings.

## Download

Grab the latest installer from the [GitHub Releases page](https://github.com/1582130940/ClevoOpenControl/releases/latest).

The FluentSetup installer bundles the .NET 11 Desktop Runtime when needed, installs
`ClevoOpenControl.SetupHelper.exe`, and on install:

- installs **PawnIO** when missing, updates when older than the bundled version, and skips
  when the installed version is already current;
- updates the **Clevo Insyde AcpiBridge** driver only when a newer bundled INF matches the
  hardware present on the machine, then removes strictly older matching driver packages;
- registers the elevated logon task for auto-start (optional).

## Used frameworks and libraries

- [.NET 11](https://dotnet.microsoft.com/) — WPF desktop runtime
- [WPF UI](https://github.com/lepoco/wpfui) — Fluent design controls and theming
- [FluentSetup](https://github.com/TIANLI0/FluentSetup) — installer
- [Octokit](https://github.com/octokit/octokit.net) — GitHub Releases update checks
- [NAudio](https://github.com/naudio/NAudio) — CoreAudio volume/mute
- [TaskScheduler](https://github.com/dahall/TaskScheduler) — elevated logon auto-start
- [System.Management](https://learn.microsoft.com/dotnet/api/system.management) — WMI telemetry

Clevo Open Control also draws architectural inspiration from
[LenovoLegionToolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) and
other community Clevo control projects. No code from those projects is bundled.

## Building

Everything needed to compile is kept inside the working directory and is ignored by git:

```powershell
# 1. Place the portable .NET 11 SDK in .tools\dotnet (already present in this workspace)
# 2. Optional: fetch PawnIO installer + copy the local AcpiBridge driver payload
.\scripts\fetch-deps.ps1
# 3. Publish app + setup helper into publish\app
.\scripts\build.ps1
# 4. Build the FluentSetup installer (requires FluentSetup CLI)
fsetup build .\installer\fluentsetup.json -D Version=0.0.0.4 -D PawnIOVersion=2.2.0.0
```

Safe UI mode (no hardware DLL loads or writes; simulated telemetry):

```powershell
.\publish\app\ClevoOpenControl.exe --safe-mode --show
```

Version format: `0.0.0.4 <8-char commit id>` (for example `0.0.0.4 1234abcd`).

## Warnings

- **EC/ACPI writes can brick or destabilize a laptop.** Only use features shown by the app
  on hardware you own. Fan curves, GPU switching, charging thresholds and driver updates are
  applied at your own risk.
- Do not run Clevo Open Control and Control Center simultaneously; enable the built-in
  CC shield or use the deep-clean script.
- `CCDCHUService` belongs to the AcpiBridge driver package and is intentionally left running
  by the shield/cleanup tools so `InsydeDCHU.dll` continues to work.
- GPU switching and deep cleaning may require a restart. Nothing reboots without an explicit
  confirmation dialog.
- Firmware/driver updates can fail if the bundled INF does not match your exact hardware ID;
  the setup helper checks this before touching drivers.

## Donation

If this project is useful to you, consider supporting its development:

- GitHub Sponsors: <https://github.com/sponsors/1582130940>
- Share bug reports and hardware capability dumps via GitHub Issues — they help extend
  support to more Clevo Insyde models.

## License

MIT — see [LICENSE](LICENSE).
