# Third-party notices

Clevo Open Control is licensed under the GNU General Public License v3.0 or later (see `LICENSE`).
The following third-party components are used or bundled:

- **WPF UI** (https://github.com/lepoco/wpfui) 4.3.0 — MIT License.
- **Octokit** (https://github.com/octokit/octokit.net) 14.0.0 — MIT License.
- **NAudio.Wasapi** (https://github.com/naudio/NAudio) 22.0.0 — MIT License.
- **TaskScheduler** (https://github.com/dahall/TaskScheduler) 2.12.2 — MIT License.
- **System.Management** (Microsoft .NET) 11.0.1 — MIT License.
- **FluentSetup** (https://github.com/TIANLI0/FluentSetup) 1.6.1 — used to build the installer; MIT License.
- **PawnIO** (https://github.com/namazso/PawnIO) — LGPL-2.1-or-later. PawnIO 2.2.0 is bundled in `drivers\PawnIO_setup.exe` and verified by SHA-256.
- **PawnIO.Modules** (https://github.com/namazso/PawnIO.Modules) — LGPL-2.1-or-later. Signed modules
  `IntelPCHThermal.bin`, `IntelOOBMSM.bin` and `IntelMSR.bin` are distributed in `ClevoOpenControl/Assets/PawnIO`;
  the upstream license text is included in `ClevoOpenControl/Assets/PawnIO/COPYING.txt`.
- **.NET Desktop Runtime** — MIT License, bundled by FluentSetup when required.
- **Colorful Control Center** (https://github.com/y4Nkk/colorful-control-center) — GPL-3.0-or-later. The per-key
  keyboard keycap geometry/120-LED layout facts in `Controls/PerKeyLayout.cs` and protocol notes were derived from
  this GPL-3.0 project.
- **OEM driver payloads** — `drivers\AcpiBridge`, `drivers\AcpiBridge1`, `drivers\DCHU` and `drivers\PawnIO_setup.exe`
  contain the original Clevo/Insyde AcpiBridge driver packages and the PawnIO installer redistributed unmodified for
  device compatibility and driver repair. All rights remain with their respective owners; `drivers\PawnIO_setup.exe`
  is subject to the PawnIO license.

Architectural inspiration was drawn from Lenovo Legion Toolkit and community Clevo control projects; no code from
those projects is bundled.
