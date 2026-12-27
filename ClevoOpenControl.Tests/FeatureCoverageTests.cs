// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

/// <summary>
/// Offline checks for documented features that are not exercised by the hardware,
/// telemetry or protocol-focused suites: update checks, trend history, localization,
/// changelog, display/audio/keyboard safe-mode paths, GPU names/counters, color picker,
/// per-key layout, GitHub profile caching, process capture and settings boundaries.
/// </summary>
internal static class FeatureCoverageTests
{
    internal static async Task Run()
    {
        UpdateRulesAndSchedule();
        TrendCodecAndHistory();
        LocalizationAndChangelog();
        await AudioDisplayKeyboardAndGpuSwitch();
        await DiscreteGpuActivity();
        GpuRulesAndSwitch();
        ColorAndPerKeyLayout();
        await GitHubProfileSafeMode();
        await ProcessOutputBoundsAndTimeout();
        SettingsAndEnvironmentBoundaries();
    }

    private static void UpdateRulesAndSchedule()
    {
        if (UpdateService.CompareVersions("0.0.8.0", "0.0.8.0") != 0 ||
            UpdateService.CompareVersions("0.0.9.3", "0.0.8.0") <= 0 ||
            UpdateService.CompareVersions("0.0.7.9", "0.0.8.0") >= 0 ||
            UpdateService.CompareVersions("1.2.3-beta", "1.2.3") != 0 ||
            UpdateService.CompareVersions("", "0.0.0.1") >= 0 ||
            UpdateService.CompareVersions("1.2", "1.2.0.0") != 0)
            throw new Exception("Release version comparison changed");

        if (UpdateRulesNative.NormalizeVersion("v1.2.3") != "1.2.3" ||
            UpdateRulesNative.NormalizeVersion("Release v0.0.3.24") != "0.0.3.24" ||
            UpdateRulesNative.NormalizeVersion("abc 7.8 def") != "7.8" ||
            UpdateRulesNative.NormalizeVersion("1.2.3.4.5") != "1.2.3.4" ||
            UpdateRulesNative.NormalizeVersion("  V2 ") != "2" ||
            UpdateRulesNative.NormalizeVersion("   ") is not null ||
            UpdateRulesNative.NormalizeVersion("") is not null)
            throw new Exception("Release version normalization changed");

        if (UpdateRulesNative.ExtractTag("https://github.com/1582130940/ClevoOpenControl/releases/tag/v0.0.8.0?x=1#top") != "v0.0.8.0" ||
            UpdateRulesNative.ExtractTag("tag:github.com,2008:Repository/123456/v1.2.3") != "v1.2.3" ||
            UpdateRulesNative.ExtractTag("https://github.com/1582130940/ClevoOpenControl/releases") is not null ||
            UpdateRulesNative.ExtractTag("") is not null ||
            UpdateRulesNative.ExtractTag("https://github.com/1582130940/ClevoOpenControl/releases/tag/") != string.Empty)
            throw new Exception("Release link tag extraction changed");

        var settings = new AppSettings { AutoUpdateCheck = false, UpdateCheckIntervalHours = 24, LastUpdateCheckUtc = default };
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        if (UpdateCheckScheduler.IsDue(settings, now))
            throw new Exception("A disabled automatic update check became due");
        settings.AutoUpdateCheck = true;
        if (!UpdateCheckScheduler.IsDue(settings, now))
            throw new Exception("A profile that never checked for updates must be due");
        settings.UpdateCheckIntervalHours = 12;
        settings.LastUpdateCheckUtc = now.AddHours(-12);
        if (!UpdateCheckScheduler.IsDue(settings, now) || UpdateCheckScheduler.IsDue(settings, now.AddMinutes(-1)))
            throw new Exception("The configured update interval boundary changed");
        settings.LastUpdateCheckUtc = now.AddHours(1);
        if (UpdateCheckScheduler.IsDue(settings, now))
            throw new Exception("A future last-check timestamp must not trigger an immediate check");
        settings.LastUpdateCheckUtc = now.AddHours(-23);
        settings.UpdateCheckIntervalHours = 999;
        if (UpdateCheckScheduler.IsDue(settings, now))
            throw new Exception("An invalid interval must fall back to the 24 hour default");
        settings.LastUpdateCheckUtc = now.AddHours(-24);
        if (!UpdateCheckScheduler.IsDue(settings, now))
            throw new Exception("The fallback 24 hour interval did not become due");
    }

    private static void TrendCodecAndHistory()
    {
        var start = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);
        var first = new TrendPoint
        {
            Timestamp = start,
            CpuTemperatureC = 55.5,
            GpuTemperatureC = null,
            CpuPowerW = 40.0,
            GpuPowerW = null,
            CpuFanRpm = 1500,
            GpuFanRpm = null,
            BatteryPercent = 80.0,
            BatteryChargeW = 12.5,
            BatteryDischargeW = null,
        };
        var second = new TrendPoint
        {
            Timestamp = start.AddSeconds(2),
            CpuTemperatureC = 56.0,
            GpuTemperatureC = 60.0,
            CpuPowerW = 42.0,
            GpuPowerW = 30.0,
            CpuFanRpm = 1510,
            GpuFanRpm = 1200,
            BatteryPercent = 79.5,
            BatteryChargeW = null,
            BatteryDischargeW = 5.5,
        };
        byte[] snapshot = TrendCodec.BuildSnapshot([first, second], 60);
        var decoded = new List<TrendPoint>();
        TrendCodec.DecodeStream(snapshot, decoded, out int records, out bool torn, out int retention);
        if (records != 2 || torn || retention != 60 || decoded.Count != 2 ||
            decoded[0].Timestamp != first.Timestamp || decoded[0].CpuTemperatureC != 55.5 ||
            decoded[0].GpuTemperatureC is not null || decoded[0].CpuPowerW != 40.0 ||
            decoded[0].GpuPowerW is not null || decoded[0].CpuFanRpm != 1500 ||
            decoded[0].GpuFanRpm is not null || decoded[0].BatteryPercent != 80.0 ||
            decoded[0].BatteryChargeW != 12.5 || decoded[0].BatteryDischargeW is not null ||
            decoded[1].Timestamp != second.Timestamp || decoded[1].GpuTemperatureC != 60.0 ||
            decoded[1].GpuPowerW != 30.0 || decoded[1].GpuFanRpm != 1200 ||
            decoded[1].BatteryChargeW is not null || decoded[1].BatteryDischargeW != 5.5)
            throw new Exception("Trend history snapshot must round-trip all readings and missing-value sentinels");

        var appended = new List<byte>(snapshot);
        var third = new TrendPoint { Timestamp = start.AddSeconds(4), CpuTemperatureC = 57.0, CpuFanRpm = 1520 };
        TrendCodec.WritePointRecord(appended, third);
        var appendedPoints = new List<TrendPoint>();
        TrendCodec.DecodeStream(appended.ToArray(), appendedPoints, out records, out torn, out retention);
        if (records != 3 || torn || retention != 60 || appendedPoints.Count != 3 ||
            appendedPoints[2].Timestamp != third.Timestamp || appendedPoints[2].CpuTemperatureC != 57.0 ||
            appendedPoints[2].CpuFanRpm != 1520 || appendedPoints[2].GpuTemperatureC is not null)
            throw new Exception("Appended trend records must preserve the stream header and later points");

        var tornData = appended.ToArray();
        Array.Resize(ref tornData, tornData.Length - 5);
        var tornPoints = new List<TrendPoint>();
        TrendCodec.DecodeStream(tornData, tornPoints, out records, out torn, out retention);
        if (!torn || records != 2 || tornPoints.Count != 2 || retention != 60)
            throw new Exception("A truncated trend record must keep complete records and report the torn tail");

        byte[] legacy;
        using (var buffer = new MemoryStream())
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(TrendCodec.FileMagic);
            writer.Write(TrendCodec.FileVersionLegacy);
            writer.Write(1);
            writer.Write(first.Timestamp.ToBinary());
            writer.Write(50.0);
            writer.Write(double.NaN);
            writer.Write(40.0);
            writer.Write(20.0);
            writer.Write(-1);
            writer.Write(1700);
            writer.Write(70.0);
            writer.Write(double.NaN);
            writer.Write(5.0);
            legacy = buffer.ToArray();
        }
        var legacyPoints = new List<TrendPoint>();
        if (!TrendCodec.TryLoadLegacyV1(legacy, legacyPoints) || legacyPoints.Count != 1 ||
            legacyPoints[0].Timestamp != first.Timestamp || legacyPoints[0].CpuTemperatureC != 50.0 ||
            legacyPoints[0].CpuFanRpm is not null || legacyPoints[0].GpuFanRpm != 1700 ||
            legacyPoints[0].BatteryPercent != 70.0 || legacyPoints[0].BatteryDischargeW != 5.0)
            throw new Exception("Legacy v1 trend snapshots must still load");
        legacy[0] ^= 0xFF;
        if (TrendCodec.TryLoadLegacyV1(legacy, legacyPoints))
            throw new Exception("A legacy trend snapshot with the wrong magic must be rejected");
        string appendPath = Path.Combine(Path.GetTempPath(), "coc-trend-append-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            if (TrendHistoryService.CanAppendHistoryFile(appendPath))
                throw new Exception("A missing trend file must not be treated as appendable");
            File.WriteAllBytes(appendPath, snapshot);
            if (!TrendHistoryService.CanAppendHistoryFile(appendPath))
                throw new Exception("A valid trend snapshot must be appendable");
            File.WriteAllBytes(appendPath, [0, 1]);
            if (TrendHistoryService.CanAppendHistoryFile(appendPath))
                throw new Exception("A truncated trend file must not be treated as appendable");
        }
        finally
        {
            try { File.Delete(appendPath); } catch { }
        }

        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        hardware.InitializeAsync().GetAwaiter().GetResult();
        using var telemetry = new TelemetryService(hardware, periodic: false);
        var history = new TrendHistoryService(Path.Combine(Path.GetTempPath(), "coc-trend-" + Guid.NewGuid().ToString("N") + ".bin"));
        history.Attach(telemetry);
        // Query from the widest range down: GetPoints narrows retention and permanently drops expired samples.
        var threeHours = history.GetPoints(180);
        var oneHour = history.GetPoints(60);
        var fifteenMinutes = history.GetPoints(15);
        var afterShrink = history.GetPoints(60);
        DateTime now = DateTime.Now;
        if (oneHour.Count < 500 || fifteenMinutes.Count <= 0 || fifteenMinutes.Count >= oneHour.Count ||
            threeHours.Count != oneHour.Count || afterShrink.Count > fifteenMinutes.Count + 1 ||
            oneHour.Any(p => p.Timestamp > now.AddSeconds(1) || p.Timestamp < now.AddMinutes(-61)) ||
            fifteenMinutes.Any(p => p.Timestamp < now.AddMinutes(-15.1)) ||
            oneHour.Zip(oneHour.Skip(1), (a, b) => b.Timestamp >= a.Timestamp).Any(inOrder => !inOrder))
            throw new Exception("Trend range selection must filter safe-mode history to the requested trailing window");
        history.Detach();
    }

    private static void LocalizationAndChangelog()
    {
        var catalog = LanguageCatalog.Load();
        if (catalog.DefaultCode != "en" || catalog.Languages.Count != 3 ||
            catalog.Find("zh-CN")?.Code != "zh-Hans" || catalog.Find("zh-HK")?.Code != "zh-Hant" ||
            catalog.Resolve("auto", "zh-TW").Code != "zh-Hant" || catalog.Resolve("missing", "zh-CN").Code != "en")
            throw new Exception("Language catalog resolution changed");

        string langDir = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "Lang");
        string changelogDir = Path.Combine(AppEnvironment.BaseDirectory, "Changelog");
        static HashSet<string> Placeholders(string text) =>
            Regex.Matches(text, @"\{(\d+)(?:[^{}]*)\}").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var english = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(langDir, "en.json"), Encoding.UTF8), AppJson.Options);
        if (english is not { Count: > 0 })
            throw new Exception("English language table is missing");
        var changelogHeadings = new HashSet<string>(StringComparer.Ordinal);
        string[]? expectedChangelogOrder = null;
        foreach (var language in catalog.Languages)
        {
            string jsonPath = Path.Combine(langDir, language.FileName);
            var table = JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(jsonPath, Encoding.UTF8), AppJson.Options);
            if (table is null || table.Count != english.Count || table.Any(pair => string.IsNullOrWhiteSpace(pair.Value)) ||
                english.Any(pair => !table.ContainsKey(pair.Key) ||
                    !Placeholders(pair.Value).SetEquals(Placeholders(table[pair.Key]))))
                throw new Exception($"Language table {language.FileName} must match the default keys and placeholders with no empty values");
            string changelog = File.ReadAllText(Path.Combine(changelogDir, language.ChangelogFile), Encoding.UTF8);
            string heading = changelog.Split('\n', 2)[0].Trim();
            if (string.IsNullOrWhiteSpace(changelog) || !heading.StartsWith("## ", StringComparison.Ordinal))
                throw new Exception($"Changelog {language.ChangelogFile} must start with a version heading");
            changelogHeadings.Add(heading);
            string[] order = changelog.Split('\n')
                .Where(line => line.StartsWith("## ", StringComparison.Ordinal))
                .Select(line => line.Trim())
                .ToArray();
            if (order.Length < 6 || !order.Contains("## 0.0.8.1", StringComparer.Ordinal) ||
                order[^1] != "## 0.0.0.1")
                throw new Exception($"Changelog {language.ChangelogFile} must retain the full release history");
            if (expectedChangelogOrder is null) expectedChangelogOrder = order;
            else if (!expectedChangelogOrder.SequenceEqual(order, StringComparer.Ordinal))
                throw new Exception("Changelog translations must list the same releases in the same order");
        }
        if (changelogHeadings.Count != 1)
            throw new Exception("All changelog translations must describe the same released version");

        var loc = LocalizationService.Instance;
        string previous = loc.CurrentLanguage;
        try
        {
            int changes = 0;
            void OnLanguageChanged(object? sender, EventArgs e) => changes++;
            loc.LanguageChanged += OnLanguageChanged;
            try
            {
                loc.ApplyPreference("zh-Hans");
                if (loc.CurrentLanguage != "zh-Hans" || loc.Get("Common.OK") != "确定" ||
                    loc.Get("Test.Missing.Key") != "Test.Missing.Key" ||
                    loc.TryGet("Test.Missing.Key", out string missing) || missing != "Test.Missing.Key" ||
                    loc.Format("Overview.VramClockTooltip", 1750.0, 28002.0) != "显存频率 1750 MHz · 等效 28002 MHz" ||
                    loc.GetChangelogFile("zh-TW") != "zh-Hant.md" ||
                    loc.GetChangelogFile("xx-YY") != "en.md" || changes != 1)
                    throw new Exception("Localization switching, formatting or fallback changed");
                loc.ApplyPreference("en");
                if (loc.CurrentLanguage != "en" || loc.Get("Common.OK") != "OK" ||
                    loc.Format("Overview.VramClockTooltip", 1750.0, 28002.0) != "Memory clock 1750 MHz · effective 28002 MHz")
                    throw new Exception("Switching back to English did not restore the language table");
            }
            finally
            {
                loc.LanguageChanged -= OnLanguageChanged;
            }
        }
        finally
        {
            if (loc.CurrentLanguage != previous) loc.ApplyPreference(previous);
        }

        string builtIn = ChangelogService.LoadBuiltIn("zh-Hans");
        string defaultChangelog = ChangelogService.LoadBuiltIn("xx-YY");
        string currentHeading = "## " + AppEnvironment.VersionOnly;
        if (string.IsNullOrWhiteSpace(builtIn) || builtIn == defaultChangelog ||
            !builtIn.Contains(currentHeading, StringComparison.Ordinal) ||
            !defaultChangelog.Contains(currentHeading, StringComparison.Ordinal))
            throw new Exception("Built-in changelog loading or language fallback failed");
        string currentRelease = ChangelogService.LoadCurrentRelease("zh-Hans");
        if (string.IsNullOrWhiteSpace(currentRelease) ||
            !currentRelease.StartsWith(currentHeading, StringComparison.Ordinal) ||
            currentRelease.IndexOf("\n## ", StringComparison.Ordinal) >= 0 ||
            currentRelease.Contains("## 0.0.8.0", StringComparison.Ordinal))
            throw new Exception("Current-version changelog extraction failed");

        string tempRoot = Path.Combine(Path.GetTempPath(), "coc-lang-" + Guid.NewGuid().ToString("N"));
        try
        {
            string manifestDir = Path.Combine(tempRoot, "Assets", "Lang");
            Directory.CreateDirectory(manifestDir);
            File.WriteAllText(Path.Combine(manifestDir, "languages.json"), "{broken", Encoding.UTF8);
            var fallback = LanguageCatalog.Load(tempRoot);
            if (fallback.Languages.Count != 3 || fallback.DefaultCode != "en")
                throw new Exception("A malformed language manifest must fall back to the built-in catalog");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static async Task AudioDisplayKeyboardAndGpuSwitch()
    {
        CheckSafeMode();
        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        var caps = hardware.Capabilities;
        if (caps is not
            {
                HasBrightness: true, HasVolume: true, HasBlueLightFilter: true, HasMicrophone: true,
                HasKeyboardSettings: true, HasCameraControl: true, HasTouchpadControl: true, HasGpuSwitch: true,
            })
            throw new Exception("Safe mode must expose the display, audio, keyboard and GPU switch previews");

        if (!hardware.Os.TryGetBrightness(out int brightness) || brightness != SafeModeData.BrightnessPercent ||
            !hardware.Os.TrySetBrightness(65) ||
            !hardware.Os.TryGetVolume(out int volume, out bool muted) || volume != SafeModeData.VolumePercent || muted ||
            !hardware.Os.TrySetVolume(65, true) ||
            !hardware.Os.TryGetBlueLightPercent(out double blue) || blue != SafeModeData.BlueLightPercent ||
            !hardware.Os.TrySetBlueLightPercent(35) ||
            !hardware.TryAdjustBrightness(5, out int adjustedBrightness) || adjustedBrightness is < 0 or > 100 ||
            !hardware.ToggleMicrophone(out bool microphoneMuted) || !microphoneMuted)
            throw new Exception("Display, audio or microphone controls changed in safe mode");

        if (!hardware.ReadCamera() || !hardware.SetCamera(false) || hardware.ReadCamera() ||
            !hardware.SetCamera(true) || !hardware.ReadCamera() ||
            !hardware.ReadTouchpad() || !hardware.SetTouchpad(false) || hardware.ReadTouchpad() ||
            !hardware.SetTouchpad(true) || !hardware.ReadTouchpad())
            throw new Exception("Camera and touchpad toggles must apply through the capability-gated paths");

        if (!hardware.TryAdjustKeyboardBrightness(1, out int keyboardLevel) || keyboardLevel is < 0 or > 5)
            throw new Exception("Keyboard backlight adjustment failed in safe mode");
        if (!hardware.WriteKeyboardSettings(true, false, true))
            throw new Exception("Keyboard lock settings write failed in safe mode");
        var locked = hardware.ReadKeyboardSettings();
        if (!locked.WinKeyLock || !locked.FnKeyLock)
            throw new Exception("Keyboard lock settings were not read back in safe mode");
        if (!hardware.WriteKeyboardSettings(false, false, false))
            throw new Exception("Keyboard lock settings restore failed in safe mode");
        var unlocked = hardware.ReadKeyboardSettings();
        if (unlocked.WinKeyLock || unlocked.FnKeyLock)
            throw new Exception("Keyboard lock settings were not restored in safe mode");

        if (!HardwareRulesNative.TryDecodeKeyboardSettings([1, 2, 1, 9, 8], out bool fnLock, out bool winLock, out bool swapWinFn) ||
            !fnLock || !winLock || !swapWinFn ||
            HardwareRulesNative.TryDecodeKeyboardSettings([3, 2, 1, 0, 0], out _, out _, out _) ||
            HardwareRulesNative.TryDecodeKeyboardSettings([1, 2, 1, 0], out _, out _, out _) ||
            !HardwareRulesNative.BuildKeyboardRequest(true, false, true, 7, 9, out byte[] target, out byte[] request) ||
            Convert.ToHexString(target) != "010202" || Convert.ToHexString(request) != "000102020709")
            throw new Exception("Decoded keyboard lock states or package 25 requests changed");

        var gpu = hardware.GetGpuSwitchInfo();
        if (gpu is not
            {
                CurrentMode: GpuMode.Hybrid, SupportsIntegrated: true, SupportsDiscrete: true,
                SupportsHybrid: true, SupportsDynamic: true,
            } ||
            !hardware.SetGpuMode(GpuMode.Discrete) || !hardware.SetGpuMode(GpuMode.Dynamic))
            throw new Exception("GPU switch preview or safe-mode mode selection failed");
    }

    private static async Task DiscreteGpuActivity()
    {
        CheckSafeMode();
        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        var activities = await hardware.DiscreteGpu.GetAdapterActivitiesAsync(includeProcesses: true);
        var primary = await hardware.DiscreteGpu.GetPrimaryActivityAsync(includeProcesses: true);
        var integrated = await hardware.DiscreteGpu.GetAdapterActivityAsync(@"PCI\SAFE\GPU1");
        var missing = await hardware.DiscreteGpu.GetAdapterActivityAsync(@"PCI\MISSING");
        if (activities.Count != 2 || !activities.Any(a => a.IsDiscrete) || !activities.Any(a => !a.IsDiscrete) ||
            !primary.IsDiscrete || primary.Processes.Count != 4 || primary.AppCount != 3 ||
            integrated is not { IsDiscrete: false, Processes.Count: 1 } || missing is not null ||
            hardware.DiscreteGpu.GetRestartBlockReason(primary) != DiscreteGpuBlockReason.None ||
            hardware.DiscreteGpu.GetRestartBlockReason(integrated!) != DiscreteGpuBlockReason.IntegratedGpu)
            throw new Exception("Safe-mode GPU activity listing, app grouping or restart eligibility changed");
        var closed = await hardware.DiscreteGpu.CloseProcessesAsync(primary.Processes);
        var restarted = await hardware.DiscreteGpu.RestartDeviceAsync();
        if (!closed.Success || closed.ClosedCount != primary.Processes.Count ||
            closed.RequestedCount != primary.Processes.Count || !restarted.Success ||
            hardware.Os.GetGpuDevices() is not { Count: 2 } devices ||
            !devices.Any(d => d.IsDiscrete) || !devices.Any(d => !d.IsDiscrete))
            throw new Exception("Safe-mode GPU process closing, device restart or adapter list changed");
    }

    private static void GpuRulesAndSwitch()
    {
        const ulong luid = 0x00000001_0000ABCDUL;
        const string instance = "pid_1234_luid_0x00000001_0x0000ABCD_phys_134217728_eng_0";
        if (GpuRulesNative.NormalizeGpuName("  NVIDIA   GeForce   RTX(TM)  4090 (R) ") != "NVIDIA GeForce RTX 4090" ||
            !GpuRulesNative.GpuNamesMatch("NVIDIA GeForce RTX(TM) 4090", "NVIDIA GeForce RTX 4090") ||
            !GpuRulesNative.IsNvidiaGpuName("NVIDIA GeForce RTX 4090") ||
            !GpuRulesNative.IsAmdGpuName("AMD Radeon RX 7900") ||
            !GpuRulesNative.IsIntelGpuName("Intel(R) UHD Graphics") ||
            !GpuRulesNative.IsDiscreteGpuName("NVIDIA GeForce RTX 4090") ||
            GpuRulesNative.IsDiscreteGpuName("Intel(R) UHD Graphics") ||
            !GpuRulesNative.IsVirtualGpuName("Parsec Virtual Display Adapter") ||
            GpuRulesNative.IsVirtualGpuName("Intel UHD Graphics") ||
            GpuRulesNative.LuidToken(luid) != "luid_0x00000001_0x0000ABCD" ||
            !GpuRulesNative.MatchesLuid(luid, 0x0000ABCD, 1) ||
            GpuRulesNative.MatchesLuid(luid, 0x0000ABCD, 2) ||
            GpuRulesNative.ParsePerfCounterPid(instance) != 1234 ||
            GpuRulesNative.ParsePerfCounterPid("pid_12") != 0 ||
            GpuRulesNative.ParsePerfCounterPid("pid_foo") != 0 ||
            GpuRulesNative.ParsePerfCounterPid("xxx_12_foo") != 0 ||
            !GpuRulesNative.MatchesPerfCounterInstance(luid, 134217728, instance) ||
            !GpuRulesNative.MatchesPerfCounterInstance(luid, null, instance) ||
            GpuRulesNative.MatchesPerfCounterInstance(luid, 134217729, instance) ||
            GpuRulesNative.MatchesPerfCounterInstance(null, null, instance) ||
            GpuRulesNative.ClampPercent(-5) != 0 || GpuRulesNative.ClampPercent(42.5) != 42.5 ||
            GpuRulesNative.ClampPercent(250) != 100)
            throw new Exception("GPU vendor/name matching or performance counter instance rules changed");
    }

    private static void ColorAndPerKeyLayout()
    {
        if (ColorUtils.HsvToRgb(0, 1, 1) != 0xFF0000 || ColorUtils.HsvToRgb(120, 1, 1) != 0x00FF00 ||
            ColorUtils.HsvToRgb(240, 1, 1) != 0x0000FF || ColorUtils.HsvToRgb(360, 1, 1) != 0xFF0000 ||
            ColorUtils.HsvToRgb(-120, 1, 1) != 0x0000FF || ColorUtils.HsvToRgb(0, 0, 1) != 0xFFFFFF ||
            ColorUtils.HsvToRgb(0, 1, 0) != 0 || ColorUtils.HsvToRgb(0, 2, 2) != 0xFF0000 ||
            ColorUtils.HsvToRgb(0, -1, -1) != 0)
            throw new Exception("Color picker HSV to RGB conversions changed");
        ColorUtils.RgbToHsv(0xFF0000, out double h, out double s, out double v);
        if (h != 0 || s != 1 || v != 1)
            throw new Exception("RGB to HSV conversion changed for a primary color");
        ColorUtils.RgbToHsv(0x336699, out h, out s, out v);
        int roundTrip = ColorUtils.HsvToRgb(h, s, v);
        if (ColorUtils.R(roundTrip) != 0x33 || ColorUtils.G(roundTrip) != 0x66 || ColorUtils.B(roundTrip) != 0x99)
            throw new Exception("RGB/HSV color picker round-trip lost a channel");
        ColorUtils.RgbToHsv(0x808080, out h, out s, out v);
        if (h != 0 || s != 0 || Math.Abs(v - 128.0 / 255.0) > 0.0001)
            throw new Exception("Grayscale color must have zero hue and saturation");

        var seen = new HashSet<int>();
        if (PerKeyLayout.Width <= 0 || PerKeyLayout.Height <= 0 || PerKeyLayout.Keys.Length < 100)
            throw new Exception("Per-key keyboard layout is empty");
        foreach (var key in PerKeyLayout.Keys)
        {
            if (key.Width <= 0 || key.Height <= 0 || key.X < 0 || key.Y < 0 ||
                key.X + key.Width > PerKeyLayout.Width + 0.01 || key.Y + key.Height > PerKeyLayout.Height + 0.01 ||
                key.Leds.Length == 0)
                throw new Exception("A per-key keycap lies outside the 120-LED keyboard deck or has no LED");
            foreach (int led in key.Leds)
            {
                if (led is < 0 or >= 120 || !seen.Add(led))
                    throw new Exception("Per-key LED indices must be unique and within the 120-LED matrix");
            }
        }
    }

    private static async Task GitHubProfileSafeMode()
    {
        CheckSafeMode();
        var cached = GitHubProfileService.GetCached();
        if (cached.Login != AppEnvironment.GitHubOwner || cached.DisplayName.Length == 0 ||
            cached.AvatarPath.Length != 0 ||
            GitHubProfileService.ProfileUrl != $"https://github.com/{AppEnvironment.GitHubOwner}")
            throw new Exception("Safe-mode GitHub profile must use the built-in owner identity without network access");
        var refreshed = await GitHubProfileService.RefreshAsync();
        if (refreshed.Login != cached.Login || refreshed.AvatarPath.Length != 0)
            throw new Exception("Safe-mode GitHub profile refresh must return cached data without touching the network");
    }

    private static async Task ProcessOutputBoundsAndTimeout()
    {
        string bounded = await ProcessOutput.ReadBoundedAsync(new StringReader(new string('x', 5000)), 64);
        string tiny = await ProcessOutput.ReadBoundedAsync(new StringReader("abc"), 0);
        if (bounded.Length != 64 || bounded.Any(c => c != 'x') || tiny != "a")
            throw new Exception("Bounded process output reader no longer truncates to the requested size");

        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var slow = new ProcessStartInfo(cmd, "/c ping -n 10 127.0.0.1 >nul");
        var capture = ProcessOutput.RunCaptured(slow, timeoutMs: 250, drainTimeoutMs: 500, killDrainMs: 500);
        if (!capture.Started || !capture.TimedOut || capture.Success || capture.ExitCode != -1 || capture.OutputComplete)
            throw new Exception("A child process exceeding the capture timeout must be killed and reported as timed out");
    }

    private static void SettingsAndEnvironmentBoundaries()
    {
        if (SettingRanges.OsdOpacityPercent is not { Min: 0, Max: 100, Default: 50 } ||
            SettingRanges.TelemetryIntervalMs is not { Min: 1000, Max: 5000 } ||
            SettingRanges.TelemetryRuntimeIntervalMs is not { Min: 500, Max: 10000 } ||
            SettingRanges.TrendRangeMinutes is not { Min: 15, Max: 180 } ||
            SettingRanges.FanOffsetPercent is not { Min: 0, Max: 100, Default: 0 } ||
            SettingRanges.BatteryCustomStart is not { Min: 1, Max: 99, Default: 70 } ||
            SettingRanges.BatteryCustomStop is not { Min: 2, Max: 100, Default: 80 } ||
            SettingRanges.KeyboardBrightness is not { Min: 0, Max: 5, Default: 2 } ||
            SettingRanges.KeyboardSpeed is not { Min: 1, Max: 3, Default: 2 } ||
            SettingRanges.KeyboardSleepSeconds is not { Min: 5, Max: 43200, Default: 30 } ||
            SettingRanges.LightBarBrightness is not { Min: 0, Max: 4, Default: 2 } ||
            SettingRanges.LightBarSnapshotBrightness is not { Min: 1, Max: 4, Default: 2 } ||
            SettingRanges.LightBarSpeed is not { Min: 1, Max: 3, Default: 2 } ||
            !SettingRanges.IsValidOsdDurationMs(1000) || !SettingRanges.IsValidOsdDurationMs(2000) ||
            !SettingRanges.IsValidOsdDurationMs(5000) || SettingRanges.IsValidOsdDurationMs(1500) ||
            SettingRanges.IsValidOsdDurationMs(999) || SettingRanges.IsValidOsdDurationMs(6000) ||
            !SettingChoices.Contains(SettingChoices.UpdateCheckIntervalHours, 168) ||
            SettingChoices.Contains(SettingChoices.UpdateCheckIntervalHours, 24 * 2) ||
            !SettingChoices.Contains(SettingChoices.TrendRangeMinutes, 180) ||
            SettingChoices.Contains(SettingChoices.TrendRangeMinutes, 30) ||
            !SettingChoices.Contains(SettingChoices.LogRetentionDays, 30) ||
            SettingChoices.Contains(SettingChoices.LogRetentionDays, 5))
            throw new Exception("Shared setting ranges or choices changed");

        string profile = "{\"SettingsSchema\":16,\"OsdDurationMs\":1500,\"OsdOpacity\":120," +
            "\"TelemetryIntervalMs\":50,\"TrendRangeMinutes\":42,\"VramClockDisplay\":99," +
            "\"LogRetentionDays\":5,\"UpdateCheckIntervalHours\":5,\"BatteryCustomStart\":90," +
            "\"BatteryCustomStop\":80,\"TrayStatusEnabled\":false,\"EfficiencyMode\":false}";
        var parsed = SettingsService.ParseProfile(profile, out bool changed);
        if (!changed || parsed.OsdDurationMs != 2000 || parsed.OsdOpacity != 50 ||
            parsed.TelemetryIntervalMs != 2000 || parsed.TrendRangeMinutes != 60 ||
            parsed.VramClockDisplay != VramClockDisplayMode.Frequency || parsed.LogRetentionDays != 3 ||
            parsed.UpdateCheckIntervalHours != 24 || parsed.BatteryCustomStart != 70 ||
            parsed.BatteryCustomStop != 80 || parsed.TrayStatusEnabled || parsed.EfficiencyMode)
            throw new Exception("Current-schema out-of-range values must normalize without overwriting explicit preferences");

        if (AppEnvironment.HexColor(0x123456) != "#123456" ||
            !AppEnvironment.TryParseHexColor("#abc", out int shortHex) || shortHex != 0xAABBCC ||
            !AppEnvironment.TryParseHexColor("123456", out int longHex) || longHex != 0x123456 ||
            AppEnvironment.TryParseHexColor("", out _) || AppEnvironment.TryParseHexColor("xyz", out _) ||
            !AppEnvironment.IsSameOrUnder(@"C:\Program Files\App\sub", @"C:\Program Files\App") ||
            !AppEnvironment.IsSameOrUnder(@"C:\Program Files\App\", @"C:\Program Files\App") ||
            AppEnvironment.IsSameOrUnder(@"C:\Program Files\Application", @"C:\Program Files\App") ||
            AppEnvironment.IsSameOrUnder(@"C:\Other", @"C:\Program Files\App"))
            throw new Exception("Environment hex color or same-or-under path rules changed");

        int retention = AppEnvironment.LogRetentionDays;
        try
        {
            AppEnvironment.LogRetentionDays = 15;
            if (AppEnvironment.LogRetentionDays != 15)
                throw new Exception("A supported log retention choice was rejected");
            AppEnvironment.LogRetentionDays = 99;
            if (AppEnvironment.LogRetentionDays != 3)
                throw new Exception("An unsupported log retention value must fall back to the default");
        }
        finally
        {
            AppEnvironment.LogRetentionDays = retention;
        }
    }

    private static void CheckSafeMode()
    {
        if (!AppEnvironment.IsSafeMode) throw new Exception("Feature coverage tests require safe mode");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
