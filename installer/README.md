# Installer

The installer is built with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Payload files

Driver payloads are committed under `drivers\`:

- `PawnIO_setup.exe` — PawnIO 2.2.0 installer
- `PawnIO.version` — expected PawnIO version `2.2.0.0`
- `AcpiBridge1\` — `ACPI\CLV0002` package
- `AcpiBridge\` — `ACPI\CLV0001` package
- `DCHU\InsydeDCHU.dll` — DCHU interface copied into the app directory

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
and setup rerun. The setup helper (`afterInstall`) runs on both first install and updates to verify and repair the
driver and DCHU components.

Before any driver action runs, setup calls `ClevoOpenControl.SetupHelper.exe --check-acpi`. The helper reads the
hardware IDs from the bundled `AcpiBridge.Inf` and `AcpiBridge1.Inf`, requires both `ACPI\CLV0001` and `ACPI\CLV0002`
in the PnP registry, and otherwise shows an unsupported-hardware notice, fails the action and makes FluentSetup roll
back the installed files, shortcuts and registration. The check itself writes no logs or user data files.

## Installer actions

- Installs the app, setup helper and dependencies into `%ProgramFiles%\Clevo Open Control`.
- Runs `ClevoOpenControl.SetupHelper.exe --check-acpi` first; missing ACPI hardware cancels and rolls back the install.
- Runs `ClevoOpenControl.SetupHelper.exe --silent` to check `InsydeDCHU.dll`, the `ACPI\CLV0001` and `ACPI\CLV0002`
  devices and their drivers, `CCDCHUService` and PawnIO.
- Installs PawnIO when missing, updates it when older and skips it when current.
- Handles AcpiBridge and AcpiBridge1 independently, installing newer matching drivers and removing strictly older
  leftover packages with the same original INF name.
- Treats exit code 3010 and "restart required" output as success and reports that Windows must restart.
- Registers the elevated `ClevoOpenControl` Task Scheduler logon task.
- Uninstall removes the task and `%LocalAppData%\ClevoOpenControl`; in-place updates keep settings and trend history.

The setup helper also provides a localized Fluent interface, launched with `--interactive --lang zh-CN` or from
Settings, with component and driver status, progress, log copy and re-check. It reads the same `Assets\Lang\*.json`
resources and language manifest as the main app.

## Scripts

- `installer\scripts\cc-shield.ps1` — stops Control Center processes and disables its startup hooks and tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — uninstalls Control Center packages and classic
  installations, then removes leftover services, folders and unsupported configuration.
