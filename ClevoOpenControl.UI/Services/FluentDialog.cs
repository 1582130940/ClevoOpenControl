// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfMessageBox = Wpf.Ui.Controls.MessageBox;
using WpfMessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;

namespace ClevoOpenControl.Services;

/// <summary>WPF UI Fluent message and confirmation dialogs used instead of Win32 MessageBox.</summary>
public static class FluentDialog
{
    public static void Warn(string message) =>
        _ = ShowAlertAsync(AppEnvironment.AppName, message);

    public static void Info(string message) =>
        _ = ShowAlertAsync(AppEnvironment.AppName, message);

    public static void Info(string title, string message) =>
        _ = ShowAlertAsync(title, message);

    public static async Task<bool> ConfirmAsync(string title, string message, string? primaryText = null, string? secondaryText = null)
    {
        try
        {
            var box = CreateBox(title, message);
            box.PrimaryButtonText = primaryText ?? AppServices.Loc["Common.Yes"];
            box.SecondaryButtonText = secondaryText ?? AppServices.Loc["Common.No"];
            box.CloseButtonText = string.Empty;
            box.IsCloseButtonEnabled = false;
            box.IsPrimaryButtonEnabled = true;
            box.IsSecondaryButtonEnabled = true;
            return await box.ShowDialogAsync() == WpfMessageBoxResult.Primary;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Confirmation dialog failed", ex);
            return false;
        }
    }

    public static async Task ShowAlertAsync(string title, string message)
    {
        try
        {
            var box = CreateBox(title, message);
            box.PrimaryButtonText = string.Empty;
            box.SecondaryButtonText = string.Empty;
            box.CloseButtonText = AppServices.Loc["Common.OK"];
            box.IsCloseButtonEnabled = true;
            await box.ShowDialogAsync();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Message dialog failed", ex);
        }
    }

    private static WpfMessageBox CreateBox(string title, string message)
    {
        var owner = AppServices.Shell?.OwnerWindow;
        var content = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 20,
            Margin = new Thickness(0, 0, 0, 2),
        };
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(content, TextRenderingMode.ClearType);
        var box = new WpfMessageBox
        {
            Title = title,
            Content = content,
            WindowStartupLocation = owner is { IsVisible: true }
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            UseLayoutRounding = true,
        };
        TextOptions.SetTextFormattingMode(box, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(box, TextRenderingMode.ClearType);
        if (owner is { IsVisible: true }) box.Owner = owner;
        return box;
    }
}
