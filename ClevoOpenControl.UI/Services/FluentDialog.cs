// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ClevoOpenControl.Controls;

namespace ClevoOpenControl.Services;

/// <summary>WinUI ContentDialog based message and confirmation dialogs.</summary>
public static class FluentDialog
{
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    public static void Warn(string message) => _ = ShowAlertCoreAsync(AppEnvironment.AppName, message, warning: true);

    public static void Info(string message) => _ = ShowAlertCoreAsync(AppEnvironment.AppName, message, warning: false);

    public static void Info(string title, string message) => _ = ShowAlertCoreAsync(title, message, warning: false);

    public static async Task<bool> ConfirmAsync(string title, string message, string? primaryText = null, string? secondaryText = null)
    {
        return await ShowInternalAsync(title, message,
            primaryText ?? AppServices.Loc["Common.Yes"],
            secondaryText ?? AppServices.Loc["Common.No"],
            closeText: string.Empty,
            canPrimary: true, canSecondary: true);
    }

    public static Task ShowAlertAsync(string title, string message) =>
        ShowAlertCoreAsync(title, message, warning: false);

    private static async Task ShowAlertCoreAsync(string title, string message, bool warning)
    {
        try
        {
            if (!UiThread.HasAccess)
            {
                if (!UiThread.TryPost(() => _ = ShowAlertCoreAsync(title, message, warning)))
                    MessageBoxW(IntPtr.Zero, message, title, WindowsNative.MbOk | (warning ? WindowsNative.MbIconWarning : WindowsNative.MbIconInformation));
                return;
            }
            var (root, theme) = FindDialogTarget();
            if (root is null)
            {
                MessageBoxW(IntPtr.Zero, message, title, WindowsNative.MbOk | (warning ? WindowsNative.MbIconWarning : WindowsNative.MbIconInformation));
                return;
            }
            await DialogGate.WaitAsync();
            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    RequestedTheme = theme,
                    Title = title,
                    Content = CreateContent(message),
                    CloseButtonText = AppServices.Loc["Common.OK"],
                    DefaultButton = ContentDialogButton.Close,
                };
                ApplyDialogFont(dialog);
                await dialog.ShowAsync();
            }
            finally { DialogGate.Release(); }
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
                if (!UiThread.TryPost(async () =>
                {
                    try { tcs.TrySetResult(await ShowInternalAsync(title, message, primaryText, secondaryText, closeText, canPrimary, canSecondary)); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                })) return false;
                return await tcs.Task;
            }
            var (root, theme) = FindDialogTarget();
            if (root is null) return false;
            await DialogGate.WaitAsync();
            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    RequestedTheme = theme,
                    Title = title,
                    Content = CreateContent(message),
                    PrimaryButtonText = primaryText,
                    SecondaryButtonText = secondaryText,
                    CloseButtonText = closeText,
                    IsPrimaryButtonEnabled = canPrimary,
                    IsSecondaryButtonEnabled = canSecondary,
                    DefaultButton = ContentDialogButton.Primary,
                };
                ApplyDialogFont(dialog);
                var result = await dialog.ShowAsync();
                return result == ContentDialogResult.Primary;
            }
            finally { DialogGate.Release(); }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Confirmation dialog failed", ex);
            return false;
        }
    }

    private static void ApplyDialogFont(ContentDialog dialog)
    {
        dialog.FontFamily = UiFontService.Current;
        if (ThemeResources.TryResource("DialogButtonStyle", out Style style))
        {
            var localized = UiFontService.LocalizeStyle(style);
            dialog.PrimaryButtonStyle = localized;
            dialog.SecondaryButtonStyle = localized;
            dialog.CloseButtonStyle = localized;
        }
    }

    private static TextBlock CreateContent(string message) => new()
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = UiFontService.Current,
        FontSize = 13,
        LineHeight = 20,
        Margin = new Thickness(0, 0, 0, 2),
    };

    private static (XamlRoot? Root, ElementTheme Theme) FindDialogTarget()
    {
        IntPtr foreground = GetForegroundWindow();
        XamlRoot? fallback = null;
        ElementTheme fallbackTheme = ElementTheme.Default;
        foreach (var window in WindowHelper.OpenWindows())
        {
            if (!WindowHelper.IsShown(window) || WindowHelper.IsMinimized(window)) continue;
            if (window.Content is not FrameworkElement root || root.XamlRoot is not { } xamlRoot) continue;
            if (window.AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true }) continue;
            IntPtr hwnd = WindowHelper.GetHwnd(window);
            if (hwnd != IntPtr.Zero && IsPopupWindow(hwnd)) continue;
            if (hwnd != IntPtr.Zero && hwnd == foreground)
                return (xamlRoot, root.ActualTheme);
            if (fallback is null)
            {
                fallback = xamlRoot;
                fallbackTheme = root.ActualTheme;
            }
        }
        return (fallback, fallbackTheme);
    }

    private static bool IsPopupWindow(IntPtr hwnd)
    {
        long style = GetWindowLongPtrW(hwnd, WindowsNative.GwlExStyle).ToInt64();
        return (style & WindowsNative.WsExToolWindow) != 0 || (style & WindowsNative.WsExNoActivate) != 0;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
