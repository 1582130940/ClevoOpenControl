# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [string]$PawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe",
    [string]$PawnIoVersion = "2.2.0.0",
    [string]$PawnIoSha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032",
    [string]$AcpiBridgeSource = "G:\Model\Clevo X58xWNx\Driver\Clevo AcpiBridge1 7.0.67.0",
    [string]$OutputDir = "$PSScriptRoot\..\installer\payload\drivers"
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

# Clevo Insyde AcpiBridge driver package (copied from the local OEM package for packaging only).
if (Test-Path $AcpiBridgeSource) {
    $driverOut = Join-Path $OutputDir "AcpiBridge1"
    New-Item -ItemType Directory -Force -Path $driverOut | Out-Null
    foreach ($name in @("AcpiBridge1.Inf", "AcpiBridge1.Sys", "AcpiBridge1.cat", "InsydeDCHU.dll", "DCHUService.exe", "WakePanelUp_Hook.exe")) {
        $src = Join-Path $AcpiBridgeSource $name
        if (Test-Path $src) { Copy-Item $src $driverOut -Force }
    }
    Write-Host "Copied AcpiBridge1 driver package from $AcpiBridgeSource"
} else {
    Write-Warning "AcpiBridge source not found: $AcpiBridgeSource (driver update payload skipped)"
}
