// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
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

        if (options.Silent)
        {
            int exit = SetupEngine.Run(options, report: null);
            Shutdown(exit);
            return;
        }

        try
        {
            var theme = ApplicationThemeManager.GetSystemTheme() == SystemTheme.Dark
                ? ApplicationTheme.Dark
                : ApplicationTheme.Light;
            ApplicationThemeManager.Apply(theme, WindowBackdropType.Mica, true);
        }
        catch { }

        var window = new SetupWindow(options);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }
}
