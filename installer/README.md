# Installer

The installer is generated with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Preparing the payload

1. Run `scripts\fetch-deps.ps1` from the repository root (or place the files manually under `installer\payload\drivers`):
   - `PawnIO_setup.exe` — pinned PawnIO 2.2.0 installer (SHA-256 verified by the script)
   - `PawnIO.version` — expected PawnIO FileVersion (`2.2.0.0`)
   - `AcpiBridge1\AcpiBridge1.Inf` (+ `.Sys`, `.cat`, `InsydeDCHU.dll`, `DCHUService.exe`, `WakePanelUp_Hook.exe`)
     for `ACPI\CLV0002`, and `AcpiBridge\AcpiBridge.Inf` (+ `.Sys`, `.cat`)
     for `ACPI\CLV0001`, copied from the local Clevo OEM driver packages
2. Run `scripts\build.ps1` — it publishes the app into `publish\app`, copies `drivers\` next to the
   executable, and omits debug symbols. `InsydeDCHU.dll` is resolved at runtime from the installed
   `CCDCHUService` driver package or the Control Center DCHU folder, so it is not bundled.
3. Build the installer with FluentSetup:

   ```powershell
   fsetup build installer\fluentsetup.json -D Version=0.0.0.6 -D PawnIOVersion=2.2.0.0
   ```

## What the installer does

- Installs `ClevoOpenControl.exe` and its runtime dependencies into `%ProgramFiles%\Clevo Open Control`.
- Requires the .NET 11 Desktop Runtime (bundled by FluentSetup when missing).
- Runs `ClevoOpenControl.SetupHelper.exe --silent` after install:
  - **PawnIO**: compares the installed `DisplayVersion` with the bundled version; installs when missing,
    updates when older, skips when current (`-install -silent`, exit code 0/183 accepted).
  - **AcpiBridge**: handles `ACPI\CLV0001` (`AcpiBridge.Inf`) and `ACPI\CLV0002` (`AcpiBridge1.Inf`)
    independently. For each present device it compares the bundled `DriverVer` with the installed
    driver, installs the newer matching INF with `pnputil`, and removes only strictly older packages
    with the same original INF name that are not bound to either device.
- Registers (or removes) the elevated `ClevoOpenControl` logon task for auto-start.
- The app itself runs as administrator by default, starts minimized to tray, and can apply the CC shield
  (Control Center processes and startup hooks) from Settings.

## Standalone cleanup scripts

- `installer\scripts\cc-shield.ps1` — reversible shield; stops CC processes, disables CC startup hooks and tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — deep clean; uninstalls `CLEVOCO.*` AppX packages,
  removes `C:\Program Files (x86)\ControlCenter`, startup hooks, and unsupported Flexikey/CPU OC/GPU OC configs.
