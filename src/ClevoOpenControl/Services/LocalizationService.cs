// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using System.IO;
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
        var culture = CultureInfo.CurrentUICulture;
        if (culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var c in new[] { culture, culture.Parent, CultureInfo.CurrentUICulture })
            {
                if (c.Name.Contains("TW") || c.Name.Contains("HK") || c.Name.Contains("MO") || c.Name.Contains("Hant"))
                    return "zh-TW";
            }
            return "zh-CN";
        }
        return "en";
    }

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
                _strings = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                           ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Localization load failed: {file}", ex);
        }
    }
}
