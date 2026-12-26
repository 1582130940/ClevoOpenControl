// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class SettingsTests
{
    internal static void Run()
    {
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
        if (simplified is not { Language: "zh-Hans", SettingsSchema: 15 } ||
            traditional is not { Language: "zh-Hant", SettingsSchema: 15 } ||
            current is not { Language: "zh-Hans", SettingsSchema: 15 } ||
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
}
