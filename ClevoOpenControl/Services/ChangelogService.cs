// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;

namespace ClevoOpenControl.Services;

/// <summary>Loads the built-in changelog shipped with the application.</summary>
public static class ChangelogService
{
    public static string LoadBuiltIn(string? language = null)
    {
        try
        {
            var lang = string.IsNullOrWhiteSpace(language) ? LocalizationService.Instance.CurrentLanguage : language;
            var dir = Path.Combine(AppEnvironment.BaseDirectory, "Changelog");
            var path = Path.Combine(dir, $"{lang}.md");
            if (!File.Exists(path)) path = Path.Combine(dir, "en.md");
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch (Exception ex) { AppEnvironment.Log("Load built-in changelog failed", ex); }
        return string.Empty;
    }
}
