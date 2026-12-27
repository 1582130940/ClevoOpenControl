# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$All
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root ".tools"

function Test-IsReparsePath([string]$path) {
    try {
        $current = [IO.Path]::GetFullPath($path)
        while (-not [string]::IsNullOrEmpty($current)) {
            if (Test-Path -LiteralPath $current) {
                $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true }
            }
            $parent = Split-Path -Parent $current
            if (-not $parent -or $parent -eq $current) { break }
            $current = $parent
        }
    } catch { return $true }
    return $false
}

function Remove-Target([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    if (Test-IsReparsePath $path) {
        Write-Warning "Skipping reparse point path: $path"
        return
    }
    Write-Host "Removing $path"
    Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
}

function Add-UsedPackage($used, [string]$name, [string]$version) {
    if (-not $name -or -not $version) { return }
    $version = $version.Trim().TrimStart('[').TrimEnd(']').Trim()
    if ($version.Contains(',')) { $version = $version.Split(',')[0].Trim() }
    if (-not $version) { return }
    $key = $name.ToLowerInvariant()
    if (-not $used.ContainsKey($key)) {
        $used[$key] = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    }
    [void]$used[$key].Add($version)
}

function Get-UsedNuGetPackages {
    $used = @{}
    Get-ChildItem -LiteralPath $root -Recurse -Filter project.assets.json -File -ErrorAction SilentlyContinue |
        Where-Object { -not $_.FullName.StartsWith($tools, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object {
            try {
                $assets = Get-Content -LiteralPath $_.FullName -Raw -ErrorAction Stop | ConvertFrom-Json
                if ($null -eq $assets.libraries) { return }
                foreach ($property in $assets.libraries.PSObject.Properties) {
                    $parts = $property.Name.Split('/')
                    if ($parts.Length -ne 2) { continue }
                    Add-UsedPackage $used $parts[0] $parts[1]
                }
                # Self-contained publish also downloads implicit reference/runtime packs
                # which only appear under downloadDependencies, not in libraries.
                if ($null -ne $assets.project -and $null -ne $assets.project.frameworks) {
                    foreach ($framework in $assets.project.frameworks.PSObject.Properties) {
                        foreach ($dep in @($framework.Value.downloadDependencies)) {
                            if ($null -ne $dep) { Add-UsedPackage $used ([string]$dep.name) ([string]$dep.version) }
                        }
                    }
                }
            } catch { }
        }
    return $used
}

function Get-InstalledRuntimeVersions {
    $versions = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $shared = Join-Path $tools "dotnet\shared"
    if (-not (Test-Path -LiteralPath $shared)) { return $versions }
    foreach ($frameworkDir in Get-ChildItem -LiteralPath $shared -Directory -ErrorAction SilentlyContinue) {
        foreach ($versionDir in Get-ChildItem -LiteralPath $frameworkDir.FullName -Directory -ErrorAction SilentlyContinue) {
            [void]$versions.Add($versionDir.Name)
        }
    }
    return $versions
}

function Get-RequiredCargoCrates {
    $required = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $lock = Join-Path $root "native\Cargo.lock"
    if (-not (Test-Path -LiteralPath $lock)) { return $required }
    $name = $null
    $version = $null
    $source = $null
    foreach ($line in Get-Content -LiteralPath $lock) {
        if ($line -eq '[[package]]') {
            if ($name -and $version -and $source) { [void]$required.Add("$name-$version") }
            $name = $null; $version = $null; $source = $null; continue
        }
        if ($line -match '^name = "([^"]+)"$') { $name = $Matches[1] }
        elseif ($line -match '^version = "([^"]+)"$') { $version = $Matches[1] }
        elseif ($line -match '^source = "registry\+') { $source = $true }
    }
    if ($name -and $version -and $source) { [void]$required.Add("$name-$version") }
    return $required
}

# Read references before obj/ is deleted so stale package versions can be pruned.
$projects = @('ClevoOpenControl', 'ClevoOpenControl.Core', 'ClevoOpenControl.UI',
    'ClevoOpenControl.Views', 'ClevoOpenControl.SetupHelper', 'ClevoOpenControl.Probe',
    'ClevoOpenControl.Tests')
$missingAssets = @($projects | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $root "$_\obj\project.assets.json"))
})
$usedNuGet = Get-UsedNuGetPackages
$installedRuntimes = Get-InstalledRuntimeVersions
$requiredCargo = Get-RequiredCargoCrates

# Repository build outputs (recreated by build.ps1 / test.ps1).
foreach ($project in $projects) {
    Remove-Target (Join-Path $root "$project\bin")
    Remove-Target (Join-Path $root "$project\obj")
}
Remove-Target (Join-Path $root "publish")
Remove-Target (Join-Path $root "installer\dist")
Remove-Target (Join-Path $root "native\target")

# Transient .tools outputs and caches; toolchains and current package versions stay.
Remove-Target (Join-Path $tools "fluentsetup-cache")
Remove-Target (Join-Path $tools "dotnet-home\.nuget")
Remove-Target (Join-Path $tools "rust-download")
Remove-Target (Join-Path $tools "rust-smoke")

if ($All) {
    # Drop the offline package caches entirely; the next restore needs network.
    Remove-Target (Join-Path $tools "nuget")
    Remove-Target (Join-Path $tools "cargo\registry")
    Remove-Target (Join-Path $tools "cargo\git")
} else {
    # Keep only NuGet package versions referenced by current project assets. Requiring a
    # complete assets set avoids treating packages that belong to an unrestored project as stale.
    $nugetRoot = Join-Path $tools "nuget"
    if ($missingAssets.Count -gt 0) {
        Write-Host "Skipping stale NuGet pruning: missing project.assets.json for $($missingAssets -join ', ')."
    } elseif ($usedNuGet.Count -gt 0 -and (Test-Path -LiteralPath $nugetRoot)) {
        $pruned = 0
        foreach ($packageDir in Get-ChildItem -LiteralPath $nugetRoot -Directory -ErrorAction SilentlyContinue) {
            $name = $packageDir.Name.ToLowerInvariant()
            $versions = if ($usedNuGet.ContainsKey($name)) { $usedNuGet[$name] } else { $null }
            $isRuntimePack = $name -match '^microsoft\.(netcore|aspnetcore|windowsdesktop)\.app\.runtime\.'
            foreach ($versionDir in Get-ChildItem -LiteralPath $packageDir.FullName -Directory -ErrorAction SilentlyContinue) {
                if ($null -ne $versions -and $versions.Contains($versionDir.Name)) { continue }
                # Runtime packs are restored only for self-contained publish and match the
                # installed shared framework version.
                if ($isRuntimePack -and $installedRuntimes.Contains($versionDir.Name)) { continue }
                if (Test-IsReparsePath $versionDir.FullName) {
                    Write-Warning "Skipping reparse point package directory: $($versionDir.FullName)"
                    continue
                }
                Write-Host "Pruning stale NuGet package $($packageDir.Name)/$($versionDir.Name)"
                Remove-Item -LiteralPath $versionDir.FullName -Recurse -Force -ErrorAction SilentlyContinue
                $pruned++
            }
            if (-not (Test-IsReparsePath $packageDir.FullName) -and
                -not (Get-ChildItem -LiteralPath $packageDir.FullName -Force -ErrorAction SilentlyContinue)) {
                Remove-Item -LiteralPath $packageDir.FullName -Force -ErrorAction SilentlyContinue
            }
        }
        if ($pruned -gt 0) { Write-Host "Pruned $pruned stale NuGet package version(s)." }
    }

    # Keep only registry crates named in native/Cargo.lock.
    $registryRoot = Join-Path $tools "cargo\registry"
    if ($requiredCargo.Count -gt 0 -and (Test-Path -LiteralPath $registryRoot)) {
        $pruned = 0
        foreach ($area in 'src', 'cache') {
            $areaDir = Join-Path $registryRoot $area
            if (-not (Test-Path -LiteralPath $areaDir)) { continue }
            foreach ($indexDir in Get-ChildItem -LiteralPath $areaDir -Directory -ErrorAction SilentlyContinue) {
                foreach ($entry in Get-ChildItem -LiteralPath $indexDir.FullName -Force -ErrorAction SilentlyContinue) {
                    $key = if ($entry.PSIsContainer) { $entry.Name } elseif ($entry.Name.EndsWith('.crate', [StringComparison]::OrdinalIgnoreCase)) { $entry.Name.Substring(0, $entry.Name.Length - 6) } else { $null }
                    if (-not $key -or $requiredCargo.Contains($key)) { continue }
                    if (Test-IsReparsePath $entry.FullName) {
                        Write-Warning "Skipping reparse point Cargo cache entry: $($entry.FullName)"
                        continue
                    }
                    Write-Host "Pruning stale Cargo crate $($entry.Name)"
                    Remove-Item -LiteralPath $entry.FullName -Recurse -Force -ErrorAction SilentlyContinue
                    $pruned++
                }
            }
        }
        if ($pruned -gt 0) { Write-Host "Pruned $pruned stale Cargo cache entr(y/ies)." }
    }
}
Write-Host "Clean complete."
