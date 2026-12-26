// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.Json;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class SettingsTests
{
    internal static void Run()
    {
        MigrationAndCleanup();
        var settings = new SettingsService();
        int events = 0;
        settings.SettingsChanged += (_, _) => events++;
        var original = settings.Current;
        original.Keyboard.Brightness = 2;
        if (settings.TryCommit(s => { s.Keyboard.Brightness = 1; return true; },
                _ => throw new IOException("Simulated disk failure")) ||
            !ReferenceEquals(original, settings.Current) || original.Keyboard.Brightness != 2 || events != 0)
            throw new Exception("Failed save published a changed configuration");
        bool wrote = false;
        if (settings.TryCommit(_ => false, _ => wrote = true) || wrote || events != 0)
            throw new Exception("Canceled import wrote settings");
        if (!settings.TryCommit(s => { s.Keyboard.Brightness = 1; return true; }, _ => wrote = true) ||
            !wrote || settings.Current.Keyboard.Brightness != 1 || events != 1 || original.Keyboard.Brightness != 2)
            throw new Exception("The successful import did not publish exactly one snapshot");
        if (settings.TryCommit(_ => true) || !AppEnvironment.LogDir.Contains("preview", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Preview and installed settings are not isolated");

        var prior = settings.Current;
        if (settings.Replace(new(), _ => throw new IOException("Full disk")) || prior != settings.Current || events != 1)
            throw new Exception("Failed replacement published the candidate");
        settings.SettingsChanged += (_, _) => throw new InvalidOperationException("Broken observer");
        int notified = 0;
        settings.SettingsChanged += (_, _) => notified++;
        if (!settings.TryCommit(s => { s.AutoStart = false; return true; }, _ => { }) ||
            settings.Current.AutoStart || notified != 1 || events != 2)
            throw new Exception("A failed observer must not invalidate a successful transaction");
        if (!settings.Update(s => s.AutoStart = true) || !settings.Current.AutoStart || events != 2)
            throw new Exception("Safe-mode edits must remain in memory");

        var simplified = SettingsService.ParseProfile("{\"Language\":\"zh-CN\",\"SettingsSchema\":14}");
        var traditional = SettingsService.ParseProfile("{\"Language\":\"zh-TW\",\"SettingsSchema\":14}");
        var current = SettingsService.ParseProfile("{\"Language\":\"zh-Hans\",\"SettingsSchema\":15}");
        if (simplified is not { Language: "zh-Hans" } || simplified.SettingsSchema != AppSettings.CurrentSettingsSchema ||
            traditional is not { Language: "zh-Hant" } || traditional.SettingsSchema != AppSettings.CurrentSettingsSchema ||
            current is not { Language: "zh-Hans" } || current.SettingsSchema != AppSettings.CurrentSettingsSchema ||
            LanguageCatalog.NormalizePreference("zh_CN") != "zh-Hans" ||
            LanguageCatalog.NormalizePreference("zh_TW") != "zh-Hant" ||
            LanguageCatalog.NormalizePreference("auto") != "auto" ||
            LanguageCatalog.NormalizePreference("xx-YY") != "xx-YY")
            throw new Exception("Legacy Chinese language codes must migrate to zh-Hans/zh-Hant without touching other preferences");

        var catalog = LanguageCatalog.Load();
        if (catalog.Resolve("zh-CN").Code != "zh-Hans" || catalog.Resolve("zh-TW").Code != "zh-Hant" ||
            catalog.Resolve("zh-Hans").ChangelogFile != "zh-Hans.md" ||
            catalog.Resolve("zh-Hant").ChangelogFile != "zh-Hant.md" ||
            catalog.Resolve("auto", "zh-CN").Code != "zh-Hans" ||
            catalog.Resolve("auto", "zh-TW").Code != "zh-Hant")
            throw new Exception("Legacy --lang values and system language detection must resolve to the renamed Chinese resources");
    }

    private static void MigrationAndCleanup()
    {
        Check(SettingsService.ParseProfile("{}").EfficiencyMode &&
              !SettingsService.ParseProfile("{\"EfficiencyMode\":false}").EfficiencyMode,
            "Efficiency mode must default to on and preserve an explicit opt-out.");
        // Profiles before schema 2 omitted SettingsSchema entirely and must still run every migration.
        var ancient = SettingsService.ParseProfile("{\"Language\":\"zh-CN\",\"OsdDurationMs\":1200}", out bool ancientChanged);
        Check(ancientChanged && ancient.SettingsSchema == AppSettings.CurrentSettingsSchema &&
              ancient.Language == "zh-Hans" && ancient.OsdDurationMs == AppSettings.DefaultOsdDurationMs &&
              ancient.FirstRunCompleted && ancient.AutoUpdateCheck,
            "A profile without a schema marker must run every one-time migration.");

        var legacyCurves = AppSettings.CreateDefaultFanCurves();
        legacyCurves[0].Points[3].Duty = 47;
        string legacyJson =
            "{\"SettingsSchema\":6,\"CustomFanCurves\":" + JsonSerializer.Serialize(legacyCurves) +
            ",\"SupplementalGpuSensors\":false,\"GpuSensorEnhancement\":false," +
            "\"LastLegacyChargeMode\":true,\"FnHotkeysEnabled\":true,\"FanDefaults\":{}," +
            "\"SidebarCollapsed\":true,\"ShowMainWindowOnStartup\":false," +
            "\"UpdateChannelName\":\"GitHubRelease\",\"UpdateChannel\":99," +
            "\"Language\":\"zh-CN\",\"OsdOpacity\":150,\"OsdDurationMs\":1200," +
            "\"Theme\":99,\"LastPowerMode\":99,\"BatteryChargeMode\":99," +
            "\"BatteryCustomStart\":95,\"BatteryCustomStop\":80,\"PcieAspm\":99," +
            "\"FanOffsetEnabled\":true,\"FanOffsetPercent\":250,\"TrendRangeMinutes\":42," +
            "\"Pl1Watts\":-5,\"BlueLightLevel\":140,\"Brightness\":130,\"Volume\":-5," +
            "\"FanModeByPowerMode\":{\"Quiet\":\"max\",\"Performance\":\"99\"}," +
            "\"Keyboard\":{\"Effect\":99,\"Speed\":9,\"Brightness\":9,\"SleepTimerSeconds\":1," +
            "\"PerKeyColors\":null,\"ZoneColors\":[1],\"BreatheColor\":-1," +
            "\"LightBarEffect\":99,\"LightBarBrightness\":9,\"LightBarSpeed\":0,\"LightBarColor\":-2," +
            "\"LightBarColorsByEffect\":null}," +
            "\"LastLitLightBar\":{\"Effect\":99,\"Brightness\":8,\"Speed\":0,\"Color\":-1}}";
        string persisted = "";
        var migrated = SettingsService.ParseAndPersist(legacyJson, json => persisted = json, out bool changed);
        Check(changed && persisted.Length > 0 &&
              migrated.SettingsSchema == AppSettings.CurrentSettingsSchema &&
              migrated.EfficiencyMode && persisted.Contains("\"EfficiencyMode\": true", StringComparison.Ordinal) &&
              migrated.Language == "zh-Hans" && !migrated.FanOffsetEnabled && migrated.FanOffsetPercent == 0 &&
              migrated.Theme == ThemePreference.System && migrated.LastPowerMode == PowerMode.Entertainment &&
              migrated.BatteryChargeMode == BatteryChargeMode.Maximum &&
              migrated.BatteryCustomStart == 70 && migrated.BatteryCustomStop == 80 &&
              migrated.PcieAspm == PcieAspmPreference.Auto &&
              migrated.UpdateChannel == UpdateChannel.GitHubRelease &&
              migrated.OsdOpacity == 50 && migrated.OsdDurationMs == AppSettings.DefaultOsdDurationMs &&
              migrated.TrendRangeMinutes == 60 && migrated.Pl1Watts == 0 &&
              migrated.BlueLightLevel == 100 && migrated.Brightness == 100 && migrated.Volume == 0 &&
              migrated.FanModeByPowerMode.Quiet == "Max" && migrated.FanModeByPowerMode.Performance == "Auto" &&
              migrated.GetFanCurve(PowerMode.Entertainment, 0).Points[3].Duty == 47 &&
              migrated.Keyboard.Effect == KeyboardEffect.Wave && migrated.Keyboard.Speed == 3 &&
              migrated.Keyboard.Brightness == 5 && migrated.Keyboard.SleepTimerSeconds == 5 &&
              migrated.Keyboard.PerKeyColors.Length == 120 && migrated.Keyboard.ZoneColors.Count == 6 &&
              migrated.Keyboard.BreatheColor == 0xFFFFFF && migrated.Keyboard.DefaultColor == 0x0000FF &&
              migrated.Keyboard.LightBarEffect == LightBarEffect.Static &&
              migrated.Keyboard.LightBarBrightness == 4 && migrated.Keyboard.LightBarSpeed == 1 &&
              migrated.Keyboard.LightBarColor == 0xFFFFFE &&
              migrated.Keyboard.LightBarColorsByEffect.Count == KeyboardState.CreateDefaultLightBarColors().Count &&
              migrated.LastLitLightBar is { Effect: LightBarEffect.Static, Brightness: 4, Speed: 1, Color: 0xFFFFFF },
            "A legacy profile must migrate, normalize invalid values and be persisted once.");

        foreach (string retired in new[]
                 {
                     "SupplementalGpuSensors", "GpuSensorEnhancement", "LastLegacyChargeMode", "FnHotkeysEnabled",
                     "FanDefaults", "SidebarCollapsed", "ShowMainWindowOnStartup", "UpdateChannelName", "CustomFanCurves",
                 })
            Check(!persisted.Contains($"\"{retired}\"", StringComparison.Ordinal),
                $"Retired profile field was not removed: {retired}");

        string currentJson = JsonSerializer.Serialize(new AppSettings());
        string rewrites = "";
        SettingsService.ParseAndPersist(currentJson, json => rewrites = json, out bool currentChanged);
        Check(!currentChanged && rewrites.Length == 0,
            "A current valid profile must not be rewritten on every launch.");

        SettingsService.ParseProfile("{\"SettingsSchema\":16,\"UpdateChannelName\":\"GitHubRelease\"}", out bool retiredChanged);
        Check(retiredChanged, "A current-schema profile with a retired property must still be cleaned.");

        var percent = SettingRanges.Percent;
        int normalizedSpeed = SettingRanges.KeyboardSpeed.Normalize(99, out bool speedChanged);
        if (percent.Clamp(-7) != 0 || percent.Clamp(42) != 42 || percent.Clamp(150) != 100 ||
            !percent.Contains(100) || percent.Contains(101) || percent.Default != 50 ||
            normalizedSpeed != 3 || !speedChanged || SettingRanges.KeyboardSpeed.Default != 2)
            throw new Exception("Shared value ranges must clamp and normalize without mutating caller state.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
