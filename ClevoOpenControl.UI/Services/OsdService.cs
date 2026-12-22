// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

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
    public const string Touchpad = "touchpad"; // drawn as a vector pad icon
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

    public event EventHandler? CapsLockPressed;

    private int _durationMs = 2000;

    /// <summary>How long the OSD stays visible after the last update, in milliseconds (1000..5000).</summary>
    public int DurationMs
    {
        get => _durationMs;
        set
        {
            _durationMs = Math.Clamp(value, 1000, 5000);
            var app = System.Windows.Application.Current;
            if (app is null) { _hideTimer.Interval = TimeSpan.FromMilliseconds(_durationMs); return; }
            app.Dispatcher.BeginInvoke(() => _hideTimer.Interval = TimeSpan.FromMilliseconds(_durationMs));
        }
    }

    private int _opacityPercent = 50;
    /// <summary>OSD card opacity in percent (0..100). Defaults to 50.</summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = Math.Clamp(value, 0, 100);
            var app = System.Windows.Application.Current;
            if (app is null) return;
            app.Dispatcher.BeginInvoke(() => { if (_window is not null) _window.OpacityPercent = _opacityPercent; });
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
                _hideTimer.Stop();
                _window?.HideImmediate();
            }
        }
    }

    public void Initialize()
    {
        // The layered transparent OSD window is created on first Show() so tray-only sessions
        // do not pay for a hidden layered window at startup.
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
        var app = System.Windows.Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() =>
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
            case 0x14: // Caps Lock
                {
                    bool caps = (GetKeyState(0x14) & 1) != 0;
                    Show(loc["Osd.CapsLock"], caps ? loc["Osd.On"] : loc["Osd.Off"], "A");
                    CapsLockPressed?.Invoke(this, EventArgs.Empty);
                    break;
                }
            case 0x90: // Num Lock
                {
                    bool num = (GetKeyState(0x90) & 1) != 0;
                    Show(loc["Osd.NumLock"], num ? loc["Osd.On"] : loc["Osd.Off"], "1");
                    break;
                }
            case 0x91: // Scroll Lock
                {
                    bool scroll = (GetKeyState(0x91) & 1) != 0;
                    Show(loc["Osd.ScrollLock"], scroll ? loc["Osd.On"] : loc["Osd.Off"], "S");
                    break;
                }
                // Volume/mute media keys are handled by Windows, which shows its own native volume OSD.
                // Do not draw a second custom overlay for those keys.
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

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    public void Dispose() => Uninstall();
}

/// <summary>Borderless, non-activating bottom-center Fluent OSD with fade/slide animation.</summary>
public sealed class OsdWindow : Window
{
    private readonly Border _card;
    private readonly Border _iconBadge;
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _icon;
    private readonly Path _iconPath;
    private readonly Path _iconSlash;
    private readonly TranslateTransform _slide = new();
    private int _animationVersion;
    private int _opacityPercent = 50;

    /// <summary>OSD opacity in percent (0..100). Defaults to 50; values below 20 fade the 20% baseline to transparent.</summary>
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
        double ratio = Math.Clamp(_opacityPercent, 0, 100) / 100.0;
        double fade = ratio >= 0.2 ? 1.0 : ratio / 0.2;
        _card.Opacity = fade;
        byte alpha = (byte)Math.Clamp((int)Math.Round(255 * ratio), 48, 255);
        _card.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x1A, 0x1E, 0x27));
        if (_card.Effect is DropShadowEffect shadow)
            shadow.Opacity = 0.2 + 0.35 * ratio;
        double textOpacity = 0.72 + 0.28 * ratio;
        _title.Opacity = textOpacity;
        _subtitle.Opacity = textOpacity;
        _iconBadge.Opacity = textOpacity;
    }

    public OsdWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        IsHitTestVisible = false;
        Opacity = 0;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        _icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 19,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        // Touchpad is a real pad outline rather than a font glyph (the Fluent icon fonts have
        // no laptop touchpad symbol; their closest glyph is a touch pointer).
        _iconPath = new Path
        {
            Width = 22,
            Height = 19,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1.7,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M5.5,4 H18.5 A2.5,2.5 0 0 1 21,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20 H5.5 A2.5,2.5 0 0 1 3,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4 Z M3,15.5 H21"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _iconSlash = new Path
        {
            Width = 27,
            Height = 27,
            Stretch = Stretch.Uniform,
            Stroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            StrokeThickness = 2.1,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M2,2 L22,22"),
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
            CornerRadius = GetRadius("ControlCornerRadius", 4),
            Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x6C, 0xBD)),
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
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 280,
        };
        _subtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0xBD, 0xCA)),
            Margin = new Thickness(0, 2, 0, 0),
            MaxWidth = 280,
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
            // Hug the content: the card should stay compact for short lock-key messages.
            MinWidth = 108,
            Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x1A, 0x1E, 0x27)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = GetRadius("PopupCornerRadius", 8),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(18),
            Child = panel,
            RenderTransform = _slide,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        Content = _card;
        TextOptions.SetTextFormattingMode(_card, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(_card, TextRenderingMode.ClearType);
        _card.UseLayoutRounding = true;
        ApplyOpacity();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | 0x08000000 | 0x00000080 | 0x00000020); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            PositionBottomCenter();
        };
        SizeChanged += (_, _) => { if (IsVisible) PositionBottomCenter(); };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(PositionBottomCenter), DispatcherPriority.Loaded);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(PositionBottomCenter), DispatcherPriority.Loaded);
    }

    private static CornerRadius GetRadius(string key, double fallback)
    {
        try
        {
            if (System.Windows.Application.Current?.TryFindResource(key) is CornerRadius radius) return radius;
        }
        catch { }
        return new CornerRadius(fallback);
    }

    /// <summary>Updates content and plays the open animation. Repeated calls smoothly refresh content.</summary>
    public void ShowContent(string title, string subtitle, string glyph, bool disabled = false)
    {
        _animationVersion++;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        ApplyIcon(glyph);
        ApplyDisabled(disabled);
        _iconBadge.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;

        if (!IsVisible) Show();
        UpdateLayout();
        PositionBottomCenter();

        BeginAnimation(OpacityProperty, null);
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        if (!SystemParameters.ClientAreaAnimation)
        {
            // Follow Windows animation settings: no custom fade/slide when animations are off.
            Opacity = 1;
            _slide.Y = 0;
            return;
        }
        Opacity = 0;
        _slide.Y = 14;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = ease,
        });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = ease,
        });
    }

    /// <summary>
    /// Sets the badge glyph and centers its ink bounds inside the badge. Fluent icon fonts and
    /// Segoe UI have different ascender/descender metrics, so centring the layout box alone
    /// leaves glyphs visually off-center; measuring the rendered geometry fixes that for every icon.
    /// </summary>
    private void ApplyDisabled(bool disabled)
    {
        _iconBadge.Background = new SolidColorBrush(disabled
            ? Color.FromRgb(0x6A, 0x70, 0x7A)
            : Color.FromRgb(0x0F, 0x6C, 0xBD));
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
        var family = iconFontGlyph
            ? new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets")
            : new FontFamily("Segoe UI, Segoe UI Variable Display");
        double fontSize = iconFontGlyph ? 19 : 21;
        var weight = iconFontGlyph ? FontWeights.Normal : FontWeights.SemiBold;
        _icon.FontFamily = family;
        _icon.FontSize = fontSize;
        _icon.FontWeight = weight;
        _icon.Margin = new Thickness(0);
        _icon.Text = glyph;
        double dx = 0, dy = 0;
        try
        {
            double pixelsPerDip = 1.0;
            try { pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var text = new FormattedText(glyph ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal), fontSize, Brushes.White, pixelsPerDip);
            var geometry = text.BuildGeometry(new Point(0, 0));
            if (!geometry.IsEmpty())
            {
                var ink = geometry.Bounds;
                dx = text.Width / 2.0 - (ink.Left + ink.Width / 2.0);
                dy = text.Height / 2.0 - (ink.Top + ink.Height / 2.0);
            }
        }
        catch { }
        _icon.RenderTransform = new TranslateTransform(dx, dy);
    }

    /// <summary>Plays the close animation and hides the window unless a newer show occurred.</summary>
    public void HideAnimated()
    {
        if (!IsVisible) return;
        if (!SystemParameters.ClientAreaAnimation) { HideImmediate(); return; }
        int version = _animationVersion;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (version != _animationVersion) return;
            BeginAnimation(OpacityProperty, null);
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            Opacity = 0;
            Hide();
        };
        BeginAnimation(OpacityProperty, fade);
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(_slide.Y, 10, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = ease,
        });
    }

    public void HideImmediate()
    {
        _animationVersion++;
        BeginAnimation(OpacityProperty, null);
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        Opacity = 0;
        if (IsVisible) Hide();
    }

    /// <summary>
    /// Places the overlay at the bottom center of the active display work area. Physical pixel
    /// coordinates from the monitor API are used so mixed-DPI multi-monitor layouts stay correct.
    /// </summary>
    private void PositionBottomCenter()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
            int width = Math.Max(1, rect.Right - rect.Left);
            int height = Math.Max(1, rect.Bottom - rect.Top);
            IntPtr monitor = ResolveTargetMonitor(hwnd, out uint dpi);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref info)) return;
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            int margin = (int)Math.Round(68.0 * scale);
            int workWidth = info.rcWork.Right - info.rcWork.Left;
            int workHeight = info.rcWork.Bottom - info.rcWork.Top;
            int left = info.rcWork.Left + Math.Max(0, (workWidth - width) / 2);
            int top = info.rcWork.Bottom - height - margin;
            left = Math.Clamp(left, info.rcWork.Left, Math.Max(info.rcWork.Left, info.rcWork.Right - width));
            top = Math.Clamp(top, info.rcWork.Top, Math.Max(info.rcWork.Top, info.rcWork.Bottom - height));
            SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
        catch { }
    }

    private static IntPtr ResolveTargetMonitor(IntPtr osdHwnd, out uint dpi)
    {
        dpi = 96;
        IntPtr monitor = IntPtr.Zero;
        try
        {
            if (System.Windows.Application.Current?.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized } main)
            {
                IntPtr mainHwnd = new WindowInteropHelper(main).Handle;
                if (mainHwnd != IntPtr.Zero) monitor = MonitorFromWindow(mainHwnd, MonitorDefaultToNearest);
            }
        }
        catch { }
        if (monitor == IntPtr.Zero && GetCursorPos(out var point))
            monitor = MonitorFromPoint(point, MonitorDefaultToPrimary);
        if (monitor == IntPtr.Zero) monitor = MonitorFromWindow(osdHwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) monitor = MonitorFromWindow(IntPtr.Zero, MonitorDefaultToPrimary);
        try
        {
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                dpi = dpiX;
        }
        catch { }
        if (dpi == 96)
        {
            try
            {
                uint windowDpi = GetDpiForWindow(osdHwnd);
                if (windowDpi > 0) dpi = windowDpi;
            }
            catch { }
        }
        return monitor;
    }

    private const int GwlExStyle = -20;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
}
