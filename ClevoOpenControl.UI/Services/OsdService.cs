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
    private bool _fadeIn;
    private int _animationVersion;
    private int _fadeVersion;
    private int _opacityPercent = 50;
    private bool _shown;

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
        byte alpha = (byte)Math.Clamp((int)Math.Round(255 * ratio), 48, 255);
        _card.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x1A, 0x1E, 0x27));
        double textOpacity = 0.72 + 0.28 * ratio;
        _title.Opacity = textOpacity;
        _subtitle.Opacity = textOpacity;
        _iconBadge.Opacity = textOpacity;
        if (fade <= 0) _root.Opacity = 0;
    }

    public OsdWindow()
    {
        Title = "Clevo Open Control OSD";
        WindowHelper.Configure(this, 320, 68, resizable: false, showInTaskbar: false, showMinimize: false,
            center: false, backdrop: false, border: false);

        _icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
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
            Data = XamlBindingHelper.ConvertValue(typeof(Geometry),
                "M5.5,4 H18.5 A2.5,2.5 0 0 1 21,6.5 V17.5 A2.5,2.5 0 0 1 18.5,20 H5.5 A2.5,2.5 0 0 1 3,17.5 V6.5 A2.5,2.5 0 0 1 5.5,4 Z M3,15.5 H21") as Geometry,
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
            Data = XamlBindingHelper.ConvertValue(typeof(Geometry), "M2,2 L22,22") as Geometry,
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
            MaxWidth = 280,
        };
        _subtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB4, 0xBD, 0xCA)),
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
            MinWidth = 108,
            Background = new SolidColorBrush(Color.FromArgb(128, 0x1A, 0x1E, 0x27)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 28, 10),
            Child = panel,
        };
        _root = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 0x1A, 0x1E, 0x27)) };
        _root.Children.Add(_card);
        Content = _root;
        _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _fadeTimer.Tick += OnFadeTick;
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
        };
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_shown) UiThread.Post(PositionBottomCenter);
    }

    private void OnFadeTick(object? sender, object e)
    {
        _fadeElapsed += 15;
        double t = Math.Clamp(_fadeElapsed / Math.Max(1, _fadeDuration), 0, 1);
        double eased = _fadeIn ? 1 - Math.Pow(1 - t, 3) : Math.Pow(t, 3);
        _root.Opacity = _fadeFrom + (_fadeTo - _fadeFrom) * eased;
        if (t < 1) return;
        _fadeTimer.Stop();
        if (!_fadeIn && _shown && _animationVersion == _fadeVersion)
        {
            _root.Opacity = 0;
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
        _root.Opacity = from;
        if (milliseconds <= 0)
        {
            _root.Opacity = to;
            if (!fadeIn) HideWindow();
            return;
        }
        _fadeTimer.Start();
    }

    public void ShowContent(string title, string subtitle, string glyph, bool disabled = false)
    {
        _animationVersion++;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        ApplyIcon(glyph);
        ApplyDisabled(disabled);
        _iconBadge.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;

        double width = Math.Clamp(100 + Math.Max(title.Length * 8.0, subtitle.Length * 6.5), 140, 420);
        WindowHelper.Resize(this, width, 68);
        if (!_shown)
        {
            _shown = true;
            ShowWindowNoActivate();
        }
        PositionBottomCenter();
        FadeTo(0, 1, 150, fadeIn: true);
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
            ? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")
            : new FontFamily("Segoe UI, Segoe UI Variable Display");
        _icon.FontSize = iconFontGlyph ? 19 : 21;
        _icon.FontWeight = iconFontGlyph ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        _icon.Text = glyph;
    }

    public void HideAnimated()
    {
        if (!_shown) return;
        _animationVersion++;
        FadeTo(_root.Opacity, 0, 150, fadeIn: false);
    }

    public void HideImmediate()
    {
        _animationVersion++;
        _fadeTimer.Stop();
        _root.Opacity = 0;
        HideWindow();
    }

    private void HideWindow()
    {
        if (!_shown) return;
        _shown = false;
        try { AppWindow.Hide(); } catch { }
    }

    private void ShowWindowNoActivate()
    {
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (!Visible) AppWindow.Show();
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | 0x08000000 | 0x00000080 | 0x00000020);
            int corner = 2;
            try { DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int)); } catch { }
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        catch { }
    }

    private void PositionBottomCenter()
    {
        try
        {
            IntPtr hwnd = WindowHelper.GetHwnd(this);
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return;
            int width = Math.Max(1, rect.Right - rect.Left);
            int height = Math.Max(1, rect.Bottom - rect.Top);
            IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfoW(monitor, ref info)) return;
            double scale = GetDpiForWindow(hwnd) / 96.0;
            if (scale <= 0) scale = 1.0;
            int margin = (int)Math.Round(68.0 * scale);
            int workWidth = info.rcWork.Right - info.rcWork.Left;
            int left = info.rcWork.Left + Math.Max(0, (workWidth - width) / 2);
            int top = info.rcWork.Bottom - height - margin;
            left = Math.Clamp(left, info.rcWork.Left, Math.Max(info.rcWork.Left, info.rcWork.Right - width));
            top = Math.Clamp(top, info.rcWork.Top, Math.Max(info.rcWork.Top, info.rcWork.Bottom - height));
            SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
        catch { }
    }

    private const int GwlExStyle = -20;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int SwShowNoActivate = 4;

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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
