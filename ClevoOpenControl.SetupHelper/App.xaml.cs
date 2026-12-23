// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.SetupHelper;

public partial class App : Application
{
    private SetupWindow? _window;

    public App()
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnLastWindowClose;
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        base.OnLaunched(args);
        UiThread.Initialize();
        // Unpackaged WinUI does not provide reliable LaunchActivatedEventArgs.Arguments.
        var options = SetupOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
        SetupText.Language = SetupText.ResolveLanguage(options.Language);

        if (!SetupEngine.IsAdministrator())
        {
            Shutdown(5);
            return;
        }
        if (options.CheckAcpi)
        {
            Shutdown(SetupEngine.CheckAcpiHardwareOnly(options.Prompt));
            return;
        }

        if (options.Silent)
        {
            Shutdown(SetupEngine.Run(options, report: null));
            return;
        }

        LocalizationService.Instance.ApplyPreference(SetupText.Language);
        var window = new SetupWindow(options);
        _window = window;
        try { ThemeService.Apply(ResolveTheme(), window); } catch { }
        WindowHelper.Show(window);
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try { AppEnvironment.Log("Setup helper unhandled UI exception", e.Exception); } catch { }
    }

    private static void Shutdown(int exitCode)
    {
        Environment.ExitCode = exitCode;
        try { Application.Current?.Exit(); } catch { }
        Environment.Exit(exitCode);
    }

    /// <summary>Uses the theme saved by Clevo Open Control; falls back to Windows when unset.</summary>
    internal static ThemePreference ResolveTheme(string? settingsFile = null)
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
                        if (string.Equals(value, "Dark", StringComparison.OrdinalIgnoreCase)) return ThemePreference.Dark;
                        if (string.Equals(value, "Light", StringComparison.OrdinalIgnoreCase)) return ThemePreference.Light;
                    }
                    else if (theme.ValueKind == JsonValueKind.Number && theme.TryGetInt32(out int numeric))
                    {
                        if (numeric == 1) return ThemePreference.Dark;
                        if (numeric == 2) return ThemePreference.Light;
                    }
                }
            }
        }
        catch { }
        return ThemeService.IsSystemDark() ? ThemePreference.Dark : ThemePreference.Light;
    }
}
