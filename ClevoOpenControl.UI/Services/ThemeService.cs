// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using ClevoOpenControl.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ClevoOpenControl.Services;

/// <summary>Applies WPF UI theme preference (System / Dark / Light).</summary>
public static class ThemeService
{
    /// <summary>Raised after the application theme changes so custom-drawn controls can repaint.</summary>
    public static event EventHandler? ThemeApplied;

    static ThemeService()
    {
        try { ApplicationThemeManager.Changed += OnApplicationThemeChanged; } catch { }
    }

    private static void OnApplicationThemeChanged(ApplicationTheme theme, Color accent)
    {
        UpdateOpenWindows(theme);
    }

    /// <summary>
    /// Re-applies Mica and the immersive dark-mode window attribute to every open FluentWindow.
    /// WPF-UI only updates Application.Current.MainWindow, which leaves non-modal dialogs with
    /// a stale title bar/backdrop after switching between light and dark themes.
    /// </summary>
    private static void UpdateOpenWindows(ApplicationTheme theme)
    {
        if (Application.Current is null) return;
        foreach (Window window in Application.Current.Windows)
        {
            if (window is not FluentWindow) continue;
            try { WindowBackgroundManager.UpdateBackground(window, theme, WindowBackdropType.Mica); }
            catch (Exception ex) { AppEnvironment.Log("Window theme update failed", ex); }
        }
    }

    public static void Apply(ThemePreference preference, Window window)
    {
        window.Closed -= OnWindowClosed;
        window.Closed += OnWindowClosed;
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

    private static void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        window.Closed -= OnWindowClosed;
        try { SystemThemeWatcher.UnWatch(window); } catch { }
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
