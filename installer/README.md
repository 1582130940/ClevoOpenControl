# Installer

The installer is generated with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Preparing the payload

Driver payloads are committed to the repository under `drivers\`:

- `PawnIO_setup.exe` — pinned PawnIO 2.2.0 installer (SHA-256 verified when refreshed)
- `PawnIO.version` — expected PawnIO version (`2.2.0.0`)
- `AcpiBridge1\` — `ACPI\CLV0002` package (`AcpiBridge1.Inf`, `.Sys`, `.cat`, `InsydeDCHU.dll`, `DCHUService.exe`, `WakePanelUp_Hook.exe`)
- `AcpiBridge\` — `ACPI\CLV0001` package (`AcpiBridge.Inf`, `.Sys`, `.cat`)
- `DCHU\InsydeDCHU.dll` — package-capable DLL copied into the app's own `DCHU\` directory

## One-click build

From the repository root:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

This downloads the portable .NET 11 SDK and FluentSetup CLI into `.tools\` (ignored by git), publishes the WPF app
(with `ClevoOpenControl.Core.dll`) and setup helper into `publish\app`, copies `drivers\` and `DCHU\`, and creates
`installer\dist\ClevoOpenControl-<version>-Setup.exe`. `scripts\build.ps1 -Installer` also runs `setup-env.ps1`
automatically if the local toolchain is missing. Nothing is installed system-wide.

To only refresh the driver payload from local OEM packages (for example after a firmware/driver update), run
`scripts\fetch-deps.ps1`.

FluentSetup requires the .NET 11 Desktop Runtime on the target machine; `installer\fluentsetup.json` configures it as
a signed `.NET` download from Microsoft when missing.

## What the installer does

- Installs `ClevoOpenControl.exe`, the setup helper and runtime dependencies into `%ProgramFiles%\Clevo Open Control`.
- Runs `ClevoOpenControl.SetupHelper.exe --silent`:
  - Checks required components: `DCHU\InsydeDCHU.dll`, `ACPI\CLV0001`/`ACPI\CLV0002` devices and bound drivers,
    `CCDCHUService` (started when present), and PawnIO.
  - **PawnIO**: installs when missing, updates when older, skips when current.
  - **AcpiBridge**: handles `ACPI\CLV0001` and `ACPI\CLV0002` independently, installs newer matching INFs, and removes
    strictly older packages with the same original INF name that are not bound to either device.
  - Treats exit code 3010 / "restart required" output as success and reports that Windows must be restarted.
- Registers the elevated `ClevoOpenControl` Task Scheduler logon task (Highest run level); no non-elevated Run-key
  fallback is used.
- Uninstall removes the task and `%LocalAppData%\ClevoOpenControl`; in-place updates keep settings and the rolling
trend history (at most three hours) under that folder.

The setup helper also provides a localized Fluent GUI (`--interactive --lang zh-CN` or launched from Settings) with
component/driver status, progress, log copy and re-check.

## Standalone scripts

- `installer\scripts\cc-shield.ps1` — stops CC processes and disables CC startup hooks/tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — uninstalls CC UWP/AppX packages and classic installer/MSI
  entries first, then removes leftover services, folders and unsupported configs.
