// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ClevoOpenControl.Controls;

namespace ClevoOpenControl.Services;

/// <summary>WinUI ContentDialog based message and confirmation dialogs.</summary>
public static class FluentDialog
{
    public static void Warn(string message) => _ = ShowAlertAsync(AppEnvironment.AppName, message);

    public static void Info(string message) => _ = ShowAlertAsync(AppEnvironment.AppName, message);

    public static void Info(string title, string message) => _ = ShowAlertAsync(title, message);

    public static async Task<bool> ConfirmAsync(string title, string message, string? primaryText = null, string? secondaryText = null)
    {
        return await ShowInternalAsync(title, message,
            primaryText ?? AppServices.Loc["Common.Yes"],
            secondaryText ?? AppServices.Loc["Common.No"],
            closeText: string.Empty,
            canPrimary: true, canSecondary: true);
    }

    public static Task ShowAlertAsync(string title, string message) =>
        ShowAlertCoreAsync(title, message);

    private static async Task ShowAlertCoreAsync(string title, string message)
    {
        try
        {
            if (!UiThread.HasAccess)
            {
                UiThread.Post(() => _ = ShowAlertCoreAsync(title, message));
                return;
            }
            var root = FindXamlRoot();
            if (root is null)
            {
                MessageBoxW(IntPtr.Zero, message, title, 0x00000000 | 0x00000040);
                return;
            }
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = CreateContent(message),
                CloseButtonText = AppServices.Loc["Common.OK"],
                DefaultButton = ContentDialogButton.Close,
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Message dialog failed", ex);
        }
    }

    private static async Task<bool> ShowInternalAsync(string title, string message,
        string primaryText, string secondaryText, string closeText, bool canPrimary, bool canSecondary)
    {
        try
        {
            if (!UiThread.HasAccess)
            {
                var tcs = new TaskCompletionSource<bool>();
                UiThread.Post(async () =>
                {
                    try { tcs.TrySetResult(await ShowInternalAsync(title, message, primaryText, secondaryText, closeText, canPrimary, canSecondary)); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                });
                return await tcs.Task;
            }
            var root = FindXamlRoot();
            if (root is null) return false;
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = title,
                Content = CreateContent(message),
                PrimaryButtonText = primaryText,
                SecondaryButtonText = secondaryText,
                CloseButtonText = closeText,
                IsPrimaryButtonEnabled = canPrimary,
                IsSecondaryButtonEnabled = canSecondary,
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Confirmation dialog failed", ex);
            return false;
        }
    }

    private static TextBlock CreateContent(string message) => new()
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 13,
        LineHeight = 20,
        Margin = new Thickness(0, 0, 0, 2),
    };

    private static XamlRoot? FindXamlRoot()
    {
        var owner = AppServices.Shell?.OwnerWindow;
        if (owner?.Content is FrameworkElement ownerRoot && ownerRoot.XamlRoot is { } ownerXamlRoot)
            return ownerXamlRoot;
        foreach (var window in WindowHelper.OpenWindows())
        {
            if (window.Content is FrameworkElement root && root.XamlRoot is { } xamlRoot)
                return xamlRoot;
        }
        return null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
