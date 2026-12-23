// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Application resources are merged from App.xaml (XamlControlsResources plus the shared
/// WinUI resource dictionaries). This entry point remains for the lazy startup paths so
/// callers can ensure the UI dispatcher and resources are initialized before a first window.
/// </summary>
public static class ApplicationResourceLoader
{
    public static void EnsureLoaded()
    {
        UiThread.Initialize();
    }
}
