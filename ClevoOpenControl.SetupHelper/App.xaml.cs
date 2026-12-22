// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.Json;
using System.Windows;
using ClevoOpenControl.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ClevoOpenControl.SetupHelper;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var options = SetupOptions.Parse(e.Args);
        SetupText.Language = SetupText.ResolveLanguage(options.Language);

        if (!SetupEngine.IsAdministrator())
        {
            Shutdown(5);
            return;
        }
        if (options.CheckAcpi)
        {
            int exit = SetupEngine.CheckAcpiHardwareOnly(options.Prompt);
            Shutdown(exit);
            return;
        }

        if (options.Silent)
        {
            int exit = SetupEngine.Run(options, report: null);
            Shutdown(exit);
            return;
        }

        try
        {
            ApplicationThemeManager.Apply(ResolveTheme(), WindowBackdropType.Mica, true);
        }
        catch { }

        LocalizationService.Instance.ApplyPreference(SetupText.Language);
        var window = new SetupWindow(options);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    /// <summary>Uses the theme saved by Clevo Open Control; falls back to Windows when unset.</summary>
    internal static ApplicationTheme ResolveTheme(string? settingsFile = null)
    {
        try
        {
            settingsFile ??= AppEnvironment.SettingsFile;
            if (File.Exists(settingsFile) && !AppEnvironment.IsReparsePoint(settingsFile))
            {
                var info = new FileInfo(settingsFile);
                if (!info.Exists || info.Length > 4 * 1024 * 1024) throw new IOException("Settings file too large");
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsFile));
                if (doc.RootElement.TryGetProperty("Theme", out var theme))
                {
                    if (theme.ValueKind == JsonValueKind.String)
                    {
                        string? value = theme.GetString();
                        if (string.Equals(value, "Dark", StringComparison.OrdinalIgnoreCase)) return ApplicationTheme.Dark;
                        if (string.Equals(value, "Light", StringComparison.OrdinalIgnoreCase)) return ApplicationTheme.Light;
                    }
                    else if (theme.ValueKind == JsonValueKind.Number && theme.TryGetInt32(out int numeric))
                    {
                        if (numeric == 1) return ApplicationTheme.Dark;
                        if (numeric == 2) return ApplicationTheme.Light;
                    }
                }
            }
        }
        catch { }
        return ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark
            ? ApplicationTheme.Dark
            : ApplicationTheme.Light;
    }
}
