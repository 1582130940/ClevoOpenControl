// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace ClevoOpenControl.Controls;

public interface IDialogResult
{
    bool? DialogResult { get; set; }
}

/// <summary>
/// Shared WinUI 3 window plumbing: custom title-bar hosts, sizing and minimum-size constraints,
/// dialogs, monitors, system menu and Mica backdrop. Keeps window lifetime out of page code.
/// </summary>
public static class WindowHelper
{
    private const int GwlExStyle = -20;
    private const int GwlHwndParent = -8;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcRButtonUp = 0x00A5;
    private const int WmSysCommand = 0x0112;
    private const int HtCaption = 2;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;
    private const uint MonitorDefaultToNearest = 2;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmLeftAlign = 0x0000;
    private const uint TpmTopAlign = 0x0000;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    private sealed record MinSize(double Width, double Height);

    private static readonly List<WeakReference<Window>> AllWindows = new();
    private static readonly Dictionary<IntPtr, MinSize> MinSizes = new();
    private static readonly Dictionary<IntPtr, SubclassProc> Subclasses = new();
    private static readonly Dictionary<XamlRoot, WeakReference<Window>> RootMap = new();

    public static IntPtr GetHwnd(Window window)
    {
        try { return WindowNative.GetWindowHandle(window); }
        catch { return IntPtr.Zero; }
    }

    public static double GetScale(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return 1.0;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    public static void Configure(Window window, double width, double height,
        double minWidth = 0, double minHeight = 0, bool resizable = true,
        bool showInTaskbar = true, bool showMinimize = false, bool center = true,
        bool backdrop = true, bool border = true)
    {
        Track(window);
        var appWindow = window.AppWindow;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(border && resizable, false);
            presenter.IsResizable = resizable;
            presenter.IsMaximizable = resizable;
            presenter.IsMinimizable = resizable && showMinimize;
        }

        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero)
        {
            try { int corner = 2; DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int)); } catch { }
            int style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt32();
            if (!showInTaskbar)
            {
                style = (style & ~WsExAppWindow) | WsExToolWindow;
                SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
            }
            if (minWidth > 0 || minHeight > 0)
            {
                MinSizes[hwnd] = new MinSize(minWidth, minHeight);
                if (!Subclasses.ContainsKey(hwnd))
                {
                    SubclassProc proc = SubclassWndProc;
                    Subclasses[hwnd] = proc;
                    SetWindowSubclass(hwnd, proc, 1, IntPtr.Zero);
                }
            }
        }

        double scale = GetScale(window);
        appWindow.Resize(new SizeInt32(
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale))));
        if (center) CenterOnScreen(window, null, width, height);
        if (backdrop) TryEnableMica(window);
    }

    public static void TryEnableMica(Window window)
    {
        try
        {
            if (!MicaController.IsSupported()) return;
            window.SystemBackdrop = new MicaBackdrop();
            if (window.Content is Grid grid) grid.Background = null;
        }
        catch { }
    }

    private static void Track(Window window)
    {
        bool found = false;
        for (int i = AllWindows.Count - 1; i >= 0; i--)
        {
            if (!AllWindows[i].TryGetTarget(out var existing)) { AllWindows.RemoveAt(i); continue; }
            if (ReferenceEquals(existing, window)) found = true;
        }
        if (!found) AllWindows.Add(new WeakReference<Window>(window));
        window.Closed += OnWindowClosed;
        if (window.Content is FrameworkElement root)
        {
            void Remember(object? sender, RoutedEventArgs e)
            {
                root.Loaded -= Remember;
                if (root.XamlRoot is { } xamlRoot) RootMap[xamlRoot] = new WeakReference<Window>(window);
            }
            if (root.IsLoaded && root.XamlRoot is { } ready) RootMap[ready] = new WeakReference<Window>(window);
            else root.Loaded += Remember;
        }
    }

    private static void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (sender is not Window window) return;
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero)
        {
            if (Subclasses.Remove(hwnd, out var proc)) RemoveWindowSubclass(hwnd, proc, 1);
            MinSizes.Remove(hwnd);
        }
        if (window.Content is FrameworkElement root && root.XamlRoot is { } xamlRoot) RootMap.Remove(xamlRoot);
        for (int i = AllWindows.Count - 1; i >= 0; i--)
        {
            if (!AllWindows[i].TryGetTarget(out var existing) || ReferenceEquals(existing, window))
                AllWindows.RemoveAt(i);
        }
    }

    public static Window? FindWindow(FrameworkElement element)
    {
        var root = element.XamlRoot;
        if (root is not null && RootMap.TryGetValue(root, out var weak) && weak.TryGetTarget(out var found))
            return found;
        for (int i = AllWindows.Count - 1; i >= 0; i--)
        {
            if (!AllWindows[i].TryGetTarget(out var window)) { AllWindows.RemoveAt(i); continue; }
            if (root is not null && window.Content is FrameworkElement content && content.XamlRoot == root)
                return window;
        }
        return null;
    }

    public static IEnumerable<Window> OpenWindows()
    {
        for (int i = AllWindows.Count - 1; i >= 0; i--)
        {
            if (!AllWindows[i].TryGetTarget(out var window)) { AllWindows.RemoveAt(i); continue; }
            yield return window;
        }
    }

    public static Rect GetWorkArea(Window? window)
    {
        IntPtr hwnd = window is null ? IntPtr.Zero : GetHwnd(window);
        IntPtr monitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MonitorDefaultToNearest) : MonitorFromPoint(new POINT(), MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            double scale = window is not null ? GetScale(window) : 1.0;
            return new Rect(info.rcWork.Left / scale, info.rcWork.Top / scale,
                (info.rcWork.Right - info.rcWork.Left) / scale, (info.rcWork.Bottom - info.rcWork.Top) / scale);
        }
        return new Rect(0, 0, 1280, 800);
    }

    public static void CenterOnScreen(Window window, Window? owner = null, double? width = null, double? height = null)
    {
        double scale = GetScale(window);
        var appWindow = window.AppWindow;
        var area = owner is not null && owner.Visible ? GetWorkArea(owner) : GetWorkArea(window);
        double w = width ?? appWindow.Size.Width / scale;
        double h = height ?? appWindow.Size.Height / scale;
        double x = area.X + Math.Max(0, (area.Width - w) / 2);
        double y = area.Y + Math.Max(0, (area.Height - h) / 2);
        appWindow.Move(new PointInt32((int)Math.Round(x * scale), (int)Math.Round(y * scale)));
    }

    public static void CenterOnOwner(Window window, Window? owner)
    {
        if (owner is null || !owner.Visible) { CenterOnScreen(window); return; }
        double scale = GetScale(window);
        var area = GetWorkArea(owner);
        var ownerSize = owner.AppWindow.Size;
        double ownerScale = GetScale(owner);
        double ow = ownerSize.Width / ownerScale, oh = ownerSize.Height / ownerScale;
        var ownerPos = owner.AppWindow.Position;
        double ox = ownerPos.X / ownerScale, oy = ownerPos.Y / ownerScale;
        double w = window.AppWindow.Size.Width / scale, h = window.AppWindow.Size.Height / scale;
        double x = ox + (ow - w) / 2;
        double y = oy + (oh - h) / 2;
        x = Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - w));
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - h));
        window.AppWindow.Move(new PointInt32((int)Math.Round(x * scale), (int)Math.Round(y * scale)));
    }

    public static void SetMinSize(Window window, double width, double height)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero) MinSizes[hwnd] = new MinSize(width, height);
    }

    public static void Resize(Window window, double width, double height)
    {
        double scale = GetScale(window);
        window.AppWindow.Resize(new SizeInt32(
            Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale))));
    }

    public static Size GetSize(Window window)
    {
        double scale = GetScale(window);
        var size = window.AppWindow.Size;
        return new Size(size.Width / scale, size.Height / scale);
    }

    public static void SetPosition(Window window, double x, double y)
    {
        double scale = GetScale(window);
        window.AppWindow.Move(new PointInt32((int)Math.Round(x * scale), (int)Math.Round(y * scale)));
    }

    public static bool IsMaximized(Window window) =>
        window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };

    public static bool IsMinimized(Window window) =>
        window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    public static void Minimize(Window window)
    {
        if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
    }

    public static void ToggleMaximize(Window window)
    {
        if (window.AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
        else if (presenter.IsMaximizable) presenter.Maximize();
    }

    public static void SetMaximized(Window window, bool maximized)
    {
        if (window.AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (maximized) presenter.Maximize();
        else presenter.Restore();
    }

    public static void Show(Window window)
    {
        if (window.Visible) window.Activate();
        else
        {
            try { window.AppWindow.Show(); } catch { }
            window.Activate();
        }
    }

    public static void Hide(Window window)
    {
        try { window.AppWindow.Hide(); } catch { }
    }

    public static void DragMove(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
    }

    public static void ShowSystemMenu(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        GetCursorPos(out var pt);
        ShowSystemMenuAt(hwnd, pt.X, pt.Y);
    }

    public static void ShowSystemMenuAt(Window window, int screenX, int screenY)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        ShowSystemMenuAt(hwnd, screenX, screenY);
    }

    private static void ShowSystemMenuAt(IntPtr hwnd, int x, int y)
    {
        IntPtr menu = GetSystemMenu(hwnd, false);
        if (menu == IntPtr.Zero) return;
        SetForegroundWindow(hwnd);
        uint command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmLeftAlign | TpmTopAlign, x, y, hwnd, IntPtr.Zero);
        if (command != 0) PostMessage(hwnd, WmSysCommand, new IntPtr((int)command), IntPtr.Zero);
    }

    public static void SetOwner(Window dialog, Window? owner)
    {
        if (owner is null) return;
        IntPtr dialogHwnd = GetHwnd(dialog), ownerHwnd = GetHwnd(owner);
        if (dialogHwnd != IntPtr.Zero && ownerHwnd != IntPtr.Zero)
            SetWindowLongPtr(dialogHwnd, GwlHwndParent, ownerHwnd);
    }

    public static async Task<bool?> ShowDialogAsync(Window dialog, Window? owner)
    {
        var tcs = new TaskCompletionSource<bool?>();
        IntPtr ownerHwnd = owner is not null && owner.Visible ? GetHwnd(owner) : IntPtr.Zero;
        if (owner is not null && owner.Visible)
        {
            SetOwner(dialog, owner);
            CenterOnOwner(dialog, owner);
        }
        if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, false);
        void OnClosed(object sender, WindowEventArgs args)
        {
            dialog.Closed -= OnClosed;
            if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, true);
            tcs.TrySetResult((dialog as IDialogResult)?.DialogResult);
        }
        dialog.Closed += OnClosed;
        Show(dialog);
        return await tcs.Task;
    }

    public static void ShowForOwner(Window dialog, Window? owner)
    {
        if (owner is not null && owner.Visible)
        {
            SetOwner(dialog, owner);
            CenterOnOwner(dialog, owner);
        }
        Show(dialog);
    }

    public static void ApplyTheme(Window window, ElementTheme theme)
    {
        if (window.Content is FrameworkElement root) root.RequestedTheme = theme;
    }

    private static IntPtr SubclassWndProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (uMsg == WmGetMinMaxInfo && MinSizes.TryGetValue(hWnd, out var min))
        {
            var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            double scale = GetDpiForWindow(hWnd) / 96.0;
            if (min.Width > 0)
                info.ptMinTrackSize.X = Math.Max(info.ptMinTrackSize.X, (int)Math.Ceiling(min.Width * scale));
            if (min.Height > 0)
                info.ptMinTrackSize.Y = Math.Max(info.ptMinTrackSize.Y, (int)Math.Ceiling(min.Height * scale));
            Marshal.StructureToPtr(info, lParam, false);
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetSystemMenu(IntPtr hwnd, bool revert);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr reserved);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
