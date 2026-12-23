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
        if (owner is { Visible: true })
        {
            WindowHelper.SetOwner(dialog, owner);
            if (dialog.Content is FrameworkElement root)
            {
                if (root.IsLoaded) WindowHelper.CenterOnOwner(dialog, owner);
                else
                {
                    void OnLoaded(object sender, RoutedEventArgs e)
                    {
                        root.Loaded -= OnLoaded;
                        WindowHelper.CenterOnOwner(dialog, owner);
                    }
                    root.Loaded += OnLoaded;
                }
            }
        }
    }

    internal static Size WorkAreaLimit(Rectangle work, double scaleX, double scaleY, Size maximum)
    {
        var (width, height) = DialogGeometry.WorkAreaLimit(work, scaleX, scaleY, maximum.Width, maximum.Height);
        return new Size(width, height);
    }

    internal static (int X, int Y) Center(Rectangle work, Rectangle? owner, Rectangle dialog) =>
        DialogGeometry.Center(work, owner, dialog);
}
