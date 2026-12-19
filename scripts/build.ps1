# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$FetchDeps,
    [switch]$SkipHelper,
    [switch]$Installer,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $root ".tools"
$localDotnetRoot = Join-Path $toolsRoot "dotnet"
$localDotnet = Join-Path $localDotnetRoot "dotnet.exe"

if ($FetchDeps) { & (Join-Path $PSScriptRoot "fetch-deps.ps1") }

# Validate the language manifest and translation resource files before building.
$languageCheck = Join-Path $PSScriptRoot "check-languages.ps1"
if (Test-Path $languageCheck) {
    & $languageCheck -Root $root
    if ($LASTEXITCODE -ne 0) { throw "Language resource validation failed" }
}

# One-click bootstrap: download the portable .NET SDK into .tools\dotnet when missing.
if (-not (Test-Path $localDotnet)) {
    Write-Host "Portable .NET SDK not found in .tools\dotnet; running scripts\setup-env.ps1 ..."
    & (Join-Path $PSScriptRoot "setup-env.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Environment setup failed" }
}
$dotnet = $localDotnet
$env:DOTNET_ROOT = $localDotnetRoot
$env:PATH = "$localDotnetRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_CLI_HOME = Join-Path $toolsRoot "dotnet-home"
New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null
$env:NUGET_PACKAGES = Join-Path $toolsRoot "nuget"

function Get-ShortHash {
    try {
        $h = (& git -C $root rev-parse --short=8 HEAD 2>$null)
        if ($h -and $h.Trim().Length -ge 8) { return $h.Trim().Substring(0, 8) }
    } catch { }
    return "00000000"
}

$version = "0.0.3.38"
$hash = Get-ShortHash
$informational = "$version+$hash"
Write-Host "Building Clevo Open Control $informational"

# Always remove old publish outputs (including versioned app-* folders from previous builds).
$publishRoot = Join-Path $root "publish"
if (Test-Path $publishRoot) {
    Get-ChildItem $publishRoot -Force -ErrorAction SilentlyContinue | ForEach-Object {
        try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Could not remove stale publish item $($_.FullName): $($_.Exception.Message)" }
    }
}
$appPublish = Join-Path $publishRoot "app"
New-Item -ItemType Directory -Force -Path $appPublish | Out-Null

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

# Bundle the app-private InsydeDCHU.dll and the driver package payloads from drivers\.
Write-Host "Copying app-private DCHU\InsydeDCHU.dll and driver payloads into the publish output."
$payloadDrivers = Join-Path $root "drivers"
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
        throw "Drivers payload missing: $dchuSource"
    }
} else {
    throw "Drivers payload folder not found: $payloadDrivers"
}

# Remove debug symbols and anything not required at runtime.
Get-ChildItem $appPublish -Recurse -Include *.pdb, *.xml -File -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "Publish output: $appPublish"

if ($Installer) {
    # Keep only the current installer in installer\dist so old versions do not pile up.
    $distDir = Join-Path $root "installer\dist"
    if (Test-Path $distDir) {
        Get-ChildItem $distDir -Filter "ClevoOpenControl-*-Setup.exe" -File -ErrorAction SilentlyContinue | ForEach-Object {
            try { Remove-Item $_.FullName -Force -ErrorAction Stop }
            catch { Write-Warning "Could not remove old installer $($_.FullName): $($_.Exception.Message)" }
        }
    }
    $fsDll = Join-Path $toolsRoot "fluentsetup\pkg\tools\net10.0\any\fsetup.dll"
    if (-not (Test-Path $fsDll)) {
        Write-Host "FluentSetup CLI not found in .tools\fluentsetup; running scripts\setup-env.ps1 ..."
        & (Join-Path $PSScriptRoot "setup-env.ps1")
    }
    if (-not (Test-Path $fsDll)) { throw "FluentSetup CLI is missing: $fsDll" }
    $env:DOTNET_ROLL_FORWARD = "Major"
    $project = Join-Path $root "installer\fluentsetup.json"
    & $dotnet $fsDll validate $project
    if ($LASTEXITCODE -ne 0) { throw "Installer project validation failed" }
    & $dotnet $fsDll build $project -D "Version=$version" -D "PawnIOVersion=2.2.0.0"
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
    $setupExe = Join-Path $root "installer\dist\ClevoOpenControl-$version-Setup.exe"
    if (-not (Test-Path $setupExe)) { throw "Installer output not found: $setupExe" }
    & $dotnet $fsDll inspect $setupExe --verify
    if ($LASTEXITCODE -ne 0) { throw "Installer verification failed" }
    Write-Host "Installer: $setupExe"
} else {
    Write-Host "To build the FluentSetup installer automatically, run:"
    Write-Host "  .\scripts\build.ps1 -Installer"
}
