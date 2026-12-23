// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using ClevoOpenControl.Controls;

namespace ClevoOpenControl.Services;

/// <summary>Segoe Fluent icon glyphs shared by every OSD notification.</summary>
public static class OsdGlyphs
{
    public const string PowerMode = "\uE7E8";
    public const string FanMode = "\uE9D9";
    public const string Lighting = "\uE790";
    public const string Tuning = "\uE9D9";
    public const string Info = "\uE946";
    public const string Airplane = "\uE709";
    public const string Touchpad = "touchpad";
    public const string Camera = "\uE722";
    public const string Lock = "\uE72E";
    public const string Unlock = "\uE785";
    public const string Brightness = "\uE706";
}

/// <summary>Topmost, non-activating on-screen display overlay used for hotkey and lock-key feedback.</summary>
public sealed class OsdService : IDisposable
{
    private OsdWindow? _window;
    private readonly DispatcherTimer _hideTimer;
    private readonly LowLevelKeyboardHook _hook;
    private bool _enabled;
    private bool _disposed;
    private int _durationMs = 2000;
    private int _opacityPercent = 50;

    public event EventHandler? CapsLockPressed;

    public int DurationMs
    {
        get => _durationMs;
        set
        {
            _durationMs = Math.Clamp(value, 1000, 5000);
            UiThread.Post(() => _hideTimer.Interval = TimeSpan.FromMilliseconds(_durationMs));
        }
    }

    /// <summary>OSD card opacity in percent (0..100). Defaults to 50.</summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = Math.Clamp(value, 0, 100);
            UiThread.Post(() => { if (_window is not null) _window.OpacityPercent = _opacityPercent; });
        }
    }

    public OsdService()
    {
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); _window?.HideAnimated(); };
        _hook = new LowLevelKeyboardHook();
        _hook.KeyUp += OnGlobalKeyUp;
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (value)
            {
                _hook.Install();
            }
            else
            {
                _hook.Uninstall();
                UiThread.Post(() =>
                {
                    _hideTimer.Stop();
                    _window?.HideImmediate();
                });
            }
        }
    }

    public void Initialize()
    {
    }

    public void Show(string title, string subtitle = "", string glyph = "", bool disabled = false)
    {
        if (!_enabled) return;
        ShowCore(title, subtitle, glyph, disabled, requireEnabled: true);
    }

    /// <summary>Shows a temporary preview without changing whether OSD notifications are enabled.</summary>
    public void Preview(string title, string subtitle = "", string glyph = "", bool disabled = false) =>
        ShowCore(title, subtitle, glyph, disabled, requireEnabled: false);

    private void ShowCore(string title, string subtitle, string glyph, bool disabled, bool requireEnabled)
    {
        UiThread.Post(() =>
        {
            if (requireEnabled && !_enabled) return;
            ApplicationResourceLoader.EnsureLoaded();
            _window ??= new OsdWindow();
            _window.OpacityPercent = _opacityPercent;
            _window.ShowContent(title, subtitle, glyph, disabled);
            _hideTimer.Stop();
            _hideTimer.Start();
        });
    }

    private void OnGlobalKeyUp(int vk)
    {
        if (!_enabled) return;
        var loc = LocalizationService.Instance;
        switch (vk)
        {
            case 0x14:
                {
                    bool caps = (GetKeyState(0x14) & 1) != 0;
                    Show(loc["Osd.CapsLock"], caps ? loc["Osd.On"] : loc["Osd.Off"], "A");
                    CapsLockPressed?.Invoke(this, EventArgs.Empty);
                    break;
                }
            case 0x90:
                {
                    bool num = (GetKeyState(0x90) & 1) != 0;
                    Show(loc["Osd.NumLock"], num ? loc["Osd.On"] : loc["Osd.Off"], "1");
                    break;
                }
            case 0x91:
                {
                    bool scroll = (GetKeyState(0x91) & 1) != 0;
                    Show(loc["Osd.ScrollLock"], scroll ? loc["Osd.On"] : loc["Osd.Off"], "S");
                    break;
                }
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;
        _hideTimer.Stop();
        _hook.Dispose();
        try { _window?.Close(); } catch { }
        _window = null;
    }
}

/// <summary>Minimal WH_KEYBOARD_LL hook that observes key-up events without blocking input.</summary>
public sealed class LowLevelKeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyUp = 0x0105;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _installed;

    public event Action<int>? KeyUp;

    public LowLevelKeyboardHook() => _proc = Callback;

    public void Install()
    {
        if (_installed) return;
        try
        {
            _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
            _installed = _hook != IntPtr.Zero;
        }
        catch { _installed = false; }
    }

    public void Uninstall()
    {
        if (!_installed) return;
        try { UnhookWindowsHookEx(_hook); } catch { }
        _installed = false;
        _hook = IntPtr.Zero;
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = wParam.ToInt32();
            if (nCode >= 0 && (msg == WmKeyUp || msg == WmSysKeyUp))
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                KeyUp?.Invoke((int)info.vkCode);
            }
        }
        catch { }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    public void Dispose() => Uninstall();
}

/// <summary>Borderless, non-activating bottom-center Fluent OSD card.</summary>
public sealed class OsdWindow : Window
{
    private readonly Grid _root;
    private readonly Border _card;
    private readonly Border _iconBadge;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _icon;
    private readonly Path _iconPath;
    private readonly Path _iconSlash;
    private readonly DispatcherTimer _fadeTimer;
    private double _fadeFrom, _fadeTo, _fadeDuration, _fadeElapsed;
    private long _fadeStartTick;
    private bool _fadeIn;
    private int _animationVersion;
    private int _fadeVersion;
    private int _opacityPercent = 50;
    private byte _windowAlpha;
    private volatile bool _shown;
    private double _cardWidthDip = 150, _cardHeightDip = 68;
    private double _lastRasterizationScale = 1.0;
    private XamlRoot? _xamlRoot;

    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = Math.Clamp(value, 0, 100);
            ApplyOpacity();
        }
    }

    private void ApplyOpacity()
    {
        if (_opacityPercent <= 0)
        {
            if (_shown) HideImmediate();
            else ApplyWindowAlpha(0);
            return;
        }
        byte alpha = OsdGeometry.WindowAlpha(_opacityPercent);
        if (_fadeTimer is { IsEnabled: true }) _fadeTo = alpha;
        else ApplyWindowAlpha(alpha);
    }

    private void ApplyWindowAlpha(byte alpha)
    {
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int style = GetWindowLong(hwnd, GwlExStyle);
            if ((style & WsExLayered) == 0)
                SetWindowLong(hwnd, GwlExStyle, style | WsExLayered);
            if (SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha))
                _windowAlpha = alpha;
        }
        catch { }
    }

    private static Geometry? TryCreateGeometry(string data)
    {
        try { return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry; }
        catch { return null; }
    }

    public OsdWindow()
    {
        Title = "Clevo Open Control OSD";

        _icon = new TextBlock
        {
            FontFamily = ThemeResources.IconFont,
            FontSize = 19,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _iconPath = new Path
        {
            Width = 22,
            Height = 19,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            StrokeThickness = 1.7,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = TryCreateGeometry(
                "M5.5,4 H18.5 A2.5,2.5 0 0 1 21,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20 H5.5 A2.5,2.5 0 0 1 3,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4 Z M3,15.5 H21"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _iconSlash = new Path
        {
            Width = 27,
            Height = 27,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            StrokeThickness = 2.1,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = TryCreateGeometry("M2,2 L22,22"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        var iconHost = new Grid();
        iconHost.Children.Add(_icon);
        iconHost.Children.Add(_iconPath);
        iconHost.Children.Add(_iconSlash);
        _iconBadge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(255, 0x0F, 0x6C, 0xBD)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = iconHost,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
        };

        _title = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 338,
        };
        _subtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB4, 0xBD, 0xCA)),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 338,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_title);
        texts.Children.Add(_subtitle);

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(_iconBadge);
        panel.Children.Add(texts);

        _card = new Border
        {
            MinWidth = 108,
            Background = new SolidColorBrush(Color.FromArgb(255, 0x1A, 0x1E, 0x27)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(14, 10, 14, 10),
            Child = panel,
        };
        // A WinUI Window has no per-pixel transparency. The card fills the whole window and
        // whole-window opacity is applied through WS_EX_LAYERED, so the desktop shows through
        // instead of a system backdrop or an opaque root rectangle behind the rounded corners.
        _root = new Grid();
        _root.Children.Add(_card);
        Content = _root;
        WindowHelper.Configure(this, 150, 68, resizable: false, showInTaskbar: false, showMinimize: false,
            center: false, backdrop: false, border: false);
        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _fadeTimer.Tick += OnFadeTick;
        ApplyOpacity();
        ApplyNoActivateStyle();
        _root.Loaded += (_, _) =>
        {
            if (_root.XamlRoot is not { } root) return;
            _xamlRoot = root;
            _lastRasterizationScale = root.RasterizationScale;
            root.Changed += OnXamlRootChanged;
        };
        try
        {
            SystemEventService.EnsureStarted();
            SystemEventService.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        catch { }
        Closed += (_, _) =>
        {
            _fadeTimer.Stop();
            SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (_xamlRoot is not null) _xamlRoot.Changed -= OnXamlRootChanged;
        };
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        UiThread.Post(() => { if (_shown) PlaceCurrent(); });
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        double scale = sender.RasterizationScale;
        if (Math.Abs(scale - _lastRasterizationScale) < 0.001) return;
        _lastRasterizationScale = scale;
        if (_shown) UiThread.Post(PlaceCurrent);
    }

    private void OnFadeTick(object? sender, object e)
    {
        _fadeElapsed = Environment.TickCount64 - _fadeStartTick;
        double t = Math.Clamp(_fadeElapsed / Math.Max(1, _fadeDuration), 0, 1);
        double eased = _fadeIn ? 1 - Math.Pow(1 - t, 3) : Math.Pow(t, 3);
        ApplyWindowAlpha((byte)Math.Round(_fadeFrom + (_fadeTo - _fadeFrom) * eased));
        if (t < 1) return;
        _fadeTimer.Stop();
        if (!_fadeIn && _shown && _animationVersion == _fadeVersion)
        {
            ApplyWindowAlpha(0);
            HideWindow();
        }
    }

    private void FadeTo(double from, double to, double milliseconds, bool fadeIn)
    {
        _fadeFrom = from;
        _fadeTo = to;
        _fadeDuration = Math.Max(1, milliseconds);
        _fadeElapsed = 0;
        _fadeIn = fadeIn;
        _fadeVersion = _animationVersion;
        _fadeTimer.Stop();
        ApplyWindowAlpha((byte)from);
        if (milliseconds <= 0)
        {
            ApplyWindowAlpha((byte)to);
            if (!fadeIn) HideWindow();
            return;
        }
        _fadeStartTick = Environment.TickCount64;
        _fadeTimer.Start();
    }

    public void ShowContent(string title, string subtitle, string glyph, bool disabled = false)
    {
        if (_opacityPercent <= 0)
        {
            HideImmediate();
            return;
        }
        _animationVersion++;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        ApplyIcon(glyph);
        ApplyDisabled(disabled);
        _iconBadge.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;

        if (!_shown)
        {
            // Layer alpha must be active before the first ShowWindow: a layered window is
            // invisible until SetLayeredWindowAttributes has been called.
            ApplyWindowAlpha(0);
            _shown = true;
            ShowWindowNoActivate();
            _root.UpdateLayout();
            MeasureCard();
            PlaceCurrent();
            FadeTo(0, OsdGeometry.WindowAlpha(_opacityPercent), 150, fadeIn: true);
        }
        else
        {
            MeasureCard();
            PlaceCurrent();
            if (_fadeTimer.IsEnabled) _fadeTo = OsdGeometry.WindowAlpha(_opacityPercent);
            else ApplyWindowAlpha(OsdGeometry.WindowAlpha(_opacityPercent));
        }
    }

    private void MeasureCard()
    {
        _card.InvalidateMeasure();
        _card.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = OsdGeometry.ClampCardSize(_card.DesiredSize.Width, _card.DesiredSize.Height);
        _cardWidthDip = size.Width;
        _cardHeightDip = size.Height;
    }

    private void ApplyDisabled(bool disabled)
    {
        _iconBadge.Background = new SolidColorBrush(disabled
            ? Color.FromArgb(255, 0x6A, 0x70, 0x7A)
            : Color.FromArgb(255, 0x0F, 0x6C, 0xBD));
        _iconSlash.Visibility = disabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyIcon(string glyph)
    {
        if (glyph == OsdGlyphs.Touchpad)
        {
            _icon.Text = string.Empty;
            _icon.Visibility = Visibility.Collapsed;
            _iconPath.Visibility = Visibility.Visible;
            _iconSlash.Visibility = Visibility.Collapsed;
            return;
        }
        _iconPath.Visibility = Visibility.Collapsed;
        _icon.Visibility = Visibility.Visible;
        bool iconFontGlyph = !string.IsNullOrEmpty(glyph) && glyph[0] >= 0xE000;
        _icon.FontFamily = iconFontGlyph
            ? ThemeResources.IconFont
            : new FontFamily("Segoe UI Variable Display, Segoe UI");
        // Match the original optical sizes: Fluent glyphs at 19, letter/number
        // lock indicators at 21. The badge grid centers the auto-sized text block
        // vertically; pinning Height would top-align the glyph inside its box.
        _icon.FontSize = iconFontGlyph ? 19 : 21;
        _icon.FontWeight = iconFontGlyph ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        _icon.Text = glyph;
    }

    public void HideAnimated()
    {
        if (!_shown) return;
        _animationVersion++;
        FadeTo(_windowAlpha, 0, 150, fadeIn: false);
    }

    public void HideImmediate()
    {
        _animationVersion++;
        _fadeTimer.Stop();
        ApplyWindowAlpha(0);
        HideWindow();
    }

    private void HideWindow()
    {
        if (!_shown) return;
        _shown = false;
        try { AppWindow.Hide(); } catch { }
    }

    private void ApplyNoActivateStyle()
    {
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow | WsExTransparent | WsExLayered);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFramechanged);
        }
        catch { }
    }

    private void ShowWindowNoActivate()
    {
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd == IntPtr.Zero) return;
        try
        {
            ApplyNoActivateStyle();
            ApplyWindowAlpha(0);
            WindowHelper.ApplyBorderlessChrome(this);
            // Show the AppWindow once so the XAML island is presented, then keep this
            // tool window out of activation and above normal windows.
            AppWindow.Show();
            WindowHelper.ApplyBorderlessChrome(this);
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        catch { }
    }

    private void PlaceCurrent()
    {
        try
        {
            IntPtr hwnd = WindowHelper.GetHwnd(this);
            if (hwnd == IntPtr.Zero) return;
            IntPtr monitor = ResolveTargetMonitor(hwnd, out double scale);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref info)) return;
            var work = new System.Drawing.Rectangle(
                info.rcWork.Left, info.rcWork.Top,
                info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
            var place = OsdGeometry.BottomCenter(work, _cardWidthDip, _cardHeightDip, scale);
            // One call sets size and position together: no resize-then-move jump.
            SetWindowPos(hwnd, IntPtr.Zero, place.X, place.Y, place.Width, place.Height,
                SwpNoZOrder | SwpNoActivate);
            ApplyRoundedRegion(hwnd, place.Width, place.Height, scale);
        }
        catch { }
    }

    private static IntPtr ResolveTargetMonitor(IntPtr osdHwnd, out double scale)
    {
        scale = 1.0;
        IntPtr monitor = IntPtr.Zero;
        try
        {
            // Restore the pre-migration rule: a minimized main window must not pin the OSD.
            if (AppServices.Shell?.OwnerWindow is { } owner &&
                WindowHelper.IsShown(owner) && !WindowHelper.IsMinimized(owner))
            {
                IntPtr ownerHwnd = WindowHelper.GetHwnd(owner);
                if (ownerHwnd != IntPtr.Zero)
                    monitor = MonitorFromWindow(ownerHwnd, MonitorDefaultToNearest);
            }
        }
        catch { }
        if (monitor == IntPtr.Zero && GetCursorPos(out var point))
            monitor = MonitorFromPoint(point, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) monitor = MonitorFromWindow(osdHwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) monitor = MonitorFromWindow(IntPtr.Zero, MonitorDefaultToPrimary);
        // Target-monitor DPI, not the DPI of the monitor the OSD is currently on.
        if (monitor != IntPtr.Zero &&
            GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
            scale = dpiX / 96.0;
        else
        {
            uint dpi = GetDpiForWindow(osdHwnd);
            if (dpi > 0) scale = dpi / 96.0;
        }
        return monitor;
    }

    private static void ApplyRoundedRegion(IntPtr hwnd, int width, int height, double scale)
    {
        // Borderless OSD windows disable DWM non-client rendering (to avoid its frame and
        // shadow), so the rounded shape is always supplied by a window region.
        try
        {
            int radius = Math.Max(1, (int)Math.Round(8 * scale));
            IntPtr rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
            if (rgn != IntPtr.Zero && SetWindowRgn(hwnd, rgn, true) == 0) DeleteObject(rgn);
        }
        catch { }
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorDefaultToPrimary = 1;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFramechanged = 0x0020;
    private const int SwShowNoActivate = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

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

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
