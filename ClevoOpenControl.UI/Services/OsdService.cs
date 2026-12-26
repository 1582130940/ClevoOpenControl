using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Unified monochrome vector glyphs shared by every OSD notification.</summary>
public static class OsdGlyphs
{
    public const VectorIconKind PowerMode = VectorIconKind.Power;
    public const VectorIconKind FanMode = VectorIconKind.PulseSquare;
    public const VectorIconKind FanOffset = VectorIconKind.Sliders;
    public const VectorIconKind Lighting = VectorIconKind.Color;
    public const VectorIconKind Info = VectorIconKind.Info;
    public const VectorIconKind Airplane = VectorIconKind.Airplane;
    public const VectorIconKind Touchpad = VectorIconKind.Touchpad;
    public const VectorIconKind Camera = VectorIconKind.Camera;
    public const VectorIconKind Lock = VectorIconKind.Lock;
    public const VectorIconKind Brightness = VectorIconKind.Brightness;
    public const VectorIconKind CapsLock = VectorIconKind.OsdCaps;
    public const VectorIconKind NumLock = VectorIconKind.OsdNum;
    public const VectorIconKind ScrollLock = VectorIconKind.OsdScroll;
}

/// <summary>Topmost, non-activating on-screen display overlay used for hotkey and lock-key feedback.</summary>
public sealed class OsdService : IDisposable
{
    private OsdWindow? _window;
    private readonly UiOneShot _hideTimer;
    private readonly LowLevelKeyboardHook _hook;
    private bool _enabled;
    private bool _disposed;
    private int _durationMs = AppSettings.DefaultOsdDurationMs;
    private int _opacityPercent = SettingRanges.OsdOpacityPercent.Default;
    private readonly object _lockKeyGate = new();
    private LockKeyStates _lockKeys;
    private bool _lockKeysKnown;

    /// <summary>Raised on the UI thread after a lock key toggles, with the new states.</summary>
    public event EventHandler<LockKeyStates>? LockKeysChanged;

    public int DurationMs
    {
        get => _durationMs;
        set
        {
            _durationMs = SettingRanges.OsdDurationMs.Clamp(value);
            UiThread.Post(() => _hideTimer.Interval = TimeSpan.FromMilliseconds(_durationMs));
        }
    }

    /// <summary>OSD card opacity in percent (0..100). Defaults to 50.</summary>
    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = SettingRanges.OsdOpacityPercent.Clamp(value);
            UiThread.Post(() => { if (_window is not null) _window.OpacityPercent = _opacityPercent; });
        }
    }

    public OsdService()
    {
        _hideTimer = new UiOneShot(TimeSpan.FromMilliseconds(_durationMs), () => _window?.HideAnimated());
        _hook = new LowLevelKeyboardHook();
        _hook.KeyUp += OnGlobalKeyUp;
        SyncLockKeys();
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
                SyncLockKeys();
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

    public void Show(string title, string subtitle = "", VectorIconKind glyph = VectorIconKind.None, bool disabled = false)
    {
        if (!_enabled) return;
        ShowCore(title, subtitle, glyph, disabled, requireEnabled: true);
    }

    /// <summary>Shows a temporary preview without changing whether OSD notifications are enabled.</summary>
    public void Preview(string title, string subtitle = "", VectorIconKind glyph = VectorIconKind.None, bool disabled = false) =>
        ShowCore(title, subtitle, glyph, disabled, requireEnabled: false);

    private void ShowCore(string title, string subtitle, VectorIconKind glyph, bool disabled, bool requireEnabled)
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
        if (vk is not (LockKeyStates.CapsLockKey or LockKeyStates.NumLockKey or LockKeyStates.ScrollLockKey)) return;
        // GetKeyState inside a low-level hook still describes the previous queue state.
        // Lock keys toggle once per key-up, so update the tracked state from the key event.
        var state = ToggleLockKeyState(vk);
        // Never create, show or update WinUI windows inside the low-level hook callback;
        // always defer the UI work to a later dispatcher turn.
        UiThread.Enqueue(() =>
        {
            if (!_enabled) return;
            var loc = LocalizationService.Instance;
            switch (vk)
            {
                case LockKeyStates.CapsLockKey:
                    ShowCore(loc["Osd.CapsLock"], state.Caps ? loc["Osd.On"] : loc["Osd.Off"], OsdGlyphs.CapsLock, false, requireEnabled: true);
                    break;
                case LockKeyStates.NumLockKey:
                    ShowCore(loc["Osd.NumLock"], state.Num ? loc["Osd.On"] : loc["Osd.Off"], OsdGlyphs.NumLock, false, requireEnabled: true);
                    break;
                case LockKeyStates.ScrollLockKey:
                    ShowCore(loc["Osd.ScrollLock"], state.Scroll ? loc["Osd.On"] : loc["Osd.Off"], OsdGlyphs.ScrollLock, false, requireEnabled: true);
                    break;
            }
            LockKeysChanged?.Invoke(this, state);
        });
    }

    private void SyncLockKeys()
    {
        var state = HardwareService.GetLockKeyStates();
        lock (_lockKeyGate)
        {
            _lockKeys = state;
            _lockKeysKnown = true;
        }
    }

    /// <summary>Returns the event-driven lock state while the OSD keyboard hook is active.</summary>
    public bool TryGetLockKeys(out LockKeyStates state)
    {
        lock (_lockKeyGate)
        {
            state = _lockKeys;
            return _enabled && _lockKeysKnown;
        }
    }

    private LockKeyStates ToggleLockKeyState(int vk)
    {
        lock (_lockKeyGate)
        {
            if (!_lockKeysKnown)
            {
                _lockKeys = HardwareService.GetLockKeyStates();
                _lockKeysKnown = true;
            }
            _lockKeys = _lockKeys.Toggle(vk);
            return _lockKeys;
        }
    }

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
    private readonly VectorIcon _icon;
    private readonly VectorIcon _slash;
    private readonly UiPeriodicTimer _fadeTimer;
    private double _fadeFrom, _fadeTo, _fadeDuration, _fadeElapsed;
    private long _fadeStartTick;
    private bool _fadeIn;
    private int _animationVersion;
    private int _fadeVersion;
    private int _opacityPercent = SettingRanges.OsdOpacityPercent.Default;
    private byte _windowAlpha;
    private volatile bool _shown;
    private double _cardWidthDip = OsdLayout.InitialWidthDip, _cardHeightDip = OsdLayout.CardHeightDip;
    private int _regionWidth, _regionHeight;
    private double _regionScale = 1.0;
    private double _lastRasterizationScale = 1.0;
    private XamlRoot? _xamlRoot;

    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            _opacityPercent = SettingRanges.OsdOpacityPercent.Clamp(value);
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
        if (_fadeTimer.IsRunning) _fadeTo = alpha;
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

    public OsdWindow()
    {
        Title = "Clevo Open Control OSD";

        var iconBrush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        _icon = new VectorIcon
        {
            Width = OsdLayout.IconSizeDip,
            Height = OsdLayout.IconSizeDip,
            FitInk = true,
            Foreground = iconBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _slash = new VectorIcon
        {
            Kind = VectorIconKind.Slash,
            Width = OsdLayout.DisabledSlashSizeDip,
            Height = OsdLayout.DisabledSlashSizeDip,
            FitInk = true,
            Foreground = iconBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var iconHost = new Grid();
        iconHost.Children.Add(_icon);
        iconHost.Children.Add(_slash);
        _iconBadge = new Border
        {
            Width = OsdLayout.IconBadgeSizeDip,
            Height = OsdLayout.IconBadgeSizeDip,
            CornerRadius = new CornerRadius(OsdLayout.IconBadgeCornerRadius),
            Background = new SolidColorBrush(Color.FromArgb(255, 0x0F, 0x6C, 0xBD)),
            BorderThickness = new Thickness(0),
            Child = iconHost,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, OsdLayout.IconBadgeGap, 0),
        };

        _title = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = OsdLayout.TextMaxWidthDip,
        };
        _subtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB4, 0xBD, 0xCA)),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = OsdLayout.TextMaxWidthDip,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_title);
        texts.Children.Add(_subtitle);

        var panel = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.Children.Add(_iconBadge);
        Grid.SetColumn(texts, 1);
        panel.Children.Add(texts);

        var cardBackground = new SolidColorBrush(Color.FromArgb(255, 0x1A, 0x1E, 0x27));
        _card = new Border
        {
            MinWidth = OsdLayout.MinWidthDip,
            Height = OsdLayout.CardHeightDip,
            Background = cardBackground,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(OsdLayout.CardCornerRadius),
            Padding = new Thickness(OsdLayout.CardPaddingHorizontal, OsdLayout.CardPaddingVertical,
                OsdLayout.CardPaddingHorizontal, OsdLayout.CardPaddingVertical),
            Child = panel,
        };
        // A WinUI Window has no per-pixel transparency. The card fills the whole window and
        // whole-window opacity is applied through WS_EX_LAYERED; the root uses the same
        // surface color so no Window background can leak at the rounded corners.
        _root = new Grid { Background = cardBackground };
        _root.Children.Add(_card);
        Content = _root;
        WindowHelper.Configure(this, (int)OsdLayout.InitialWidthDip, (int)OsdLayout.CardHeightDip, resizable: false, showInTaskbar: false, showMinimize: false,
            center: false, backdrop: false, border: false, layered: true);
        _fadeTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.OsdFadeFrameMs), OnFadeTick);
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

    private void OnFadeTick()
    {
        _fadeElapsed = Environment.TickCount64 - _fadeStartTick;
        double t = Math.Clamp(_fadeElapsed / Math.Max(1, _fadeDuration), 0, 1);
        double eased = _fadeIn ? 1 - Math.Pow(1 - t, 3) : Math.Pow(t, 3);
        ApplyWindowAlpha((byte)Math.Round(_fadeFrom + (_fadeTo - _fadeFrom) * eased));
        if (t < 1) return;
        _fadeTimer.Stop();
        if (_fadeIn) ApplyCurrentRegion();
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

    public void ShowContent(string title, string subtitle, VectorIconKind glyph, bool disabled = false)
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
        _iconBadge.Visibility = glyph == VectorIconKind.None ? Visibility.Collapsed : Visibility.Visible;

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
            FadeTo(0, OsdGeometry.WindowAlpha(_opacityPercent), OsdLayout.FadeInMs, fadeIn: true);
        }
        else
        {
            MeasureCard();
            PlaceCurrent();
            if (_fadeTimer.IsRunning) _fadeTo = OsdGeometry.WindowAlpha(_opacityPercent);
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
        _slash.Visibility = disabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyIcon(VectorIconKind glyph)
    {
        _icon.Kind = glyph;
        _icon.Visibility = glyph == VectorIconKind.None ? Visibility.Collapsed : Visibility.Visible;
    }

    public void HideAnimated()
    {
        if (!_shown) return;
        _animationVersion++;
        FadeTo(_windowAlpha, 0, OsdLayout.FadeOutMs, fadeIn: false);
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
            // AppWindow.Show() activates the window and would push the main window into the
            // background. The overload keeps the XAML island presentation without activation.
            AppWindow.Show(false);
            WindowHelper.ApplyBorderlessChrome(this);
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            WindowHelper.ApplyBorderlessChrome(this);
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
            _regionWidth = place.Width;
            _regionHeight = place.Height;
            _regionScale = scale;
            ApplyRoundedRegion(hwnd, place.Width, place.Height, scale);
        }
        catch { }
    }

    private void ApplyCurrentRegion()
    {
        if (!_shown || _regionWidth <= 0 || _regionHeight <= 0) return;
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
            ApplyRoundedRegion(hwnd, _regionWidth, _regionHeight, _regionScale);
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
        // Layered windows cannot use DWM rounded corners, so the region is the active
        // shape path on every OS version.
        try
        {
            int radius = Math.Max(1, (int)Math.Round(OsdLayout.CardCornerRadius * scale));
            IntPtr rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
            if (rgn != IntPtr.Zero && SetWindowRgn(hwnd, rgn, true) == 0) DeleteObject(rgn);
        }
        catch { }
    }

    private const int GwlExStyle = WindowsNative.GwlExStyle;
    private const int WsExNoActivate = WindowsNative.WsExNoActivate;
    private const int WsExToolWindow = WindowsNative.WsExToolWindow;
    private const int WsExTransparent = WindowsNative.WsExTransparent;
    private const int WsExLayered = WindowsNative.WsExLayered;
    private const uint LwaAlpha = WindowsNative.LwaAlpha;
    private const uint MonitorDefaultToNearest = WindowsNative.MonitorDefaultToNearest;
    private const uint MonitorDefaultToPrimary = WindowsNative.MonitorDefaultToPrimary;
    private const int MdtEffectiveDpi = WindowsNative.MdtEffectiveDpi;
    private const uint SwpNoSize = WindowsNative.SwpNoSize;
    private const uint SwpNoMove = WindowsNative.SwpNoMove;
    private const uint SwpNoZOrder = WindowsNative.SwpNoZOrder;
    private const uint SwpNoActivate = WindowsNative.SwpNoActivate;
    private const uint SwpFramechanged = WindowsNative.SwpFramechanged;
    private const int SwShowNoActivate = WindowsNative.SwShowNoActivate;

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
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
