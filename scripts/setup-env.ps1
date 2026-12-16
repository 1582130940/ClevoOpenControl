# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$Force,
    [switch]$Build,
    [switch]$Installer,
    [string]$DotNetSdkVersion = "11.0.101",
    [string]$FluentSetupVersion = "1.6.1"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root ".tools"
New-Item -ItemType Directory -Force -Path $tools | Out-Null
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-File($url, $destination) {
    if ((Test-Path $destination) -and -not $Force -and ((Get-Item $destination).Length -gt 0)) {
        Write-Host "Using existing $destination"
        return
    }
    Write-Host "Downloading $url"
    $tmp = $destination + ".download"
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
    Invoke-WebRequest -Uri $url -OutFile $tmp -UseBasicParsing
    Move-Item $tmp $destination -Force
}

# 1. Portable .NET SDK inside .tools\dotnet (nothing is installed system-wide).
$dotnetDir = Join-Path $tools "dotnet"
$dotnetExe = Join-Path $dotnetDir "dotnet.exe"
$needSdk = $Force -or -not (Test-Path $dotnetExe)
if (-not $needSdk) {
    try {
        $installedSdk = & $dotnetExe --list-sdks 2>$null | Select-String -SimpleMatch $DotNetSdkVersion
        if (-not $installedSdk) { $needSdk = $true }
    } catch { $needSdk = $true }
}
if ($needSdk) {
    $sdkArchive = Join-Path $tools "dotnet-sdk-$DotNetSdkVersion-win-x64.zip"
    $sdkUrl = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$DotNetSdkVersion/dotnet-sdk-$DotNetSdkVersion-win-x64.zip"
    Get-File $sdkUrl $sdkArchive
    Write-Host "Extracting .NET SDK $DotNetSdkVersion into .tools\dotnet ..."
    if (Test-Path $dotnetDir) { Remove-Item $dotnetDir -Recurse -Force }
    Expand-Archive -Path $sdkArchive -DestinationPath $dotnetDir -Force
    if (-not (Test-Path $dotnetExe)) { throw "dotnet.exe was not found after extracting $sdkArchive" }
}
& $dotnetExe --version

# 2. FluentSetup CLI inside .tools\fluentsetup (used by scripts\build.ps1 -Installer).
$fsDir = Join-Path $tools "fluentsetup"
$fsPkg = Join-Path $fsDir "pkg"
$fsDll = Join-Path $fsPkg "tools\net10.0\any\fsetup.dll"
if ($Force -or -not (Test-Path $fsDll)) {
    New-Item -ItemType Directory -Force -Path $fsDir | Out-Null
    $pkgZip = Join-Path $fsDir "cli.zip"
    $pkgUrl = "https://api.nuget.org/v3-flatcontainer/fluentsetup.cli/$FluentSetupVersion/fluentsetup.cli.$FluentSetupVersion.nupkg"
    Get-File $pkgUrl $pkgZip
    if (Test-Path $fsPkg) { Remove-Item $fsPkg -Recurse -Force }
    Expand-Archive -Path $pkgZip -DestinationPath $fsPkg -Force
    if (-not (Test-Path $fsDll)) { throw "FluentSetup CLI was not found after extracting $pkgZip" }
}
$env:DOTNET_ROLL_FORWARD = "Major"
& $dotnetExe $fsDll --version

$fsetupCmd = Join-Path $fsDir "fsetup.cmd"
Set-Content -Path $fsetupCmd -Encoding ASCII -Value @"
@echo off
set DOTNET_ROLL_FORWARD=Major
"%~dp0..\dotnet\dotnet.exe" "%~dp0pkg\tools\net10.0\any\fsetup.dll" %*
"@
Write-Host "Environment ready: portable .NET SDK in .tools\dotnet and FluentSetup CLI in .tools\fluentsetup."

if ($Build) {
    & (Join-Path $PSScriptRoot "build.ps1") -Installer:$Installer
}
