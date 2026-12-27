# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$Force,
    [switch]$Build,
    [switch]$Installer,
    [string]$DotNetSdkVersion = "11.0.101",
    [string]$RustVersion = "1.100.1",
    [string]$FluentSetupVersion = "1.6.1"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root ".tools"
New-Item -ItemType Directory -Force -Path $tools | Out-Null
# Keep every dotnet/NuGet artifact inside .tools and never leave build servers running.
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_CLI_HOME = Join-Path $tools "dotnet-home"
$env:NUGET_PACKAGES = Join-Path $tools "nuget"
$env:MSBUILDDISABLENODEREUSE = "1"
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null
$env:DOTNET_ROOT = Join-Path $tools "dotnet"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Remove-SafeDirectory([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    try {
        $current = [IO.Path]::GetFullPath($path)
        while (-not [string]::IsNullOrEmpty($current)) {
            if (Test-Path -LiteralPath $current) {
                $item = Get-Item -LiteralPath $current -Force -ErrorAction Stop
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                    throw "Refusing to remove through a reparse point: $path"
                }
            }
            $parent = Split-Path -Parent $current
            if (-not $parent -or $parent -eq $current) { break }
            $current = $parent
        }
    } catch { throw }
    Remove-Item -LiteralPath $path -Recurse -Force
}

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
    Remove-SafeDirectory $dotnetDir
    Expand-Archive -Path $sdkArchive -DestinationPath $dotnetDir -Force
    if (-not (Test-Path $dotnetExe)) { throw "dotnet.exe was not found after extracting $sdkArchive" }
    Remove-Item -LiteralPath $sdkArchive -Force -ErrorAction SilentlyContinue
}
& $dotnetExe --version

# 2. FluentSetup CLI inside .tools\fluentsetup (used by scripts\build.ps1 -Installer).
$fsDir = Join-Path $tools "fluentsetup"
$fsPkg = Join-Path $fsDir "pkg"
$fsDll = Join-Path $fsPkg "tools\net10.0\any\fsetup.dll"
$env:DOTNET_ROLL_FORWARD = "Major"
$fsVersion = $null
if (Test-Path -LiteralPath $fsDll) {
    try {
        $reported = & $dotnetExe $fsDll --version 2>$null | Select-Object -First 1
        if ($null -ne $reported) { $fsVersion = $reported.ToString().Trim() }
    } catch { $fsVersion = $null }
}
$fsOk = (Test-Path -LiteralPath $fsDll) -and $fsVersion -and ($fsVersion -like "$FluentSetupVersion*")
if ($Force -or -not $fsOk) {
    New-Item -ItemType Directory -Force -Path $fsDir | Out-Null
    $pkgZip = Join-Path $fsDir "cli-$FluentSetupVersion.zip"
    $pkgUrl = "https://api.nuget.org/v3-flatcontainer/fluentsetup.cli/$FluentSetupVersion/fluentsetup.cli.$FluentSetupVersion.nupkg"
    Get-File $pkgUrl $pkgZip
    Remove-SafeDirectory $fsPkg
    Expand-Archive -Path $pkgZip -DestinationPath $fsPkg -Force
    if (-not (Test-Path $fsDll)) { throw "FluentSetup CLI was not found after extracting $pkgZip" }
    Remove-Item -LiteralPath $pkgZip -Force -ErrorAction SilentlyContinue
}
& $dotnetExe $fsDll --version

$fsetupCmd = Join-Path $fsDir "fsetup.cmd"
Set-Content -Path $fsetupCmd -Encoding ASCII -Value @"
@echo off
set DOTNET_ROLL_FORWARD=Major
"%~dp0..\dotnet\dotnet.exe" "%~dp0pkg\tools\net10.0\any\fsetup.dll" %*
"@
# 3. Portable Rust toolchain inside .tools\cargo and .tools\rustup (builds coc_native.dll and coc-core-service.exe).
$cargoHome = Join-Path $tools "cargo"
$rustupHome = Join-Path $tools "rustup"
$cargoExe = Join-Path $cargoHome "bin\cargo.exe"
if ($Force -or -not (Test-Path $cargoExe)) {
    $rustupInit = Join-Path $tools "rust-download\rustup-init.exe"
    if ($Force -or -not (Test-Path $rustupInit)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $rustupInit) | Out-Null
        Get-File "https://static.rust-lang.org/rustup/dist/x86_64-pc-windows-gnu/rustup-init.exe" $rustupInit
    }
    Write-Host "Installing portable Rust toolchain into .tools\cargo and .tools\rustup ..."
    $env:RUSTUP_HOME = $rustupHome
    $env:CARGO_HOME = $cargoHome
    # Default to a fast official mirror; override RUSTUP_DIST_SERVER / RUSTUP_UPDATE_ROOT if needed.
    if (-not $env:RUSTUP_DIST_SERVER) { $env:RUSTUP_DIST_SERVER = "https://rsproxy.cn" }
    if (-not $env:RUSTUP_UPDATE_ROOT) { $env:RUSTUP_UPDATE_ROOT = "https://rsproxy.cn/rustup" }
    & $rustupInit -y --no-modify-path --profile minimal --default-host x86_64-pc-windows-gnu --default-toolchain $RustVersion
    if ($LASTEXITCODE -ne 0) { throw "Rust toolchain setup failed" }
    Remove-Item -LiteralPath $rustupInit -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath (Split-Path -Parent $rustupInit) -Force -ErrorAction SilentlyContinue
}
$env:RUSTUP_HOME = $rustupHome
$env:CARGO_HOME = $cargoHome
& $cargoExe --version
$rustcExe = Join-Path $cargoHome "bin\rustc.exe"
if (Test-Path -LiteralPath $rustcExe) {
    $rustcVersion = (& $rustcExe --version 2>$null | Out-String).Trim()
    if ($rustcVersion -notmatch [regex]::Escape(" $RustVersion ")) {
        Write-Warning "Rust $RustVersion is recommended; found: $rustcVersion"
    }
}

# 4. Portable GNU binutils helpers used by rustc for windows-sys raw-dylib imports.
$binutilsDir = Join-Path $tools "binutils"
$binutilsBin = Join-Path $binutilsDir "bin"
$needBinutils = $Force -or -not (Test-Path (Join-Path $binutilsBin "as.exe")) -or -not (Test-Path (Join-Path $binutilsBin "dlltool.exe"))
if ($needBinutils) {
    $binutilsMirror = if ($env:MSYS2_MINGW_MIRROR) { ($env:MSYS2_MINGW_MIRROR).TrimEnd("/") } else { "https://mirrors.tuna.tsinghua.edu.cn/msys2/mingw/mingw64" }
    $binutilsPackages = [ordered]@{
        "mingw-w64-x86_64-binutils-2.47-5-any.pkg.tar.zst" = "a5e6de675bcd9d47bdb94f555ab6af9589a4c7dc813ab053c1c9c71f4aa03406"
        "mingw-w64-x86_64-gettext-runtime-1.0-1-any.pkg.tar.zst" = "be68d7f260633284b910c588c6d82ee304a81c8817a686d2cd9df83f872c27af"
        "mingw-w64-x86_64-libiconv-1.19.1-1-any.pkg.tar.zst" = "50e915aa36fdbe6c84acc8954e939275609ba051cdb4eeeff3884453c28efde0"
        "mingw-w64-x86_64-zlib-1.4-3-any.pkg.tar.zst" = "5b9d8501886814d21a621635c28855737218c21dac97701a71b66e4ae8cd5e7e"
        "mingw-w64-x86_64-zstd-1.6.0-1-any.pkg.tar.zst" = "a923bc374cafd840cc05d7a35cafe84b3a8623469afe47c847ebc77509f82d7d"
    }
    $tarExe = Join-Path $env:SystemRoot "System32\tar.exe"
    if (-not (Test-Path $tarExe)) { throw "Windows tar.exe is required to extract the GNU binutils packages." }
    $binutilsTmp = Join-Path $tools "binutils-download"
    Remove-SafeDirectory $binutilsTmp
    $binutilsExtract = Join-Path $binutilsTmp "extract"
    New-Item -ItemType Directory -Force -Path $binutilsExtract | Out-Null
    foreach ($name in $binutilsPackages.Keys) {
        $archive = Join-Path $binutilsTmp $name
        $url = "$binutilsMirror/$name"
        Write-Host "Downloading $url"
        try {
            Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
        } catch {
            $fallback = "https://repo.msys2.org/mingw/mingw64/$name"
            Write-Host "Retrying $fallback"
            Invoke-WebRequest -Uri $fallback -OutFile $archive -UseBasicParsing
        }
        $actual = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $binutilsPackages[$name]) {
            throw "Checksum mismatch for $name (expected $($binutilsPackages[$name]), got $actual)"
        }
        & $tarExe -xf $archive -C $binutilsExtract
        if ($LASTEXITCODE -ne 0) { throw "Failed to extract $name" }
    }
    Remove-SafeDirectory $binutilsDir
    New-Item -ItemType Directory -Force -Path $binutilsBin | Out-Null
    foreach ($file in @("as.exe", "dlltool.exe", "libiconv-2.dll", "libintl-8.dll", "libz-1.dll", "libzstd.dll")) {
        $source = Join-Path $binutilsExtract "mingw64\bin\$file"
        if (-not (Test-Path $source)) { throw "GNU binutils payload is missing $file" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $binutilsBin $file) -Force
    }
    Remove-SafeDirectory $binutilsTmp
    Write-Host "Portable GNU binutils installed in .tools\binutils."
}

Write-Host "Environment ready: portable .NET SDK, Rust toolchain, GNU binutils and FluentSetup CLI in .tools."

if ($Build) {
    & (Join-Path $PSScriptRoot "build.ps1") -Installer:$Installer
}
