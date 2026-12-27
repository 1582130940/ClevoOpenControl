# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

#requires -RunAsAdministrator
<#
.SYNOPSIS
    Deep-cleans Clevo Control Center (UWP/AppX packages, installer entry, services, install folder,
    startup hooks and unsupported configs).
.DESCRIPTION
    Intended for users who want to remove Control Center completely to avoid conflicts.
    Control Center is uninstalled through its verified UWP/AppX packages (exact allowlist and
    Clevo publisher) and verified classic installer/MSI entries first. Residual folders,
    services and configs are removed only after at least one verified uninstall succeeds.
    CCDCHUService is part of the AcpiBridge driver package and is left untouched.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$RemoveAllCcRegistry
)

$ErrorActionPreference = "Continue"
& (Join-Path $PSScriptRoot "cc-shield.ps1") -WhatIf:$WhatIfPreference

$confirmedUninstalls = 0

# 1. Uninstall verified CC UWP/AppX packages for all users.
$appxPublisher = "6h6z29zh29qx0"
$appxNames = @(
    "CLEVOCO.FnhotkeysandOSD", "CLEVOCO.ControlCenter", "CLEVOCO.ControlCenter3.0",
    "CLEVOCO.ControlCenter4.0", "CLEVOCO.CC30", "CLEVOCO.CC40", "CLEVOCO.FanSpeedSetting",
    "CLEVOCO.504814C03D814", "CLEVOCO.LEDKeyboardSetting", "CLEVOCO.BatteryPackUtility",
    "CLEVOCO.BatteryUtility", "CLEVOCO.Flexikey", "CLEVOCO.EnergySave",
    "CLEVOCO.EnergySaveUtility", "CLEVOCO.GPUOverclocking",
    "CLEVOCO.CPUOverclocking", "Clevo.ControlCenter", "ControlCenter"
)

Get-AppxPackage -AllUsers -ErrorAction SilentlyContinue | Where-Object {
    $parts = $_.PackageFullName -split '_'
    ($appxNames -contains $_.Name) -and
    ($_.PackageFamilyName -eq "$($_.Name)_$appxPublisher") -and
    ($parts.Count -eq 5) -and ($parts[0] -eq $_.Name) -and
    ($parts[1] -match '^\d+\.\d+\.\d+\.\d+$') -and
    ($parts[2] -in @("x64", "x86", "arm64", "neutral")) -and
    ($parts[3] -eq "") -and
    ($parts[4].Equals($appxPublisher, [StringComparison]::OrdinalIgnoreCase))
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.PackageFullName, "Remove AppX package")) {
        try {
            Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction Stop
            $confirmedUninstalls++
            Write-Host "Removed UWP package $($_.Name)"
        } catch {
            try {
                Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop
                $confirmedUninstalls++
                Write-Host "Removed UWP package $($_.Name)"
            } catch { Write-Warning "Remove $($_.Name): $($_.Exception.Message)" }
        }
    }
}

Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue | Where-Object {
    $parts = $_.PackageName -split '_'
    ($appxNames -contains $_.DisplayName) -and ($parts.Count -eq 5) -and
    ($parts[0] -eq $_.DisplayName) -and
    ($parts[1] -match '^\d+\.\d+\.\d+\.\d+$') -and
    ($parts[2] -in @("x64", "x86", "arm64", "neutral")) -and
    ($parts[3] -eq "") -and
    ($parts[4].Equals($appxPublisher, [StringComparison]::OrdinalIgnoreCase))
} | ForEach-Object {
    if ($PSCmdlet.ShouldProcess($_.PackageName, "Remove provisioned AppX package")) {
        try {
            Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -ErrorAction Stop | Out-Null
            Write-Host "Removed provisioned package $($_.DisplayName)"
        } catch { Write-Warning "Remove provisioned $($_.DisplayName): $($_.Exception.Message)" }
    }
}

# 2. Uninstall verified classic installer/MSI entries for Control Center.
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
        return ([IO.Path]::GetFullPath($path)).Equals($path, [StringComparison]::OrdinalIgnoreCase)
    } catch { return $false }
}

function Test-ReparsePointPath([string]$path) {
    try {
        if (-not (Test-Path -LiteralPath $path)) { return $false }
        $item = Get-Item -LiteralPath $path -Force -ErrorAction Stop
        return (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
    } catch { return $true }
}

function Test-TreeHasReparseOrProtected([string]$root) {
    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push($root)
    while ($stack.Count -gt 0) {
        $current = $stack.Pop()
        try { $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop } catch { return $true }
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true }
        if ($item.PSIsContainer) {
            try {
                foreach ($child in Get-ChildItem -LiteralPath $current -Force -ErrorAction Stop) {
                    if (($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true }
                    if ($child.Name -match '(?i)DCHUService|^ClevoOpenControl|^Clevo Open Control') { return $true }
                    if ($child.PSIsContainer) { $stack.Push($child.FullName) }
                }
            } catch { return $true }
        }
    }
    return $false
}

function Get-SafeCcInstallDirectory([string]$location) {
    if ([string]::IsNullOrWhiteSpace($location)) { return $null }
    $trimmed = $location.Trim().Trim('"').TrimEnd('\')
    if (-not (Test-LocalCanonicalPath $trimmed)) { return $null }
    $parent = Split-Path -Path $trimmed -Parent
    $leaf = Split-Path -Path $trimmed -Leaf
    if (-not $leaf.Equals("ControlCenter", [StringComparison]::OrdinalIgnoreCase)) { return $null }
    $allowedRoots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') }
    if (-not ($allowedRoots -contains $parent)) { return $null }
    if (Test-TreeHasReparseOrProtected $trimmed) { return $null }
    return $trimmed
}

function Split-UninstallCommand([string]$command) {
    if ([string]::IsNullOrWhiteSpace($command) -or $command.IndexOfAny(@("`r", "`n", "`0")) -ge 0) { return @("", @()) }
    $t = $command.Trim()
    if ($t.StartsWith('"')) {
        $end = $t.IndexOf('"', 1)
        if ($end -lt 2) { return @("", @()) }
        if ($end + 1 -lt $t.Length -and -not [char]::IsWhiteSpace($t[$end + 1])) { return @("", @()) }
        $exe = $t.Substring(1, $end - 1)
        $rest = $t.Substring($end + 1).Trim()
    } else {
        $space = $t.IndexOfAny(@(' ', "`t"))
        if ($space -gt 0) { $exe = $t.Substring(0, $space); $rest = $t.Substring($space + 1).Trim() }
        else { $exe = $t; $rest = "" }
    }
    $args = if ($rest) { @($rest -split '\s+') } else { @() }
    return @($exe, $args)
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

$clevoPublishers = @(
    "Clevo", "CLEVO CO.", "CLEVO CORP.", "CLEVO CORPORATION",
    "CLEVO CO., LTD.", "CLEVO CO.,LTD.", "CLEVO CO., LTD", "CLEVO CO.,LTD",
    "CLEVO CO. LTD.", "CLEVO CO. LTD", "CLEVO CO LTD.", "CLEVO CO LTD"
)

function Test-VerifiedCcEntry([string]$display, [string]$publisher) {
    if ([string]::IsNullOrWhiteSpace($display) -or [string]::IsNullOrWhiteSpace($publisher)) { return $false }
    if (-not ($clevoPublishers -contains $publisher.Trim())) { return $false }
    $d = $display.Trim().ToLowerInvariant()
    if ($d.StartsWith("clevo ")) { $d = $d.Substring(6) }
    if ($d -in @("fn hotkeys and osd", "fn hot keys and osd", "fnkeypack")) { return $true }
    if ($d -match '^control\s*center(?:\s*(?:2\.0|3\.0|4\.0)(?:\s+package(?:\s+v\d+(?:\.\d+)*)?)?|\s*package)?$') { return $true }
    return $false
}

$uninstallRoots = @(
    "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
)
$confirmedDirs = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
$sharedDirs = New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)
$allowedSilentFlags = @("/S", "/SILENT", "/VERYSILENT", "/NORESTART", "/SUPPRESSMSGBOXES", "/LOG")
$allowedUninstallers = @("unins000.exe", "unins.exe", "uninstall.exe", "uninst.exe")

# Detect any unrelated product sharing a ControlCenter directory before removing anything.
foreach ($root in $uninstallRoots) {
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
        $item = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
        if (-not $item) { return }
        if (Test-VerifiedCcEntry ([string]$item.DisplayName) ([string]$item.Publisher)) { return }
        $safe = Get-SafeCcInstallDirectory ([string]$item.InstallLocation)
        if ($safe) { [void]$sharedDirs.Add($safe) }
    }
}

foreach ($root in $uninstallRoots) {
    if (-not (Test-Path $root)) { continue }
    Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
        $regPath = $_.PSPath
        $keyName = $_.PSChildName
        $item = Get-ItemProperty $regPath -ErrorAction SilentlyContinue
        if (-not $item) { return }
        $display = [string]$item.DisplayName
        $publisher = [string]$item.Publisher
        if (-not (Test-VerifiedCcEntry $display $publisher)) { return }

        $location = [string]$item.InstallLocation
        $safeLocation = if ($location) { Get-SafeCcInstallDirectory $location } else { $null }
        if ($location -and -not $safeLocation) {
            Write-Warning "Skipping unexpected Control Center install folder: $location"
        }

        if (-not $PSCmdlet.ShouldProcess($display, "Uninstall classic Control Center package")) { return }
        $validGuid = ($keyName -match '^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$') -and
            ($keyName -ne '{00000000-0000-0000-0000-000000000000}')
        $isMsi = ($item.WindowsInstaller -eq 1)
        $exitCode = -1

        if ($isMsi) {
            if (-not $validGuid) {
                Write-Warning "Skipping MSI entry ${display}: invalid product code $keyName"
                return
            }
            & msiexec.exe /x $keyName /qn /norestart | Out-Null
            $exitCode = $LASTEXITCODE
        } else {
            if ($validGuid) {
                Write-Warning "Skipping GUID entry ${display}: WindowsInstaller != 1"
                return
            }
            $quiet = [string]$item.QuietUninstallString
            $uninstall = [string]$item.UninstallString
            $source = if (-not [string]::IsNullOrWhiteSpace($quiet)) { $quiet } else { $uninstall }
            $parsed = Split-UninstallCommand $source
            $exe = [string]$parsed[0]
            $cmdArgs = @($parsed[1])
            $file = if ($exe) { (Split-Path -Path $exe -Leaf).ToLowerInvariant() } else { "" }
            $dir = if ($exe) { Split-Path -Path $exe -Parent } else { "" }
            $flagsOk = $true
            foreach ($a in $cmdArgs) {
                if (-not ($allowedSilentFlags -contains $a)) { $flagsOk = $false; break }
            }
            if (-not $safeLocation -or -not (Test-LocalCanonicalPath $exe) -or -not (Test-Path -LiteralPath $exe -PathType Leaf) -or
                (Test-ReparsePointPath $exe) -or -not ($allowedUninstallers -contains $file) -or
                -not $dir.Equals($safeLocation, [StringComparison]::OrdinalIgnoreCase) -or -not $flagsOk) {
                Write-Warning "Skipping untrusted uninstaller for ${display}: $source"
                return
            }
            if ([string]::IsNullOrWhiteSpace($quiet) -or $cmdArgs.Count -eq 0) {
                $extra = if ($file -in @("unins000.exe", "unins.exe")) { @("/VERYSILENT", "/NORESTART", "/SUPPRESSMSGBOXES") } else { @("/S") }
                $cmdArgs = @($cmdArgs + $extra)
            }
            & $exe @cmdArgs | Out-Null
            $exitCode = $LASTEXITCODE
        }

        if ($exitCode -notin @(0, 3010, 1641)) {
            Write-Warning "Uninstall ${display} exited with code $exitCode; keeping files for inspection"
            return
        }
        if (Test-Path $regPath) {
            Write-Warning "Uninstall ${display} completed but registration still exists; keeping files"
            return
        }
        $confirmedUninstalls++
        if ($safeLocation -and -not $sharedDirs.Contains($safeLocation)) {
            [void]$confirmedDirs.Add($safeLocation)
        }
        Write-Host "Uninstalled $display"
    }
}

if ($confirmedUninstalls -eq 0) {
    Write-Host "No verified Control Center installation was uninstalled; folders, services and configs retained."
    return
}

# 3. Stop and delete verified leftover HKClipSvc service (keep CCDCHUService in the driver store).
if ($confirmedDirs.Count -gt 0) {
    Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object {
        if ($_.Name -ne 'HKClipSvc') { return $false }
        if ($_.ServiceType -notmatch 'Own Process|Share Process') { return $false }
        $parsed = Split-UninstallCommand ([string]$_.PathName)
        $img = Expand-KnownProgramFilesRoot ([string]$parsed[0])
        if (-not (Test-LocalCanonicalPath $img) -or (Test-ReparsePointPath $img)) { return $false }
        if (-not (Split-Path -Path $img -Leaf).Equals("HKClipSvc.exe", [StringComparison]::OrdinalIgnoreCase)) { return $false }
        $matched = $false
        foreach ($d in $confirmedDirs) {
            if ($img.StartsWith($d + "\", [StringComparison]::OrdinalIgnoreCase)) { $matched = $true; break }
        }
        $matched
    } | ForEach-Object {
        if ($PSCmdlet.ShouldProcess($_.Name, "Stop and remove service")) {
            Stop-Service -Name $_.Name -Force -ErrorAction SilentlyContinue
            & sc.exe delete $_.Name | Out-Null
            Write-Host "Removed service $($_.Name)"
        }
    }
}

# 4. Remove verified leftover installation folders with retries after services are released.
foreach ($dir in $confirmedDirs) {
    if ($sharedDirs.Contains($dir)) { continue }
    $safeDir = Get-SafeCcInstallDirectory $dir
    if (-not $safeDir -or -not (Test-Path -LiteralPath $safeDir)) { continue }
    if (-not $PSCmdlet.ShouldProcess($safeDir, "Remove folder")) { continue }
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        try {
            Remove-Item -LiteralPath $safeDir -Recurse -Force -ErrorAction Stop
            Write-Host "Removed $safeDir"
            break
        } catch {
            if ($attempt -eq 4) { Write-Warning "Remove ${safeDir}: $($_.Exception.Message)" }
            else { Start-Sleep -Milliseconds 500 }
        }
    }
}

# 5. Remove unsupported Flexikey / CPU OC / GPU OC configurations.
$comboKeyDir = "C:\ComboKey"
$comboKeySafe = (Test-Path -LiteralPath $comboKeyDir -PathType Container) -and -not (Test-ReparsePointPath $comboKeyDir)
if ($comboKeySafe) {
    foreach ($file in @("profile_Flexikey.xml", "profile_CPUOC.xml", "profile_GPUOC.xml", "profile_CPU_OC.xml", "profile_GPU_OC.xml")) {
        $p = Join-Path $comboKeyDir $file
        if (-not (Test-Path -LiteralPath $p -PathType Leaf) -or (Test-ReparsePointPath $p)) { continue }
        if ($PSCmdlet.ShouldProcess($p, "Remove unsupported profile")) {
            Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
            Write-Host "Removed $p"
        }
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
    foreach ($sub in @("HKCU:\Software\ControlCenter2.0", "HKCU:\Software\ControlCenter3.0", "HKCU:\Software\ComboKey")) {
        if ((Test-Path $sub) -and $PSCmdlet.ShouldProcess($sub, "Remove CC registry key")) {
            Remove-Item $sub -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host "Removed $sub"
        }
    }
}

Write-Host "Control Center deep clean finished. A restart is recommended."
