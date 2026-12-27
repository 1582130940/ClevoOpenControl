# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

#requires -RunAsAdministrator
<#
.SYNOPSIS
    Stops verified Clevo Control Center processes and disables its auto-start hooks.
.DESCRIPTION
    Standalone administrative helper (also called by cc-cleanup.ps1) that stops Clevo Control
    Center processes verified under registered Program Files\ControlCenter installs or
    publisher-qualified WindowsApps packages, removes matching Run registry values and disables
    matching scheduled tasks. Removing Run values is not reversible without a prior backup; use
    the in-app Control Center shield for reversible parking. It does NOT touch the AcpiBridge
    driver package or the CCDCHUService (which belongs to the ACPI bridge driver package).
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param()

$ErrorActionPreference = "Continue"
$appxPublisher = "6h6z29zh29qx0"
$appxNames = @(
    "CLEVOCO.FnhotkeysandOSD", "CLEVOCO.ControlCenter", "CLEVOCO.ControlCenter3.0",
    "CLEVOCO.ControlCenter4.0", "CLEVOCO.CC30", "CLEVOCO.CC40", "CLEVOCO.FanSpeedSetting",
    "CLEVOCO.504814C03D814", "CLEVOCO.LEDKeyboardSetting", "CLEVOCO.BatteryPackUtility",
    "CLEVOCO.BatteryUtility", "CLEVOCO.Flexikey", "CLEVOCO.EnergySave",
    "CLEVOCO.EnergySaveUtility", "CLEVOCO.GPUOverclocking",
    "CLEVOCO.CPUOverclocking", "Clevo.ControlCenter", "ControlCenter"
)
$processNames = @(
    "CC40", "CC30", "ControlCenter30", "ControlCenter", "FanSpeedSetting", "LedKeyboardSetting",
    "KB_Perkey", "BatteryPackUtility", "BatteryUtility", "EnergySave", "FnKey", "LaunchFnkey",
    "COUWP", "Flexikey", "CPUOC_BG", "CPU_OC", "GPUOverclocking", "GPUOC", "perkeyhook", "CClnk",
    "WakePanelUp_Hook", "HkeyTray",
    "CC30_BG", "cc30wk", "PreCC30", "WKGPU", "OSFD", "TPStatus",
    "PowerBiosServer", "HotkeyService", "ControlCenterTray", "Hotkey", "LedKB",
    "DeviceControl", "FlexiAccessSrv", "QueKb", "KbColorPicker", "hotkeyrtk"
)
$keepProcessNames = @(
    "ClevoOpenControl", "ClevoOpenControl.SetupHelper", "DCHUService", "CCDCHUService",
    "HKClipSvc", "explorer", "dwm", "csrss", "winlogon"
)
$clevoPublishers = @(
    "Clevo", "CLEVO CO.", "CLEVO CORP.", "CLEVO CORPORATION",
    "CLEVO CO., LTD.", "CLEVO CO.,LTD.", "CLEVO CO., LTD", "CLEVO CO.,LTD",
    "CLEVO CO. LTD.", "CLEVO CO. LTD", "CLEVO CO LTD.", "CLEVO CO LTD"
)

function Test-LocalCanonicalPath([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path) -or $path.Length -lt 4) { return $false }
    if ($path.IndexOfAny(@("`r", "`n", "`0")) -ge 0) { return $false }
    if ($path -notmatch '^[A-Za-z]:\\') { return $false }
    if ($path.Substring(2).Contains(':')) { return $false }
    foreach ($part in ($path.Substring(3) -split '\\')) {
        if ([string]::IsNullOrEmpty($part) -or $part -eq '.' -or $part -eq '..' -or
            $part.EndsWith('.') -or $part.EndsWith(' ') -or $part -match '[/"*?<>|]') { return $false }
    }
    try {
        $full = [IO.Path]::GetFullPath($path)
        if (-not $full.Equals($path, [StringComparison]::OrdinalIgnoreCase)) { return $false }
    } catch { return $false }
    $cur = $path
    while (-not [string]::IsNullOrEmpty($cur)) {
        try {
            if (Test-Path -LiteralPath $cur) {
                $item = Get-Item -LiteralPath $cur -Force -ErrorAction Stop
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $false }
            }
        } catch { return $false }
        $parent = Split-Path -Path $cur -Parent
        if ($parent -eq $cur) { break }
        $cur = $parent
    }
    return $true
}

function Test-VerifiedCcEntry([string]$display, [string]$publisher) {
    if ([string]::IsNullOrWhiteSpace($display) -or [string]::IsNullOrWhiteSpace($publisher)) { return $false }
    if (-not ($clevoPublishers -contains $publisher.Trim())) { return $false }
    $d = $display.Trim().ToLowerInvariant()
    if ($d.StartsWith("clevo ")) { $d = $d.Substring(6) }
    if ($d -in @("fn hotkeys and osd", "fn hot keys and osd", "fnkeypack")) { return $true }
    if ($d -match '^control\s*center(?:\s*(?:2\.0|3\.0|4\.0)(?:\s+package(?:\s+v\d+(?:\.\d+)*)?)?|\s*package)?$') { return $true }
    return $false
}

function Get-VerifiedClassicDirs {
    $dirs = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
    $pfRoots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') }
    foreach ($root in @(
        "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    )) {
        if (-not (Test-Path $root)) { continue }
        Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
            $item = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            if (-not $item) { return }
            if (-not (Test-VerifiedCcEntry ([string]$item.DisplayName) ([string]$item.Publisher))) { return }
            $loc = ([string]$item.InstallLocation).Trim().Trim('"').TrimEnd('\')
            if (-not (Test-LocalCanonicalPath $loc)) { return }
            $parent = Split-Path -Path $loc -Parent
            $leaf = Split-Path -Path $loc -Leaf
            if ($leaf.Equals("ControlCenter", [StringComparison]::OrdinalIgnoreCase) -and ($pfRoots -contains $parent)) {
                [void]$dirs.Add($loc)
            }
        }
    }
    return $dirs
}

$verifiedClassicDirs = Get-VerifiedClassicDirs

function Test-CcPackageDir([string]$pkg) {
    $parts = $pkg -split '_'
    if ($parts.Count -ne 5) { return $false }
    if (-not ($appxNames -contains $parts[0])) { return $false }
    if ($parts[1] -notmatch '^\d+\.\d+\.\d+\.\d+$') { return $false }
    if ($parts[2] -notin @("x64", "x86", "arm64", "neutral")) { return $false }
    if ($parts[3] -ne "") { return $false }
    return $parts[4].Equals($appxPublisher, [StringComparison]::OrdinalIgnoreCase)
}

function Test-CcExecutablePath([string]$exePath) {
    if (-not (Test-LocalCanonicalPath $exePath)) { return $false }
    $file = Split-Path -Path $exePath -Leaf
    if (-not $file.EndsWith(".exe", [StringComparison]::OrdinalIgnoreCase)) { return $false }
    $stem = [IO.Path]::GetFileNameWithoutExtension($file)
    if (($keepProcessNames -contains $stem) -or $stem.StartsWith("ClevoOpenControl.", [StringComparison]::OrdinalIgnoreCase)) { return $false }
    if (-not ($processNames -contains $stem)) { return $false }

    $segments = $exePath.Substring(3) -split '\\'
    if ($segments.Count -lt 3) { return $false }
    for ($i = 0; $i -lt $segments.Count - 1; $i++) {
        $seg = $segments[$i].ToLowerInvariant()
        if ($seg.Contains("dchuservice") -or $seg.StartsWith("clevoopencontrol") -or $seg.StartsWith("clevo open control")) { return $false }
    }

    $roots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') }
    foreach ($root in $roots) {
        $ccDir = Join-Path $root "ControlCenter"
        if ($exePath.StartsWith($ccDir + "\", [StringComparison]::OrdinalIgnoreCase)) {
            return $verifiedClassicDirs.Contains($ccDir)
        }
        $waPrefix = (Join-Path $root "WindowsApps") + "\"
        if ($exePath.StartsWith($waPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            $rest = $exePath.Substring($waPrefix.Length)
            $pkg = ($rest -split '\\', 2)[0]
            return Test-CcPackageDir $pkg
        }
    }
    return $false
}

function Get-CommandExecutable([string]$command) {
    if ([string]::IsNullOrWhiteSpace($command)) { return "" }
    if ($command.IndexOfAny(@("`r", "`n", "`0")) -ge 0) { return "" }
    $t = $command.Trim()
    if ($t.StartsWith('"')) {
        $end = $t.IndexOf('"', 1)
        if ($end -lt 2) { return "" }
        if ($end + 1 -lt $t.Length -and -not [char]::IsWhiteSpace($t[$end + 1])) { return "" }
        return $t.Substring(1, $end - 1)
    }
    $space = $t.IndexOfAny(@(' ', "`t"))
    if ($space -gt 0) { return $t.Substring(0, $space) }
    return $t
}

function Expand-KnownProgramFilesRoot([string]$path) {
    if ($path.StartsWith("%ProgramFiles%\", [StringComparison]::OrdinalIgnoreCase) -and $env:ProgramFiles) {
        return $env:ProgramFiles + $path.Substring(14)
    }
    if ($path.StartsWith("%ProgramFiles(x86)%\", [StringComparison]::OrdinalIgnoreCase) -and ${env:ProgramFiles(x86)}) {
        return ${env:ProgramFiles(x86)} + $path.Substring(19)
    }
    return $path
}

foreach ($name in $processNames) {
    Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object {
        $exe = $null
        try { $exe = $_.Path } catch { $exe = $null }
        if (-not $exe) { return }
        if (-not $_.ProcessName.Equals([IO.Path]::GetFileNameWithoutExtension($exe), [StringComparison]::OrdinalIgnoreCase)) { return }
        if (-not (Test-CcExecutablePath $exe)) { return }
        if ($PSCmdlet.ShouldProcess("$($_.ProcessName) ($exe)", "Stop process")) {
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
        $raw = [string]$key.GetValue($valueName, "", [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($valueName -eq "ClevoOpenControl" -or $raw -like "*ClevoOpenControl*") { continue }
        $exe = Get-CommandExecutable $raw
        if ($key.GetValueKind($valueName) -eq [Microsoft.Win32.RegistryValueKind]::ExpandString) {
            $exe = Expand-KnownProgramFilesRoot $exe
        }
        if (Test-CcExecutablePath $exe) {
            if ($PSCmdlet.ShouldProcess("$path\$valueName", "Remove Run value")) {
                Remove-ItemProperty -Path $path -Name $valueName -ErrorAction SilentlyContinue
                Write-Host "Removed Run value $valueName"
            }
        }
    }
}

Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
    $task = $_
    if ($task.TaskPath -like "\Microsoft\*" -or
        $task.TaskName -match "(?i)ClevoOpenControl|DCHU" -or
        $task.TaskPath -match "(?i)ClevoOpenControl|DCHUService") { return $false }
    $matched = $false
    foreach ($action in $task.Actions) {
        $exe = Expand-KnownProgramFilesRoot (Get-CommandExecutable ([string]$action.Execute))
        if (Test-CcExecutablePath $exe) { $matched = $true; break }
    }
    $matched
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.TaskName, "Disable scheduled task")) {
        try { Disable-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -ErrorAction Stop | Out-Null; Write-Host "Disabled task $($_.TaskName)" }
        catch { Write-Warning "Task $($_.TaskName): $($_.Exception.Message)" }
    }
}
Write-Host "Control Center shield applied."
