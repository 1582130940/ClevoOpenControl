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

$binutilsBin = Join-Path $toolsRoot "binutils\bin"
if (Test-Path (Join-Path $binutilsBin "as.exe")) {
    $env:PATH = "$binutilsBin;$env:PATH"
} elseif (-not (Get-Command as -ErrorAction SilentlyContinue)) {
    throw "GNU binutils assembler not found. Run scripts\setup-env.ps1 to install the portable toolchain."
}

$manifest = Join-Path $root "native\Cargo.toml"
$profile = if ($Configuration -ieq "Debug") { "debug" } else { "release" }
& $cargo fetch --manifest-path $manifest --offline --locked 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "Fetching locked Rust crates into the portable cargo cache..."
    & $cargo fetch --manifest-path $manifest --locked
    if ($LASTEXITCODE -ne 0) { throw "Rust dependency fetch failed" }
}
$cargoArgs = @("build", "--manifest-path", $manifest, "--offline", "--locked")
if ($profile -eq "release") { $cargoArgs += "--release" }
& $cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { throw "Native Rust build failed" }

$dll = Join-Path $root "native\target\$profile\coc_native.dll"
if (-not (Test-Path $dll)) { throw "Native library output not found: $dll" }
$coreService = Join-Path $root "native\target\$profile\coc-core-service.exe"
if (-not (Test-Path $coreService)) { throw "Core service output not found: $coreService" }
$launcher = Join-Path $root "native\target\$profile\coc-launcher.exe"
if (-not (Test-Path $launcher)) { throw "Launcher output not found: $launcher" }
Write-Host "Native core: $dll"
Write-Host "Core service: $coreService"
Write-Host "Launcher: $launcher"
