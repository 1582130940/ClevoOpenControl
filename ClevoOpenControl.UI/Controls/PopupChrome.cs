// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Applies dark-mode DWM chrome to WinUI's windowed dropdown popups. The popup HWND is
/// created internally by WinUI, so its default light title/frame attributes would otherwise
/// leave a light border and shadow ring around dark ComboBox popups.
/// </summary>
public static class PopupChrome
{
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectShow = 0x8002;
    private const uint WineventOutOfContext = 0x0000;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = WindowsNative.DwmwaUseImmersiveDarkModeBefore20H1;
    private const int DwmwaUseImmersiveDarkMode = WindowsNative.DwmwaUseImmersiveDarkMode;
    private const int DwmwaTransitionsForcedisabled = WindowsNative.DwmwaTransitionsForcedisabled;
    private const int DwmwaWindowCornerPreference = WindowsNative.DwmwaWindowCornerPreference;
    private const int DwmwaBorderColor = WindowsNative.DwmwaBorderColor;
    private const int DwmWindowCornerRound = WindowsNative.DwmWindowCornerRound;
    private const int DwmColorNone = WindowsNative.DwmColorNone;
    private const int GclpHcursor = WindowsNative.GclpHcursor;
    private const int IdcArrow = WindowsNative.IdcArrow;

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject,
        int idChild, uint eventThread, uint eventTime);

    private static readonly WinEventDelegate Callback = OnWinEvent;
    private static IntPtr _hook;

    public static void Install()
    {
        if (_hook != IntPtr.Zero) return;
        try
        {
            _hook = SetWinEventHook(EventObjectCreate, EventObjectShow, IntPtr.Zero, Callback,
                (uint)Environment.ProcessId, 0, WineventOutOfContext);
        }
        catch { }
    }

    private static void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject,
        int idChild, uint eventThread, uint eventTime)
    {
        if (hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
        try
        {
            var name = new StringBuilder(128);
            if (GetClassName(hwnd, name, name.Capacity) == 0) return;
            string className = name.ToString();
            bool popup = className is "Microsoft.UI.Content.DesktopPopupSiteBridge"
                or "Microsoft.UI.Content.PopupWindowSiteBridge";
            bool child = className == "Microsoft.UI.Content.DesktopChildSiteBridge";
            if (!popup && !child) return;
            if (popup) Apply(hwnd);
            ApplyArrowCursor(hwnd);
        }
        catch { }
    }

    private static void Apply(IntPtr hwnd)
    {
        bool dark;
        try { dark = ThemeService.Resolve(AppServices.Settings.Current.Theme) == ElementTheme.Dark; }
        catch { dark = ThemeService.IsSystemDark(); }
        int value = dark ? 1 : 0;
        TryDwmSet(hwnd, DwmwaUseImmersiveDarkMode, value);
        TryDwmSet(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, value);
        TryDwmSet(hwnd, DwmwaTransitionsForcedisabled, 1);
        TryDwmSet(hwnd, DwmwaWindowCornerPreference, DwmWindowCornerRound);
        TryDwmSet(hwnd, DwmwaBorderColor, DwmColorNone);
        try
        {
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                WindowsNative.SwpFlagsNoActivate);
        }
        catch { }
    }

    private static void ApplyArrowCursor(IntPtr hwnd)
    {
        // WinUI windowed popups register a window class with no cursor. Until the input
        // site becomes ready Windows then shows the cursor left over from the main window
        // border (wait or horizontal resize). Giving the popup and its content child class
        // the arrow cursor removes the transient spinner/resize cursor on ComboBox and flyouts.
        try
        {
            IntPtr arrow = LoadCursorW(IntPtr.Zero, new IntPtr(IdcArrow));
            if (arrow != IntPtr.Zero)
            {
                SetClassLongPtrW(hwnd, GclpHcursor, arrow);
                SetCursor(arrow);
            }
        }
        catch { }
    }

    private static void TryDwmSet(IntPtr hwnd, int attribute, int value)
    {
        try { DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)); } catch { }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventDelegate callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
    private static extern IntPtr SetClassLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);
}
