# Translations

Clevo Open Control keeps user-facing strings in resource files so languages can be added or updated without changing application code. The main application, the setup helper and the changelog viewer all use the same language catalog.

## Resource files

| Path | Purpose |
|---|---|
| `ClevoOpenControl/Assets/Lang/languages.json` | Declares the available languages and their resource files |
| `ClevoOpenControl/Assets/Lang/<code>.json` | Interface strings shared by the app and setup helper |
| `ClevoOpenControl/Assets/Changelog/<code>.md` | Built-in changelog opened from the About page |
| `README.md`, `README.zh-Hans.md`, `README.zh-Hant.md` | Translated project READMEs |
| `installer/fluentsetup.json` | Installer option and action labels |

`languages.json` has one default language and a list of entries:

```json
{
  "default": "en",
  "languages": [
    {
      "code": "en",
      "displayName": "English",
      "file": "en.json",
      "changelog": "en.md"
    }
  ]
}
```

- `code` is the language tag used by settings, the setup helper `--lang` argument and changelog lookup. Chinese translations use script tags: `zh-Hans` (Simplified) and `zh-Hant` (Traditional); legacy `zh-CN` / `zh-TW` settings are migrated on load and accepted as `--lang` aliases.
- `displayName` is shown in the language selector in its own language.
- `file` is relative to `Assets/Lang`.
- `changelog` is relative to `Assets/Changelog`; it is optional and defaults to `<code>.md`.
- `default` is the fallback language and must match one of the entries. Adding an entry and the matching JSON file makes the language appear in Settings without code changes.

## Resource format and localization API

Each `<code>.json` file is a flat UTF-8 JSON object mapping a key to a string. Keys use dot-separated namespaces such as `Settings.Theme` or `Setup.AcpiGateTitle`. `en.json` is the reference file; every translation should keep the same key set.

- Keep format placeholders such as `{0}` and `{1:0.#}` intact. The placeholder indices must match the default language.
- Do not translate keys, hardware IDs, protocol names or paths. Backslashes in JSON strings must be escaped, for example `ACPI\\CLV0001`.
- Empty values and missing placeholders fail validation.

The app reads strings through `ILocalizationService`, implemented by `LocalizationService` and exposed as `AppServices.Loc`:

```csharp
string title = AppServices.Loc["Settings.General"];
string message = AppServices.Loc.Format("Components.StatusMissing", missing);
IReadOnlyList<LanguageInfo> languages = AppServices.Loc.AvailableLanguages;
```

The interface provides `CurrentLanguage`, `DefaultLanguage`, `AvailableLanguages`, the `this[key]` indexer, `Get`, `Format`, `TryGet`, `ApplyPreference` and the `LanguageChanged` event. Lookup falls back to the default language file and then to the key name itself, so a partial translation still works.

The setup helper uses `SetupText.T("Key")`, which reads the `Setup.<Key>` entries from the same `<code>.json` files. Its UI, log messages and installer hardware notice therefore translate through the same resources.

Add new user-facing text to the language files and read it through a key; avoid literal display strings in XAML or code-behind. Keys with dynamic suffixes include `Mode.*`, `FanMode.*`, `Lighting.Effect.*` and `Lighting.LightBarEffect.*`.

## Adding or updating a language

1. Copy `ClevoOpenControl/Assets/Lang/en.json` to `ClevoOpenControl/Assets/Lang/<code>.json` and translate the values.
2. Copy `ClevoOpenControl/Assets/Changelog/en.md` to `ClevoOpenControl/Assets/Changelog/<code>.md` and translate it.
3. Add the language to `ClevoOpenControl/Assets/Lang/languages.json`.
4. Optionally add `README.<code>.md` and link it from the language bar at the top of each README.
5. For installer labels, add the locale to the `label` and `name` objects in `installer/fluentsetup.json`.
6. Run the resource check and a Release build:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\check-languages.ps1
.\scripts\build.ps1 -Installer
```

`scripts/check-languages.ps1` validates the manifest, JSON parsing, duplicate keys, missing or extra keys relative to the default language, placeholder parity and the matching changelog files. `scripts/build.ps1` runs it before compiling.

## Screenshots

README screenshots are shared by all README languages, except the language-specific tray and OSD previews. The shared previews are shown in Simplified Chinese and come from Safe mode. Their version number and some interface details may be older than the current release; the current release is authoritative. Refresh them only when the interface has a clearly visible change; small fixes and wording updates do not require new screenshots.
