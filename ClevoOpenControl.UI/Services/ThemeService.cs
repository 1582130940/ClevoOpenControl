// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>Applies the WinUI element theme preference (System / Dark / Light).</summary>
public static class ThemeService
{
    /// <summary>Raised after the application theme changes so custom controls can repaint.</summary>
    public static event EventHandler? ThemeApplied;

    static ThemeService()
    {
        try
        {
            SystemEventService.EnsureStarted();
            SystemEventService.UserPreferenceChanged += (_, _) =>
            {
                UiThread.Post(() =>
                {
                    if (AppServices.Settings.Current.Theme == ThemePreference.System)
                        Apply(ThemePreference.System, null);
                });
            };
        }
        catch { }
    }

    /// <summary>Applies the saved theme preference to a newly created window.</summary>
    public static void ApplyToWindow(Window window) =>
        WindowHelper.ApplyTheme(window, Resolve(AppServices.Settings.Current.Theme));

    public static void Apply(ThemePreference preference, Window? window = null)
    {
        try
        {
            var theme = Resolve(preference);
            foreach (var open in WindowHelper.OpenWindows())
                WindowHelper.ApplyTheme(open, theme);
            if (window is not null) WindowHelper.ApplyTheme(window, theme);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Theme apply failed", ex);
        }
        try { ThemeApplied?.Invoke(null, EventArgs.Empty); }
        catch (Exception ex) { AppEnvironment.Log("Theme event failed", ex); }
    }

    public static ElementTheme Resolve(ThemePreference preference) => preference switch
    {
        ThemePreference.Dark => ElementTheme.Dark,
        ThemePreference.Light => ElementTheme.Light,
        _ => IsSystemDark() ? ElementTheme.Dark : ElementTheme.Light,
    };

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value == 0;
        }
        catch { }
        return true;
    }
}
