# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

#requires -RunAsAdministrator
<#
.SYNOPSIS
    Deep-cleans Clevo Control Center (AppX packages, install folder, startup hooks and unsupported configs).
.DESCRIPTION
    Intended for users who want to remove Control Center completely to avoid conflicts.
    CCDCHUService is part of the AcpiBridge driver package and is left untouched.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RemoveAllCcRegistry
)

$ErrorActionPreference = "Continue"
& (Join-Path $PSScriptRoot "cc-shield.ps1") -WhatIf:$WhatIfPreference

# Uninstall CC AppX packages for the current user.
Get-AppxPackage -Name "CLEVOCO.*" -ErrorAction SilentlyContinue | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.PackageFullName, "Remove AppX package")) {
        try { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop; Write-Host "Removed $($_.Name)" }
        catch { Write-Warning "Remove $($_.Name): $($_.Exception.Message)" }
    }
}

# Remove installation folder.
$ccDir = "C:\Program Files (x86)\ControlCenter"
if ((Test-Path $ccDir) -and $PSCmdlet.ShouldProcess($ccDir, "Remove folder")) {
    try { Remove-Item $ccDir -Recurse -Force -ErrorAction Stop; Write-Host "Removed $ccDir" }
    catch { Write-Warning "Remove ${ccDir}: $($_.Exception.Message)" }
}

# Remove unsupported Flexikey / CPU OC / GPU OC configurations.
foreach ($file in @("profile_Flexikey.xml", "profile_CPUOC.xml", "profile_GPUOC.xml", "profile_CPU_OC.xml", "profile_GPU_OC.xml")) {
    $p = Join-Path "C:\ComboKey" $file
    if ((Test-Path $p) -and $PSCmdlet.ShouldProcess($p, "Remove unsupported profile")) {
        Remove-Item $p -Force -ErrorAction SilentlyContinue
        Write-Host "Removed $p"
    }
}
foreach ($sub in @(
    "HKCU:\Software\ControlCenter2.0\FlexiKey",
    "HKCU:\Software\ControlCenter2.0\GPU",
    "HKCU:\Software\ControlCenter2.0\CPUOC",
    "HKCU:\Software\ControlCenter2.0\FA"
)) {
    if ((Test-Path $sub) -and $PSCmdlet.ShouldProcess($sub, "Remove unsupported registry config")) {
        Remove-Item $sub -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Removed $sub"
    }
}

if ($RemoveAllCcRegistry) {
    foreach ($sub in @("HKCU:\Software\ControlCenter2.0", "HKCU:\Software\ControlCenter3.0", "HKCU:\Software\ComboKey", "HKCU:\Software\hotkey")) {
        if ((Test-Path $sub) -and $PSCmdlet.ShouldProcess($sub, "Remove CC registry key")) {
            Remove-Item $sub -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host "Removed $sub"
        }
    }
}

Write-Host "Control Center deep clean finished. A restart is recommended."
