# SPDX-FileCopyrightText: 1582130940
# SPDX-License-Identifier: GPL-3.0-or-later

param(
    [switch]$FetchDeps,
    [switch]$SkipHelper,
    [switch]$Installer,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $root ".tools"
$localDotnetRoot = Join-Path $toolsRoot "dotnet"
$localDotnet = Join-Path $localDotnetRoot "dotnet.exe"

if ($FetchDeps) { & (Join-Path $PSScriptRoot "fetch-deps.ps1") }

# Validate the language manifest and translation resource files before building.
$languageCheck = Join-Path $PSScriptRoot "check-languages.ps1"
if (Test-Path $languageCheck) {
    & $languageCheck -Root $root
    if ($LASTEXITCODE -ne 0) { throw "Language resource validation failed" }
}

# One-click bootstrap: download the portable .NET SDK into .tools\dotnet when missing.
if (-not (Test-Path $localDotnet)) {
    Write-Host "Portable .NET SDK not found in .tools\dotnet; running scripts\setup-env.ps1 ..."
    & (Join-Path $PSScriptRoot "setup-env.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Environment setup failed" }
}
$dotnet = $localDotnet
$env:DOTNET_ROOT = $localDotnetRoot
$env:PATH = "$localDotnetRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_CLI_HOME = Join-Path $toolsRoot "dotnet-home"
New-Item -ItemType Directory -Force -Path $env:DOTNET_CLI_HOME | Out-Null
$env:NUGET_PACKAGES = Join-Path $toolsRoot "nuget"
# Do not leave MSBuild worker nodes or Roslyn compiler servers behind after the build.
$env:MSBUILDDISABLENODEREUSE = "1"
$env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"
# Keep FluentSetup's compressed stream cache inside the portable tools folder instead of
# letting it grow under %LOCALAPPDATA%\FluentSetup across builds.
$env:FLUENTSETUP_CACHE = Join-Path $toolsRoot "fluentsetup-cache"

function Get-ShortHash {
    try {
        $h = (& git -C $root rev-parse --short=8 HEAD 2>$null)
        if ($h -and $h.Trim().Length -ge 8) { return $h.Trim().Substring(0, 8) }
    } catch { }
    return "00000000"
}

$version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'Expected a four-part application version' }
foreach ($lang in 'en','zh-Hans','zh-Hant') {
    $heading = Get-Content -LiteralPath (Join-Path $root "ClevoOpenControl\Assets\Changelog\$lang.md") -Encoding UTF8 -TotalCount 1
    if ($heading -ne "## $version") { throw "Changelog version mismatch ($lang): $heading" }
}
$hash = Get-ShortHash
$informational = "$version+$hash"
Write-Host "Building Clevo Open Control $informational"

# Never collect a payload from a directory in which the app has already run.
# In particular, data and logs beside the binaries belong to the user.
function Assert-NotLink([string]$Path) {
    if ((Test-Path -LiteralPath $Path) -and
        ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to publish through a reparse point: $Path"
    }
}

$publishRoot = Join-Path $root 'publish'
$destination = Join-Path $publishRoot 'app'
$distDir = Join-Path $root 'installer/dist'
Assert-NotLink $publishRoot
Assert-NotLink $destination
if ($Installer) {
    if ($SkipHelper) { throw 'The installer requires the setup helper.' }
    Assert-NotLink (Join-Path $root 'installer')
    Assert-NotLink $distDir
}
$stageName = '.build-' + [Guid]::NewGuid().ToString('N')
$stage = Join-Path $publishRoot $stageName
# Keep publish intermediates separate from normal builds and their debug symbols.
$artifacts = Join-Path $stage 'artifacts'
$payloadStage = Join-Path $stage 'payload'
$appPublish = Join-Path $payloadStage 'app'
New-Item -ItemType Directory -Force -Path $appPublish | Out-Null
try {
    & $dotnet publish (Join-Path $root "ClevoOpenControl\ClevoOpenControl.csproj") `
        -c $Configuration -r win-x64 --self-contained false --artifacts-path $artifacts -o $appPublish `
        -p:InformationalVersion=$informational -p:IncludeSourceRevisionInInformationalVersion=false `
        -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -nodeReuse:false
    if ($LASTEXITCODE -ne 0) { throw "App publish failed" }

    if (-not $SkipHelper) {
        & $dotnet publish (Join-Path $root "ClevoOpenControl.SetupHelper\ClevoOpenControl.SetupHelper.csproj") `
            -c $Configuration -r win-x64 --self-contained false --artifacts-path $artifacts -o $appPublish `
            -p:InformationalVersion=$informational -p:IncludeSourceRevisionInInformationalVersion=false `
            -p:DebugType=None -p:DebugSymbols=false -p:UseSharedCompilation=false -nodeReuse:false
        if ($LASTEXITCODE -ne 0) { throw "Setup helper publish failed" }
    }

    # Place drivers, NOTICE.md and the thin native launcher at the install root;
    # keep all WinUI/.NET runtime binaries neatly inside app\.
    Write-Host "Verifying the private DCHU library and organizing payload layout."
    $payloadDrivers = Join-Path $root "drivers"
    $publishDrivers = Join-Path $payloadStage "drivers"
    New-Item -ItemType Directory -Force -Path $publishDrivers | Out-Null
    if (Test-Path $payloadDrivers) {
        Get-ChildItem $payloadDrivers | Where-Object { $_.Name -ne "DCHU" } | ForEach-Object {
            Copy-Item $_.FullName $publishDrivers -Recurse -Force
        }
        $dchuSource = Join-Path $payloadDrivers "DCHU\InsydeDCHU.dll"
        $dchuOutput = Join-Path $appPublish "DCHU/InsydeDCHU.dll"
        if ((Get-FileHash -LiteralPath $dchuSource -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath $dchuOutput -Algorithm SHA256).Hash) {
            throw "Published DCHU library does not match the private payload."
        }
    } else {
        throw "Drivers payload folder not found: $payloadDrivers"
    }

    $profileDir = if ($Configuration -ieq "Debug") { "debug" } else { "release" }
    $launcherExe = Join-Path $root "native\target\$profileDir\coc-launcher.exe"
    if (-not (Test-Path -LiteralPath $launcherExe)) { throw "Native launcher not found: $launcherExe" }
    Copy-Item -LiteralPath $launcherExe -Destination (Join-Path $payloadStage "ClevoOpenControl.exe") -Force
    $noticeInApp = Join-Path $appPublish "NOTICE.md"
    if (Test-Path -LiteralPath $noticeInApp) {
        Move-Item -LiteralPath $noticeInApp -Destination (Join-Path $payloadStage "NOTICE.md") -Force
    }

    # Remove debug symbols and anything not required at runtime.
    Get-ChildItem $appPublish -Recurse -Include *.pdb, *.xml -File | Remove-Item -Force

    # Keep only the cultures used by the app and WinUI resources. The Windows App SDK ships
    # MUI satellites for every Windows language and they dominate the payload size.
    $keepCultures = @('en', 'en-us', 'zh-cn', 'zh-tw', 'zh-hans', 'zh-hant')
    Get-ChildItem -LiteralPath $appPublish -Recurse -Directory | Where-Object {
        if ($keepCultures -contains $_.Name.ToLowerInvariant()) { return $false }
        try {
            [void][System.Globalization.CultureInfo]::GetCultureInfo($_.Name)
            return $true
        } catch { return $false }
    } | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object {
        if (Test-Path -LiteralPath $_.FullName) { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    }

    # COC does not host WebView2; drop the transitive component copied by the WinUI package.
    $webViewFiles = @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Core.Projection.dll',
        'Microsoft.Web.WebView2.WinForms.dll', 'Microsoft.Web.WebView2.Wpf.dll', 'WebView2Loader.dll')
    Get-ChildItem -LiteralPath $appPublish -Recurse -File | Where-Object {
        $webViewFiles -contains $_.Name
    } | Remove-Item -Force

    # Drop unused Windows App SDK managed projections/metadata plus the Mono.Posix helpers
    # pulled transitively by LibreHardwareMonitor. Native WinUI/runtime files and the
    # resources projection referenced by Microsoft.WinUI stay in place.
    $unusedPayload = @('Mono.Posix.NETStandard.dll', 'MonoPosixHelper.dll', 'libMonoPosixHelper.dll',
        'Microsoft.Windows.ApplicationModel.Background.UniversalBGTask.dll',
        'PushNotificationsLongRunningTask.ProxyStub.dll')
    Get-ChildItem -LiteralPath $appPublish -File | Where-Object {
        $name = $_.Name
        ($unusedPayload -contains $name) -or
        ($name -like 'Microsoft.Windows.*.Projection.dll' -and $name -ne 'Microsoft.Windows.ApplicationModel.Resources.Projection.dll') -or
        ($name -like 'Microsoft.Windows.*.winmd' -and $name -ne 'Microsoft.Windows.ApplicationModel.Resources.winmd')
    } | Remove-Item -Force

    # Bundle the private .NET runtime under <root>\host\ and <root>\shared\ AFTER culture pruning
    # (CultureInfo.GetCultureInfo treats 3-letter folder names like "fxr" as custom cultures).
    $fxrRoot = Join-Path $localDotnetRoot "host\fxr"
    $sharedRoot = Join-Path $localDotnetRoot "shared\Microsoft.NETCore.App"
    $runtimeVer = (Get-ChildItem -LiteralPath $sharedRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
    if (-not $runtimeVer) { throw "Portable .NET runtime not found under $sharedRoot" }
    $fxrVer = (Get-ChildItem -LiteralPath $fxrRoot -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
    $dstFxr = Join-Path $payloadStage "host\fxr\$fxrVer"
    $dstShared = Join-Path $payloadStage "shared\Microsoft.NETCore.App\$runtimeVer"
    New-Item -ItemType Directory -Force -Path $dstFxr, $dstShared | Out-Null
    Copy-Item -LiteralPath (Join-Path $fxrRoot "$fxrVer\hostfxr.dll") -Destination (Join-Path $dstFxr "hostfxr.dll") -Force
    Copy-Item -Path (Join-Path $sharedRoot "$runtimeVer\*") -Destination $dstShared -Recurse -Force
    Get-ChildItem -LiteralPath $dstShared -Include createdump.exe, mscordbi.dll, mscordaccore*.dll, Microsoft.DiaSymReader*.dll -File -ErrorAction SilentlyContinue | Remove-Item -Force

    $payloadBytes = (Get-ChildItem -LiteralPath $payloadStage -Recurse -File | Measure-Object -Property Length -Sum).Sum
    Write-Host ("Payload size: {0:N1} MB" -f ($payloadBytes / 1MB))

    if ($Installer) {
        $fsDll = Join-Path $toolsRoot "fluentsetup\pkg\tools\net10.0\any\fsetup.dll"
        if (-not (Test-Path $fsDll)) {
            Write-Host "FluentSetup CLI not found in .tools\fluentsetup; running scripts\setup-env.ps1 ..."
            & (Join-Path $PSScriptRoot "setup-env.ps1")
        }
        if (-not (Test-Path $fsDll)) { throw "FluentSetup CLI is missing: $fsDll" }
        $env:DOTNET_ROLL_FORWARD = "Major"
        $project = Join-Path $root "installer\fluentsetup.json"
        $defines = @('-D', "Version=$version", '-D', "PayloadDir=../publish/$stageName/payload",
            '-D', "SetupDir=../publish/$stageName/dist")
        & $dotnet $fsDll validate $project @defines
        if ($LASTEXITCODE -ne 0) { throw "Installer project validation failed" }
        & $dotnet $fsDll build $project @defines
        if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
        $setupExe = Join-Path $stage "dist/ClevoOpenControl-$version-Setup.exe"
        if (-not (Test-Path $setupExe)) { throw "Installer output not found: $setupExe" }
        & $dotnet $fsDll inspect $setupExe --verify
        if ($LASTEXITCODE -ne 0) { throw "Installer verification failed" }
    }

    # Replace publish\app cleanly with the organized payload layout.
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
    foreach ($file in Get-ChildItem -LiteralPath $payloadStage -File -Recurse -Force) {
        $target = Join-Path $destination $file.FullName.Substring($payloadStage.Length + 1)
        for ($item = $target; $item -ne $publishRoot; $item = Split-Path -Parent $item) {
            Assert-NotLink $item
        }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
    Write-Host "Publish output: $destination"
    if ($Installer) {
        New-Item -ItemType Directory -Force -Path $distDir | Out-Null
        $target = Join-Path $distDir (Split-Path -Leaf $setupExe)
        Assert-NotLink $target
        if (Test-Path -LiteralPath $target) {
            [IO.File]::Replace($setupExe, $target, (Join-Path $stage 'previous-setup.exe'))
        } else {
            [IO.File]::Move($setupExe, $target)
        }
        # Remove older setup packages only after the new verified installer is in place.
        Get-ChildItem -LiteralPath $distDir -Filter 'ClevoOpenControl-*-Setup.exe' -File |
            Where-Object {
                $_.FullName -ne $target -and $_.Name -match '^ClevoOpenControl-\d+\.\d+\.\d+\.\d+-Setup\.exe$'
            } |
            ForEach-Object {
                Assert-NotLink $_.FullName
                try { Remove-Item -LiteralPath $_.FullName -Force -ErrorAction Stop }
                catch { Write-Warning "Could not remove old installer $($_.FullName): $($_.Exception.Message)" }
            }
        Write-Host "Installer: $target"
    } else {
        Write-Host 'To build an installer, run .\scripts\build.ps1 -Installer'
    }
} finally {
    try { & $dotnet build-server shutdown 2>$null | Out-Null } catch { }
    Remove-Item -LiteralPath $stage -Recurse -Force
    # Keep .tools caches bounded. Some tools ignore the portable env vars (or never evict
    # old entries), so remove duplicate caches and prune the FluentSetup stream cache.
    $duplicateNuget = Join-Path $env:DOTNET_CLI_HOME ".nuget"
    if (Test-Path -LiteralPath $duplicateNuget) {
        Remove-Item -LiteralPath $duplicateNuget -Recurse -Force -ErrorAction SilentlyContinue
    }
    $fsCache = Join-Path $toolsRoot "fluentsetup-cache"
    if (Test-Path -LiteralPath $fsCache) {
        try {
            $cutoff = (Get-Date).AddDays(-14)
            Get-ChildItem -LiteralPath $fsCache -Recurse -File -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.LastWriteTime -lt $cutoff } |
                Remove-Item -Force -ErrorAction SilentlyContinue
            $files = @(Get-ChildItem -LiteralPath $fsCache -Recurse -File -Force -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending)
            [long]$limit = 256MB
            [long]$total = 0
            foreach ($file in $files) { $total += $file.Length }
            if ($total -gt $limit) {
                [long]$kept = 0
                foreach ($file in $files) {
                    if ($kept + $file.Length -le $limit) { $kept += $file.Length; continue }
                    Remove-Item -LiteralPath $file.FullName -Force -ErrorAction SilentlyContinue
                }
            }
            Get-ChildItem -LiteralPath $fsCache -Directory -Recurse -Force -ErrorAction SilentlyContinue |
                Sort-Object { $_.FullName.Length } -Descending |
                ForEach-Object {
                    if (-not (Get-ChildItem -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue)) {
                        Remove-Item -LiteralPath $_.FullName -Force -ErrorAction SilentlyContinue
                    }
                }
        } catch { }
    }
}
