# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

#requires -RunAsAdministrator
<#
.SYNOPSIS
    Stops Clevo Control Center processes and disables its auto-start hooks.
.DESCRIPTION
    Reversible "shield" used by Clevo Open Control. It does NOT touch the AcpiBridge driver
    package or the CCDCHUService (which belongs to the ACPI bridge driver package).
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param()

$ErrorActionPreference = "Continue"
$processNames = @(
    "CC40", "ControlCenter30", "FanSpeedSetting", "LedKeyboardSetting", "KB_Perkey",
    "BatteryPackUtility", "EnergySave", "FnKey", "LaunchFnkey", "COUWP", "Flexikey",
    "CPUOC_BG", "GPUOverclocking", "perkeyhook", "CClnk", "ControlCenter"
)
$needles = @("ControlCenter", "Clevo", "CC30", "CC40", "FnKey", "LaunchFnkey", "FanSpeedSetting", "LedKeyboardSetting", "EnergySave", "BatteryPackUtility", "Flexikey")

foreach ($name in $processNames) {
    Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object {
        if ($PSCmdlet.ShouldProcess($_.ProcessName, "Stop process")) {
            try { $_ | Stop-Process -Force -ErrorAction Stop; Write-Host "Stopped $name" } catch { Write-Warning "Stop ${name}: $($_.Exception.Message)" }
        }
    }
}

foreach ($path in @(
    "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run",
    "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run",
    "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"
)) {
    if (-not (Test-Path $path)) { continue }
    $key = Get-Item $path
    foreach ($valueName in $key.GetValueNames()) {
        $value = [string]$key.GetValue($valueName)
        if ($valueName -eq "ClevoOpenControl" -or $value -like "*ClevoOpenControl*") { continue }
        if ($needles | Where-Object { $valueName -like "*$_*" -or $value -like "*$_*" }) {
            if ($PSCmdlet.ShouldProcess("$path\$valueName", "Remove Run value")) {
                Remove-ItemProperty -Path $path -Name $valueName -ErrorAction SilentlyContinue
                Write-Host "Removed Run value $valueName"
            }
        }
    }
}

Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
    $_.TaskName -match "Clevo|ControlCenter|CC30|CC40|FnKey" -and $_.TaskName -notmatch "ClevoOpenControl"
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.TaskName, "Disable scheduled task")) {
        try { Disable-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -ErrorAction Stop | Out-Null; Write-Host "Disabled task $($_.TaskName)" }
        catch { Write-Warning "Task $($_.TaskName): $($_.Exception.Message)" }
    }
}
Write-Host "Control Center shield applied."
