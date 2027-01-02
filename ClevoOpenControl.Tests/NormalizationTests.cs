// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

/// <summary>Offline checks for the shared document storage, JSON and motion/runtime helpers.</summary>
internal static class NormalizationTests
{
    private sealed record Sample(string Name, int Value, ThemePreference Theme);

    internal static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "coc-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string textPath = Path.Combine(dir, "note.txt");
            string jsonPath = Path.Combine(dir, "sample.json");
            string zipPath = Path.Combine(dir, "export.zip");

            if (AppFile.TryReadText(textPath, out _) != FileReadStatus.Missing)
                throw new Exception("A missing document must report Missing");
            AppFile.WriteAllTextAtomic(textPath, "hello 世界");
            if (AppFile.TryReadText(textPath, out string text) != FileReadStatus.Ok || text != "hello 世界")
                throw new Exception("Atomic text write/read roundtrip failed");
            if (AppFile.TryReadText(textPath, out _, maxBytes: 3) != FileReadStatus.TooLarge)
                throw new Exception("Document reads must enforce the size limit");
            if (File.Exists(textPath + ".tmp"))
                throw new Exception("Atomic write left a temporary file behind");

            // Shared JSON options accept comments/trailing commas and write enums by name.
            File.WriteAllText(jsonPath, "{\n  // comment\n  \"Name\": \"probe\",\n  \"Value\": 7,\n  \"Theme\": \"Dark\",\n}");
            if (AppFile.TryReadJson<Sample>(jsonPath, out var sample, AppJson.Options) != FileReadStatus.Ok ||
                sample is not { Name: "probe", Value: 7, Theme: ThemePreference.Dark })
                throw new Exception("Shared JSON options must read enum names, comments and trailing commas");
            string serialized = JsonSerializer.Serialize(sample, AppJson.Options);
            if (!serialized.Contains("\"Theme\": \"Dark\"", StringComparison.Ordinal) ||
                !serialized.Contains("\n", StringComparison.Ordinal))
                throw new Exception("Shared JSON options must indent and serialize enums by name");
            File.WriteAllText(jsonPath, "{broken");
            if (AppFile.TryReadJson<Sample>(jsonPath, out _, AppJson.Options) != FileReadStatus.Failed)
                throw new Exception("Invalid JSON must report Failed instead of throwing");

            AppFile.WriteZipAtomic(zipPath, archive =>
            {
                using var writer = new StreamWriter(archive.CreateEntry("report.txt").Open());
                writer.Write("ok");
            });
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                if (zip.Entries.Count != 1 || zip.Entries[0].FullName != "report.txt")
                    throw new Exception("Atomic ZIP export must contain the expected entry");
                using var reader = new StreamReader(zip.Entries[0].Open());
                if (reader.ReadToEnd() != "ok") throw new Exception("ZIP entry content mismatch");
            }
            if (Directory.GetFiles(dir, "*.tmp").Length != 0)
                throw new Exception("Atomic ZIP export left a temporary file behind");

            string logPath = Path.Combine(dir, "run.log");
            if (!AppFile.AppendTextRotating(logPath, "first\n", maxBytes: 10) ||
                !AppFile.AppendTextRotating(logPath, "second\n", maxBytes: 10) ||
                !File.Exists(logPath + ".1") || File.ReadAllText(logPath) != "second\n")
                throw new Exception("Rotating log append must keep one backup when the size limit is exceeded");
            long before = new FileInfo(logPath).Length;
            AppFile.AppendTextRotating(logPath, "second\n", maxBytes: 10);
            if (new FileInfo(logPath).Length != before)
                throw new Exception("Repeated identical log runs must be skipped");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }

        if (MotionTokens.PageTransitionMs != 180 || MotionTokens.PageTransitionOffsetDip != 16 ||
            MotionTokens.OsdFadeMs != 150 || MotionTokens.NavTransitionMs != 120 ||
            MotionTokens.ToggleTransitionMs != 150 || MotionTokens.PreviewStateCheckFrames != 15 ||
            MotionTokens.PreviewSpeedBase + MotionTokens.PreviewSpeedPerStep != 1.0)
            throw new Exception("Motion tokens must keep the shared UI timing values");

        if (RuntimePolicy.ShouldThrottle(false, true, false, true) ||
            !RuntimePolicy.ShouldThrottle(false, true, false, false))
            throw new Exception("Safe mode must never apply background throttling");
        var safePlan = RuntimePolicy.Evaluate(new RuntimePolicyInput(false, true, false, true, false, true, true,
            RuntimePolicy.IdleTrimDelay, RuntimePolicy.IdleTrimInterval));
        if (safePlan.BackgroundThrottle || safePlan.TrimAfterBackground || safePlan.TrimIdle || !safePlan.PauseTelemetry)
            throw new Exception("Runtime policy must keep safe mode unthrottled while still pausing telemetry");

        ProcessOutputContract();
        PowerRulesParity();
        DchuAndNativeConstants();
    }

    private static void ProcessOutputContract()
    {
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var psi = new ProcessStartInfo(cmd, "/c echo coc-capture-ok");
        var ok = ProcessOutput.RunCaptured(psi, timeoutMs: 5000, drainTimeoutMs: 2000, killDrainMs: 500);
        if (!ok.Success || !ok.Output.Contains("coc-capture-ok", StringComparison.Ordinal) || !string.IsNullOrEmpty(ok.Error))
            throw new Exception("Shared process capture must return bounded stdout and a successful exit code");
        var missing = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), "coc-missing-" + Guid.NewGuid().ToString("N") + ".exe"));
        var failed = ProcessOutput.RunCaptured(missing, timeoutMs: 500);
        if (failed.Started || failed.Success || failed.ExitCode == 0)
            throw new Exception("Shared process capture must report start failures without throwing");
        var errorPsi = new ProcessStartInfo(cmd, "/c echo coc-out & echo coc-err 1>&2 & exit /b 3");
        var errored = ProcessOutput.RunCaptured(errorPsi, timeoutMs: 5000, drainTimeoutMs: 2000, killDrainMs: 500);
        if (!errored.Started || errored.Success || errored.ExitCode != 3 ||
            !errored.Output.Contains("coc-out", StringComparison.Ordinal) ||
            !errored.Error.Contains("coc-err", StringComparison.Ordinal) ||
            !errored.Combined.Contains("coc-out", StringComparison.Ordinal) ||
            !errored.Combined.Contains("coc-err", StringComparison.Ordinal))
            throw new Exception("Shared process capture must preserve stdout/stderr and non-zero exit codes");
    }

    private static void PowerRulesParity()
    {
        string root = FindRoot();
        string rust = File.ReadAllText(Path.Combine(root, "native", "crates", "coc-core", "src", "power_rules.rs"));
        static int RustInt(string source, string name)
        {
            var m = Regex.Match(source, $@"const\s+{name}\s*:\s*[^=]+=\s*([0-9_]+)");
            if (!m.Success) throw new Exception($"Missing Rust power constant {name}");
            return int.Parse(m.Groups[1].Value.Replace("_", string.Empty), CultureInfo.InvariantCulture);
        }
        static double RustDouble(string source, string name)
        {
            var m = Regex.Match(source, $@"const\s+{name}\s*:\s*[^=]+=\s*([0-9_.]+)");
            if (!m.Success) throw new Exception($"Missing Rust power constant {name}");
            return double.Parse(m.Groups[1].Value.Replace("_", string.Empty), CultureInfo.InvariantCulture);
        }
        var options = Regex.Match(rust, @"const\s+PL_TIME_OPTIONS\s*:\s*\[u8;\s*24\]\s*=\s*\[([^\]]+)\]");
        if (!options.Success) throw new Exception("Missing Rust PL_TIME_OPTIONS table");
        int[] rustOptions = options.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        if (RustInt(rust, "POWER_LIMIT_MIN_WATTS") != PowerLimitTransaction.MinWatts ||
            RustInt(rust, "POWER_LIMIT_MAX_WATTS") != PowerLimits.DchuMaxWatts ||
            RustInt(rust, "POWER_LIMIT_MAX_WATTS") != PowerLimitTransaction.MaxWatts ||
            RustDouble(rust, "PL_TIME_MAX") != PowerLimits.PlTimeMaxSeconds ||
            RustDouble(rust, "LIVE_POWER_LIMIT_MAX_WATTS") != PowerLimits.LivePlMaxWatts ||
            RustDouble(rust, "GPU_POWER_LIMIT_TOLERANCE_W") != PowerLimits.GpuToleranceWatts ||
            !rustOptions.SequenceEqual(PowerLimitTransaction.TimeOptions.ToArray()))
            throw new Exception("Managed and Rust power-limit constants or time options drifted apart");
    }

    private static void DchuAndNativeConstants()
    {
        if (DchuConstants.PageOffset(DchuConstants.Pages.Fan, DchuConstants.Fan.ModeOffset) != DchuConstants.Fan.ModeLinear ||
            DchuConstants.PageOffset(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset) != DchuConstants.Fan.TurboLinear ||
            DchuConstants.Fan.ModeLinear != 1029 || DchuConstants.Fan.TurboLinear != 1032 ||
            DchuConstants.Addresses.TouchpadLinear != 266 || DchuConstants.Addresses.CameraLinear != 262 ||
            DchuConstants.Packages.FanTelemetry != 12 || DchuConstants.Packages.FanInfo != 13 ||
            DchuConstants.Packages.KeyboardSettingsRead != 24 || DchuConstants.Packages.KeyboardSettingsWrite != 25 ||
            DchuConstants.Commands.FanControl != 121 || DchuConstants.SubCommands.AntiDust != 41 ||
            DchuConstants.PageOffset(DchuConstants.Pages.Fan, DchuConstants.Fan.OffsetOffset) != 1031 ||
            DchuConstants.PageOffset(DchuConstants.Pages.Fan, DchuConstants.Fan.OffsetOffset) != DchuConstants.Fan.OffsetLinear ||
            DchuConstants.Fan.OffsetSlotBase != 1098 || DchuConstants.Fan.DttLinear != 288 ||
            DchuConstants.Addresses.KeyboardSettingsLinear != 292 || DchuConstants.Addresses.LightBarState != 620 ||
            DchuConstants.Addresses.PerKeyMatrix != 640 ||
            DchuConstants.Packages.ReportedPower != 18 || DchuConstants.Packages.GpuSwitch != 21 ||
            DchuConstants.Packages.GpuSwitchSet != 22 || DchuConstants.Packages.ChargeRead != 30 ||
            DchuConstants.Packages.ChargeWrite != 31 || DchuConstants.Packages.FanTableReadBase != 40 ||
            DchuConstants.Packages.FanTableWriteBase != 41 || DchuConstants.Packages.RgbZones != 44 ||
            DchuConstants.Packages.NoiselessRestore != 54 || DchuConstants.Packages.NoiselessRequest != 55 ||
            DchuConstants.SubCommands.FanMode != 1 || DchuConstants.SubCommands.FanOffset != 14 ||
            DchuConstants.SubCommands.KeyboardSleepTimer != 24 || DchuConstants.SubCommands.FanStatus != 25 ||
            DchuConstants.Commands.Camera != 34 || DchuConstants.Commands.LegacyLighting != 103 ||
            DchuConstants.Commands.ManualFanDuty != 0x69 || DchuConstants.Commands.LegacyFanTable != 14 ||
            DchuConstants.Commands.WhiteKeyboardBrightnessSet != 0x27 || DchuConstants.Commands.AirplaneHotkey != 19 ||
            DchuConstants.Commands.EnableKeyEvents != 0x46 || DchuConstants.Commands.PrimeRead != 70 ||
            DchuConstants.Commands.LegacyFanInfoCpu != 0x63 || DchuConstants.Commands.LegacyFanInfoGpu != 0x64 ||
            DchuConstants.Commands.LegacyFanDuty != 0x68 ||
            DchuConstants.SubCommands.KeyboardBootLight != 0x1E ||
            DchuConstants.SubCommands.LegacyKeyboardBootLight != 0xF7)
            throw new Exception("Named DCHU page/address/command constants must match the firmware layout");
        if (WindowsGuids.DisplayClass != new Guid("4d36e968-e325-11ce-bfc1-08002be10318") ||
            WindowsGuids.DeviceFmtId != new Guid("a45c254e-df1c-4efd-8020-67d146a850e0") ||
            WindowsNative.DwmColorNone != unchecked((int)0xFFFFFFFE) ||
            WindowsNative.LwaAlpha != 2 || WindowsNative.WsExLayered != 0x00080000 ||
            WindowsGuids.DisplayClassRegistryPath != @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}" ||
            WindowsNative.SwpFlagsNoActivate != (WindowsNative.SwpNoSize | WindowsNative.SwpNoMove |
                WindowsNative.SwpNoZOrder | WindowsNative.SwpNoActivate | WindowsNative.SwpFramechanged) ||
            UiLayout.WindowHeaderHeight != 48 || UiLayout.TrendChartHeight != 200 ||
            UiLayout.CardGap != 12 || UiLayout.MetricRowHeight != 22 || UiLayout.CardHeaderHeight != 24)
            throw new Exception("Shared Windows/UI constants must match the original Win32 and XAML values");
        if (CapabilityMasks.FanChannelAll != 0x0F || CapabilityMasks.FanChannelCpu != 0x01 ||
            CapabilityMasks.FanChannelGpu != 0x06 || CapabilityMasks.FanChannel2 != 0x02 ||
            CapabilityMasks.FanChannel3 != 0x04 || CapabilityMasks.FanChannelSystem != 0x08 ||
            CapabilityMasks.Wmi16CpuOc != 0x40 || CapabilityMasks.Wmi96NoFanOffset != 0x0400 ||
            CapabilityMasks.Wmi96Dtt != 0x1000 || CapabilityMasks.Wmi96AntiDust != 0x80 ||
            CapabilityMasks.Wmi96PcieAspm != 0x200 || CapabilityMasks.Wmi122AirplaneHotkey != 0x40 ||
            CapabilityMasks.Wmi122BrightnessFiveSteps != 0x4000 || CapabilityMasks.Wmi122FanLess != 0x8000 ||
            CapabilityMasks.Cap16PcieAspm != 0x08 || CapabilityMasks.Cap16TurboFan != 0x10 ||
            CapabilityMasks.Cap18GpuSwitch != 0x01 || CapabilityMasks.Cap20Noiseless != 0x01 ||
            CapabilityMasks.Cap21Fn09HotkeyDisable != 0x20 || CapabilityMasks.Cap23LightBar != 0x80 ||
            CapabilityMasks.Cap23MultiZoneSix != 0x20 || CapabilityMasks.Cap23MultiZoneFive != 0x08)
            throw new Exception("Capability masks must keep the firmware bit layout");
        SourceContracts();
        TypedXamlResources();
    }

    private static void SourceContracts()
    {
        string root = FindRoot();
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { root }.Concat(parts).ToArray()));
        string dchu = Read("ClevoOpenControl.Core", "Services", "Hardware", "Platforms", "Dchu", "DchuConstants.cs");
        string cooling = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Cooling.cs");
        string lighting = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Lighting.cs");
        string system = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.System.cs");
        string power = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareService.Power.cs");
        string Platform(params string[] parts) => Read(
            new[] { "ClevoOpenControl.Core", "Services", "Hardware", "Platforms" }.Concat(parts).ToArray());
        string dchuCapabilities = Platform("Dchu", "DchuCapabilities.cs");
        string dchuSystem = Platform("Dchu", "System", "DchuSystemBackend.cs");
        string[] platformSources =
        [
            Platform("PlatformProfile.cs"),
            dchuCapabilities,
            dchuSystem,
            Platform("Dchu", "Fan", "DchuClassicFanCodec.cs"),
            Platform("Dchu", "Fan", "DchuPackageFanCodec.cs"),
            Platform("Dchu", "Fan", "DchuIntegerFanCodec.cs"),
            Platform("Dchu", "Charge", "DchuChargeBackend.cs"),
            Platform("Dchu", "Lighting", "KeyboardProfile.cs"),
            Platform("Dchu", "Lighting", "WhiteKeyboardBackend.cs"),
            Platform("Dchu", "Lighting", "Legacy103KeyboardBackend.cs"),
            Platform("Dchu", "Lighting", "MultiZone44KeyboardBackend.cs"),
            Platform("Dchu", "Lighting", "PerKeyHidBackend.cs"),
            Platform("Dchu", "Lighting", "LightBarBackend.cs"),
            Platform("Dchu", "Lighting", "LightBarService.cs"),
            Platform("Dchu", "Transport", "DchuProtocol.cs"),
            Platform("LegacyEc", "LegacyEcRules.cs"),
            Platform("LegacyEc", "ClevoEcService.cs"),
            Platform("LegacyWmi", "LegacyWmiRules.cs"),
            Platform("LegacyWmi", "ClevoWmiService.cs"),
            Platform("LegacyWmi", "LegacyWmiFanCodec.cs"),
            Platform("LegacyWmi", "LegacyWmiChargeBackend.cs"),
            Platform("Quirks", "X58xWNx", "X58xWNxLightBarProfile.cs"),
            Platform("Quirks", "X58xWNx", "X58xWNxKeyboardWakeQuirk.cs"),
        ];
        if (!dchu.Contains("PageOffset", StringComparison.Ordinal) ||
            !cooling.Contains("DchuConstants.Pages.Fan", StringComparison.Ordinal) ||
            !cooling.Contains("DchuConstants.SubCommands.AntiDust", StringComparison.Ordinal) ||
            !lighting.Contains("DchuConstants.Packages.RgbZones", StringComparison.Ordinal) ||
            !dchuSystem.Contains("DchuConstants.Addresses.CameraLinear", StringComparison.Ordinal) ||
            !power.Contains("DchuConstants.Pages.Power", StringComparison.Ordinal) ||
            Regex.IsMatch(string.Join("\n", platformSources.Concat([cooling, lighting, system, power])),
                @"TryReadApp\(\s*[46]\s*,|SetSubCommand\(\s*121\s*,|TryPackage\(\s*(24|25)\s*,"))
            throw new Exception("Hardware platform backends must use named DCHU page/address/command/package constants");
        string process = Read("ClevoOpenControl.Core", "Services", "ProcessOutput.cs");
        string discrete = Read("ClevoOpenControl.Core", "Services", "Hardware", "DiscreteGpuService.cs");
        string gpu = Read("ClevoOpenControl.Core", "Services", "Hardware", "OsHardwareProvider.Gpu.cs");
        string packages = Read("ClevoOpenControl.Core", "Services", "CcCleanupService.Packages.cs");
        string setup = Read("ClevoOpenControl.SetupHelper", "SetupEngine.cs");
        if (!process.Contains("RunCaptured(", StringComparison.Ordinal) ||
            !discrete.Contains("ProcessOutput.RunCaptured(", StringComparison.Ordinal) ||
            !gpu.Contains("ProcessOutput.RunCaptured(", StringComparison.Ordinal) ||
            !packages.Contains("ProcessOutput.RunCaptured(", StringComparison.Ordinal) ||
            !setup.Contains("ProcessOutput.RunCaptured(", StringComparison.Ordinal) ||
            discrete.Contains("ProcessOutput.ReadBoundedAsync", StringComparison.Ordinal) ||
            gpu.Contains("ProcessOutput.ReadBoundedAsync", StringComparison.Ordinal) ||
            packages.Contains("ProcessOutput.ReadBoundedAsync", StringComparison.Ordinal) ||
            setup.Contains("ProcessOutput.ReadBoundedAsync", StringComparison.Ordinal))
            throw new Exception("Process capture call sites must share ProcessOutput.RunCaptured");
        string features = Read("ClevoOpenControl.Core", "Services", "Hardware", "HardwareFeatures.cs");
        string ifeature = Read("ClevoOpenControl.Core", "Services", "Hardware", "IFeature.cs");
        if (!ifeature.Contains("IContextualFeature<", StringComparison.Ordinal) ||
            !features.Contains("FanOffsetFeature", StringComparison.Ordinal) ||
            !features.Contains("GpuPowerLimitFeature", StringComparison.Ordinal) ||
            !features.Contains("IContextualFeature<int, PowerMode>", StringComparison.Ordinal) ||
            !features.Contains("IContextualFeature<double, GpuPowerLimitInfo?>", StringComparison.Ordinal))
            throw new Exception("Contextual hardware features must wrap expected-state operations separately from IFeature");
        string shared = Read("ClevoOpenControl.UI", "Themes", "SharedResources.xaml");
        string settings = Read("ClevoOpenControl.Views", "Pages", "SettingsPage.xaml");
        string dashboard = Read("ClevoOpenControl.Views", "Pages", "DashboardPage.xaml");
        string firstRun = Read("ClevoOpenControl.Views", "Windows", "FirstRunNoticeWindow.xaml");
        if (!shared.Contains("<GridLength x:Key=\"WindowHeaderHeight\">48</GridLength>", StringComparison.Ordinal) ||
            shared.Contains("<x:Double x:Key=\"WindowHeaderHeight\">", StringComparison.Ordinal) ||
            !shared.Contains("<x:Double x:Key=\"TrendChartHeight\">200</x:Double>", StringComparison.Ordinal) ||
            !shared.Contains("<x:Double x:Key=\"MetricRowHeight\">22</x:Double>", StringComparison.Ordinal) ||
            !shared.Contains("<x:Double x:Key=\"CardHeaderHeight\">24</x:Double>", StringComparison.Ordinal) ||
            !shared.Contains("<Thickness x:Key=\"DialogContentMargin\">20,2,20,12</Thickness>", StringComparison.Ordinal) ||
            !shared.Contains("<Thickness x:Key=\"DialogFooterMargin\">20,0,20,16</Thickness>", StringComparison.Ordinal) ||
            !shared.Contains("x:Key=\"PercentSliderStyle\"", StringComparison.Ordinal) ||
            !shared.Contains("<Style x:Key=\"NoticeBadgeStyle\" TargetType=\"Border\">", StringComparison.Ordinal) ||
            !shared.Contains("<Style x:Key=\"NoticeIconStyle\" TargetType=\"controls:VectorIcon\">", StringComparison.Ordinal) ||
            !shared.Contains("<Setter Property=\"Width\" Value=\"{StaticResource NoticeBadgeSize}\" />", StringComparison.Ordinal) ||
            !shared.Contains("<Setter Property=\"Height\" Value=\"{StaticResource NoticeBadgeSize}\" />", StringComparison.Ordinal) ||
            !shared.Contains("<Setter Property=\"Width\" Value=\"{StaticResource NoticeIconSize}\" />", StringComparison.Ordinal) ||
            !shared.Contains("<Setter Property=\"Height\" Value=\"{StaticResource NoticeIconSize}\" />", StringComparison.Ordinal) ||
            !settings.Contains("Style=\"{StaticResource PercentSliderStyle}\"", StringComparison.Ordinal) ||
            !dashboard.Contains("Style=\"{StaticResource PercentSliderStyle}\"", StringComparison.Ordinal) ||
            !firstRun.Contains("Style=\"{StaticResource NoticeBadgeStyle}\"", StringComparison.Ordinal) ||
            !firstRun.Contains("Style=\"{StaticResource NoticeIconStyle}\"", StringComparison.Ordinal))
            throw new Exception("XAML windows and pages must use the shared layout, slider and notice-badge resources with matching resource types");
        foreach (string window in new[]
        {
            "ClevoOpenControl/MainWindow.xaml",
            "ClevoOpenControl.Views/Windows/ChangelogWindow.xaml",
            "ClevoOpenControl.Views/Windows/ColorPickerWindow.xaml",
            "ClevoOpenControl.Views/Windows/DiscreteGpuWindow.xaml",
            "ClevoOpenControl.Views/Windows/DonationWindow.xaml",
            "ClevoOpenControl.Views/Windows/FirstRunNoticeWindow.xaml",
            "ClevoOpenControl.Views/Windows/HardwareNoticeWindow.xaml",
            "ClevoOpenControl.Views/Windows/SystemInfoWindow.xaml",
            "ClevoOpenControl.SetupHelper/SetupWindow.xaml",
        })
        {
            if (!Read(window.Split('/')).Contains("<RowDefinition Height=\"{StaticResource WindowHeaderHeight}\" />", StringComparison.Ordinal))
                throw new Exception($"Window header height must use the shared GridLength resource in {window}");
        }
        string telemetry = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryService.cs");
        string cadence = Read("ClevoOpenControl.Core", "Services", "Hardware", "TelemetryCadence.cs");
        if (!cadence.Contains("LhmInitialDelayMs = 5_000", StringComparison.Ordinal) ||
            !cadence.Contains("NpuInitialDelayMs = 8_000", StringComparison.Ordinal) ||
            !cadence.Contains("DisposeGateWaitMs = 5_000", StringComparison.Ordinal) ||
            !telemetry.Contains("TelemetryCadence.LhmInitialDelayMs", StringComparison.Ordinal) ||
            !telemetry.Contains("TelemetryCadence.NpuInitialDelayMs", StringComparison.Ordinal) ||
            !telemetry.Contains("TelemetryCadence.DisposeGateWaitMs", StringComparison.Ordinal) ||
            !telemetry.Contains("CapabilityMasks.FanChannelAll", StringComparison.Ordinal))
            throw new Exception("Telemetry delays and capability masks must use the shared named constants");
        string native = Read("ClevoOpenControl.Core", "Services", "WindowsInteropValues.cs");
        string helper = Read("ClevoOpenControl.UI", "Controls", "WindowHelper.cs");
        string osd = Read("ClevoOpenControl.UI", "Services", "OsdService.cs");
        if (!native.Contains("WindowsGuids", StringComparison.Ordinal) ||
            !helper.Contains("WindowsNative.DwmwaBorderColor", StringComparison.Ordinal) ||
            !osd.Contains("WindowsNative.SwpNoActivate", StringComparison.Ordinal))
            throw new Exception("UI plumbing must use shared Win32 and GUID constants");
    }


    /// <summary>
    /// Resolves every typed resource key across app XAML and rejects assignments whose target
    /// property has an incompatible type (for example x:Double into RowDefinition.Height).
    /// </summary>
    private static void TypedXamlResources()
    {
        string root = FindRoot();
        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var documents = new List<(string Path, XDocument Doc)>();
        foreach (string dir in new[] { "ClevoOpenControl", "ClevoOpenControl.Views", "ClevoOpenControl.SetupHelper", "ClevoOpenControl.UI" })
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(root, dir), "*.xaml", SearchOption.AllDirectories))
            {
                string[] parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(p => p is "bin" or "obj")) continue;
                documents.Add((path, XDocument.Load(path)));
            }
        }
        var typed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, doc) in documents)
        {
            foreach (var element in doc.Descendants())
            {
                string? key = element.Attribute(xamlNs + "Key")?.Value;
                string local = element.Name.LocalName;
                if (key is null || local is not ("Double" or "Thickness" or "GridLength")) continue;
                if (typed.TryGetValue(key, out string? existing) && existing != local)
                    throw new Exception($"XAML resource {key} is declared with conflicting types {existing}/{local} in {Path.GetRelativePath(root, path)}");
                typed[key] = local;
            }
        }
        if (typed.Count < 10) throw new Exception("Expected shared typed XAML resources to be discovered");

        // Every shared theme dictionary must declare the same brush keys. A key that exists
        // only in one theme (for example Light) makes an implicit style fail during Measure
        // with "Cannot find a Resource" when WinUI resolves the style in another theme.
        var sharedEntry = documents.FirstOrDefault(d => d.Path.EndsWith(
            Path.Combine("Themes", "SharedResources.xaml"), StringComparison.OrdinalIgnoreCase));
        if (sharedEntry.Doc is null) throw new Exception("SharedResources.xaml was not discovered");
        var themeProperty = sharedEntry.Doc.Root?.Element(sharedEntry.Doc.Root.Name.Namespace + "ResourceDictionary.ThemeDictionaries");
        var themeDictionaries = themeProperty?.Elements()
            .Where(e => e.Name.LocalName == "ResourceDictionary")
            .ToDictionary(
                e => e.Attribute(xamlNs + "Key")?.Value ?? string.Empty,
                e => e.Elements().Select(child => child.Attribute(xamlNs + "Key")?.Value)
                    .Where(key => !string.IsNullOrEmpty(key)).Select(key => key!).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);
        if (themeDictionaries is null ||
            !new[] { "Default", "Dark", "Light", "HighContrast" }.All(themeDictionaries.ContainsKey))
            throw new Exception("SharedResources.xaml must define Default, Dark, Light and HighContrast theme dictionaries");
        foreach (string key in new[]
                 {
                     "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush",
                     "TextFillColorDisabledBrush", "CardBackgroundFillColorDefaultBrush", "CardStrokeColorDefaultBrush",
                     "ControlStrokeColorDefaultBrush", "ControlStrokeColorSecondaryBrush",
                     "SliderThumbHoverBrush", "SliderThumbPressedBrush",
                 })
        {
            foreach (string theme in new[] { "Default", "Dark", "Light", "HighContrast" })
                if (!themeDictionaries[theme].Contains(key))
                    throw new Exception($"SharedResources theme dictionary {theme} is missing {key}; themed styles cannot resolve it during measure");
        }
        var defaultKeys = themeDictionaries["Default"];
        foreach (string theme in new[] { "Dark", "Light", "HighContrast" })
            if (!defaultKeys.SetEquals(themeDictionaries[theme]))
                throw new Exception($"SharedResources theme dictionary {theme} must declare the same brush keys as Default");
        static bool IsDoubleProperty(string property) =>
            property is "Width" or "Height" or "MinWidth" or "MinHeight" or "MaxWidth" or "MaxHeight" or "FontSize" or "Spacing";
        static bool IsThicknessProperty(string property) =>
            property is "Margin" or "Padding" or "BorderThickness" or "Spacing";
        var paddingPattern = new Regex(@"^\s*([-\d.]+)\s*,\s*([-\d.]+)\s*,\s*([-\d.]+)\s*,\s*([-\d.]+)\s*$");
        foreach (var (path, doc) in documents)
        {
            foreach (var element in doc.Descendants())
            {
                if (element.Name.LocalName == "ComboBox" && element.Attribute("Padding") is { } comboPadding)
                {
                    var match = paddingPattern.Match(comboPadding.Value);
                    if (!match.Success ||
                        !double.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double top) ||
                        !double.TryParse(match.Groups[4].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double bottom) ||
                        Math.Abs(top - bottom) > 0.01)
                        throw new Exception($"ComboBox padding must be vertically symmetric to keep its text centered in {Path.GetRelativePath(root, path)}");
                }
                string? setterTarget = element.Name.LocalName == "Setter" ? element.Attribute("Property")?.Value : null;
                foreach (var attr in element.Attributes())
                {
                    string value = attr.Value;
                    if (!value.StartsWith("{StaticResource ", StringComparison.Ordinal) || !value.EndsWith('}')) continue;
                    string key = value["{StaticResource ".Length..^1].Trim();
                    if (!typed.TryGetValue(key, out string? type)) continue;
                    string property = attr.Name.LocalName;
                    bool gridLengthTarget = element.Name.LocalName is "RowDefinition" or "ColumnDefinition" && property is "Height" or "Width";
                    bool compatible = type switch
                    {
                        // RowDefinition/ColumnDefinition Height and Width are GridLength, never Double.
                        "Double" => !gridLengthTarget && (IsDoubleProperty(property) ||
                            (property == "Value" && setterTarget is not null && IsDoubleProperty(setterTarget))),
                        "Thickness" => IsThicknessProperty(property) ||
                            (property == "Value" && setterTarget is not null && IsThicknessProperty(setterTarget)),
                        "GridLength" => gridLengthTarget,
                        _ => true,
                    };
                    if (!compatible)
                        throw new Exception($"XAML {type} resource {key} cannot be assigned to {element.Name.LocalName}.{property} in {Path.GetRelativePath(root, path)}");
                }
            }
        }
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ClevoOpenControl.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root not found");
    }
}
