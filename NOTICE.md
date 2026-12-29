# Third-party Notices

Clevo Open Control is licensed under the GNU General Public License v3.0 or later; see `LICENSE`.
This project is an independent community work and is not affiliated with, endorsed by, or sponsored
by Clevo, Insyde, Intel, NVIDIA, or any other OEM or ODM. All product names and trademarks belong to
their respective owners.

## Third-party Components

- **[Windows App SDK (WinUI)](https://learn.microsoft.com/windows/apps/windows-app-sdk/)** 2.7.2 — MIT License.
- **[windows-rs (`windows-sys`)](https://github.com/microsoft/windows-rs)** 0.101.0 — MIT OR Apache-2.0 License.
- **[Lucide](https://github.com/lucide-icons/lucide)** 1.94.0 — ISC License (Feather-derived icons also MIT License). Retained GPU, fan and wind glyphs.
- **[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)** — MIT License. Monochrome Regular glyphs and color SVG assets.
- **[Source Han Sans](https://github.com/adobe-fonts/source-han-sans)** 2.005R — SIL Open Font License 1.1,
  Copyright 2014–2025 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source'.
  `SourceHanSansCN-VF.ttf` and `SourceHanSansTW-VF.ttf` are bundled unmodified under
  `ClevoOpenControl.UI/Assets/Fonts` with `SourceHanSans_LICENSE.txt`.
- **[NAudio.Wasapi and NAudio.Core](https://github.com/naudio/NAudio)** 3.4.0 — MIT License.
- **[TaskScheduler](https://github.com/dahall/TaskScheduler)** 2.12.2 — MIT License.
- **[System.Management](https://learn.microsoft.com/dotnet/api/system.management)** 11.0.1 — MIT License.
- **[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** 0.9.6 — Mozilla Public
  License 2.0 (unmodified NuGet dependency; loads installed GPU vendor libraries without bundling them).
  Transitive dependencies shipped unmodified:
  - **[BlackSharp.Core](https://www.nuget.org/packages/BlackSharp.Core/1.0.7)** 1.0.7 — MPL-2.0.
  - **[DiskInfoToolkit](https://www.nuget.org/packages/DiskInfoToolkit/1.1.2)** 1.1.2 — MPL-2.0.
  - **[RAMSPDToolkit-NDD](https://www.nuget.org/packages/RAMSPDToolkit-NDD/1.4.2)** 1.4.2 — MPL-2.0.
  - **[HidSharp](https://www.nuget.org/packages/HidSharp/2.6.4)** 2.6.4 — Apache-2.0, Copyright 2010–2025 James F. Bellinger.
- **[FluentSetup](https://github.com/TIANLI0/FluentSetup)** 1.6.1 — MIT License (installer builder).
- **[Rust](https://www.rust-lang.org/)** — MIT / Apache-2.0 (build toolchain; not redistributed).
- **[GNU binutils](https://www.gnu.org/software/binutils/)** 2.47 — GPL-3.0-or-later (build tool; not redistributed).
- **[PawnIO](https://github.com/namazso/PawnIO)** 2.2.0 — LGPL-2.1-or-later (`drivers\PawnIO_setup.exe`, SHA-256 verified in `scripts/fetch-deps.ps1`).
- **[PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)** — LGPL-2.1-or-later (`IntelPCHThermal.bin`, `IntelOOBMSM.bin`, `IntelMSR.bin`, `SmbusI801.bin`, `AMDFamily17.bin`, `LpcACPIEC.bin` under `ClevoOpenControl/Assets/PawnIO`; license in `COPYING.txt`).
- **[.NET Runtime](https://dotnet.microsoft.com/download/dotnet/11.0)** — MIT License (published self-contained).
- **[Colorful Control Center](https://github.com/y4Nkk/colorful-control-center)** by y4Nkk — GPL-3.0-or-later. Keycap geometry and 120-LED layout facts in `PerKeyLayout.cs`.

## Vendor and OEM Binary Payloads

`drivers\AcpiBridge\*`, `drivers\AcpiBridge1\*` and `drivers\DCHU\InsydeDCHU.dll` are unmodified OEM
packages redistributed for device compatibility and driver repair. Copyright and all other rights
remain with their respective owners and licensors; these binaries are not covered by this project's
GPL-3.0-or-later license. Distributors are responsible for confirming OEM redistribution terms. No
ownership is claimed over any vendor binary, driver, firmware or trademark. See `docs/PLATFORM.md`.

`drivers\PawnIO_setup.exe` is the unmodified PawnIO installer under LGPL-2.1-or-later. See
https://github.com/namazso/PawnIO and `ClevoOpenControl/Assets/PawnIO/COPYING.txt`.

## Reference Projects and Attribution

The following projects were studied for protocol, hardware capability and UI design (full list in
`docs/UPSTREAMS.md`):

- **[Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit)** — UI layout, navigation and service structure.
- **[CppKeyboardColour](https://github.com/DeviceIoControl/CppKeyboardColour)** — legacy DCHU 103 keyboard protocol.
- **[Clevo Control Panel](https://github.com/xukuncai-hub/ClevoControlPanel)** — DCHU lighting, fan offset/turbo and `CLEVO_GET` fallback.
- **[ClevoFanControl](https://github.com/XiaoQing235/ClevoFanControl)** — PK04(1)/`0xC1` duty protocol and fan safety.
- **[clevo-light](https://github.com/ChuTTy32/clevo-light)** — Clevo ACPI/WMI lighting reference.
- **[ColorfulToolkit](https://github.com/55openoi/ColorfulToolkit)** — wake-free GPU D3 detection, sampling interval and EcoQoS.
- **[p15-control](https://github.com/yctfjsdjb/p15-control)** — core unparking, HAGS toggle and blue-light filter reapplication.
- **[THRM](https://github.com/TIANLI0/THRM)** — trend charts/persistence, IPC timeouts/bounded queues and LHM supervision.
- **[clevo-cc-linux](https://github.com/aipno/clevo-cc-linux)** / **[Clevo-cc30-linux](https://github.com/BoringNeko/Clevo-cc30-linux)** — page 7 capability layout and CC 3.0 protocol reference.
- **[custom-clevo-laptop-controller-windows-app](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app)** — page 7 capability bit map cross-check.
- **[ClevoThermal](https://github.com/ren85688/ClevoThermal)** — WMI/integer fan backend and PCIe ASPM reference.
- **[Clevo-Helper](https://github.com/xyg-xjzzqy/Clevo-Helper)** — anti-dust, thermal cutoff and FlexiCharger reference.

## Lucide Icons — ISC License

Copyright (c) 2026 Lucide Icons and Contributors

Permission to use, copy, modify, and/or distribute this software for any
purpose with or without fee is hereby granted, provided that the above
copyright notice and this permission notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING FROM,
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

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
