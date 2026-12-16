# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$FetchDeps,
    [switch]$SkipHelper,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnetRoot = Join-Path $root ".tools\dotnet"
$dotnet = Join-Path $dotnetRoot "dotnet.exe"
if (-not (Test-Path $dotnet)) {
    throw "Local .NET SDK not found at $dotnet. Extract dotnet-sdk-11.0.101-win-x64.zip into .tools\dotnet first."
}

$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_HOME = Join-Path $root ".tools\dotnet-home"
$env:NUGET_PACKAGES = Join-Path $root ".tools\nuget"

function Get-ShortHash {
    try {
        $h = (& git -C $root rev-parse --short=8 HEAD 2>$null)
        if ($h -and $h.Trim().Length -ge 8) { return $h.Trim().Substring(0, 8) }
    } catch { }
    return "00000000"
}

$version = "0.0.0.6"
$hash = Get-ShortHash
$informational = "$version+$hash"
Write-Host "Building Clevo Open Control $informational"

if ($FetchDeps) { & (Join-Path $PSScriptRoot "fetch-deps.ps1") }

$appPublish = Join-Path $root "publish\app"
if (Test-Path $appPublish) {
    try { Remove-Item $appPublish -Recurse -Force -ErrorAction Stop }
    catch {
        # A previous instance may still be locking the default output folder.
        $appPublish = Join-Path $root ("publish\app-" + $version)
        if (Test-Path $appPublish) { Remove-Item $appPublish -Recurse -Force }
    }
}

& $dotnet publish (Join-Path $root "src\ClevoOpenControl\ClevoOpenControl.csproj") `
    -c $Configuration -r win-x64 --self-contained false -o $appPublish `
    -p:InformationalVersion=$informational -p:IncludeSourceRevisionInInformationalVersion=false `
    -p:ApplicationIcon="$root\src\ClevoOpenControl\Assets\app.ico" `
    -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "App publish failed" }

if (-not $SkipHelper) {
    & $dotnet publish (Join-Path $root "src\ClevoOpenControl.SetupHelper\ClevoOpenControl.SetupHelper.csproj") `
        -c $Configuration -r win-x64 --self-contained false -o $appPublish `
        -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "Setup helper publish failed" }
}

# InsydeDCHU.dll is resolved at runtime from the installed CCDCHUService package
# (DriverStore AcpiBridge package) or the ControlCenter DCHU folder, matching upstream.
# Do not bundle a stale 5-export copy from the model driver package.
Write-Host "InsydeDCHU.dll is resolved at runtime from the installed AcpiBridge package."

# Copy installer payload (drivers) into the publish tree so FluentSetup can bundle it.
$payloadDrivers = Join-Path $root "installer\payload\drivers"
$publishDrivers = Join-Path $appPublish "drivers"
New-Item -ItemType Directory -Force -Path $publishDrivers | Out-Null
if (Test-Path $payloadDrivers) {
    Copy-Item (Join-Path $payloadDrivers "*") $publishDrivers -Recurse -Force
}
if (-not (Test-Path (Join-Path $publishDrivers "README.txt"))) {
    Set-Content -Path (Join-Path $publishDrivers "README.txt") -Encoding UTF8 -Value @"
Optional driver payload:
  PawnIO_setup.exe   - PawnIO installer (detected/updated/skipped by ClevoOpenControl.SetupHelper.exe)
  PawnIO.version     - expected PawnIO version, e.g. 2.2.0.0
  AcpiBridge1\       - ACPI\CLV0002 Insyde DCHU bridge INF/SYS/CAT/DLL package
  AcpiBridge\        - ACPI\CLV0001 legacy Insyde AcpiBridge INF/SYS/CAT package
Run scripts\fetch-deps.ps1 before building to populate these files.
"@
}

# Remove debug symbols and anything not required at runtime.
Get-ChildItem $appPublish -Recurse -Include *.pdb, *.xml -File -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "Publish output: $appPublish"
Write-Host "To build the FluentSetup installer, run from a machine with the FluentSetup CLI:"
Write-Host "  fsetup build installer\fluentsetup.json -D Version=$version -D PawnIOVersion=2.2.0.0"
