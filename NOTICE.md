# Third-party notices

Clevo Open Control is licensed under the GNU General Public License v3.0 or later; see `LICENSE`. The project is an
independent community work and is not affiliated with, endorsed by, or sponsored by Clevo, Insyde, Intel, NVIDIA, or
any other OEM or ODM. All product names and trademarks belong to their respective owners.

The following third-party components are used or bundled:

- **[Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/)** 2.7.2 — MIT License.
- **[windows-rs (windows-sys)](https://github.com/microsoft/windows-rs)** 0.101.0 — MIT OR Apache-2.0 License. Official
  Rust bindings for Win32 used by `native/crates/coc-win32` for process priority, EcoQoS, memory priority,
  working-set trimming, idle time and AC power status.
- **[Lucide](https://github.com/lucide-icons/lucide)** — ISC License; Feather-derived icons are also covered by the
  MIT License. Retained line icons for GPU, fan and wind symbols in `VectorIcon`.
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — MIT License. Monochrome Regular
  outline and fill glyphs rendered by the single `VectorIcon` table for the sidebar, tray, title bar, cards, OSD and
  Setup Helper; only the OSD lock-key letter glyphs are original paths in the same table. Color SVG assets are
  rendered unchanged through Microsoft's `SvgImageSource`.
- **[Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** 2.005R — SIL Open Font License 1.1,
  Copyright 2014–2025 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source'. `SourceHanSansCN-VF.ttf`
  (China subset) and `SourceHanSansTW-VF.ttf` (Taiwan subset) are bundled unmodified as the application UI fonts
  in `ClevoOpenControl.UI/Assets/Fonts` and copied beside the published app; Simplified Chinese uses the
  CN-first stack, Traditional Chinese uses the TW-first stack, and the license text is retained as
  `SourceHanSans_LICENSE.txt` in the same folder.
- **[NAudio.Wasapi and NAudio.Core](https://github.com/naudio/NAudio)** 3.4.0 — MIT License.
- **[TaskScheduler](https://github.com/dahall/TaskScheduler)** 2.12.2 — MIT License.
- **[System.Management](https://learn.microsoft.com/dotnet/api/system.management)** 11.0.1 — MIT License.
- **[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** 0.9.6 — Mozilla Public
  License 2.0. Used unmodified as a NuGet dependency for fallback CPU, GPU, memory, motherboard and storage sensors.
  Source is available at the upstream repository. It loads vendor libraries supplied by the installed GPU driver (`nvapi64.dll`/`nvml.dll`,
  `atiadlxx.dll`, `ControlLib.dll`); those libraries are not bundled.
- **[FluentSetup](https://github.com/TIANLI0/FluentSetup)** 1.6.1 — MIT License. Used to build the installer.
- **[Rust](https://www.rust-lang.org/)** — MIT / Apache-2.0 licenses. Portable compiler toolchain used to build
  `coc_native.dll`; the toolchain itself is not redistributed.
- **[GNU binutils](https://www.gnu.org/software/binutils/)** 2.47 — GPL-3.0-or-later licenses. Portable assembler
  and import-library tool used by the Rust GNU target during builds; not redistributed.
- **[PawnIO](https://github.com/namazso/PawnIO)** — LGPL-2.1-or-later. PawnIO 2.2.0 is bundled as
  `drivers\PawnIO_setup.exe`; its download is pinned and verified by SHA-256 in `scripts/fetch-deps.ps1`.
- **[PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)** — LGPL-2.1-or-later. Signed modules
  `IntelPCHThermal.bin`, `IntelOOBMSM.bin`, `IntelMSR.bin`, `SmbusI801.bin`, `AMDFamily17.bin` and `LpcACPIEC.bin` are distributed
  in `ClevoOpenControl/Assets/PawnIO`; the upstream license text is in `ClevoOpenControl/Assets/PawnIO/COPYING.txt`.
- **[.NET Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)** — MIT License. Published self-contained
  with the application; no separate runtime installation is required.
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** by y4Nkk — GPL-3.0-or-later. The keycap
  geometry and 120-LED layout facts in `ClevoOpenControl.UI/Controls/PerKeyLayout.cs` and related protocol notes were derived from this
  project.

## Vendor and OEM binary payloads

`drivers\AcpiBridge\*`, `drivers\AcpiBridge1\*` and `drivers\DCHU\InsydeDCHU.dll` contain unmodified OEM AcpiBridge
driver packages and the DCHU interface, redistributed for device compatibility and driver repair. These components
are required because the EC/DCHU interface is not exposed by native Windows APIs. Copyright and all other rights
remain with their respective owners and licensors. These binaries are not covered by this project's
GPL-3.0-or-later license; the original OEM license terms apply. Distributors are responsible for confirming that the
OEM terms permit redistribution of these unmodified packages. No ownership is claimed over these binaries, drivers,
firmware or trademarks. See `docs/PLATFORM.md` for the dependency and licensing summary.

`drivers\PawnIO_setup.exe` is the unmodified PawnIO installer redistributed for installation and repair. It is
subject to the PawnIO license, LGPL-2.1-or-later. See https://github.com/namazso/PawnIO and
`ClevoOpenControl/Assets/PawnIO/COPYING.txt`.

## Reference projects and attribution

The following community projects were studied for protocol details, hardware capability research and UI reference:

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** by LenovoLegionToolkit-Team — UI layout, card rows,
  navigation, service and client architecture, and status-dot styling.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** by DeviceIoControl — legacy DCHU command 103 keyboard
  protocol and keyboard type identification.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** by xukuncai-hub — DCHU 15-color keyboard effects, fan
  offset and turbo flags, and `CLEVO_GET` WMI fallback.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** by XiaoQing235 — per-fan PK04(1)/0xC1 duty protocol,
  firmware auto restore and fan control safety research.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** by ChuTTy32 — Clevo ACPI and WMI interface and lighting reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** by 55openoi — wake-free GPU D3 state detection, selectable
  telemetry interval and EcoQoS while hidden in the tray.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** by yctfjsdjb — CPU core unparking, HAGS toggle and blue-light filter
  reapplication after display changes.
- **[THRM](https://github.com/TIANLI0/THRM)** by TIANLI0 — trend hover readout, drag-selected time range, zoom reset and
  append-only history persistence.
- **[clevo-cc-linux](https://github.com/aipno/clevo-cc-linux)** by aipno — page 7 V0/V1 capability layout, read-only GCMD
  fallback and Rust workspace structure.
- **[Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux)** by BoringNeko — Clevo Control Center 3.0
  Linux protocol reference.
- **[custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app)**
  by Ömer Faruk BORAN — page 7 capability bit map used to cross-check turbo fan and fan offset gating.
- **[ClevoThermal](https://github.com/ren85688/ClevoThermal)** by ren85688 — WMI fan backend reference and PCIe ASPM cooling
  research.
- **[Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper)** by xyg-xjzzqy and xukuncai — anti-dust, thermal cutoff and FlexiCharger preset
  research.

The complete reviewed list, absorption timeline and TUXEDO review are in `docs/UPSTREAMS.md`.

## Lucide icons — ISC License

Copyright (c) 2026 Lucide Icons and Contributors

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

## MIT License

- [Feather-derived Lucide icons](https://github.com/lucide-icons/lucide/blob/1.94.0/LICENSE): Copyright (c) 2013-present Cole Bemis
- [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons/blob/main/LICENSE): Copyright (c) 2020 Microsoft Corporation
- [NAudio](https://github.com/naudio/NAudio/blob/v3.4.0/LICENSE): Copyright 2008-2026 Mark Heath
- [System.Numerics.Tensors](https://github.com/dotnet/runtime): Copyright (c) .NET Foundation and Contributors. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
