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
            var loc = LocalizationService.Instance;
            var dir = Path.Combine(AppEnvironment.BaseDirectory, "Changelog");
            string[] candidates =
            [
                loc.GetChangelogFile(language),
                loc.GetChangelogFile(loc.DefaultLanguage),
            ];
            foreach (string file in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string path = Path.Combine(dir, file);
                if (AppFile.TryReadText(path, out string text, AppFile.MaxConfigBytes, checkReparse: false) == FileReadStatus.Ok)
                    return text;
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Load built-in changelog failed", ex); }
        return string.Empty;
    }

    /// <summary>
    /// Loads only the section for the running application version so the changelog window
    /// stays small no matter how many releases have accumulated in the changelog file.
    /// </summary>
    public static string LoadCurrentRelease(string? language = null) =>
        ExtractVersion(LoadBuiltIn(language), AppEnvironment.VersionOnly);

    internal static string ExtractVersion(string markdown, string version)
    {
        if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(version)) return string.Empty;
        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string heading = "## " + version.Trim();
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!string.Equals(lines[i].Trim(), heading, StringComparison.OrdinalIgnoreCase)) continue;
            start = i;
            break;
        }
        if (start < 0) return string.Empty;
        int end = lines.Length;
        for (int i = start + 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("## ", StringComparison.Ordinal))
            {
                end = i;
                break;
            }
        }
        return string.Join('\n', lines, start, end - start).TrimEnd() + "\n";
    }
}
