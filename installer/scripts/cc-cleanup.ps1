# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

#requires -RunAsAdministrator
<#
.SYNOPSIS
    Deep-cleans Clevo Control Center (UWP/AppX packages, installer entry, services, install folder,
    startup hooks and unsupported configs).
.DESCRIPTION
    Intended for users who want to remove Control Center completely to avoid conflicts.
    Control Center is uninstalled through its UWP/AppX packages and classic installer/MSI entry first.
    CCDCHUService is part of the AcpiBridge driver package and is left untouched.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RemoveAllCcRegistry
)

$ErrorActionPreference = "Continue"
& (Join-Path $PSScriptRoot "cc-shield.ps1") -WhatIf:$WhatIfPreference

# 1. Uninstall CC UWP/AppX packages for all users.
$patterns = @('CLEVOCO.*', 'Clevo.ControlCenter*', 'ControlCenter')
Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object {
    $name = $_.Name
    $patterns | Where-Object { $name -like $_ }
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.PackageFullName, "Remove AppX package")) {
        try {
            Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction Stop
            Write-Host "Removed UWP package $($_.Name)"
        } catch {
            try { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop; Write-Host "Removed UWP package $($_.Name)" }
            catch { Write-Warning "Remove $($_.Name): $($_.Exception.Message)" }
        }
    }
}

Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object {
    $display = $_.DisplayName
    $patterns | Where-Object { $display -like $_ }
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.PackageName, "Remove provisioned AppX package")) {
        try {
            Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -ErrorAction Stop | Out-Null
            Write-Host "Removed provisioned package $($_.DisplayName)"
        } catch { Write-Warning "Remove provisioned $($_.DisplayName): $($_.Exception.Message)" }
    }
}

# 2. Uninstall classic installer/MSI entries for Control Center.
$uninstallRoots = @(
    "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
)
$ccDirs = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
[void]$ccDirs.Add("C:\Program Files (x86)\ControlCenter")

foreach ($root in $uninstallRoots) {
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
        $item = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
        if (-not $item) { return }
        $display = [string]$item.DisplayName
        $publisher = [string]$item.Publisher
        if ($display -like "*Clevo Open Control*" -or $display -like "*Killer*" -or $publisher -like "*Rivet*") { return }
        $isCc = ($display -like "*ControlCenter*") -or
                (($display -like "*Control Center*") -and (($publisher -like "*Control Center*") -or ($publisher -like "*Clevo*")))
        if (-not $isCc) { return }

        $location = [string]$item.InstallLocation
        if ($location -and (Test-Path $location)) { [void]$ccDirs.Add($location.TrimEnd('\')) }

        if (-not $PSCmdlet.ShouldProcess($display, "Uninstall classic Control Center package")) { return }
        $keyName = $_.PSChildName
        $productCode = if ($keyName -match '^\{.*\}$') { $keyName } else { $null }
        $quiet = [string]$item.QuietUninstallString
        $uninstall = [string]$item.UninstallString
        if ($quiet) {
            & cmd.exe /c $quiet | Out-Null
        } elseif ($uninstall -match 'msiexec') {
            $args = $uninstall -replace '(?i)/I(?=\s|$)', '/X'
            if ($args -notmatch '(?i)/q') { $args += ' /qn' }
            if ($args -notmatch '(?i)/norestart') { $args += ' /norestart' }
            & cmd.exe /c "$args" | Out-Null
        } elseif ($productCode) {
            & msiexec.exe /x $productCode /qn /norestart | Out-Null
        } elseif ($uninstall) {
            & cmd.exe /c $uninstall | Out-Null
        }
        Write-Host "Uninstalled $display"
    }
}

# 3. Stop and delete leftover Control Center services (keep CCDCHUService in the driver store).
Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object {
    $_.Name -notmatch 'DCHU' -and $_.PathName -match '\\ControlCenter\\|\\CLEVOCO\.'
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.Name, "Stop and remove service")) {
        Stop-Service -Name $_.Name -Force -ErrorAction SilentlyContinue
        & sc.exe delete $_.Name | Out-Null
        Write-Host "Removed service $($_.Name)"
    }
}

# 4. Remove leftover installation folders with retries after services are released.
foreach ($dir in $ccDirs) {
    if (-not (Test-Path $dir)) { continue }
    if (-not $PSCmdlet.ShouldProcess($dir, "Remove folder")) { continue }
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            Remove-Item $dir -Recurse -Force -ErrorAction Stop
            Write-Host "Removed $dir"
            break
        } catch {
            if ($attempt -eq 4) { Write-Warning "Remove ${dir}: $($_.Exception.Message)" }
            else { Start-Sleep -Milliseconds 500 }
        }
    }
}

# 5. Remove unsupported Flexikey / CPU OC / GPU OC configurations.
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
