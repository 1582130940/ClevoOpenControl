# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$langDir = Join-Path $Root 'ClevoOpenControl\Assets\Lang'
$changelogDir = Join-Path $Root 'ClevoOpenControl\Assets\Changelog'
$script:errors = New-Object System.Collections.Generic.List[string]

function Add-Error([string]$message) {
    $script:errors.Add($message)
}

function Read-JsonFile([string]$path) {
    $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    return $text | ConvertFrom-Json
}

function Read-StringMap([string]$path) {
    $obj = Read-JsonFile $path
    $map = @{}
    foreach ($prop in $obj.PSObject.Properties) {
        $map[$prop.Name] = [string]$prop.Value
    }
    return $map
}

function Get-PlaceholderKey([string]$value) {
    $indices = @()
    $found = [regex]::Matches($value, '\{(\d+)(?:[^{}]*)\}')
    foreach ($match in $found) {
        $indices += [int]$match.Groups[1].Value
    }
    return (($indices | Sort-Object -Unique) -join ',')
}

function Get-DuplicateKeys([string]$path) {
    $seen = @{}
    $dupes = New-Object System.Collections.Generic.List[string]
    foreach ($line in [System.IO.File]::ReadAllLines($path, [System.Text.Encoding]::UTF8)) {
        if ($line -match '^\s*"((?:[^"\\]|\\.)*)"\s*:') {
            $key = $Matches[1]
            if ($seen.ContainsKey($key)) {
                $dupes.Add($key)
            }
            else {
                $seen[$key] = $true
            }
        }
    }
    return $dupes
}

$manifestPath = Join-Path $langDir 'languages.json'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    Add-Error "Missing language manifest: $manifestPath"
    $manifest = $null
}
else {
    try {
        $manifest = Read-JsonFile $manifestPath
    }
    catch {
        Add-Error "Invalid language manifest: $($_.Exception.Message)"
        $manifest = $null
    }
}

$entries = @()
$defaultCode = ''
$files = @{}
$displayNames = @{}
if ($null -ne $manifest) {
    $defaultCode = ([string]$manifest.default).Trim()
    if ($null -ne $manifest.languages) {
        $entries = @($manifest.languages)
    }
    if ($entries.Count -eq 0) {
        Add-Error 'languages.json must declare at least one language'
    }
    foreach ($entry in $entries) {
        $code = ([string]$entry.code).Trim()
        if ([string]::IsNullOrWhiteSpace($code) -or $code -ieq 'auto') {
            Add-Error 'Language entry has an empty or reserved code'
            continue
        }
        $lower = $code.ToLowerInvariant()
        if ($displayNames.ContainsKey($lower)) {
            Add-Error "Duplicate language code: $code"
            continue
        }
        $displayNames[$lower] = [string]$entry.displayName
        if ([string]::IsNullOrWhiteSpace([string]$entry.displayName)) {
            Add-Error "Language '$code' has no displayName"
        }
        $file = ([string]$entry.file).Trim()
        if ([string]::IsNullOrWhiteSpace($file) -or $file -ne [System.IO.Path]::GetFileName($file)) {
            Add-Error "Language '$code' has an invalid file name: $file"
            continue
        }
        $path = Join-Path $langDir $file
        if (-not (Test-Path -LiteralPath $path)) {
            Add-Error "Language '$code' file is missing: $file"
            continue
        }
        $files[$lower] = $path

        $changelog = ([string]$entry.changelog).Trim()
        if ([string]::IsNullOrWhiteSpace($changelog)) {
            $changelog = "$code.md"
        }
        if ($changelog -ne [System.IO.Path]::GetFileName($changelog)) {
            Add-Error "Language '$code' has an invalid changelog name: $changelog"
        }
        elseif (-not (Test-Path -LiteralPath (Join-Path $changelogDir $changelog))) {
            Add-Error "Language '$code' changelog is missing: $changelog"
        }
    }
    if ([string]::IsNullOrWhiteSpace($defaultCode)) {
        Add-Error 'languages.json has no default language'
    }
    elseif (-not $displayNames.ContainsKey($defaultCode.ToLowerInvariant())) {
        Add-Error "Default language '$defaultCode' is not listed in languages"
    }
}

$defaultPath = $null
if ($displayNames.ContainsKey($defaultCode.ToLowerInvariant())) {
    $defaultPath = $files[$defaultCode.ToLowerInvariant()]
}
$defaultMap = $null
if ($null -ne $defaultPath) {
    try {
        $defaultMap = Read-StringMap $defaultPath
    }
    catch {
        Add-Error "Invalid JSON in ${defaultCode}: $($_.Exception.Message)"
    }
}

foreach ($lower in $files.Keys) {
    $path = $files[$lower]
    $code = if ($lower -eq $defaultCode.ToLowerInvariant()) { $defaultCode } else { $lower }
    $name = [System.IO.Path]::GetFileName($path)
    foreach ($dup in (Get-DuplicateKeys $path)) {
        Add-Error "Duplicate key '$dup' in $name"
    }
    try {
        $map = Read-StringMap $path
    }
    catch {
        Add-Error "Invalid JSON in ${name}: $($_.Exception.Message)"
        continue
    }
    if ($map.Count -eq 0) {
        Add-Error "$name has no keys"
    }
    foreach ($key in $map.Keys) {
        if ([string]::IsNullOrWhiteSpace([string]$map[$key])) {
            Add-Error "$code has an empty value for '$key'"
        }
    }
    if ($null -eq $defaultMap -or $lower -eq $defaultCode.ToLowerInvariant()) {
        continue
    }
    foreach ($key in $defaultMap.Keys) {
        if (-not $map.ContainsKey($key)) {
            Add-Error "$code is missing key '$key'"
        }
    }
    foreach ($key in $map.Keys) {
        if (-not $defaultMap.ContainsKey($key)) {
            Add-Error "$code has extra key '$key'"
            continue
        }
        $expected = Get-PlaceholderKey ([string]$defaultMap[$key])
        $actual = Get-PlaceholderKey ([string]$map[$key])
        if ($expected -ne $actual) {
            Add-Error "$code placeholder mismatch for '$key' (expected {$expected}, got {$actual})"
        }
    }
}

foreach ($readme in @('README.md', 'README.zh-Hans.md', 'README.zh-Hant.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $Root $readme))) {
        Add-Error "Missing README translation: $readme"
    }
}

if ($script:errors.Count -gt 0) {
    Write-Host 'Language resource check failed:' -ForegroundColor Red
    foreach ($message in $script:errors) {
        Write-Host "  - $message"
    }
    exit 1
}

$keyCount = if ($null -ne $defaultMap) { $defaultMap.Count } else { 0 }
Write-Host "Language resources OK: $($entries.Count) languages, $keyCount keys."
exit 0
