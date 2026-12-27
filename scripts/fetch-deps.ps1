# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [string]$PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
    [string]$PawnIoVersion = "2.2.0.0",
    [string]$PawnIoSha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032",
    [string]$AcpiBridgeSource = "",
    [string]$AcpiBridgeLegacySource = "",
    [string]$DchuSource = "C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll",
    [string]$OutputDir = "$PSScriptRoot\..\drivers"
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# PawnIO installer (pinned version + SHA-256 verified, never executed by this script).
$pawnPath = Join-Path $OutputDir "PawnIO_setup.exe"
if (-not (Test-Path $pawnPath)) {
    Write-Host "Downloading PawnIO $PawnIoVersion ..."
    Invoke-WebRequest -Uri $PawnIoUrl -OutFile $pawnPath -UseBasicParsing
}
$hash = (Get-FileHash $pawnPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $PawnIoSha256.ToLowerInvariant()) {
    Remove-Item $pawnPath -Force -ErrorAction SilentlyContinue
    throw "PawnIO_setup.exe SHA-256 mismatch: $hash"
}
Set-Content -Path (Join-Path $OutputDir "PawnIO.version") -Value $PawnIoVersion -Encoding ASCII
Write-Host "PawnIO $PawnIoVersion ready ($hash)"

# Clevo Insyde AcpiBridge driver packages (refresh the copies committed under drivers/ from local OEM packages).
# ACPI\CLV0002 -> AcpiBridge1 (newer Insyde DCHU bridge)
if (-not [string]::IsNullOrWhiteSpace($AcpiBridgeSource) -and (Test-Path $AcpiBridgeSource)) {
    $driverOut = Join-Path $OutputDir "AcpiBridge1"
    New-Item -ItemType Directory -Force -Path $driverOut | Out-Null
    foreach ($name in @("AcpiBridge1.Inf", "AcpiBridge1.Sys", "AcpiBridge1.cat", "InsydeDCHU.dll", "DCHUService.exe", "WakePanelUp_Hook.exe")) {
        $src = Join-Path $AcpiBridgeSource $name
        if (Test-Path $src) { Copy-Item $src $driverOut -Force }
    }
    Write-Host "Copied AcpiBridge1 driver package (ACPI\CLV0002) from $AcpiBridgeSource"
} elseif (-not [string]::IsNullOrWhiteSpace($AcpiBridgeSource)) {
    Write-Warning "AcpiBridge1 source not found: $AcpiBridgeSource (CLV0002 driver payload skipped)"
}

# ACPI\CLV0001 -> older Insyde AcpiBridge package
if (-not [string]::IsNullOrWhiteSpace($AcpiBridgeLegacySource) -and (Test-Path $AcpiBridgeLegacySource)) {
    $driverOut = Join-Path $OutputDir "AcpiBridge"
    New-Item -ItemType Directory -Force -Path $driverOut | Out-Null
    foreach ($name in @("AcpiBridge.Inf", "AcpiBridge.Sys", "acpibridge.cat")) {
        $src = Join-Path $AcpiBridgeLegacySource $name
        if (Test-Path $src) { Copy-Item $src $driverOut -Force }
    }
    Write-Host "Copied AcpiBridge driver package (ACPI\CLV0001) from $AcpiBridgeLegacySource"
} elseif (-not [string]::IsNullOrWhiteSpace($AcpiBridgeLegacySource)) {
    Write-Warning "AcpiBridge legacy source not found: $AcpiBridgeLegacySource (CLV0001 driver payload skipped)"
}


# Full InsydeDCHU.dll (package-capable build) for the app's private DCHU directory.
# It is copied into the publish app's own DCHU\ folder, never left in Control Center's folder.
if (Test-Path $DchuSource) {
    $dchuOut = Join-Path $OutputDir "DCHU"
    New-Item -ItemType Directory -Force -Path $dchuOut | Out-Null
    Copy-Item $DchuSource (Join-Path $dchuOut "InsydeDCHU.dll") -Force
    Write-Host "Copied InsydeDCHU.dll from $DchuSource into the private DCHU payload"
} else {
    Write-Warning "InsydeDCHU.dll source not found: $DchuSource (app-private DCHU payload will be missing; package-based DCHU features will be unavailable until it is provided)"
}
