// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Windows.Foundation;

namespace ClevoOpenControl.Services;

/// <summary>
/// Lightweight state kept while the main window is closed to the tray. When the UI window is
/// recreated from the tray icon or a Fn key, it restores the same page, placement and
/// maximized state without keeping the closed window's visual tree in memory.
/// </summary>
public sealed record ShellWindowState(string Tag, bool Maximized, Rect Bounds);
