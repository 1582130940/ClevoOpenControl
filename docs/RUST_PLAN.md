# Rust migration plan

The WPF client remains the shipping application while portable Rust components are
prepared and validated. The toolchain stays inside `.tools`; nothing is installed
system-wide. Set `RUSTUP_HOME`, `CARGO_HOME` and `PATH` for the local shell only.

## Target workspace

| Crate | Responsibility |
|---|---|
| `coc-protocol` | DCHU and ACPI packet layouts, page 7 V0/V1 capability parsing, bounds checks, write fences, golden vectors |
| `coc-transport` | Windows adapters for DCHU, ACPI/WMI, PawnIO, SetupAPI/CfgMgr32, PDH and NVIDIA tools |
| `coc-safety` | capability model, range and rate limits, read-back verification, fan mode interlock state machine |
| `coc-core` | fan curves, telemetry, trend history, settings and logging |
| `coc-probe` | read-only diagnostic CLI matching ClevoOpenControl.Probe and its JSON output |
| `coc-ui` | frontend shell, evaluated after core parity; options are WinUI 3 through `windows-rs` or WPF hosting a Rust core over IPC |

## Steps

1. Keep protocol rules, capability parsing and safety gates separated from WPF view models
   so they can be tested without a window.
2. Add the portable Rust workspace and implement `coc-probe` first. Compare its output with
   the existing .NET Probe on the same machine using read-only calls only.
3. Port `coc-protocol` and `coc-safety`, keeping every write behind an explicit capability
   check, clamped range, duplicate suppression, rate limit, read-back verification and
   firmware-auto restore.
4. Connect the Rust core to the current client through a local sidecar or C ABI before
   deciding whether to replace the UI shell.
5. Keep Fluent styling, system animation settings, JSON localization and the installer
   layout unchanged during the transition.

## Constraints

- New code is GPL-3.0-or-later. Upstream licenses and attribution stay in `NOTICE.md` and
  `docs/UPSTREAMS.md`.
- Do not copy TUXEDO driver code without following its `Codeveloped-by` contact process.
- Hardware validation stays read-only unless the user explicitly approves a write test.
- The build uses portable tools only; no system Rust, Visual Studio workload or SDK is
  installed by the project.
