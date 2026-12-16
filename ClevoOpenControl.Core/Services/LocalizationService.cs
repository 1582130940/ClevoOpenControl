// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ClevoOpenControl.Services;

/// <summary>
/// JSON-backed localization with live switching. Language files live in Assets/Lang.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly (string Code, string FileName, string DisplayName)[] Languages =
    [
        ("auto", "", "System"),
        ("en", "en.json", "English"),
        ("zh-CN", "zh-CN.json", "简体中文"),
        ("zh-TW", "zh-TW.json", "繁體中文"),
    ];

    public static LocalizationService Instance { get; } = new();

    private Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);
    private string _currentLanguage = "en";

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public IReadOnlyList<(string Code, string FileName, string DisplayName)> AvailableLanguages => Languages;

    public string CurrentLanguage => _currentLanguage;

    private LocalizationService()
    {
        Load("en");
        ApplyPreference("auto");
    }

    public string this[string key] =>
        _strings.TryGetValue(key, out var value) ? value : key;

    public static string SystemLanguageCode()
    {
        // Prefer the Windows display language; fall back to .NET UI culture.
        try
        {
            ushort langId = GetUserDefaultUILanguage();
            if ((langId & 0x3FF) == 0x04) // LANG_CHINESE
                return langId is 0x0404 or 0x0C04 or 0x1404 ? "zh-TW" : "zh-CN";
            if ((langId & 0x3FF) != 0x09) // not English -> inspect .NET culture below
            {
                var ui = CultureInfo.CurrentUICulture;
                if (ui.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                    return IsTraditional(ui) ? "zh-TW" : "zh-CN";
            }
            return "en";
        }
        catch { }

        foreach (var culture in new[] { CultureInfo.CurrentUICulture, CultureInfo.InstalledUICulture })
        {
            if (!culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) continue;
            return IsTraditional(culture) ? "zh-TW" : "zh-CN";
        }
        return "en";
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

    public void ApplyPreference(string preference)
    {
        var code = string.IsNullOrWhiteSpace(preference) || preference.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? SystemLanguageCode()
            : preference;

        if (!Languages.Any(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))
            code = "en";

        Load(code);
        _currentLanguage = code switch
        {
            "zh-CN" => "zh-CN",
            "zh-TW" => "zh-TW",
            _ => "en",
        };
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Load(string code)
    {
        var file = code switch
        {
            "zh-CN" => "zh-CN.json",
            "zh-TW" => "zh-TW.json",
            _ => "en.json",
        };
        var baseDir = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "Lang");
        var path = Path.Combine(baseDir, file);
        try
        {
            if (!File.Exists(path))
            {
                // Fallback to English when a translation file is missing.
                path = Path.Combine(baseDir, "en.json");
            }
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                _strings = parsed is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Localization load failed: {file}", ex);
        }
    }
}
