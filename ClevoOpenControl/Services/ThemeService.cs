// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ClevoOpenControl.Services;

/// <summary>Applies WPF UI theme preference (System / Dark / Light).</summary>
public static class ThemeService
{
    /// <summary>Raised after the application theme changes so custom-drawn controls can repaint.</summary>
    public static event EventHandler? ThemeApplied;

    public static void Apply(ThemePreference preference, Window window)
    {
        try
        {
            switch (preference)
            {
                case ThemePreference.System:
                    ApplicationThemeManager.Apply(GetSystemApplicationTheme(), WindowBackdropType.Mica, true);
                    SystemThemeWatcher.Watch(window, WindowBackdropType.Mica, true);
                    break;
                case ThemePreference.Dark:
                    // UnWatch throws while the window is not loaded yet (startup applies the
                    // saved theme before the first Show).
                    if (window.IsLoaded) SystemThemeWatcher.UnWatch(window);
                    ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, true);
                    break;
                case ThemePreference.Light:
                    if (window.IsLoaded) SystemThemeWatcher.UnWatch(window);
                    ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, true);
                    break;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Theme apply failed", ex);
        }
        ThemeApplied?.Invoke(null, EventArgs.Empty);
    }

    public static ApplicationTheme Resolve(ThemePreference preference) => preference switch
    {
        ThemePreference.Dark => ApplicationTheme.Dark,
        ThemePreference.Light => ApplicationTheme.Light,
        _ => GetSystemApplicationTheme(),
    };

    private static ApplicationTheme GetSystemApplicationTheme() =>
        ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark
            ? ApplicationTheme.Dark
            : ApplicationTheme.Light;
}
