# Installer

The installer is built with [FluentSetup](https://github.com/TIANLI0/FluentSetup).

## Payload Files

Driver payloads are committed under `drivers\`:

- `PawnIO_setup.exe` / `PawnIO.version` — PawnIO 2.2.0 installer (`LGPL-2.1-or-later`; license in `PawnIO\COPYING.txt`)
- `AcpiBridge1\` — `ACPI\CLV0002` OEM package (unmodified)
- `AcpiBridge\` — `ACPI\CLV0001` OEM package (unmodified)
- `DCHU\InsydeDCHU.dll` — app-private package-capable DCHU library (`SetDCHU_DataEx`, unmodified OEM binary)

OEM AcpiBridge and DCHU payloads are not covered by this project's GPL license. Vendor GPU libraries
are never bundled; see [docs/PLATFORM.md](../docs/PLATFORM.md) for the dependency matrix.

## Build

From the repository root:

```powershell
.\scripts\setup-env.ps1 -Build -Installer
```

This populates portable toolchains in `.tools\` (.NET 11 SDK, Rust, GNU binutils, FluentSetup CLI),
builds the native core and app, and writes `installer\dist\ClevoOpenControl-<version>-Setup.exe`.
With toolchains already present, rebuild with `.\scripts\build.ps1 -Installer`. Installer builds
stage into a clean temporary directory; `publish\app` is an incremental local-run mirror.

To refresh payloads from local OEM packages, run `scripts\fetch-deps.ps1` with `-AcpiBridgeSource`,
`-AcpiBridgeLegacySource` and `-DchuSource`. PawnIO is downloaded and SHA-256 verified.

For unattended installation from an elevated prompt, pass `/quiet` or `/silent` to `Setup.exe`.

## Installer Actions

- Installs the self-contained app, core service and Setup Helper into `%ProgramFiles%\Clevo Open Control`
  (downgrades allowed; updates remove obsolete files from previous releases).
- Runs `ClevoOpenControl.SetupHelper.exe --check-acpi` before driver changes: requires `ACPI\CLV0001`,
  `ACPI\CLV0002`, legacy `CLEVO_GET` WMI, or Clevo PCI subsystem `0x1558` (otherwise rolls back).
- Runs `ClevoOpenControl.SetupHelper.exe --silent` to verify `DCHU\InsydeDCHU.dll`, install/update
  AcpiBridge drivers and `CCDCHUService` (`CLV0002` only), and install/update PawnIO on Intel and
  AMD family 17h–1Ah CPUs. Unused older packages of the same driver family are retired non-forcibly.
- Applies the chosen elevated logon task preference once per install/upgrade and records an
  installation ID. In-place updates preserve `%LocalAppData%\ClevoOpenControl`; uninstall removes
  installed files, scheduled task, markers and LocalAppData data.

Setup Helper also provides a localized UI (`--interactive --lang <code>` or from Settings) and
writes `setup-helper.log` only on failure or incomplete steps.

## Scripts

- `installer\scripts\cc-shield.ps1` — stops Control Center processes and disables its startup hooks/tasks.
- `installer\scripts\cc-cleanup.ps1 [-RemoveAllCcRegistry]` — uninstalls Control Center packages and
  classic installations, then removes leftover services, folders and unsupported configuration.
