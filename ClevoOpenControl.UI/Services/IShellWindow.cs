// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>
/// Host window surface shared by the UI library and the application shell.
/// Keeps AppServices free of a direct dependency on the executable project.
/// </summary>
public interface IShellWindow
{
    Window OwnerWindow { get; }
    void RefreshSystemState();
    void OnPowerModeChangedExternally(PowerMode mode);
    void ShowFromTray(bool resetPlacement = false, ShellWindowState? state = null);
    void ResetWindowPlacement();
    void PrepareExit();
}
