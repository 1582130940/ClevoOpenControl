# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $root ".tools"
$dotnetRoot = Join-Path $toolsRoot "dotnet"
$dotnet = Join-Path $dotnetRoot "dotnet.exe"
if (-not (Test-Path $dotnet)) { throw "Portable .NET SDK not found in .tools\dotnet; run scripts\setup-env.ps1 first." }

$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_CLI_HOME = Join-Path $toolsRoot "dotnet-home"
$env:NUGET_PACKAGES = Join-Path $toolsRoot "nuget"
$env:MSBUILDDISABLENODEREUSE = "1"
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null

$code = 1
try {
    $languageCheck = Join-Path $PSScriptRoot "check-languages.ps1"
    if (Test-Path -LiteralPath $languageCheck) {
        & $languageCheck -Root $root
        $code = $LASTEXITCODE
    } else {
        $code = 0
    }
    if ($code -eq 0) {
        & $dotnet build (Join-Path $root "ClevoOpenControl.slnx") -c $Configuration -v:minimal `
            -nodeReuse:false -p:UseSharedCompilation=false --disable-build-servers
        $code = $LASTEXITCODE
    }
    if ($code -eq 0) {
        $tests = Join-Path $root "ClevoOpenControl.Tests\bin\$Configuration\net11.0-windows\ClevoOpenControl.Tests.dll"
        & $dotnet $tests
        $code = $LASTEXITCODE
    }
    if ($code -eq 0) {
        $cargoHome = Join-Path $toolsRoot "cargo"
        $cargo = Join-Path $cargoHome "bin\cargo.exe"
        if (Test-Path -LiteralPath $cargo) {
            $env:RUSTUP_HOME = Join-Path $toolsRoot "rustup"
            $env:CARGO_HOME = $cargoHome
            $binutilsBin = Join-Path $toolsRoot "binutils\bin"
            if (Test-Path -LiteralPath (Join-Path $binutilsBin "as.exe")) {
                $env:PATH = "$binutilsBin;$env:PATH"
            }
            & $cargo test --manifest-path (Join-Path $root "native\Cargo.toml") --offline --locked
            $code = $LASTEXITCODE
        }
    }
} finally {
    try { & $dotnet build-server shutdown 2>$null | Out-Null } catch { }
    $duplicateNuget = Join-Path $env:DOTNET_CLI_HOME ".nuget"
    if (Test-Path -LiteralPath $duplicateNuget) {
        Remove-Item -LiteralPath $duplicateNuget -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit $code
