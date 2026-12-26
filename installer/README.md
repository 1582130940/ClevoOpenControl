# Installer

The installer is built with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Payload files

Driver payloads are committed under `drivers\`:

- `PawnIO_setup.exe` — PawnIO 2.2.0 installer for Intel and supported AMD telemetry modules (LGPL-2.1-or-later)
- `PawnIO.version` — expected PawnIO version `2.2.0.0`
- `AcpiBridge1\` — `ACPI\CLV0002` package (unmodified OEM package)
- `AcpiBridge\` — `ACPI\CLV0001` package (unmodified OEM package)
- `DCHU\InsydeDCHU.dll` — package-capable DCHU interface copied into the app directory (unmodified OEM binary; includes `SetDCHU_DataEx`)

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
system-wide. Installer builds use a fresh temporary staging folder; `publish\app` is an incrementally refreshed
local-run mirror and is not swept, so keep stale files out of it when testing preview builds.

To refresh the driver payload from local OEM packages, run `scripts\fetch-deps.ps1`.

The app and setup helper are published self-contained with the .NET 11 runtime, so setup does not require or download
a separate .NET runtime. The setup helper (`afterInstall`) runs on both first install and updates to verify the
private DCHU file and repair the AcpiBridge/CCDCHUService driver components; the private DCHU file is installed with
the app and is never replaced from the older copy inside the AcpiBridge1 driver package.

For unattended installation, run `Setup.exe /quiet` or `/silent` from an elevated prompt. The bundled steps already
run without UI: `PawnIO_setup.exe -install -silent`, `pnputil.exe /add-driver ... /install`, `sc.exe start`, and
`ClevoOpenControl.SetupHelper.exe --silent`.

Before driver setup, `ClevoOpenControl.SetupHelper.exe --check-acpi` requires at least one present
`ACPI\CLV0001` or `ACPI\CLV0002` device. An unbound device qualifies; a stale registry entry does not.
No matching device or a failed query stops installation before driver changes. The check itself writes
no logs or user data. Both original driver packages ship unchanged, regardless of the machine used to build COC.

## Installer actions

- Installs the app, setup helper and dependencies into `%ProgramFiles%\Clevo Open Control`.
- Allows replacing a newer installed version with this package instead of stopping at the downgrade check.
- Updates automatically remove files recorded by the previous installation that are no longer part of the new
  package. `install.cleanup.removeFiles` also removes known untracked leftovers (the temporary logon marker and
  obsolete WPF-UI or WebView2 files) without sweeping unrelated files from the install folder.
- Runs `ClevoOpenControl.SetupHelper.exe --check-acpi` first; missing ACPI hardware cancels and rolls back the install.
- Runs `ClevoOpenControl.SetupHelper.exe --silent` to check the app-private `DCHU\InsydeDCHU.dll`, the
  detected bridges and their drivers, `CCDCHUService` for CLV0002 and PawnIO (Intel CPUs and
  AMD family 17h–1Ah CPUs). The older `InsydeDCHU.dll` inside `drivers\AcpiBridge1` is installed only for
  `CCDCHUService` and is not used to replace the app-private copy.
- Installs PawnIO when missing, updates it when older and skips it when current; other CPU platforms skip PawnIO
  because no matching telemetry module is bundled. The installer minimum is Windows 10 build 17763 (1809);
  `pnputil /add-driver` requires Windows 10 1607+ and the app's GPU restart feature requires Windows 10 2004+.
- Verifies each present binding independently. A restart request defers cleanup until a subsequent check.
- Checks for older packages of the same driver family even when no update is needed. Only verified, unused
  packages older than the current binding qualify. Windows can refuse removal; setup does not force it,
  uninstall devices or disable Windows Update.
- Applies the selected elevated logon task preference once per install or upgrade.
- Records an installation ID for the next profile check. Setup does not reset fan mode or apply power policies.
- Uninstall removes the task, installation markers and `%LocalAppData%\ClevoOpenControl`; in-place updates keep
  settings and trend history.

The setup helper also provides a localized Fluent interface, launched with `--interactive --lang zh-Hans` or from
Settings, with component and driver status, progress, log copy and re-check. It reads the same `Assets\Lang\*.json`
resources and language manifest as the main app. It writes `setup-helper.log` only when a step fails or is incomplete;
successful runs keep the log in the UI only.

## Scripts

- `installer\scripts\cc-shield.ps1` — stops Control Center processes and disables its startup hooks and tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — uninstalls Control Center packages and classic
  installations, then removes leftover services, folders and unsupported configuration.
