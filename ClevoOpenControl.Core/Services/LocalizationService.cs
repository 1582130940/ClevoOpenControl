// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ClevoOpenControl.Services;

/// <summary>
/// Public localization interface used by UI code and available to translation tooling.
/// Keys are dot-separated identifiers defined in Assets/Lang/*.json.
/// </summary>
public interface ILocalizationService
{
    string CurrentLanguage { get; }
    string DefaultLanguage { get; }
    IReadOnlyList<LanguageInfo> AvailableLanguages { get; }

    string this[string key] { get; }
    string Get(string key);
    string Format(string key, params object[] args);
    bool TryGet(string key, out string value);

    void ApplyPreference(string preference);
    event EventHandler? LanguageChanged;
}

/// <summary>
/// JSON-backed localization with live switching. Language files live in Assets/Lang and are
/// declared by languages.json. Missing keys fall back to the default language and then to the key.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged, ILocalizationService
{
    public static LocalizationService Instance { get; } = new();

    private readonly LanguageCatalog _catalog;
    private readonly Dictionary<string, string> _fallbackStrings;
    private Dictionary<string, string> _strings;
    private string _currentLanguage;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public IReadOnlyList<LanguageInfo> AvailableLanguages => _catalog.Languages;
    public string DefaultLanguage => _catalog.DefaultCode;
    public string CurrentLanguage => _currentLanguage;

    private LocalizationService()
    {
        _catalog = LanguageCatalog.Load();
        _fallbackStrings = LoadTable(_catalog.GetDefault()) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _strings = _fallbackStrings;
        _currentLanguage = _catalog.GetDefault().Code;
        ApplyPreference("auto");
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (_strings.TryGetValue(key, out var value)) return value;
        if (_fallbackStrings.TryGetValue(key, out var fallback)) return fallback;
        return key;
    }

    public string Format(string key, params object[] args)
    {
        string pattern = Get(key);
        if (args.Length == 0) return pattern;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, pattern, args);
        }
        catch (FormatException)
        {
            return pattern;
        }
    }

    public bool TryGet(string key, out string value)
    {
        if (_strings.TryGetValue(key, out value!)) return true;
        if (_fallbackStrings.TryGetValue(key, out value!)) return true;
        value = key;
        return false;
    }

    /// <summary>Detects the Windows UI language and maps it to a supported catalog code.</summary>
    public static string SystemLanguageCode() => LanguageCatalog.DetectSystemLanguage();

    /// <summary>Returns the built-in changelog file for a language code, falling back to the default.</summary>
    public string GetChangelogFile(string? language = null)
    {
        var info = string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? _catalog.Find(_currentLanguage)
            : _catalog.Find(language);
        return (info ?? _catalog.GetDefault()).ChangelogFile;
    }

    public void ApplyPreference(string preference)
    {
        var language = _catalog.Resolve(preference);
        Load(language);
        _currentLanguage = language.Code;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Load(LanguageInfo language)
    {
        var table = LoadTable(language);
        if (table is null)
        {
            AppEnvironment.Log($"Localization load failed: {language.FileName}, using {_catalog.GetDefault().FileName}");
            _strings = _fallbackStrings;
            return;
        }
        _strings = table;
    }

    private static Dictionary<string, string>? LoadTable(LanguageInfo language)
    {
        try
        {
            string path = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "Lang", language.FileName);
            if (AppFile.TryReadText(path, out string text, AppFile.MaxConfigBytes, checkReparse: false) != FileReadStatus.Ok)
                return null;
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(text, AppJson.Options);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Localization load failed: {language.FileName}", ex);
            return null;
        }
    }
}
