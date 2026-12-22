// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using Rectangle = System.Drawing.Rectangle;

namespace ClevoOpenControl.Controls;

/// <summary>Fits ordinary dialogs to their monitor and keeps asynchronous content centered.</summary>
public static class DialogPlacement
{
    private const double WorkAreaInset = 20;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int WmMoving = 0x0216;
    private const int WmSizing = 0x0214;
    private const int WmExitSizeMove = 0x0232;

    public static void Prepare(Window dialog, Window? owner = null)
    {
        if (owner is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        dialog.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var dialog = (Window)sender;
        dialog.Loaded -= OnLoaded;
        if (PresentationSource.FromVisual(dialog) is not HwndSource source) return;

        var minimum = new Size(dialog.MinWidth, dialog.MinHeight);
        var maximum = new Size(dialog.MaxWidth, dialog.MaxHeight);
        bool pending = false, userPlaced = false;
        HwndSourceHook hook = TrackMove;
        source.AddHook(hook);
        dialog.Closed += (_, _) =>
        {
            if (!source.IsDisposed) source.RemoveHook(hook);
        };
        dialog.SizeChanged += (_, _) => QueuePlacement();
        dialog.DpiChanged += (_, _) => QueuePlacement();
        QueuePlacement();

        // SizeToContent may still be updating the HWND during SizeChanged. Measure once
        // after layout, including any follow-up resize caused by the work area limit.
        void QueuePlacement()
        {
            if (pending) return;
            pending = true;
            dialog.Dispatcher.InvokeAsync(() =>
            {
                pending = false;
                if (!source.IsDisposed && dialog.IsVisible && dialog.WindowState == WindowState.Normal)
                    Place(dialog, source.Handle, minimum, maximum, userPlaced);
            }, DispatcherPriority.Loaded);
        }

        IntPtr TrackMove(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // A manual move/resize wins over subsequent refreshes; a DPI change alone does not.
            if (msg is WmMoving or WmSizing) userPlaced = true;
            if (msg == WmExitSizeMove && userPlaced) QueuePlacement();
            return IntPtr.Zero;
        }
    }

    private static void Place(Window dialog, IntPtr hwnd, Size minimum, Size maximum, bool userPlaced)
    {
        var owner = !userPlaced && dialog.Owner is { IsVisible: true, WindowState: not WindowState.Minimized } visible
            ? visible : null;
        IntPtr anchor = owner is null ? hwnd : new WindowInteropHelper(owner).Handle;
        IntPtr monitor = MonitorFromWindow(anchor, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
        var work = info.rcWork.Bounds;
        if (work.Width <= 0 || work.Height <= 0) return;

        // Only WPF layout constraints are in DIPs. Keep the virtual desktop origin,
        // owner, measured outer window and SetWindowPos in the same pixel coordinates.
        var limit = WorkAreaLimit(work, VisualTreeHelper.GetDpi(owner ?? dialog), maximum);
        dialog.MinWidth = Math.Min(minimum.Width, limit.Width);
        dialog.MinHeight = Math.Min(minimum.Height, limit.Height);
        if (dialog.SizeToContent != SizeToContent.Manual)
        {
            dialog.MaxWidth = limit.Width;
            dialog.MaxHeight = limit.Height;
        }
        else if (!userPlaced)
        {
            // Fit the initial size without capping a resizable window's maximize bounds.
            if (dialog.Width > limit.Width) dialog.Width = limit.Width;
            if (dialog.Height > limit.Height) dialog.Height = limit.Height;
        }

        if (userPlaced || !GetWindowRect(hwnd, out var rect)) return;
        var bounds = rect.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        Rectangle? ownerBounds = owner is not null && GetWindowRect(anchor, out var parent) ? parent.Bounds : null;
        var (x, y) = Center(work, ownerBounds, bounds);
        if (x != bounds.Left || y != bounds.Top)
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    internal static Size WorkAreaLimit(Rectangle work, DpiScale dpi, Size maximum) => new(
        Math.Min(maximum.Width, Math.Max(1, Math.Floor(work.Width / dpi.DpiScaleX) - 2 * WorkAreaInset)),
        Math.Min(maximum.Height, Math.Max(1, Math.Floor(work.Height / dpi.DpiScaleY) - 2 * WorkAreaInset)));

    internal static (int X, int Y) Center(Rectangle work, Rectangle? owner, Rectangle dialog)
    {
        var anchor = owner is { Width: > 0, Height: > 0 } parent && parent.IntersectsWith(work) ? parent : work;
        int x = anchor.Left + (anchor.Width - dialog.Width) / 2;
        int y = anchor.Top + (anchor.Height - dialog.Height) / 2;
        return (Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - dialog.Width)),
                Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - dialog.Height)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
