# Rust migration plan

The WPF client remains the shipping application. Portable Rust modules live in `native/` and are
built as a C ABI library (`coc_native.dll`) loaded by `ClevoOpenControl.Core`. UI, XAML and
WPF-coupled services stay managed. The toolchain stays inside `.tools`; nothing is installed
system-wide.

## Workspace

| Path | Responsibility |
|---|---|
| `native/crates/coc-core` | Pure portable domain logic: fan curve math, fan mode rules, fan telemetry decoding and fan table layout rules, power limit, GPU switch and power mode rules, battery charge and capacity/health/status rules, Control Center cleanup matching and uninstall command rules, GPU adapter name and performance-counter matching rules, internal display mode rules, ACPI bridge/component and keyboard settings rules, release version and tag rules, nvidia-smi output parsers, keyboard lighting encoders, keyboard scan mapping, light bar state/command rules and trend history record codec |
| `native/crates/coc-protocol` | DCHU packet allow-lists, range checks, fan-table package-pair validation, EC request checks and payload hashing |
| `native/crates/coc-safety` | Fan control temperature filter, hysteresis, thermal guard, target deadband and slew limiting |
| `native/crates/coc-abi` | Stable C ABI cdylib (`coc_native.dll`) with caller-owned buffers and `coc_abi_version` |
| `native/crates/coc-probe` | Planned: read-only diagnostic CLI matching `ClevoOpenControl.Probe` |
| `scripts/build-native.ps1` | Builds the workspace with the portable toolchain; called by the Core MSBuild target |

## Rules

1. Convert one self-contained module at a time and verify parity against the managed
   implementation with read-only tests and golden vectors before wiring it in.
2. Keep UI output, Fluent styling, system animation settings, JSON localization and the
   installer layout unchanged during conversion.
3. Do not convert WPF pages/controls, themes or other UI-facing code that would make upstream
   syncing harder.
4. Keep Win32/DLL/process/WMI adapters in C#; only pure, deterministic rules cross into Rust.
5. Hardware writes remain behind capability checks, clamped ranges, duplicate suppression,
   rate limits, read-back verification and firmware-auto restore.
6. Native ABI entry points validate pointer alignment, lengths and caller-owned output buffers;
   pure Rust logic must not panic on malformed input because the release profile aborts on panic.

## Constraints

- New code is GPL-3.0-or-later. Upstream licenses and attribution stay in `NOTICE.md` and
  `docs/UPSTREAMS.md`.
- Do not copy TUXEDO driver code without following its `Codeveloped-by` contact process.
- Hardware validation stays read-only unless the user explicitly approves a write test.
- The build uses portable tools only; no system Rust, Visual Studio workload or SDK is
  installed by the project.
