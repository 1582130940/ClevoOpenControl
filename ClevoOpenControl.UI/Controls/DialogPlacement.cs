// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Rectangle = System.Drawing.Rectangle;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>Fits ordinary dialogs to their monitor and keeps asynchronous content centered.</summary>
public static class DialogPlacement
{
    public static void Prepare(Window dialog, Window? owner = null)
    {
        if (owner is not null && WindowHelper.IsShown(owner) && !WindowHelper.IsMinimized(owner))
            WindowHelper.SetOwner(dialog, owner);
    }

    /// <summary>Shows a dialog with the owner and places it over the owner on the first frame.</summary>
    public static void Show(Window dialog, Window? owner) => WindowHelper.ShowOwned(dialog, owner);

    internal static Size WorkAreaLimit(Rectangle work, double scaleX, double scaleY, Size maximum)
    {
        var (width, height) = DialogGeometry.WorkAreaLimit(work, scaleX, scaleY, maximum.Width, maximum.Height);
        return new Size(width, height);
    }

    internal static (int X, int Y) Center(Rectangle work, Rectangle? owner, Rectangle dialog) =>
        DialogGeometry.Center(work, owner, dialog);
}
