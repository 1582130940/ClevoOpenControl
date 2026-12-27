// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

public interface IDialogResult
{
    bool? DialogResult { get; set; }
}

/// <summary>
/// Shared WinUI 3 window plumbing: TitleBar control integration, sizing and minimum-size
/// constraints, dialogs, monitors and Mica backdrop. Keeps window lifetime out of page code.
/// </summary>
public static class WindowHelper
{
    private const int GwlStyle = WindowsNative.GwlStyle;
    private const int GwlExStyle = WindowsNative.GwlExStyle;
    private const int GwlHwndParent = -8;
    private const int WsSysMenu = WindowsNative.WsSysMenu;
    private const int WsMaximizeBox = WindowsNative.WsMaximizeBox;
    private const int WsMinimizeBox = WindowsNative.WsMinimizeBox;
    private const int WsCaption = WindowsNative.WsCaption;
    private const int WsThickFrame = WindowsNative.WsThickFrame;
    private const int WsBorder = WindowsNative.WsBorder;
    private const int WsPopup = WindowsNative.WsPopup;
    private const int WsExLayered = WindowsNative.WsExLayered;
    private const uint LwaAlpha = WindowsNative.LwaAlpha;
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint WmActivate = 0x0006;
    private const uint WmSize = 0x0005;
    private const int WaInactive = 0;
    private const uint WmNcMouseMove = 0x00A0;
    private const int SizeRestored = 0;
    private const int SizeMinimized = 1;
    private const int SizeMaximized = 2;
    private const int HtNowhere = 0;
    private const uint SwpNoMove = WindowsNative.SwpNoMove;
    private const uint SwpNoSize = WindowsNative.SwpNoSize;
    private const uint SwpNoZOrder = WindowsNative.SwpNoZOrder;
    private const uint SwpNoActivate = WindowsNative.SwpNoActivate;
    private const uint SwpFramechanged = WindowsNative.SwpFramechanged;
    private const int SwRestore = 9;
    private const int WsExToolWindow = WindowsNative.WsExToolWindow;
    private const int WsExAppWindow = WindowsNative.WsExAppWindow;
    private const uint MonitorDefaultToNearest = WindowsNative.MonitorDefaultToNearest;
    private const int DwmwaNcRenderingPolicy = WindowsNative.DwmwaNcRenderingPolicy;
    private const int DwmwaTransitionsForcedisabled = WindowsNative.DwmwaTransitionsForcedisabled;
    private const int DwmwaCloak = WindowsNative.DwmwaCloak;
    private const int DwmwaUseImmersiveDarkMode = WindowsNative.DwmwaUseImmersiveDarkMode;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = WindowsNative.DwmwaUseImmersiveDarkModeBefore20H1;
    private const int DwmwaWindowCornerPreference = WindowsNative.DwmwaWindowCornerPreference;
    private const int DwmwaBorderColor = WindowsNative.DwmwaBorderColor;
    private const int DwmNcRenderingDisabled = WindowsNative.DwmNcRenderingDisabled;
    private const int DwmNcRenderingEnabled = WindowsNative.DwmNcRenderingEnabled;
    private const int DwmWindowCornerRound = WindowsNative.DwmWindowCornerRound;
    private const int DwmWindowCornerDoNotRound = WindowsNative.DwmWindowCornerDoNotRound;
    private const int DwmColorNone = WindowsNative.DwmColorNone;
    private const double BorderlessRadiusDip = 8;
    private const int FirstFrameCloakTimeoutMs = 500;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, IntPtr dwRefData);

    private sealed record MinSize(double Width, double Height);

    private static readonly List<WeakReference<Window>> AllWindows = new();
    private static readonly Dictionary<IntPtr, MinSize> MinSizes = new();
    private static readonly Dictionary<IntPtr, SubclassProc> Subclasses = new();
    private static readonly Dictionary<IntPtr, IntPtr> OwnerHwnds = new();
    private static readonly HashSet<IntPtr> BorderlessHwnds = new();
    private static readonly HashSet<IntPtr> CloakedHwnds = new();
    private static readonly HashSet<IntPtr> LayeredHwnds = new();
    private static readonly HashSet<IntPtr> MinimizedHwnds = new();
    private static readonly Dictionary<XamlRoot, WeakReference<Window>> RootMap = new();
    private static readonly Dictionary<Window, XamlRoot> WindowRoots = new();
    private static readonly Dictionary<Window, IntPtr> WindowHandles = new();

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
        bool backdrop = true, bool border = true, TitleBar? titleBar = null,
        bool layered = false)
    {
        Track(window);
        var appWindow = window.AppWindow;
        bool customTitleBar = border && titleBar is not null;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            // Custom-titlebar windows keep the presenter's system title bar so the native
            // caption buttons stay available; the DWM border color is set per theme below
            // to remove the stale black frame after a light-theme switch.
            if (!customTitleBar) presenter.SetBorderAndTitleBar(border, false);
            presenter.IsResizable = resizable;
            presenter.IsMaximizable = resizable;
            presenter.IsMinimizable = resizable && showMinimize;
        }
        if (customTitleBar)
        {
            // Official WinUI 3 full title-bar customization: keep the system caption
            // buttons (snap layouts, active/inactive states, accessibility) and let the
            // TitleBar control manage drag and pass-through regions.
            try
            {
                window.ExtendsContentIntoTitleBar = true;
                window.SetTitleBar(titleBar);
                if (AppWindowTitleBar.IsCustomizationSupported())
                {
                    appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                    appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
                }
                ApplyTitleBarTheme(window, ThemeService.Resolve(AppServices.Settings.Current.Theme));
            }
            catch { }
        }
        // A borderless window must keep the full client height. Setting
        // ExtendsContentIntoTitleBar on a titlebar-less window leaves a 1px strip that
        // shows the Window's default white/black background above the content.
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath)) appWindow.SetIcon(iconPath);
        }
        catch { }

        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero) WindowHandles[window] = hwnd;
        if (hwnd != IntPtr.Zero)
        {
            if (!border)
            {
                BorderlessHwnds.Add(hwnd);
                if (layered) LayeredHwnds.Add(hwnd); else LayeredHwnds.Remove(hwnd);
                ApplyBorderlessFrame(hwnd, layered);
                ApplyDwmChrome(hwnd, false);
            }
            else
            {
                ApplyDwmChrome(hwnd, true);
                // System caption buttons follow the window style bits even when the WinUI
                // TitleBar control replaces the title bar. Keep a system menu for right-click
                // and disable Minimize/Maximize exactly when the presenter does.
                int windowStyle = GetWindowLongPtr(hwnd, GwlStyle).ToInt32();
                windowStyle |= WsSysMenu;
                if (resizable) windowStyle |= WsMaximizeBox; else windowStyle &= ~WsMaximizeBox;
                if (resizable && showMinimize) windowStyle |= WsMinimizeBox; else windowStyle &= ~WsMinimizeBox;
                SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(windowStyle));
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFramechanged);
                int style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt32();
                if (!showInTaskbar)
                {
                    style = (style & ~WsExAppWindow) | WsExToolWindow;
                    SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFramechanged);
                }
            }
            if (minWidth > 0 || minHeight > 0)
            {
                MinSizes[hwnd] = new MinSize(minWidth, minHeight);
                EnsureSubclass(hwnd);
            }
        }
        try { ThemeService.ApplyToWindow(window); } catch { }
        if (customTitleBar)
        {
            try
            {
                if (AppWindowTitleBar.IsCustomizationSupported())
                {
                    appWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                    appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
                }
            }
            catch { }
            ApplyTitleBarTheme(window, ThemeService.Resolve(AppServices.Settings.Current.Theme));
            AttachTitleBarInsetFix(window, titleBar!);
            window.Activated -= OnCustomTitleBarActivated;
            window.Activated += OnCustomTitleBarActivated;
            if (hwnd != IntPtr.Zero) EnsureSubclass(hwnd);
        }

        double scale = GetScale(window);
        int pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        int pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        if (!border && hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, pixelWidth, pixelHeight,
                SwpNoMove | SwpNoZOrder | SwpNoActivate);
            ApplyBorderlessRegion(hwnd);
        }
        else
        {
            appWindow.Resize(new SizeInt32(pixelWidth, pixelHeight));
        }
        if (center) CenterOnScreen(window, null, width, height);
        if (backdrop) TryEnableMica(window);
        // Re-assert after the presenter/style changes and Mica setup so the transitions
        // policy cannot be dropped by the frame recreation triggered above.
        if (hwnd != IntPtr.Zero) ApplyDwmChrome(hwnd, border);
    }

    /// <summary>
    /// Makes a helper window a real borderless popup. Keeping WS_THICKFRAME/WS_CAPTION
    /// lets DWM paint a frame and cast a shadow, which appears as a black line above the
    /// tray menu. A WS_POPUP with DWM-native rounded corners has no frame; layered OSD
    /// windows keep WS_EX_LAYERED for whole-window opacity and use a region fallback.
    /// </summary>
    private static void ApplyBorderlessFrame(IntPtr hwnd, bool layered)
    {
        try
        {
            int style = GetWindowLongPtr(hwnd, GwlStyle).ToInt32();
            style &= ~(WsCaption | WsThickFrame | WsBorder | WsMinimizeBox | WsMaximizeBox | WsSysMenu);
            style |= WsPopup;
            SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style));

            int exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt32();
            exStyle = (exStyle & ~WsExAppWindow) | WsExToolWindow;
            if (layered) exStyle |= WsExLayered; else exStyle &= ~WsExLayered;
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(exStyle));
            if (layered) SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFramechanged);
        }
        catch { }
    }

    private static void ApplyDwmChrome(IntPtr hwnd, bool border)
    {
        // WinUI's default window entrance transition is driven by DWM. The app paints
        // its own layout synchronously before showing, so system transitions only add
        // a visible pop/jank on the first frame.
        TryDwmSet(hwnd, DwmwaTransitionsForcedisabled, 1);
        try
        {
            int dark = ThemeService.Resolve(AppServices.Settings.Current.Theme) == ElementTheme.Dark ? 1 : 0;
            if (!TryDwmSet(hwnd, DwmwaUseImmersiveDarkMode, dark))
                TryDwmSet(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, dark);
        }
        catch { }
        if (border)
        {
            // DWMWA_COLOR_NONE leaves a black 1px line on this Windows build after a
            // theme change; an explicit theme-matched border keeps the rounded frame
            // subtle and readable in both light and dark modes.
            bool darkBorder;
            try { darkBorder = ThemeService.Resolve(AppServices.Settings.Current.Theme) == ElementTheme.Dark; }
            catch { darkBorder = true; }
            TryDwmSet(hwnd, DwmwaBorderColor, darkBorder ? 0x003A3A3A : 0x00E5E5E5);
            if (SupportsDwmRoundedCorners())
                TryDwmSet(hwnd, DwmwaWindowCornerPreference, DwmWindowCornerRound);
            return;
        }

        bool layered = LayeredHwnds.Contains(hwnd);
        if (!layered && SupportsDwmRoundedCorners())
        {
            // Windows 11: DWM rounds the opaque popup surface itself. Keep non-client
            // rendering enabled and never combine this with SetWindowRgn.
            TryDwmSet(hwnd, DwmwaNcRenderingPolicy, DwmNcRenderingEnabled);
            TryDwmSet(hwnd, DwmwaWindowCornerPreference, DwmWindowCornerRound);
            TryDwmSet(hwnd, DwmwaBorderColor, DwmColorNone);
            return;
        }

        // Windows 10 fallback and globally-alpha-layered OSD windows cannot use DWM
        // rounded corners, so disable DWM non-client rendering and clip with a region.
        TryDwmSet(hwnd, DwmwaNcRenderingPolicy, DwmNcRenderingDisabled);
        TryDwmSet(hwnd, DwmwaWindowCornerPreference, DwmWindowCornerDoNotRound);
        TryDwmSet(hwnd, DwmwaBorderColor, DwmColorNone);
        ApplyBorderlessRegion(hwnd);
    }

    /// <summary>
    /// WinUI's TitleBar template applies AppWindowTitleBar.RightInset (physical pixels) as
    /// a DIP column width. At non-100% scaling that leaves an oversized gap between the
    /// right header and the system caption buttons. Keep the template's right padding column
    /// aligned with the real caption-button inset in DIPs.
    /// </summary>
    private static void AttachTitleBarInsetFix(Window window, TitleBar titleBar)
    {
        void Apply()
        {
            if (!IsWindowAlive(window)) return;
            try
            {
                if (FindTitleBarLayout(titleBar) is not Grid layout || layout.ColumnDefinitions.Count == 0) return;
                if (!AppWindowTitleBar.IsCustomizationSupported()) return;
                int rightInset = window.AppWindow.TitleBar.RightInset;
                if (rightInset <= 0) return;
                double scale = GetScale(window);
                if (scale <= 0) scale = 1.0;
                double dip = Math.Max(0, rightInset / scale);
                var column = layout.ColumnDefinitions[layout.ColumnDefinitions.Count - 1];
                if (column.Width.IsAbsolute && Math.Abs(column.Width.Value - dip) < 0.25) return;
                column.Width = new GridLength(dip);
            }
            catch { }
        }
        titleBar.Loaded += (_, _) => Apply();
        titleBar.LayoutUpdated += (_, _) => Apply();
        Apply();
    }

    private static Grid? FindTitleBarLayout(DependencyObject root)
    {
        if (root is Grid grid && grid.Name == "PART_LayoutRoot") return grid;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            if (FindTitleBarLayout(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private static bool SupportsDwmRoundedCorners() => Environment.OSVersion.Version.Build >= 22000;

    private static bool UsesRegionFallback(IntPtr hwnd) =>
        !SupportsDwmRoundedCorners() || LayeredHwnds.Contains(hwnd);

    private static void ApplyBorderlessRegion(IntPtr hwnd)
    {
        try
        {
            if (!UsesRegionFallback(hwnd) || hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
            int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return;
            double scale = GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0) scale = 1.0;
            int radius = Math.Max(1, (int)Math.Round(BorderlessRadiusDip * scale));
            IntPtr region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
            if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
        }
        catch { }
    }

    /// <summary>Re-applies the rounded region of a borderless window after a size or DPI change.</summary>
    public static void ApplyBorderlessRegion(Window window)
    {
        if (!IsWindowAlive(window)) return;
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero && BorderlessHwnds.Contains(hwnd)) ApplyBorderlessRegion(hwnd);
    }

    private static void EnsureSubclass(IntPtr hwnd)
    {
        if (Subclasses.ContainsKey(hwnd)) return;
        SubclassProc proc = SubclassWndProc;
        Subclasses[hwnd] = proc;
        SetWindowSubclass(hwnd, proc, 1, IntPtr.Zero);
    }

    /// <summary>Re-applies the borderless DWM chrome after a popup has been shown.</summary>
    public static void ApplyBorderlessChrome(Window window)
    {
        if (!IsWindowAlive(window)) return;
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero) ApplyDwmChrome(hwnd, false);
    }

    private static bool TryDwmSet(IntPtr hwnd, int attribute, int value)
    {
        try { return DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) == 0; }
        catch { return false; }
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
            UiFontService.EnsureInstalled();
            void Remember(object? sender, RoutedEventArgs e)
            {
                root.Loaded -= Remember;
                if (root.XamlRoot is { } xamlRoot)
                {
                    RootMap[xamlRoot] = new WeakReference<Window>(window);
                    WindowRoots[window] = xamlRoot;
                }
            }
            void ApplyFont(object? sender, RoutedEventArgs e)
            {
                root.Loaded -= ApplyFont;
                UiFontService.ApplyToTree(root);
            }
            if (root.IsLoaded && root.XamlRoot is { } ready)
            {
                RootMap[ready] = new WeakReference<Window>(window);
                WindowRoots[window] = ready;
            }
            else root.Loaded += Remember;
            if (root.IsLoaded) UiFontService.ApplyToTree(root);
            else root.Loaded += ApplyFont;
        }
    }

    private static void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (sender is not Window window) return;
        IntPtr hwnd = GetHwnd(window);
        if (WindowHandles.Remove(window, out var savedHwnd) && hwnd == IntPtr.Zero) hwnd = savedHwnd;
        if (hwnd != IntPtr.Zero)
        {
            if (Subclasses.Remove(hwnd, out var proc)) RemoveWindowSubclass(hwnd, proc, 1);
            MinSizes.Remove(hwnd);
            OwnerHwnds.Remove(hwnd);
            BorderlessHwnds.Remove(hwnd);
            Uncloak(hwnd);
            LayeredHwnds.Remove(hwnd);
            MinimizedHwnds.Remove(hwnd);
        }
        window.Activated -= OnCustomTitleBarActivated;
        if (WindowRoots.Remove(window, out var savedRoot)) RootMap.Remove(savedRoot);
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
            double scale = GetMonitorScale(monitor, window is not null ? GetScale(window) : 1.0);
            return new Rect(info.rcWork.Left / scale, info.rcWork.Top / scale,
                (info.rcWork.Right - info.rcWork.Left) / scale, (info.rcWork.Bottom - info.rcWork.Top) / scale);
        }
        return new Rect(0, 0, 1280, 800);
    }

    public static void CenterOnScreen(Window window, Window? owner = null, double? width = null, double? height = null)
    {
        if (!IsWindowAlive(window)) return;
        try
        {
            IntPtr hwnd = GetHwnd(window);
            IntPtr anchorHwnd = owner is not null && IsShown(owner) ? GetHwnd(owner) : hwnd;
            IntPtr monitor = anchorHwnd != IntPtr.Zero
                ? MonitorFromWindow(anchorHwnd, MonitorDefaultToNearest)
                : MonitorFromPoint(new POINT(), MonitorDefaultToNearest);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                // Compute placement in physical pixels using the target monitor's DPI so
                // centering across monitors with different scales never shifts the window.
                double targetScale = GetMonitorScale(monitor, GetScale(window));
                int pixelW = width is double w
                    ? Math.Max(1, (int)Math.Round(w * targetScale))
                    : hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var wr)
                        ? Math.Max(1, wr.Right - wr.Left)
                        : Math.Max(1, window.AppWindow.Size.Width);
                int pixelH = height is double h
                    ? Math.Max(1, (int)Math.Round(h * targetScale))
                    : hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var hr)
                        ? Math.Max(1, hr.Bottom - hr.Top)
                        : Math.Max(1, window.AppWindow.Size.Height);
                int workW = Math.Max(1, info.rcWork.Right - info.rcWork.Left);
                int workH = Math.Max(1, info.rcWork.Bottom - info.rcWork.Top);
                int px = info.rcWork.Left + Math.Max(0, (workW - pixelW) / 2);
                int py = info.rcWork.Top + Math.Max(0, (workH - pixelH) / 2);
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                else
                    window.AppWindow.Move(new PointInt32(px, py));
                return;
            }
            double scale = GetScale(window);
            var area = GetWorkArea(window);
            double dw = width ?? window.AppWindow.Size.Width / scale;
            double dh = height ?? window.AppWindow.Size.Height / scale;
            int fx = (int)Math.Round((area.X + Math.Max(0, (area.Width - dw) / 2)) * scale);
            int fy = (int)Math.Round((area.Y + Math.Max(0, (area.Height - dh) / 2)) * scale);
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, IntPtr.Zero, fx, fy, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            else
                window.AppWindow.Move(new PointInt32(fx, fy));
        }
        catch { }
    }

    public static void CenterOnOwner(Window window, Window? owner)
    {
        if (owner is null || !IsShown(owner) || IsMinimized(owner)) { CenterOnScreen(window); return; }
        IntPtr ownerHwnd = GetHwnd(owner);
        if (ownerHwnd == IntPtr.Zero) { CenterOnScreen(window); return; }
        CenterOnOwnerHwnd(window, ownerHwnd);
    }

    private static void CenterOnOwnerHwnd(Window window, IntPtr ownerHwnd)
    {
        if (!IsWindowAlive(window)) return;
        if (ownerHwnd == IntPtr.Zero || !GetWindowRect(ownerHwnd, out var ownerRect))
        {
            CenterOnScreen(window);
            return;
        }
        IntPtr monitor = MonitorFromWindow(ownerHwnd, MonitorDefaultToNearest);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            CenterOnScreen(window);
            return;
        }
        // Work entirely in physical pixels so monitors with different DPI scales do not
        // shift dialogs away from the owner window.
        IntPtr dialogHwnd = GetHwnd(window);
        if (dialogHwnd == IntPtr.Zero) return;
        int width, height;
        if (GetWindowRect(dialogHwnd, out var dialogRect))
        {
            width = Math.Max(1, dialogRect.Right - dialogRect.Left);
            height = Math.Max(1, dialogRect.Bottom - dialogRect.Top);
        }
        else
        {
            var size = window.AppWindow.Size;
            width = Math.Max(1, size.Width);
            height = Math.Max(1, size.Height);
        }
        int x = ownerRect.Left + ((ownerRect.Right - ownerRect.Left) - width) / 2;
        int y = ownerRect.Top + ((ownerRect.Bottom - ownerRect.Top) - height) / 2;
        x = Math.Clamp(x, info.rcWork.Left, Math.Max(info.rcWork.Left, info.rcWork.Right - width));
        y = Math.Clamp(y, info.rcWork.Top, Math.Max(info.rcWork.Top, info.rcWork.Bottom - height));
        // Use Win32 directly: AppWindow.Move can be discarded by a pending WinUI show/layout pass.
        SetWindowPos(dialogHwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>
    /// Resizes a non-resizable dialog to the natural height of its root layout, clamped to
    /// the current monitor work area, and keeps it centered on its owner when already visible.
    /// WinUI has no SizeToContent equivalent, so fixed placeholder heights would otherwise
    /// leave large empty cards or clip dynamically populated content.
    /// </summary>
    public static void FitHeightToContent(Window window, FrameworkElement root, double maxHeight = 0, double minHeight = 0,
        ScrollViewer? fitScroll = null)
    {
        if (!IsWindowAlive(window) || root is null) return;
        try
        {
            var size = GetSize(window);
            if (size.Width <= 1) return;
            bool shown = IsShown(window);
            double scale = Math.Max(0.01, GetScale(window));
            IntPtr windowHwnd = GetHwnd(window);
            if (windowHwnd == IntPtr.Zero ||
                !GetWindowRect(windowHwnd, out var windowRect) ||
                !GetClientRect(windowHwnd, out var clientRect)) return;
            int outerWidth = Math.Max(1, windowRect.Right - windowRect.Left);
            int outerHeight = Math.Max(1, windowRect.Bottom - windowRect.Top);
            int clientPxWidth = Math.Max(0, clientRect.Right - clientRect.Left);
            int clientPxHeight = Math.Max(0, clientRect.Bottom - clientRect.Top);
            int frameWidth = Math.Max(0, outerWidth - clientPxWidth);
            int frameHeight = Math.Max(0, outerHeight - clientPxHeight);
            if (root.IsLoaded) root.UpdateLayout();
            // Measure at the exact client width of the configured window. A hidden window can
            // report a stale ActualWidth from WinUI's first layout pass, so prefer the Win32
            // client size; the frame is measured in pixels to avoid a DIP-rounding error.
            double clientWidth = clientPxWidth > 1 ? clientPxWidth / scale : 0;
            double width = shown && root.ActualWidth > 1 ? root.ActualWidth
                : clientWidth > 0 ? clientWidth : Math.Max(1, size.Width - frameWidth / scale);
            if (width <= 1) return;
            double workMax = Math.Max(240, GetWorkArea(window).Height - 24);
            double limit = maxHeight > 0 ? Math.Min(maxHeight, workMax) : workMax;
            int pixelHeight = MeasureFitPixels(root, width, frameHeight, minHeight, limit, scale);
            root.InvalidateMeasure();
            bool changed = pixelHeight != outerHeight;
            if (changed) ResizePixels(window, outerWidth, pixelHeight);
            if (changed) CenterAfterFit(window, outerWidth, pixelHeight, scale);
            if (!root.IsLoaded)
            {
                // Correct any residual DIP/pixel rounding once real layout metrics exist.
                // The window is still cloaked on its first show, so this adjustment is not
                // visible as a resize; it relies purely on measured layout values.
                void OnLoaded(object sender, RoutedEventArgs e)
                {
                    root.Loaded -= OnLoaded;
                    if (!IsWindowAlive(window)) return;
                    ReconcileFit(window, root, minHeight, limit, fitScroll);
                }
                root.Loaded += OnLoaded;
            }
        }
        catch { }
    }

    /// <summary>Exact outer height in pixels for the root's unrestrained desired height.</summary>
    private static int MeasureFitPixels(FrameworkElement root, double width, int frameHeight,
        double minHeight, double maxHeight, double scale)
    {
        root.InvalidateMeasure();
        root.Measure(new Size(width, double.PositiveInfinity));
        double desired = root.DesiredSize.Height;
        root.InvalidateMeasure();
        return DialogGeometry.FitHeightPixels(desired, frameHeight, minHeight, maxHeight, scale);
    }

    /// <summary>
    /// Re-measures the realized layout (including the ScrollViewer viewport/extent when one
    /// owns the dialog content) to land exactly on the content height without fixed slack.
    /// </summary>
    private static void ReconcileFit(Window window, FrameworkElement root, double minHeight,
        double maxHeight, ScrollViewer? fitScroll)
    {
        if (!IsWindowAlive(window)) return;
        try
        {
            double scale = Math.Max(0.01, GetScale(window));
            IntPtr hwnd = GetHwnd(window);
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var windowRect) ||
                !GetClientRect(hwnd, out var clientRect)) return;
            int outerWidth = Math.Max(1, windowRect.Right - windowRect.Left);
            int outerHeight = Math.Max(1, windowRect.Bottom - windowRect.Top);
            int clientPxWidth = Math.Max(0, clientRect.Right - clientRect.Left);
            int clientPxHeight = Math.Max(0, clientRect.Bottom - clientRect.Top);
            int frameHeight = Math.Max(0, outerHeight - clientPxHeight);
            if (clientPxWidth <= 1) return;
            double width = root.ActualWidth > 1 ? root.ActualWidth : clientPxWidth / scale;
            root.UpdateLayout();
            int targetHeight = MeasureFitPixels(root, width, frameHeight, minHeight, maxHeight, scale);
            bool resized = targetHeight != outerHeight;
            if (resized)
            {
                ResizePixels(window, outerWidth, targetHeight);
                outerHeight = targetHeight;
            }
            if (fitScroll is { IsLoaded: true })
            {
                root.UpdateLayout();
                double overflow = fitScroll.ExtentHeight - fitScroll.ViewportHeight;
                double clientHeight = (outerHeight - frameHeight) / scale;
                int adjusted = DialogGeometry.FitHeightPixels(clientHeight + overflow, frameHeight,
                    minHeight, maxHeight, scale);
                if (adjusted != outerHeight)
                {
                    ResizePixels(window, outerWidth, adjusted);
                    outerHeight = adjusted;
                    resized = true;
                }
            }
            if (resized) CenterAfterFit(window, outerWidth, outerHeight, scale);
        }
        catch { }
    }

    private static void CenterAfterFit(Window window, int outerWidthPx, int outerHeightPx, double scale)
    {
        IntPtr hwnd = GetHwnd(window);
        double width = outerWidthPx / scale;
        double height = outerHeightPx / scale;
        if (IsShown(window) && hwnd != IntPtr.Zero &&
            OwnerHwnds.TryGetValue(hwnd, out var ownerHwnd) &&
            ownerHwnd != IntPtr.Zero && IsWindow(ownerHwnd) && IsWindowVisible(ownerHwnd) && !IsIconic(ownerHwnd))
            CenterOnOwnerHwnd(window, ownerHwnd);
        else
            CenterOnScreen(window, null, width, height);
    }

    /// <summary>
    /// Resizes a window to an exact client-area height (no DIP rounding loss) while keeping
    /// its current pixel width, and returns the resulting outer height in DIPs.
    /// </summary>
    public static double ResizeClientHeight(Window window, double clientHeight, double minHeight = 0, double maxHeight = 0)
    {
        if (!IsWindowAlive(window)) return 0;
        try
        {
            double scale = Math.Max(0.01, GetScale(window));
            IntPtr hwnd = GetHwnd(window);
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var windowRect) ||
                !GetClientRect(hwnd, out var clientRect)) return 0;
            int outerWidth = Math.Max(1, windowRect.Right - windowRect.Left);
            int outerHeight = Math.Max(1, windowRect.Bottom - windowRect.Top);
            int frameHeight = Math.Max(0, outerHeight - (clientRect.Bottom - clientRect.Top));
            int targetHeight = DialogGeometry.FitHeightPixels(clientHeight, frameHeight, minHeight, maxHeight, scale);
            if (targetHeight != outerHeight) ResizePixels(window, outerWidth, targetHeight);
            return targetHeight / scale;
        }
        catch { return 0; }
    }

    /// <summary>Fits the window height once its root layout has been realized.</summary>
    public static void FitHeightOnLoaded(Window window, FrameworkElement root, double maxHeight = 0, double minHeight = 0)
    {
        void Apply()
        {
            window.DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsWindowAlive(window)) return;
                FitHeightToContent(window, root, maxHeight, minHeight);
            });
        }
        if (root.IsLoaded)
        {
            Apply();
            return;
        }
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            root.Loaded -= OnLoaded;
            Apply();
        }
        root.Loaded += OnLoaded;
    }

    public static void SetMinSize(Window window, double width, double height)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return;
        MinSizes[hwnd] = new MinSize(width, height);
        EnsureSubclass(hwnd);
    }

    public static void Resize(Window window, double width, double height)
    {
        if (!IsWindowAlive(window)) return;
        try
        {
            double scale = GetScale(window);
            ResizePixels(window, Math.Max(1, (int)Math.Round(width * scale)),
                Math.Max(1, (int)Math.Round(height * scale)));
        }
        catch { }
    }

    private static void ResizePixels(Window window, int pixelWidth, int pixelHeight)
    {
        if (!IsWindowAlive(window)) return;
        try
        {
            IntPtr hwnd = GetHwnd(window);
            if (hwnd != IntPtr.Zero && BorderlessHwnds.Contains(hwnd))
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, pixelWidth, pixelHeight,
                    SwpNoMove | SwpNoZOrder | SwpNoActivate);
                ApplyBorderlessRegion(window);
            }
            else
            {
                window.AppWindow.Resize(new SizeInt32(pixelWidth, pixelHeight));
            }
        }
        catch { }
    }

    public static Size GetSize(Window window)
    {
        try
        {
            double scale = GetScale(window);
            var size = window.AppWindow.Size;
            return new Size(size.Width / scale, size.Height / scale);
        }
        catch { return new Size(0, 0); }
    }

    /// <summary>Outer window rectangle in DIPs, including the non-client frame.</summary>
    public static Rect GetOuterBounds(Window window)
    {
        try
        {
            IntPtr hwnd = GetHwnd(window);
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect))
            {
                double scale = Math.Max(0.01, GetScale(window));
                return new Rect(rect.Left / scale, rect.Top / scale,
                    Math.Max(1, rect.Right - rect.Left) / scale, Math.Max(1, rect.Bottom - rect.Top) / scale);
            }
            var size = GetSize(window);
            return new Rect(0, 0, size.Width, size.Height);
        }
        catch { return new Rect(0, 0, 0, 0); }
    }

    private const int MdtEffectiveDpi = 0;

    /// <summary>Restores an outer window rectangle in DIPs before the window is shown again.</summary>
    public static void SetOuterBounds(Window window, Rect bounds, double sourceScale = 0)
    {
        if (!IsWindowAlive(window) || bounds.Width <= 1 || bounds.Height <= 1) return;
        try
        {
            double windowScale = Math.Max(0.01, GetScale(window));
            double srcScale = sourceScale > 0.01 ? sourceScale : windowScale;
            int probeX = (int)Math.Round(bounds.X * srcScale);
            int probeY = (int)Math.Round(bounds.Y * srcScale);
            int probeW = Math.Max(1, (int)Math.Round(bounds.Width * srcScale));
            int probeH = Math.Max(1, (int)Math.Round(bounds.Height * srcScale));
            var target = new RECT { Left = probeX, Top = probeY, Right = probeX + probeW, Bottom = probeY + probeH };
            IntPtr monitor = MonitorFromRect(ref target, MonitorDefaultToNearest);
            int x = probeX, y = probeY, width = probeW, height = probeH;
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    double targetScale = GetMonitorScale(monitor, windowScale);
                    var work = new System.Drawing.Rectangle(
                        info.rcWork.Left,
                        info.rcWork.Top,
                        Math.Max(1, info.rcWork.Right - info.rcWork.Left),
                        Math.Max(1, info.rcWork.Bottom - info.rcWork.Top));
                    (x, y, width, height) = DialogGeometry.RestoreBoundsPixels(
                        bounds.X, bounds.Y, bounds.Width, bounds.Height, srcScale, targetScale, work);
                }
            }
            IntPtr hwnd = GetHwnd(window);
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
                // Moving across monitors can trigger WM_DPICHANGED inside SetWindowPos, causing
                // WinUI's default handler to apply Windows' suggested rect; re-assert once if so.
                if (GetWindowRect(hwnd, out var actual) &&
                    (Math.Abs((actual.Right - actual.Left) - width) > 2 ||
                     Math.Abs((actual.Bottom - actual.Top) - height) > 2))
                {
                    SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
                }
            }
            else
            {
                window.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            }
        }
        catch { }
    }

    /// <summary>Effective DPI scale of the monitor currently hosting <paramref name="window"/>.</summary>
    public static double GetMonitorScale(Window window)
    {
        double fallback = GetScale(window);
        IntPtr hwnd = GetHwnd(window);
        if (hwnd == IntPtr.Zero) return fallback;
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        return GetMonitorScale(monitor, fallback);
    }

    private static double GetMonitorScale(IntPtr monitor, double fallback)
    {
        try
        {
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch { }
        return Math.Max(0.01, fallback);
    }

    /// <summary>Height of the non-client window frame in DIPs (outer window height minus client height).</summary>
    public static double GetFrameHeight(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var windowRect) && GetClientRect(hwnd, out var clientRect))
        {
            double scale = Math.Max(0.01, GetScale(window));
            int framePx = (windowRect.Bottom - windowRect.Top) - (clientRect.Bottom - clientRect.Top);
            return Math.Max(0, framePx / scale);
        }
        return 0;
    }

    /// <summary>Client-area width in DIPs, excluding the non-client frame and invisible borders.</summary>
    public static double GetClientWidth(Window window)
    {
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out var clientRect))
            return Math.Max(0, clientRect.Right - clientRect.Left) / Math.Max(0.01, GetScale(window));
        return GetSize(window).Width;
    }

    public static void SetPosition(Window window, double x, double y)
    {
        double scale = GetScale(window);
        window.AppWindow.Move(new PointInt32((int)Math.Round(x * scale), (int)Math.Round(y * scale)));
    }

    public static bool IsMaximized(Window window)
    {
        try { return IsWindowAlive(window) && window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized }; }
        catch { return false; }
    }

    public static bool IsMinimized(Window window)
    {
        try { return IsWindowAlive(window) && window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }; }
        catch { return false; }
    }

    public static void SetMaximized(Window window, bool maximized)
    {
        if (!IsWindowAlive(window)) return;
        try
        {
            if (window.AppWindow.Presenter is not OverlappedPresenter presenter) return;
            if (maximized) presenter.Maximize();
            else presenter.Restore();
        }
        catch { }
    }

    public static bool IsWindowAlive(Window window)
    {
        try
        {
            IntPtr hwnd = GetHwnd(window);
            return hwnd != IntPtr.Zero && IsWindow(hwnd);
        }
        catch { return false; }
    }

    public static bool IsShown(Window window)
    {
        try
        {
            IntPtr hwnd = GetHwnd(window);
            return hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd);
        }
        catch { return false; }
    }

    /// <summary>True when any window owned by this process currently has foreground focus.</summary>
    public static bool IsAppForeground()
    {
        try
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }
        catch { return false; }
    }

    public static bool Show(Window window)
    {
        if (!IsWindowAlive(window)) return false;
        IntPtr hwnd = GetHwnd(window);
        try
        {
            // Window.Visible can stay stale after AppWindow.Hide; always ask the
            // AppWindow to show, then explicitly bring the window to the foreground.
            bool borderless = hwnd != IntPtr.Zero && BorderlessHwnds.Contains(hwnd);
            bool cloaked = hwnd != IntPtr.Zero && !borderless && !IsWindowVisible(hwnd) && CloakFirstFrame(hwnd);
            if (borderless)
            {
                ApplyDwmChrome(hwnd, false);
            }
            else if (hwnd != IntPtr.Zero)
            {
                ApplyDwmChrome(hwnd, true);
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) ClearStaleCaptionHover(hwnd);
            }
            window.AppWindow.Show();
            if (cloaked) ArmUncloakAfterFirstFrame(window, hwnd);
            if (hwnd != IntPtr.Zero) ApplyDwmChrome(hwnd, !borderless);
            window.Activate();
            if (hwnd != IntPtr.Zero)
            {
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                SetForegroundWindow(hwnd);
                ClearStaleCaptionHover(hwnd);
            }
            return true;
        }
        catch
        {
            Uncloak(hwnd);
            return false;
        }
    }

    private static bool CloakFirstFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || CloakedHwnds.Contains(hwnd)) return false;
        if (!TryDwmSet(hwnd, DwmwaCloak, 1)) return false;
        CloakedHwnds.Add(hwnd);
        return true;
    }

    private static void Uncloak(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !CloakedHwnds.Remove(hwnd)) return;
        TryDwmSet(hwnd, DwmwaCloak, 0);
    }

    /// <summary>
    /// WinUI 3 presents a new window's DWM surface before XAML's first frame reaches the
    /// screen, so a dark window can flash white/black empty frames. Cloak the HWND before
    /// the first show and remove the cloak only after a visible frame has been rendered and
    /// committed; a short timeout guarantees the window can never remain hidden if no frame
    /// arrives.
    /// </summary>
    private static void ArmUncloakAfterFirstFrame(Window window, IntPtr hwnd)
    {
        if (!CloakedHwnds.Contains(hwnd)) return;
        FrameworkElement? root = window.Content as FrameworkElement;
        bool committing = false;
        UiOneShot? timeout = null;
        timeout = new UiOneShot(TimeSpan.FromMilliseconds(FirstFrameCloakTimeoutMs), () => Finish());
        void Finish()
        {
            timeout?.Stop();
            window.Closed -= OnClosed;
            CompositionTarget.Rendered -= OnRendered;
            Uncloak(hwnd);
        }
        void OnClosed(object sender, WindowEventArgs args) => Finish();
        void OnRendered(object? sender, RenderedEventArgs e)
        {
            if (committing || root is { IsLoaded: false } || !IsWindowAlive(window) || !IsWindowVisible(hwnd)) return;
            committing = true;
            _ = CommitAndUncloakAsync();
        }
        async System.Threading.Tasks.Task CommitAndUncloakAsync()
        {
            try { await window.Compositor.RequestCommitAsync(); } catch { }
            Finish();
        }
        window.Closed += OnClosed;
        CompositionTarget.Rendered += OnRendered;
        timeout.Start();
    }

    /// <summary>
    /// Clears WinUI's cached caption hover on the main window. Clicking minimize or close
    /// ends InputNonClientPointerSource tracking while the pointer is still on the button,
    /// so the leave event is dropped and the button keeps its hover look after the window
    /// is restored from the taskbar or reopened from the tray. A non-client move with
    /// HTNOWHERE raises pointer-exited for the previous caption region.
    /// </summary>
    public static void ClearCaptionHover(Window window)
    {
        if (!IsWindowAlive(window)) return;
        ClearStaleCaptionHover(GetHwnd(window));
    }

    private static void ClearStaleCaptionHover(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (!GetCursorPos(out POINT cursor)) return;
            long lParam = ((long)(ushort)cursor.Y << 16) | (ushort)cursor.X;
            SendMessageW(hwnd, WmNcMouseMove, new IntPtr(HtNowhere), new IntPtr(lParam));
        }
        catch { }
    }

    private static void OnCustomTitleBarActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        if (sender is Window window) ClearStaleCaptionHover(GetHwnd(window));
    }

    public static void Hide(Window window)
    {
        if (!IsWindowAlive(window)) return;
        try { window.AppWindow.Hide(); } catch { }
    }

    public static void SetOwner(Window dialog, Window? owner)
    {
        if (owner is null) return;
        IntPtr dialogHwnd = GetHwnd(dialog), ownerHwnd = GetHwnd(owner);
        if (dialogHwnd != IntPtr.Zero && ownerHwnd != IntPtr.Zero)
        {
            SetWindowLongPtr(dialogHwnd, GwlHwndParent, ownerHwnd);
            OwnerHwnds[dialogHwnd] = ownerHwnd;
        }
    }

    public static async Task<bool?> ShowDialogAsync(Window dialog, Window? owner)
    {
        var tcs = new TaskCompletionSource<bool?>();
        bool hasOwner = owner is not null && IsShown(owner) && !IsMinimized(owner);
        IntPtr ownerHwnd = hasOwner ? GetHwnd(owner!) : IntPtr.Zero;
        if (hasOwner) SetOwner(dialog, owner!);
        bool disabledOwner = ownerHwnd != IntPtr.Zero && IsWindowEnabled(ownerHwnd);
        if (disabledOwner) EnableWindow(ownerHwnd, false);
        void RestoreOwner()
        {
            if (disabledOwner && ownerHwnd != IntPtr.Zero)
            {
                EnableWindow(ownerHwnd, true);
                ownerHwnd = IntPtr.Zero;
            }
            disabledOwner = false;
        }
        void OnClosed(object sender, WindowEventArgs args)
        {
            dialog.Closed -= OnClosed;
            RestoreOwner();
            tcs.TrySetResult((dialog as IDialogResult)?.DialogResult);
        }
        dialog.Closed += OnClosed;
        if (!ShowOwned(dialog, hasOwner ? owner : null))
        {
            dialog.Closed -= OnClosed;
            RestoreOwner();
            return null;
        }
        return await tcs.Task;
    }

    /// <summary>
    /// Shows a dialog and centers it on its owner. The position is set both while hidden
    /// and immediately after Show so no frame is presented at the default screen center.
    /// </summary>
    public static bool ShowOwned(Window dialog, Window? owner)
    {
        bool owned = owner is not null && IsShown(owner) && !IsMinimized(owner);
        if (owned)
        {
            SetOwner(dialog, owner!);
            CenterOnOwner(dialog, owner!);
        }
        bool shown = Show(dialog);
        if (shown)
        {
            if (owned) CenterOnOwner(dialog, owner!);
            else CenterOnScreen(dialog);
        }
        return shown;
    }

    public static void ShowForOwner(Window dialog, Window? owner) => ShowOwned(dialog, owner);

    public static void ApplyTheme(Window window, ElementTheme theme)
    {
        if (window.Content is FrameworkElement root) root.RequestedTheme = theme;
        IntPtr hwnd = GetHwnd(window);
        if (hwnd != IntPtr.Zero)
        {
            // Re-assert corner preference, border color and borderless clipping after a theme
            // change; DWM can restore a stale dark frame otherwise.
            ApplyDwmChrome(hwnd, !BorderlessHwnds.Contains(hwnd));
        }
        ApplyTitleBarTheme(window, theme);
        if (hwnd != IntPtr.Zero && !BorderlessHwnds.Contains(hwnd)) ClearStaleCaptionHover(hwnd);
    }

    /// <summary>
    /// Keeps the system caption buttons in sync with the app theme. The WinUI TitleBar
    /// control and the system caption buttons have separate theming settings.
    /// </summary>
    private static void ApplyTitleBarTheme(Window window, ElementTheme theme)
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported()) return;
            window.AppWindow.TitleBar.PreferredTheme = theme switch
            {
                ElementTheme.Dark => TitleBarTheme.Dark,
                ElementTheme.Light => TitleBarTheme.Light,
                _ => TitleBarTheme.UseDefaultAppMode,
            };
        }
        catch { }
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
        else if (uMsg == WmActivate && !BorderlessHwnds.Contains(hWnd) &&
                 ((int)wParam & 0xFFFF) == WaInactive)
        {
            ClearStaleCaptionHover(hWnd);
            return DefSubclassProc(hWnd, uMsg, wParam, lParam);
        }
        else if (uMsg == WmSize)
        {
            int size = (int)wParam & 0xFFFF;
            if (size == SizeMinimized)
            {
                MinimizedHwnds.Add(hWnd);
                IntPtr minimized = DefSubclassProc(hWnd, uMsg, wParam, lParam);
                if (!BorderlessHwnds.Contains(hWnd)) ClearStaleCaptionHover(hWnd);
                return minimized;
            }
            bool restored = size is SizeRestored or SizeMaximized && MinimizedHwnds.Remove(hWnd);
            IntPtr result = DefSubclassProc(hWnd, uMsg, wParam, lParam);
            // Restoring from minimize leaves the caption button that was clicked in its
            // hover state while the pointer is now on the taskbar or another window.
            if (restored) ClearStaleCaptionHover(hWnd);
            return result;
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
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
