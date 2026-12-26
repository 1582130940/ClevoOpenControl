// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ClevoOpenControl.Services;

/// <summary>One translation declared in Assets/Lang/languages.json.</summary>
public sealed record LanguageInfo(string Code, string DisplayName, string FileName, string ChangelogFile);

/// <summary>
/// Loads the language manifest and resolves language codes. The manifest is the single place
/// that declares which translations exist, so adding an entry and a matching resource file
/// makes a language available to the app, setup helper and changelog viewer.
/// </summary>
public sealed class LanguageCatalog
{
    public const string DefaultLanguageCode = "en";

    private static readonly JsonSerializerOptions JsonOptions = new(AppJson.CreateOptions())
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly LanguageInfo[] BuiltInLanguages =
    [
        new("en", "English", "en.json", "en.md"),
        new("zh-Hans", "简体中文", "zh-Hans.json", "zh-Hans.md"),
        new("zh-Hant", "繁體中文", "zh-Hant.json", "zh-Hant.md"),
    ];

    /// <summary>Maps legacy region-tagged Chinese language preferences to script-tagged codes.</summary>
    internal static string NormalizePreference(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference)) return "auto";
        string value = preference.Trim();
        if (value.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) || value.Equals("zh_CN", StringComparison.OrdinalIgnoreCase))
            return "zh-Hans";
        if (value.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) || value.Equals("zh_TW", StringComparison.OrdinalIgnoreCase))
            return "zh-Hant";
        return value;
    }

    private LanguageCatalog(string defaultCode, IReadOnlyList<LanguageInfo> languages)
    {
        DefaultCode = defaultCode;
        Languages = languages;
    }

    public string DefaultCode { get; }
    public IReadOnlyList<LanguageInfo> Languages { get; }

    public static LanguageCatalog Load(string? baseDirectory = null)
    {
        try
        {
            string directory = Path.Combine(baseDirectory ?? AppEnvironment.BaseDirectory, "Assets", "Lang");
            string manifestPath = Path.Combine(directory, "languages.json");
            if (AppFile.TryReadText(manifestPath, out string manifestJson, AppFile.MaxImportBytes, checkReparse: false) == FileReadStatus.Ok)
            {
                var manifest = JsonSerializer.Deserialize<Manifest>(manifestJson, JsonOptions);
                var languages = new List<LanguageInfo>();
                foreach (var entry in manifest?.Languages ?? [])
                {
                    string? code = entry.Code?.Trim();
                    if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string file = string.IsNullOrWhiteSpace(entry.File) ? $"{code}.json" : entry.File.Trim();
                    if (file.Length == 0 || !string.Equals(Path.GetFileName(file), file, StringComparison.Ordinal))
                        continue;
                    string displayName = string.IsNullOrWhiteSpace(entry.DisplayName) ? code : entry.DisplayName.Trim();
                    string changelog = string.IsNullOrWhiteSpace(entry.Changelog) ? $"{code}.md" : entry.Changelog.Trim();
                    if (changelog.Length == 0 || !string.Equals(Path.GetFileName(changelog), changelog, StringComparison.Ordinal))
                        changelog = $"{code}.md";
                    if (languages.Any(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    languages.Add(new LanguageInfo(code, displayName, file, changelog));
                }

                if (languages.Count > 0)
                {
                    string defaultCode = manifest?.Default?.Trim() ?? string.Empty;
                    var defaultEntry = languages.FirstOrDefault(l => l.Code.Equals(defaultCode, StringComparison.OrdinalIgnoreCase))
                                       ?? languages.FirstOrDefault(l => l.Code.Equals(DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
                                       ?? languages[0];
                    return new LanguageCatalog(defaultEntry.Code, languages);
                }
            }
        }
        catch
        {
            // Fall through to the built-in catalog when the manifest is missing or malformed.
        }

        return new LanguageCatalog(DefaultLanguageCode, BuiltInLanguages);
    }

    public LanguageInfo GetDefault() =>
        Languages.FirstOrDefault(l => l.Code.Equals(DefaultCode, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];

    public LanguageInfo? Find(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string normalized = code.Trim().Replace('_', '-');
        var exact = Languages.FirstOrDefault(l => l.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        if (normalized.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            bool traditional = normalized.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                               normalized.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                               normalized.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
                               normalized.Contains("Hant", StringComparison.OrdinalIgnoreCase);
            string target = traditional ? "zh-Hant" : "zh-Hans";
            return Languages.FirstOrDefault(l => l.Code.Equals(target, StringComparison.OrdinalIgnoreCase));
        }

        return Languages.FirstOrDefault(l =>
            normalized.StartsWith(l.Code + "-", StringComparison.OrdinalIgnoreCase) ||
            l.Code.StartsWith(normalized + "-", StringComparison.OrdinalIgnoreCase));
    }

    public LanguageInfo Resolve(string? preference, string? systemLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(preference) || preference.Equals("auto", StringComparison.OrdinalIgnoreCase))
            preference = systemLanguage ?? DetectSystemLanguage();
        return Find(preference) ?? GetDefault();
    }

    public static string DetectSystemLanguage()
    {
        try
        {
            ushort langId = GetUserDefaultUILanguage();
            if ((langId & 0x3FF) == 0x04)
                return langId is 0x0404 or 0x0C04 or 0x1404 ? "zh-Hant" : "zh-Hans";
            if ((langId & 0x3FF) == 0x09)
                return DefaultLanguageCode;
        }
        catch { }

        foreach (var culture in new[] { CultureInfo.CurrentUICulture, CultureInfo.InstalledUICulture })
        {
            if (string.IsNullOrWhiteSpace(culture.Name)) continue;
            if (culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return IsTraditional(culture) ? "zh-Hant" : "zh-Hans";
            return culture.Name;
        }
        return DefaultLanguageCode;
    }

    private static bool IsTraditional(CultureInfo culture)
    {
        string name = culture.Name;
        return name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
               (culture.Parent?.Name ?? string.Empty).Contains("Hant", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    private sealed class Manifest
    {
        public string? Default { get; set; }
        public List<ManifestLanguage>? Languages { get; set; }
    }

    private sealed class ManifestLanguage
    {
        public string? Code { get; set; }
        public string? DisplayName { get; set; }
        public string? File { get; set; }
        public string? Changelog { get; set; }
    }
}
