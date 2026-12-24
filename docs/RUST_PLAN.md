# Rust migration plan

The WinUI 3 client is the shipping application. Portable Rust modules live in `native/` and are
built as a C ABI library (`coc_native.dll`) loaded by `ClevoOpenControl.Core`. UI, XAML and
UI-coupled services stay managed. The toolchain stays inside `.tools`; nothing is installed
system-wide.

## Workspace

| Path | Responsibility |
|---|---|
| `native/crates/coc-core` | Pure portable domain logic: fan curve math, fan mode rules, fan telemetry decoding and fan table layout rules, power limit, GPU switch and power mode rules, battery charge and capacity/health/status rules, Control Center cleanup matching and uninstall command rules, GPU adapter name and performance-counter matching rules, internal display mode rules, ACPI bridge/component and keyboard settings rules, release version and tag rules, nvidia-smi output parsers, keyboard lighting encoders, keyboard scan mapping, light bar state/command rules and trend history record codec |
| `native/crates/coc-protocol` | DCHU packet allow-lists, range checks, fan-table package-pair validation, EC request checks and payload hashing |
| `native/crates/coc-safety` | Fan control temperature filter, hysteresis, thermal guard, target deadband and slew limiting |
| `native/crates/coc-win32` | Documented Win32 process and system-state helpers via `windows-sys` 0.101.0: background priority/EcoQoS/memory priority, working-set trim, idle time and AC power status |
| `native/crates/coc-abi` | Stable C ABI cdylib (`coc_native.dll`) with caller-owned buffers and `coc_abi_version` |
| `native/crates/coc-probe` | Planned: read-only diagnostic CLI matching `ClevoOpenControl.Probe` |
| `scripts/build-native.ps1` | Builds the workspace with the portable toolchain; called by the Core MSBuild target |

## Rules

1. Convert one self-contained module at a time and verify parity against the managed
   implementation with read-only tests and golden vectors before wiring it in.
2. Keep UI output, WinUI styling and theme, JSON localization and the installer layout
   unchanged during conversion.
3. Do not convert WinUI pages/controls, themes or other UI-facing code that would make upstream
   syncing harder.
4. Keep hardware, driver, DLL, WMI and UI-window adapters in C#; Rust owns pure deterministic
   rules plus the documented process/system calls in `coc-win32`. Undocumented powrprof overlay
   APIs stay in C# with runtime export probing.
   For Control Center cleanup, native name and path matches identify candidates only. The
   managed service checks registration, publisher and installation path or Windows package
   identity before acting. An empty inventory is not confirmation of an uninstall.
5. Keep capability and range checks at the write boundary. Verify saved fields or device
   responses where available. Command acceptance and recovery attempts do not establish
   physical fan speed, light output or power enforcement.
6. Native ABI entry points validate pointer alignment, lengths and caller-owned output buffers;
   pure Rust logic must not panic on malformed input because the release profile aborts on panic.
   `NativeRuntime` checks `coc_abi_version` once for all managed bindings. An incompatible
   library is rejected before the first call into a rule module.

## Constraints

- New code is GPL-3.0-or-later. Upstream licenses and attribution stay in `NOTICE.md` and
  `docs/UPSTREAMS.md`.
- Do not copy TUXEDO driver code without following its `Codeveloped-by` contact process.
- Hardware validation stays read-only unless the user explicitly approves a write test.
- The build uses portable tools only; no system Rust, Visual Studio workload or SDK is
  installed by the project. `coc-win32` uses `windows-sys` 0.101.0 raw-dylib bindings, so rustc
  needs an assembler and GNU dlltool; `scripts\setup-env.ps1` installs pinned binutils 2.47
  (`as.exe`, `dlltool.exe` and their runtime DLLs) into `.tools\binutils` and `build-native.ps1`
  adds it to `PATH`. Locked crates are fetched into `.tools\cargo` on the first build and builds
  then run offline.
