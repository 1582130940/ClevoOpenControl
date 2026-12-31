// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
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
        if (_disposed) return;
        UiThread.Post(() =>
        {
            if (_disposed || (requireEnabled && !_enabled)) return;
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

/// <summary>
/// Borderless, non-activating bottom-center Fluent OSD card.
///
/// WinUI has no per-pixel transparency for Windows, and clipping a layered window with
/// SetWindowRgn is a 1-bit mask that stair-steps rounded corners on every DPI. The card is
/// therefore laid out in an invisible offscreen WinUI host, rendered to premultiplied BGRA
/// with RenderTargetBitmap (anti-aliased rounded corners, text and vector icons), and
/// presented through a separate WS_EX_LAYERED popup with UpdateLayeredWindow. Opacity and
/// fades scale only that layer's constant alpha, so the rounded edge stays smooth at every
/// transparency level and on both Windows 10 and Windows 11.
/// </summary>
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
    private readonly OsdOverlayWindow _overlay;
    private double _fadeFrom, _fadeTo, _fadeDuration, _fadeElapsed;
    private long _fadeStartTick;
    private bool _fadeIn;
    private int _animationVersion;
    private int _fadeVersion;
    private int _renderVersion;
    private int _opacityPercent = SettingRanges.OsdOpacityPercent.Default;
    private byte _windowAlpha;
    private bool _shown;
    private bool _closed;
    private bool _overlayVisible;
    private double _cardWidthDip = OsdLayout.InitialWidthDip, _cardHeightDip = OsdLayout.CardHeightDip;
    private (int X, int Y, int Width, int Height) _lastPlace;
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
            HideImmediate();
            return;
        }
        byte alpha = OsdGeometry.WindowAlpha(_opacityPercent);
        if (!_shown) return;
        if (_fadeTimer.IsRunning)
        {
            if (_fadeIn) _fadeTo = alpha;
            else FadeTo(_windowAlpha, alpha, OsdLayout.FadeInMs, fadeIn: true);
            return;
        }
        ApplyOverlayAlpha(alpha);
    }

    private void ApplyOverlayAlpha(byte alpha)
    {
        if (!_overlayVisible) return;
        if (_overlay.Present(_lastPlace, alpha)) _windowAlpha = alpha;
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
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = OsdLayout.TextMaxWidthDip,
        };
        OpticalText.SetCenter(_title, true);
        _subtitle = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xB4, 0xBD, 0xCA)),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = OsdLayout.TextMaxWidthDip,
        };
        OpticalText.SetCenter(_subtitle, true);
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
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        // The render host root stays transparent: everything outside the rounded card must
        // carry alpha 0 so the per-pixel layered overlay shows clean anti-aliased corners.
        _root = new Grid();
        _root.Children.Add(_card);
        Content = _root;
        WindowHelper.Configure(this, (int)OsdLayout.InitialWidthDip, (int)OsdLayout.CardHeightDip, resizable: false, showInTaskbar: false, showMinimize: false,
            center: false, backdrop: false, border: false, layered: false);
        WindowHelper.Resize(this, 520, 160);
        _fadeTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.OsdFadeFrameMs), OnFadeTick);
        _overlay = new OsdOverlayWindow();
        ShowRenderHost();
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
            _closed = true;
            _shown = false;
            _renderVersion++;
            _fadeTimer.Stop();
            SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (_xamlRoot is not null) _xamlRoot.Changed -= OnXamlRootChanged;
            _overlay.Dispose();
        };
    }

    /// <summary>
    /// Keeps the WinUI render host alive offscreen with no activation and no taskbar/Alt+Tab
    /// presence. It is only a render source; the visible OSD is the native overlay window.
    /// </summary>
    private void ShowRenderHost()
    {
        IntPtr hwnd = WindowHelper.GetHwnd(this);
        if (hwnd == IntPtr.Zero) return;
        try
        {
            AppWindow.IsShownInSwitchers = false;
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow | WsExTransparent);
            SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, 0, 0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
            AppWindow.Show(false);
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, 0, 0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
            WindowHelper.ApplyBorderlessChrome(this);
        }
        catch { }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        UiThread.Post(() => { if (!_closed && _shown) _ = RenderCurrentAsync(); });

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        double scale = sender.RasterizationScale;
        if (Math.Abs(scale - _lastRasterizationScale) < 0.001) return;
        _lastRasterizationScale = scale;
        if (!_closed && _shown) UiThread.Post(() => { if (!_closed && _shown) _ = RenderCurrentAsync(); });
    }

    private void OnFadeTick()
    {
        _fadeElapsed = Environment.TickCount64 - _fadeStartTick;
        double t = Math.Clamp(_fadeElapsed / Math.Max(1, _fadeDuration), 0, 1);
        double eased = _fadeIn ? 1 - Math.Pow(1 - t, 3) : Math.Pow(t, 3);
        ApplyOverlayAlpha((byte)Math.Round(_fadeFrom + (_fadeTo - _fadeFrom) * eased));
        if (t < 1) return;
        _fadeTimer.Stop();
        if (!_fadeIn && _shown && _animationVersion == _fadeVersion)
            HideOverlayWindow();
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
        ApplyOverlayAlpha((byte)from);
        if (milliseconds <= 0)
        {
            ApplyOverlayAlpha((byte)to);
            if (!fadeIn) HideOverlayWindow();
            return;
        }
        _fadeStartTick = Environment.TickCount64;
        _fadeTimer.Start();
    }

    public void ShowContent(string title, string subtitle, VectorIconKind glyph, bool disabled = false)
    {
        if (_closed) return;
        if (_opacityPercent <= 0)
        {
            HideImmediate();
            return;
        }
        _animationVersion++;
        _shown = true;
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        ApplyIcon(glyph);
        ApplyDisabled(disabled);
        _iconBadge.Visibility = glyph == VectorIconKind.None ? Visibility.Collapsed : Visibility.Visible;
        _ = RenderCurrentAsync();
    }

    private async Task RenderCurrentAsync()
    {
        int version = ++_renderVersion;
        try
        {
            if (_closed || !_shown) return;
            MeasureCard();
            if (!TryComputePlacement(out var place)) return;
            // RenderAsync treats scaledWidth/Height as DIPs and multiplies them by the
            // XamlRoot rasterization scale. Passing the physical pixel size here would
            // apply the DPI scale twice: the bitmap becomes scale times larger than the
            // overlay window and the card is clipped at the right and bottom. Convert the
            // target pixel rectangle back to the render host's DIP space first.
            double hostScale = _card.XamlRoot?.RasterizationScale ?? 0;
            if (!(hostScale > 0.01)) hostScale = WindowHelper.GetScale(this);
            if (!(hostScale > 0.01)) hostScale = _lastRasterizationScale;
            if (!(hostScale > 0.01)) hostScale = 1.0;
            int renderWidth = Math.Max(1, (int)Math.Round(place.Width / hostScale));
            int renderHeight = Math.Max(1, (int)Math.Round(place.Height / hostScale));
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(_card, renderWidth, renderHeight);
            var buffer = await bitmap.GetPixelsAsync();
            if (_closed || version != _renderVersion || !_shown) return;
            byte[] pixels = buffer.ToArray();
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
            if (width <= 0 || height <= 0 || !_overlay.SetBitmap(pixels, width, height)) return;
            if (width != place.Width || height != place.Height)
            {
                // Rounding at fractional DPI scales can leave a one-pixel difference; keep
                // the bitmap and layered window identical and anchored to the same center.
                place = (place.X - (width - place.Width) / 2, place.Y - (height - place.Height), width, height);
            }
            _lastPlace = place;
            if (!_overlayVisible)
            {
                if (!_overlay.Show(place, 0)) return;
                _overlayVisible = true;
                _windowAlpha = 0;
                FadeTo(0, OsdGeometry.WindowAlpha(_opacityPercent), OsdLayout.FadeInMs, fadeIn: true);
                return;
            }
            byte target = OsdGeometry.WindowAlpha(_opacityPercent);
            if (_fadeTimer.IsRunning)
            {
                if (!_fadeIn) FadeTo(_windowAlpha, target, OsdLayout.FadeInMs, fadeIn: true);
                else _fadeTo = target;
                return;
            }
            _overlay.Present(place, _windowAlpha);
            if (_windowAlpha < target)
            {
                FadeTo(_windowAlpha, target, OsdLayout.FadeInMs, fadeIn: true);
                return;
            }
            ApplyOverlayAlpha(target);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("OSD render failed", ex);
        }
    }

    private void MeasureCard()
    {
        _card.Width = double.NaN;
        _card.Height = double.NaN;
        _card.InvalidateMeasure();
        _card.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = OsdGeometry.ClampCardSize(_card.DesiredSize.Width, _card.DesiredSize.Height);
        _cardWidthDip = size.Width;
        _cardHeightDip = size.Height;
        _card.Width = size.Width;
        _card.Height = size.Height;
        _root.UpdateLayout();
    }

    private bool TryComputePlacement(out (int X, int Y, int Width, int Height) place)
    {
        place = default;
        IntPtr monitor = ResolveTargetMonitor(_overlay.Hwnd, out double scale);
        if (monitor == IntPtr.Zero) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(monitor, ref info)) return false;
        var work = new System.Drawing.Rectangle(
            info.rcWork.Left, info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
        place = OsdGeometry.BottomCenter(work, _cardWidthDip, _cardHeightDip, scale);
        return true;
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
        if (!_overlayVisible)
        {
            HideImmediate();
            return;
        }
        FadeTo(_windowAlpha, 0, OsdLayout.FadeOutMs, fadeIn: false);
    }

    public void HideImmediate()
    {
        _animationVersion++;
        _renderVersion++;
        _fadeTimer.Stop();
        _fadeFrom = _fadeTo = 0;
        HideOverlayWindow();
    }

    private void HideOverlayWindow()
    {
        _overlay.Hide();
        _overlayVisible = false;
        _windowAlpha = 0;
        _shown = false;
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

    private const int GwlExStyle = WindowsNative.GwlExStyle;
    private const int WsExNoActivate = WindowsNative.WsExNoActivate;
    private const int WsExToolWindow = WindowsNative.WsExToolWindow;
    private const int WsExTransparent = WindowsNative.WsExTransparent;
    private const uint LwaAlpha = WindowsNative.LwaAlpha;
    private const uint MonitorDefaultToNearest = WindowsNative.MonitorDefaultToNearest;
    private const uint MonitorDefaultToPrimary = WindowsNative.MonitorDefaultToPrimary;
    private const int MdtEffectiveDpi = WindowsNative.MdtEffectiveDpi;
    private const uint SwpNoSize = WindowsNative.SwpNoSize;
    private const uint SwpNoZOrder = WindowsNative.SwpNoZOrder;
    private const uint SwpNoActivate = WindowsNative.SwpNoActivate;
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
}

/// <summary>
/// Per-pixel-alpha layered popup that presents the rendered OSD card. UpdateLayeredWindow
/// keeps the anti-aliased alpha of the rendered rounded corners, and SourceConstantAlpha
/// applies opacity and fades without touching the card pixels. The window is click-through,
/// never activates and never appears in the taskbar or Alt+Tab.
/// </summary>
internal sealed class OsdOverlayWindow : IDisposable
{
    private const int WmEraseBkgnd = 0x0014;
    private const int WmMouseActivate = 0x0021;
    private const int WmNcHitTest = 0x0084;
    private const int MaNoActivate = 3;
    private const int HtTransparent = -1;
    private const int WsExTopMost = 0x00000008;
    private const int WsExLayered = WindowsNative.WsExLayered;
    private const int WsExTransparent = WindowsNative.WsExTransparent;
    private const int WsExToolWindow = WindowsNative.WsExToolWindow;
    private const int WsExNoActivate = WindowsNative.WsExNoActivate;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int SwShowNoActivate = WindowsNative.SwShowNoActivate;
    private const int SwHide = 0;
    private const uint SwpNoActivate = WindowsNative.SwpNoActivate;
    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;

    private static readonly object ClassGate = new();
    private static WndProc? _wndProc;
    private static string? _className;

    private readonly IntPtr _hwnd;
    private IntPtr _memoryDc;
    private IntPtr _bitmap;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _width;
    private int _height;
    private bool _disposed;

    public IntPtr Hwnd => _hwnd;

    public OsdOverlayWindow() => _hwnd = CreateOverlayWindow();

    private static IntPtr CreateOverlayWindow()
    {
        lock (ClassGate)
        {
            if (_className is null)
            {
                _wndProc = OverlayProc;
                IntPtr instance = GetModuleHandleW(null);
                string name = "ClevoOpenControl.OsdOverlay." + Environment.ProcessId;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = instance,
                    lpszClassName = name,
                };
                if (RegisterClassExW(ref wc) == 0) return IntPtr.Zero;
                _className = name;
            }
            return CreateWindowExW(
                WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost,
                _className, string.Empty, WsPopup, -32000, -32000, 1, 1,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        }
    }

    private static IntPtr OverlayProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) => msg switch
    {
        WmNcHitTest => new IntPtr(HtTransparent),
        WmMouseActivate => new IntPtr(MaNoActivate),
        WmEraseBkgnd => new IntPtr(1),
        _ => DefWindowProcW(hwnd, msg, wParam, lParam),
    };

    /// <summary>Copies a premultiplied BGRA pixel buffer into the layered window's DIB.</summary>
    public bool SetBitmap(byte[] pixels, int width, int height)
    {
        if (_disposed || _hwnd == IntPtr.Zero || width <= 0 || height <= 0) return false;
        if (pixels.Length < width * height * 4) return false;
        if (width != _width || height != _height || _memoryDc == IntPtr.Zero)
        {
            ReleaseBitmap();
            IntPtr screen = GetDC(IntPtr.Zero);
            _memoryDc = CreateCompatibleDC(screen);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            if (_memoryDc == IntPtr.Zero) return false;
            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0,
                },
            };
            _bitmap = CreateDIBSection(_memoryDc, ref info, 0, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || _bits == IntPtr.Zero)
            {
                ReleaseBitmap();
                return false;
            }
            _oldBitmap = SelectObject(_memoryDc, _bitmap);
            _width = width;
            _height = height;
        }
        Marshal.Copy(pixels, 0, _bits, width * height * 4);
        return true;
    }

    public bool Present((int X, int Y, int Width, int Height) place, byte alpha)
    {
        if (_disposed || _hwnd == IntPtr.Zero || _memoryDc == IntPtr.Zero || _bitmap == IntPtr.Zero) return false;
        if (place.Width <= 0 || place.Height <= 0) return false;
        IntPtr screen = GetDC(IntPtr.Zero);
        var destination = new POINT { X = place.X, Y = place.Y };
        var size = new SIZE { Width = place.Width, Height = place.Height };
        var source = new POINT();
        var blend = new BLENDFUNCTION
        {
            BlendOp = AcSrcOver,
            BlendFlags = 0,
            SourceConstantAlpha = alpha,
            AlphaFormat = AcSrcAlpha,
        };
        bool ok = UpdateLayeredWindow(_hwnd, screen, ref destination, ref size, _memoryDc, ref source, 0, ref blend, UlwAlpha);
        if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        return ok;
    }

    public bool Show((int X, int Y, int Width, int Height) place, byte alpha)
    {
        if (!Present(place, alpha)) return false;
        ShowWindow(_hwnd, SwShowNoActivate);
        SetWindowPos(_hwnd, new IntPtr(-1), place.X, place.Y, place.Width, place.Height, SwpNoActivate);
        return true;
    }

    public void Hide()
    {
        if (!_disposed && _hwnd != IntPtr.Zero) ShowWindow(_hwnd, SwHide);
    }

    private void ReleaseBitmap()
    {
        if (_memoryDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_memoryDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }
        if (_bitmap != IntPtr.Zero)
        {
            DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
        }
        if (_memoryDc != IntPtr.Zero)
        {
            DeleteDC(_memoryDc);
            _memoryDc = IntPtr.Zero;
        }
        _bits = IntPtr.Zero;
        _width = _height = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseBitmap();
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowTitle, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
}
