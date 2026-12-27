# Native Rust Architecture

Portable domain logic lives in `native/` and compiles into `coc_native.dll` (loaded by
`ClevoOpenControl.Core`) using the portable Rust toolchain under `.tools\`.

## Workspace

| Path | Responsibility |
|---|---|
| `native/crates/coc-core` | Pure domain logic: fan curves/modes/telemetry/tables, power limits, GPU/power-mode rules, battery capacity/health/charge rules, Control Center matching, display/GPU-counter matching, keyboard lighting & light-bar encoders, trend history codec, release version rules and runtime policy |
| `native/crates/coc-protocol` | DCHU command allow-lists, range checks, fan-table pair validation, EC request checks and payload hashing |
| `native/crates/coc-safety` | Fan temperature filtering, hysteresis, thermal guard, deadband and slew limiting |
| `native/crates/coc-win32` | Win32 helpers via `windows-sys` 0.101.0: priority, EcoQoS, memory priority, working-set trim, idle time and AC power status |
| `native/crates/coc-abi` | C ABI cdylib (`coc_native.dll`) with caller-owned buffers and `coc_abi_version` |
| `scripts/build-native.ps1` | Builds the workspace with the portable toolchain; invoked automatically by the Core MSBuild target |

## Architecture Boundaries

- **Native vs. Managed**: Pure rules, protocol validation, fan safety math and Win32 process helpers
  live in `native/`; WinUI views, styling, localization and orchestration stay in C#.
- **Safety & ABI**: Capability and range checks are enforced at the write boundary. ABI entry points
  validate pointer alignment, lengths and caller-owned output buffers; `NativeRuntime` verifies
  `coc_abi_version` once before calling into native rules.
- **Build & Licensing**: Builds run offline after `.tools\` is populated by `scripts\setup-env.ps1`
  (pinned Rust toolchain, Cargo cache and GNU binutils 2.47 for `windows-sys` raw-dylib imports).
  New code is GPL-3.0-or-later; upstream attribution is recorded in [NOTICE.md](../NOTICE.md) and
  [UPSTREAMS.md](UPSTREAMS.md).
