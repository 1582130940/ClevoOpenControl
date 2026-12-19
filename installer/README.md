# Installer

The installer is built with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Payload files

Driver payloads are committed under `drivers\`:

- `PawnIO_setup.exe` — PawnIO 2.2.0 installer for Intel and supported AMD telemetry modules (LGPL-2.1-or-later)
- `PawnIO.version` — expected PawnIO version `2.2.0.0`
- `AcpiBridge1\` — `ACPI\CLV0002` package (unmodified OEM package)
- `AcpiBridge\` — `ACPI\CLV0001` package (unmodified OEM package)
- `DCHU\InsydeDCHU.dll` — newer package-capable DCHU interface copied into the app directory (unmodified OEM binary; includes `SetDCHU_DataEx`)

The AcpiBridge and DCHU payloads are required for EC/DCHU communication and are not covered by the project's GPL
license; OEM terms apply. PawnIO's license text ships in `PawnIO\COPYING.txt`. Vendor GPU libraries (`nvidia-smi`,
`nvapi64.dll`/`nvml.dll`, `atiadlxx.dll`, `ControlLib.dll`) are not bundled; see `docs/PLATFORM.md` for the full
dependency and OS version matrix.

## Build

From the repository root:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

This downloads the portable .NET 11 SDK and FluentSetup CLI into `.tools\`, publishes the app and setup helper into
`publish\app`, copies the driver payloads and creates `installer\dist\ClevoOpenControl-<version>-Setup.exe`.
`scripts\build.ps1 -Installer` runs `setup-env.ps1` automatically when the toolchain is missing. Nothing is installed
system-wide.

To refresh the driver payload from local OEM packages, run `scripts\fetch-deps.ps1`.

When the .NET 11 Desktop Runtime is missing, FluentSetup downloads Microsoft's official installer
(`requirements.dotNet[0].download`, signature checked) and installs it silently. If the download or installation
fails, setup stops and shows the official .NET download page (`helpUrl`) so the runtime can be installed manually
and setup rerun. The setup helper (`afterInstall`) runs on both first install and updates to verify the private DCHU
file and repair the AcpiBridge/CCDCHUService driver components; the private DCHU file is installed with the app and is
never replaced from the older copy inside the AcpiBridge1 driver package.

Before any driver action runs, setup calls `ClevoOpenControl.SetupHelper.exe --check-acpi`. The helper reads the
hardware IDs from the bundled `AcpiBridge.Inf` and `AcpiBridge1.Inf`, requires both `ACPI\CLV0001` and `ACPI\CLV0002`
in the PnP registry, and otherwise shows an unsupported-hardware notice, fails the action and makes FluentSetup roll
back the installed files, shortcuts and registration. The check itself writes no logs or user data files.

## Installer actions

- Installs the app, setup helper and dependencies into `%ProgramFiles%\Clevo Open Control`.
- Runs `ClevoOpenControl.SetupHelper.exe --check-acpi` first; missing ACPI hardware cancels and rolls back the install.
- Runs `ClevoOpenControl.SetupHelper.exe --silent` to check the app-private `DCHU\InsydeDCHU.dll`, the
  `ACPI\CLV0001` and `ACPI\CLV0002` devices and their drivers, `CCDCHUService` and PawnIO (Intel CPUs and
  AMD family 17h–1Ah CPUs). The older `InsydeDCHU.dll` inside `drivers\AcpiBridge1` is installed only for
  `CCDCHUService` and is not used to replace the app-private copy.
- Installs PawnIO when missing, updates it when older and skips it when current; other CPU platforms skip PawnIO
  because no matching telemetry module is bundled. The installer minimum is Windows 10 build 17763 (1809);
  `pnputil /add-driver` requires Windows 10 1607+ and the app's GPU restart feature requires Windows 10 2004+.
- Handles AcpiBridge and AcpiBridge1 independently, installing newer matching drivers and removing strictly older
  leftover packages with the same original INF name.
- Treats exit code 3010 and "restart required" output as success and reports that Windows must restart.
- Registers the elevated `ClevoOpenControl` Task Scheduler logon task.
- Uninstall removes the task and `%LocalAppData%\ClevoOpenControl`; in-place updates keep settings and trend history.

The setup helper also provides a localized Fluent interface, launched with `--interactive --lang zh-CN` or from
Settings, with component and driver status, progress, log copy and re-check. It reads the same `Assets\Lang\*.json`
resources and language manifest as the main app. It writes `setup-helper.log` only when a step fails or is incomplete;
successful runs keep the log in the UI only.

## Scripts

- `installer\scripts\cc-shield.ps1` — stops Control Center processes and disables its startup hooks and tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — uninstalls Control Center packages and classic
  installations, then removes leftover services, folders and unsupported configuration.
