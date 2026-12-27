# Translations

User-facing strings for the main application, setup helper and changelog viewer live in shared
resource files so languages can be added or updated without code changes.

## Resource Files

| Path | Purpose |
|---|---|
| `ClevoOpenControl/Assets/Lang/languages.json` | Declares available languages and resource files |
| `ClevoOpenControl/Assets/Lang/<code>.json` | UI and setup helper strings |
| `ClevoOpenControl/Assets/Changelog/<code>.md` | Built-in changelog shown from the About page |
| `README.md`, `README.zh-Hans.md`, `README.zh-Hant.md` | Translated project READMEs |
| `installer/fluentsetup.json` | Installer option and action labels |

`languages.json` declares a `default` language and `languages` entries (`code`, `displayName`,
`file` relative to `Assets/Lang`, optional `changelog` relative to `Assets/Changelog`):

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

Chinese translations use script tags `zh-Hans` and `zh-Hant`; legacy `zh-CN` / `zh-TW` settings and
`--lang` arguments are mapped automatically.

## Format Rules

Each `<code>.json` file is a flat UTF-8 JSON object with dot-separated keys (e.g. `Settings.Theme`,
`Setup.AcpiGateTitle`), using `en.json` as the reference key set:

- Keep format placeholders (`{0}`, `{1:0.#}`) and their indices identical to `en.json`.
- Do not translate keys, hardware IDs, protocol names or paths; escape backslashes in JSON (`ACPI\\CLV0001`).
- Empty values, duplicate keys or missing placeholders fail validation.
- In code, read strings via `AppServices.Loc` (or `SetupText.T` for `Setup.*` keys in SetupHelper)
  rather than hardcoding display text.

## Adding or Updating a Language

1. Copy `ClevoOpenControl/Assets/Lang/en.json` to `<code>.json` and translate the values.
2. Copy `ClevoOpenControl/Assets/Changelog/en.md` to `<code>.md` and translate it (keep the same version headings and order).
3. Register the language in `ClevoOpenControl/Assets/Lang/languages.json`.
4. Optionally add `README.<code>.md` and link it in the top language bar of each README.
5. Add the locale to `label` and `name` in `installer/fluentsetup.json`.
6. Run offline checks and a Release build:

```powershell
.\scripts\test.ps1
.\scripts\build.ps1 -Installer
```

Both `scripts/test.ps1` and `scripts/build.ps1` run `scripts/check-languages.ps1` to verify manifest
entries, JSON syntax, key/placeholder parity and changelog files.

## Screenshots

README screenshots are shared across all languages (captured in Simplified Chinese under Safe mode),
except for the language-specific tray and OSD previews. Update screenshots only after clearly visible
UI changes.
