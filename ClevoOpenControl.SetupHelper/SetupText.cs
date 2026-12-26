// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.IO;
using System.Text.Json;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.SetupHelper;

/// <summary>
/// Localized strings for the setup helper. The helper shares Assets/Lang/*.json with the main
/// application, using Setup.* keys, so every language declared in languages.json is supported.
/// </summary>
internal static class SetupText
{
    private const string Prefix = "Setup.";
    private static readonly LanguageCatalog Catalog = LanguageCatalog.Load();
    private static readonly Dictionary<string, string> English = LoadTable(Catalog.GetDefault());
    private static string _language = Catalog.GetDefault().Code;
    private static Dictionary<string, string> _current = English;

    public static string Language
    {
        get => _language;
        set
        {
            var resolved = Catalog.Resolve(value);
            _language = resolved.Code;
            _current = LoadTable(resolved);
            if (_current.Count == 0) _current = English;
        }
    }

    public static string ResolveLanguage(string? requested) => Catalog.Resolve(requested).Code;

    public static string T(string key, params object[] args)
    {
        string full = key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? key : Prefix + key;
        if (!_current.TryGetValue(full, out var value) && !English.TryGetValue(full, out value))
            return key;
        if (args.Length == 0) return value;
        try { return string.Format(CultureInfo.CurrentCulture, value, args); }
        catch (FormatException) { return value; }
    }

    private static Dictionary<string, string> LoadTable(LanguageInfo language)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Lang", language.FileName);
            if (AppFile.TryReadText(path, out string json, AppFile.MaxConfigBytes, checkReparse: false) != FileReadStatus.Ok)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json, AppJson.Options);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
