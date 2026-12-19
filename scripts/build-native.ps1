# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $root ".tools"
$portableCargoHome = Join-Path $toolsRoot "cargo"
$portableCargo = Join-Path $portableCargoHome "bin\cargo.exe"

if (Test-Path $portableCargo) {
    $cargo = $portableCargo
    $env:RUSTUP_HOME = Join-Path $toolsRoot "rustup"
    $env:CARGO_HOME = $portableCargoHome
} else {
    $systemCargo = Get-Command cargo -ErrorAction SilentlyContinue
    if (-not $systemCargo) {
        throw "Rust toolchain not found. Run scripts\setup-env.ps1 to install the portable toolchain under .tools."
    }
    $cargo = $systemCargo.Source
}

$manifest = Join-Path $root "native\Cargo.toml"
$profile = if ($Configuration -ieq "Debug") { "debug" } else { "release" }
$cargoArgs = @("build", "--manifest-path", $manifest, "--offline", "--locked")
if ($profile -eq "release") { $cargoArgs += "--release" }
& $cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { throw "Native Rust build failed" }

$dll = Join-Path $root "native\target\$profile\coc_native.dll"
if (-not (Test-Path $dll)) { throw "Native library output not found: $dll" }
Write-Host "Native core: $dll"
