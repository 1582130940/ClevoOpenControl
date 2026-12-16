// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ClevoOpenControl.Services;

/// <summary>Topmost, non-activating on-screen display overlay used for hotkey and lock-key feedback.</summary>
public sealed class OsdService : IDisposable
{
    private OsdWindow? _window;
    private readonly DispatcherTimer _hideTimer;
    private readonly LowLevelKeyboardHook _hook;
    private bool _enabled;

    public event EventHandler? CapsLockPressed;

    public OsdService()
    {
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); _window?.Hide(); };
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
            if (value) _hook.Install();
            else _hook.Uninstall();
        }
    }

    public void Initialize()
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;
        app.Dispatcher.Invoke(() =>
        {
            if (_window is null)
            {
                _window = new OsdWindow();
                _window.Show();
                _window.Hide();
            }
        });
    }

    public void Show(string title, string subtitle = "", string glyph = "")
    {
        if (!_enabled) return;
        var app = System.Windows.Application.Current;
        if (app is null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            if (_window is null)
            {
                _window = new OsdWindow();
                _window.Show();
            }
            _window.SetContent(title, subtitle, glyph);
            _window.Show();
            _hideTimer.Stop();
            _hideTimer.Start();
        });
    }

    private void OnGlobalKeyUp(int vk)
    {
        if (!_enabled) return;
        switch (vk)
        {
            case 0x14: // Caps Lock
                bool caps = (GetKeyState(0x14) & 1) != 0;
                Show(caps ? "CAPS LOCK" : "CAPS LOCK", caps ? "ON" : "OFF", "A");
                CapsLockPressed?.Invoke(this, EventArgs.Empty);
                break;
            case 0x90: // Num Lock
                bool num = (GetKeyState(0x90) & 1) != 0;
                Show("NUM LOCK", num ? "ON" : "OFF", "1");
                break;
            case 0x91: // Scroll Lock
                bool scroll = (GetKeyState(0x91) & 1) != 0;
                Show("SCROLL LOCK", scroll ? "ON" : "OFF", "↕");
                break;
            case 0xAD: // Volume mute
                Show("VOLUME", "Mute", "🔇");
                break;
            case 0xAE:
                Show("VOLUME", "Down", "🔉");
                break;
            case 0xAF:
                Show("VOLUME", "Up", "🔊");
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

/// <summary>Borderless bottom-center OSD window.</summary>
public sealed class OsdWindow : Window
{
    private readonly TextBlock _title;
    private readonly TextBlock _subtitle;
    private readonly TextBlock _glyph;

    public OsdWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        IsHitTestVisible = false;

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 24, 28, 36)),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(22, 12, 22, 12),
            Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.45 },
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _glyph = new TextBlock
        {
            FontSize = 26, Foreground = new SolidColorBrush(Color.FromRgb(90, 200, 255)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), MinWidth = 26,
            TextAlignment = TextAlignment.Center,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        _subtitle = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 205)) };
        texts.Children.Add(_title);
        texts.Children.Add(_subtitle);
        panel.Children.Add(_glyph);
        panel.Children.Add(texts);
        border.Child = panel;
        Content = border;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(hwnd, GwlExStyle);
            SetWindowLong(hwnd, GwlExStyle, style | 0x08000000); // WS_EX_NOACTIVATE
            PositionBottomCenter();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) PositionBottomCenter(); };
    }

    public void SetContent(string title, string subtitle, string glyph)
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        _glyph.Text = glyph;
        _glyph.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PositionBottomCenter()
    {
        UpdateLayout();
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2.0;
        Top = area.Bottom - ActualHeight - 80;
    }

    private const int GwlExStyle = -20;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
