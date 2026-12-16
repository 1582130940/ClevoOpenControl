# Installer

The installer is generated with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Preparing the payload

1. Run `scripts\fetch-deps.ps1` from the repository root, or place files manually under `installer\payload\drivers`:
   - `PawnIO_setup.exe` — pinned PawnIO 2.2.0 installer (SHA-256 verified by the script)
   - `PawnIO.version` — expected PawnIO version (`2.2.0.0`)
   - `AcpiBridge1\` — `ACPI\CLV0002` package (`AcpiBridge1.Inf`, `.Sys`, `.cat`, `InsydeDCHU.dll`, `DCHUService.exe`)
   - `AcpiBridge\` — `ACPI\CLV0001` package (`AcpiBridge.Inf`, `.Sys`, `.cat`)
   - `DCHU\InsydeDCHU.dll` — package-capable DLL copied into the app's own `DCHU\` directory
2. Run `scripts\build.ps1` — publishes into `publish\app`, copies `drivers\` and `DCHU\`, and omits debug symbols.
   The script uses the local `.tools\dotnet` SDK if present, otherwise `dotnet` from `PATH`.
3. Build the installer with FluentSetup:

   ```powershell
   fsetup build installer\fluentsetup.json -D Version=0.0.0.10 -D PawnIOVersion=2.2.0.0
   ```

## What the installer does

- Installs `ClevoOpenControl.exe` and runtime dependencies into `%ProgramFiles%\Clevo Open Control`.
- Requires the .NET 11 Desktop Runtime (downloaded by FluentSetup when missing; signed by `.NET`).
- Runs `ClevoOpenControl.SetupHelper.exe --silent`:
  - **PawnIO**: installs when missing, updates when older, skips when current.
  - **AcpiBridge**: handles `ACPI\CLV0001` and `ACPI\CLV0002` independently, installs newer matching INFs, and removes
    strictly older packages with the same original INF name that are not bound to either device.
- Registers the elevated `ClevoOpenControl` Task Scheduler logon task (Highest run level); no non-elevated Run-key
  fallback is used.
- Uninstall removes the task and `%LocalAppData%\ClevoOpenControl`.

The setup helper also provides a localized Fluent GUI (`--interactive --lang zh-CN` or launched from Settings) with
status per driver, progress, log copy and re-check.

## Standalone scripts

- `installer\scripts\cc-shield.ps1` — stops CC processes and disables CC startup hooks/tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — deep clean including `CLEVOCO.*` AppX packages.
