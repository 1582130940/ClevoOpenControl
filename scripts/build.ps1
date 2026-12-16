# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$FetchDeps,
    [switch]$SkipHelper,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$localDotnetRoot = Join-Path $root ".tools\dotnet"
$localDotnet = Join-Path $localDotnetRoot "dotnet.exe"
if (Test-Path $localDotnet) {
    $dotnet = $localDotnet
    $env:DOTNET_ROOT = $localDotnetRoot
    $env:PATH = "$localDotnetRoot;$env:PATH"
} else {
    $dotnet = "dotnet"
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "No .NET SDK found. Install the .NET 11 SDK, or extract dotnet-sdk-11.0.101-win-x64.zip into .tools\dotnet."
    }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_HOME = Join-Path $root ".tools\dotnet-home"
New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null
$env:NUGET_PACKAGES = Join-Path $root ".tools\nuget"

function Get-ShortHash {
    try {
        $h = (& git -C $root rev-parse --short=8 HEAD 2>$null)
        if ($h -and $h.Trim().Length -ge 8) { return $h.Trim().Substring(0, 8) }
    } catch { }
    return "00000000"
}

$version = "0.0.0.10"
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

& $dotnet publish (Join-Path $root "ClevoOpenControl\ClevoOpenControl.csproj") `
    -c $Configuration -r win-x64 --self-contained false -o $appPublish `
    -p:InformationalVersion=$informational -p:IncludeSourceRevisionInInformationalVersion=false `
    -p:ApplicationIcon="$root\ClevoOpenControl\Assets\app.ico" `
    -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "App publish failed" }

if (-not $SkipHelper) {
    & $dotnet publish (Join-Path $root "ClevoOpenControl.SetupHelper\ClevoOpenControl.SetupHelper.csproj") `
        -c $Configuration -r win-x64 --self-contained false -o $appPublish `
        -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "Setup helper publish failed" }
}

# InsydeDCHU.dll is resolved at runtime from the installed CCDCHUService package
# (DriverStore AcpiBridge package) or the ControlCenter DCHU folder, matching upstream.
# Do not bundle a stale 5-export copy from the model driver package.
Write-Host "InsydeDCHU.dll is copied into the app's own DCHU folder; CCDCHUService remains in the driver store."

# Copy installer payload (drivers) into the publish tree so FluentSetup can bundle it.
$payloadDrivers = Join-Path $root "installer\payload\drivers"
$publishDrivers = Join-Path $appPublish "drivers"
New-Item -ItemType Directory -Force -Path $publishDrivers | Out-Null
if (Test-Path $payloadDrivers) {
    Get-ChildItem $payloadDrivers | Where-Object { $_.Name -ne "DCHU" } | ForEach-Object {
        Copy-Item $_.FullName $publishDrivers -Recurse -Force
    }
    $dchuSource = Join-Path $payloadDrivers "DCHU\InsydeDCHU.dll"
    if (Test-Path $dchuSource) {
        $dchuOut = Join-Path $appPublish "DCHU"
        New-Item -ItemType Directory -Force -Path $dchuOut | Out-Null
        Copy-Item $dchuSource (Join-Path $dchuOut "InsydeDCHU.dll") -Force
    } else {
        Write-Warning "Private DCHU payload missing; the app will use the CCDCHUService driver directory."
    }
}
if (-not (Test-Path (Join-Path $publishDrivers "README.txt"))) {
    Set-Content -Path (Join-Path $publishDrivers "README.txt") -Encoding UTF8 -Value @"
Optional driver payload:
  PawnIO_setup.exe   - PawnIO installer (detected/updated/skipped by ClevoOpenControl.SetupHelper.exe)
  PawnIO.version     - expected PawnIO version, e.g. 2.2.0.0
  AcpiBridge1\       - ACPI\CLV0002 Insyde DCHU bridge INF/SYS/CAT/DLL package
  AcpiBridge\        - ACPI\CLV0001 legacy Insyde AcpiBridge INF/SYS/CAT package
  DCHU\InsydeDCHU.dll - package-capable InsydeDCHU.dll copied into the app's own DCHU folder
Run scripts\fetch-deps.ps1 before building to populate these files.
"@
}

# Remove debug symbols and anything not required at runtime.
Get-ChildItem $appPublish -Recurse -Include *.pdb, *.xml -File -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "Publish output: $appPublish"
Write-Host "To build the FluentSetup installer, run from a machine with the FluentSetup CLI:"
Write-Host "  fsetup build installer\fluentsetup.json -D Version=$version -D PawnIOVersion=2.2.0.0"
