# Third-party notices

Clevo Open Control is licensed under the GNU General Public License v3.0 or later (see `LICENSE`).
The project is an independent community work and is not affiliated with, endorsed by, or sponsored by
Clevo, Insyde, Intel, NVIDIA, or any other OEM/ODM. All product names and trademarks remain the property
of their respective owners.

The following third-party components are used or bundled:

- **[WPF UI](https://github.com/lepoco/wpfui)** 4.3.0 — MIT License.
- **[NAudio.Wasapi](https://github.com/naudio/NAudio)** 22.0.0 — MIT License.
- **[TaskScheduler](https://github.com/dahall/TaskScheduler)** 2.12.2 — MIT License.
- **[System.Management](https://learn.microsoft.com/dotnet/api/system.management)** 11.0.1 — MIT License.
- **[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** 0.9.6 — Mozilla Public
  License 2.0 (MPL-2.0). Used unmodified as a NuGet dependency for supplemental GPU sensors (GPU memory junction
  temperature and fallbacks). Source is available at the upstream repository above.
- **[FluentSetup](https://github.com/TIANLI0/FluentSetup)** 1.6.1 — used to build the installer; MIT License.
- **[PawnIO](https://github.com/namazso/PawnIO)** — LGPL-2.1-or-later. PawnIO 2.2.0 is bundled in
  `drivers\PawnIO_setup.exe` and verified by SHA-256.
- **[PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)** — LGPL-2.1-or-later. Signed modules
  `IntelPCHThermal.bin`, `IntelOOBMSM.bin`, `IntelMSR.bin` and `SmbusI801.bin` are distributed in `ClevoOpenControl/Assets/PawnIO`;
  the upstream license text is included in `ClevoOpenControl/Assets/PawnIO/COPYING.txt`.
- **[.NET Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)** — MIT License, bundled by FluentSetup
  when required.
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** — GPL-3.0-or-later. The per-key
  keyboard keycap geometry/120-LED layout facts in `Controls/PerKeyLayout.cs` and protocol notes were derived from
  this GPL-3.0 project.

## Vendor / OEM binary payloads

`drivers\AcpiBridge\*`, `drivers\AcpiBridge1\*` and `drivers\DCHU\InsydeDCHU.dll` contain the unmodified
OEM AcpiBridge driver packages and DCHU interface redistributed for device compatibility and driver repair.
Copyright and all other rights in these binaries remain with their respective owners and licensors. They are
**not** covered by this project's GPL-3.0-or-later license; the original OEM license terms apply. No ownership
is claimed over these binaries, drivers, firmware, or trademarks.

`drivers\PawnIO_setup.exe` is the unmodified PawnIO installer redistributed for installation/repair; it is
subject to the PawnIO license (LGPL-2.1-or-later for PawnIO and its modules). See
https://github.com/namazso/PawnIO and the license text in `ClevoOpenControl/Assets/PawnIO/COPYING.txt`.

## Reference projects and attribution

The following community projects were studied for protocol details, hardware capability research, UI structure,
and behavior reference. Their source code is not bundled unless explicitly listed above:

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI layout, Fluent
  card rows, navigation, service/client architecture and README style inspiration.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — legacy DCHU command 103 keyboard
  protocol and KB type identification reference.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU 15-color keyboard effects,
  fan offset/turbo flags and `CLEVO_GET` WMI fallback reference.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — direct per-fan duty protocol
  (PK04(1)/0xC1), firmware auto restore and fan control ownership research.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI interface and lighting reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — design ideas only: wake-free dGPU D3 state
  detection, selectable telemetry polling interval, EcoQoS while hidden in the tray.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — design ideas only: Windows CPU core unparking, HAGS
  toggle, blue-light filter re-application after display changes.
- **[THRM](https://github.com/TIANLI0/THRM)** — interaction ideas only: trend hover readout, opaque tooltip card,
  drag-selected time range and double-click zoom reset.

No code or binary from these reference projects is included in Clevo Open Control. LibreHardwareMonitorLib is the
only library consumed from this list and is used as an unmodified NuGet package under MPL-2.0.
