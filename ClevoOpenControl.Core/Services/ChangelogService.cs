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
}
