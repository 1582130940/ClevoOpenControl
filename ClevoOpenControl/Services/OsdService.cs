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
using System.Windows.Threading;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Segoe Fluent icon glyphs shared by every OSD notification.</summary>
public static class OsdGlyphs
{
    public const string PowerMode = "\uE7E8";
    public const string FanMode = "\uE9D9";
    public const string Lighting = "\uE790";
    public const string Tuning = "\uE9D9";
    public const string Info = "\uE946";
}

/// <summary>Topmost, non-activating on-screen display overlay used for hotkey and lock-key feedback.</summary>
public sealed class OsdService : IDisposable
{
    private OsdWindow? _window;
    private readonly DispatcherTimer _hideTimer;
    private readonly LowLevelKeyboardHook _hook;
    private readonly OsHardwareProvider _os = new();
    private bool _enabled;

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
    /// <summary>OSD card opacity in percent (20..100). Defaults to 50.</summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = Math.Clamp(value, 20, 100);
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
        var app = System.Windows.Application.Current;
        if (app is null) return;
        app.Dispatcher.Invoke(() =>
        {
            _window ??= new OsdWindow();
            _window.OpacityPercent = _opacityPercent;
        });
    }

    public void Show(string title, string subtitle = "", string glyph = "")
    {
        if (!_enabled) return;
        var app = System.Windows.Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            if (!_enabled) return;
            _window ??= new OsdWindow();
            _window.OpacityPercent = _opacityPercent;
            _window.ShowContent(title, subtitle, glyph);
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
            case 0xAD: // Volume mute
                if (_os.TryGetVolume(out var mutedVolume, out var muted))
                    Show(loc["Osd.Volume"], muted ? loc["Osd.Muted"] : $"{mutedVolume}%", muted ? "\uE74F" : "\uE767");
                else
                    Show(loc["Osd.Volume"], loc["Osd.Mute"], "\uE74F");
                break;
            case 0xAE:
            case 0xAF:
                if (_os.TryGetVolume(out var volume, out var isMuted) && !isMuted)
                    Show(loc["Osd.Volume"], $"{volume}%", "\uE767");
                else
                    Show(loc["Osd.Volume"], loc["Osd.Muted"], "\uE74F");
                break;
            case 0xB0: // Media next / prev / play
            case 0xB1:
            case 0xB2:
            case 0xB3:
                break;
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    public void Dispose()
    {
        _hideTimer.Stop();
        _hook.Dispose();
        try { _window?.Close(); } catch { }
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
    private readonly TranslateTransform _slide = new();
    private int _animationVersion;
    private int _opacityPercent = 50;

    /// <summary>Card background opacity in percent; 50 keeps the OSD readable but translucent.</summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = Math.Clamp(value, 20, 100);
            ApplyOpacity();
        }
    }

    private void ApplyOpacity()
    {
        byte alpha = (byte)Math.Clamp((int)Math.Round(255 * _opacityPercent / 100.0), 48, 255);
        _card.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x1A, 0x1E, 0x27));
        if (_card.Effect is DropShadowEffect shadow)
            shadow.Opacity = 0.2 + 0.35 * (_opacityPercent / 100.0);
        double textOpacity = 0.72 + 0.28 * (_opacityPercent / 100.0);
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

        _icon = new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 19,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
        _iconBadge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = GetRadius("ControlCornerRadius", 4),
            Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x6C, 0xBD)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = _icon,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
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
            Margin = new Thickness(0, 1, 0, 0),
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
        ApplyOpacity();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | 0x08000000 | 0x00000080); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            PositionBottomCenter();
        };
        SizeChanged += (_, _) => { if (IsVisible) PositionBottomCenter(); };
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
    public void ShowContent(string title, string subtitle, string glyph)
    {
        _animationVersion++;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        ApplyIcon(glyph);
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
    /// Sets the badge glyph and centres its ink bounds inside the badge. Fluent icon fonts and
    /// Segoe UI have different ascender/descender metrics, so centring the layout box alone
    /// leaves glyphs visually off-centre; measuring the rendered geometry fixes that for every icon.
    /// </summary>
    private void ApplyIcon(string glyph)
    {
        bool iconFontGlyph = !string.IsNullOrEmpty(glyph) && glyph[0] >= 0xE000;
        var family = iconFontGlyph
            ? new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets")
            : new FontFamily("Segoe UI Variable Display,Segoe UI");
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

    private void PositionBottomCenter()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2.0;
        Top = area.Bottom - ActualHeight - 68;
    }

    private const int GwlExStyle = -20;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
