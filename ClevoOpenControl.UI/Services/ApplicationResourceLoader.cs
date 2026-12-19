// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;

namespace ClevoOpenControl.Services;

/// <summary>
/// Loads the WPF-UI theme/control dictionaries and shared application resources on first use.
/// Tray-only startup keeps the process without parsing these dictionaries until a window or
/// dialog is actually created.
/// </summary>
public static class ApplicationResourceLoader
{
    private static bool _loaded;

    public static void EnsureLoaded()
    {
        var app = Application.Current;
        if (app is null || _loaded) return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(EnsureLoaded);
            return;
        }
        if (_loaded) return;
        _loaded = true;
        var merged = app.Resources.MergedDictionaries;
        merged.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
        merged.Add(new Wpf.Ui.Markup.ControlsDictionary());
        merged.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/ClevoOpenControl.UI;component/Themes/AppResources.xaml", UriKind.Absolute),
        });
    }
}
