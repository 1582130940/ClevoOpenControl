# Native Rust Architecture

Portable domain logic and hardware-facing runtime services live in `native/` and compile into two
artifacts using the portable Rust toolchain under `.tools\`:

- `coc_native.dll` — C ABI library loaded by `ClevoOpenControl.Core`.
- `coc-core-service.exe` — resident per-session core service launched by `ClevoOpenControl.exe`.

## Workspace

| Path | Responsibility |
|---|---|
| `native/crates/coc-core` | Pure domain logic: fan curves/modes/telemetry/tables, power limits, GPU/power-mode rules, battery capacity/health/charge rules, Control Center matching, display/GPU-counter matching, keyboard lighting & light-bar encoders (`lighting_rules/`), trend history codec, release version rules and runtime policy |
| `native/crates/coc-protocol` | DCHU command allow-lists, range checks, fan-table pair validation, EC request checks and payload hashing |
| `native/crates/coc-safety` | Fan temperature filtering, hysteresis, thermal guard, deadband and slew limiting |
| `native/crates/coc-win32` | Win32 helpers via `windows-sys` 0.101.0: priority, EcoQoS, memory priority, working-set trim, idle time and AC power status |
| `native/crates/coc-abi` | C ABI cdylib (`coc_native.dll`) with caller-owned buffers and `coc_abi_version` |
| `native/crates/coc-core-service` | Resident service (`coc-core-service.exe`): authenticated per-session named pipe, settings store, runtime policy, serialized DCHU/PawnIO transports, fan telemetry and scheduler, tray telemetry, system events and Fn hotkey listener |
| `scripts/build-native.ps1` | Builds the workspace with the portable toolchain; invoked automatically by the Core MSBuild target |

## Architecture Boundaries

- **Core vs. UI**: `coc-core-service` owns settings persistence, hardware transports, fan scheduling,
  background tray telemetry, system events and Fn hotkey listening. The WinUI process owns windows,
  tray UI, OSD, lock-key hooks and Fn hotkey actions; safe mode and offline diagnostics use the
  in-process managed fallback.
- **Safety & ABI**: Capability and range checks are enforced at the write boundary. ABI entry points
  validate pointer alignment, lengths and caller-owned output buffers; `NativeRuntime` verifies
  `coc_abi_version` once before calling into native rules.
- **Build & Licensing**: Builds run offline after `.tools\` is populated by `scripts\setup-env.ps1`
  (pinned Rust toolchain, Cargo cache and GNU binutils 2.47 for `windows-sys` raw-dylib imports).
  New code is GPL-3.0-or-later; upstream attribution is recorded in [NOTICE.md](../NOTICE.md) and
  [UPSTREAMS.md](UPSTREAMS.md).
