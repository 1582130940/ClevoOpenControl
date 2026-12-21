// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Illustrated 6-row Clevo per-key keyboard deck. Keycaps are blank blocks laid out from the
/// 120-LED matrix geometry (no printed legends). Supports animated lighting effects and, when
/// per-key editing is active, click/drag painting of individual key colors.
/// </summary>
public sealed class KeyboardLightingPreview : FrameworkElement
{
    private const int LedCount = 120;
    private const int IdlePollIntervalMs = 500;
    private readonly DispatcherTimer _sleepTimer;
    private Window? _window;
    private double _phase; // animation clock in seconds
    private long _lastRenderTick;
    private bool _renderHooked;
    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;
    private bool _painting;
    private KeyShape[] _shapes = Array.Empty<KeyShape>();
    private double _shapesWidth;
    private double _shapesHeight;
    private int _shapesZoneCount = -1;
    private bool _themeResolved;
    private bool _darkTheme;

    private readonly struct KeyShape
    {
        public Rect GlowRect { get; init; }
        public Rect BevelRect { get; init; }
        public Rect FaceRect { get; init; }
        public Rect GlossRect { get; init; }
        public double Radius { get; init; }
        public double GlowRadius { get; init; }
        public double GlossRadius { get; init; }
        public int Led { get; init; }
        public double XNorm { get; init; }
        public double YNorm { get; init; }
        public int Zone { get; init; }
        public int[] Leds { get; init; }
    }

    private bool _whiteOnly;
    private int _brightnessMax = 4;
    public KeyboardEffect PreviewEffect { get; set; } = KeyboardEffect.Custom;
    public int ColorRgb { get; set; } = 0x0000FF;
    public int Brightness { get; set; } = 2;
    public int Speed { get; set; } = 2;
    public bool IsPerKey { get; set; } = true;
    public bool RandomVariant { get; set; }
    public int ZoneCount { get; set; } = 4;
    public int[]? ZoneColors { get; set; }

    /// <summary>When true, renders and edits <see cref="PerKeyColors"/> instead of an animated effect.</summary>
    public bool EditingPerKey { get; set; }
    public int PaintColor { get; set; } = 0x0000FF;
    public int[]? PerKeyColors { get; set; }
    public event EventHandler? PerKeyChanged;

    public KeyboardLightingPreview()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        Focusable = false;
        _sleepTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(IdlePollIntervalMs) };
        _sleepTimer.Tick += (_, _) => UpdateAnimationState();
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window is not null)
            {
                _window.StateChanged += OnWindowStateChanged;
                _window.Activated += OnWindowStateChanged;
                _window.Deactivated += OnWindowStateChanged;
            }
            ThemeService.ThemeApplied += OnThemeApplied;
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            IsVisibleChanged += OnIsVisibleChanged;
            UpdateAnimationState();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
            {
                _window.StateChanged -= OnWindowStateChanged;
                _window.Activated -= OnWindowStateChanged;
                _window.Deactivated -= OnWindowStateChanged;
            }
            _window = null;
            ThemeService.ThemeApplied -= OnThemeApplied;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            IsVisibleChanged -= OnIsVisibleChanged;
            StopRenderLoop();
            _sleepTimer.Stop();
        };
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateAnimationState();

    private void OnWindowStateChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(UpdateAnimationState);

    private void StartRenderLoop()
    {
        if (_renderHooked) return;
        _lastRenderTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        _renderHooked = true;
    }

    private void StopRenderLoop()
    {
        if (!_renderHooked) return;
        CompositionTarget.Rendering -= OnRendering;
        _renderHooked = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!IsAnimated) { StopRenderLoop(); return; }
        if (IsLightingAsleepNow())
        {
            // Pause the preview together with the keyboard/light bar sleep timer and poll slowly.
            StopRenderLoop();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastRenderTick) / (double)Stopwatch.Frequency;
        _lastRenderTick = now;
        if (dt > 0.2) dt = 0.2;
        _phase += dt;
        InvalidateVisual();
    }

    private static bool IsLightingAsleepNow()
    {
        try { return AppServices.Hardware.IsLightingAsleep; }
        catch { return false; }
    }

    /// <summary>Only dynamic effects redraw each composited frame; static/custom/off states stay idle.</summary>
    private bool IsAnimated =>
        !_whiteOnly && SystemParameters.ClientAreaAnimation && IsVisible &&
        _window is { IsActive: true, WindowState: not WindowState.Minimized } &&
        (!EditingPerKey || PreviewEffect == KeyboardEffect.Blink) && Brightness > 0 &&
        PreviewEffect is not (KeyboardEffect.Custom or KeyboardEffect.Fn);

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        _themeResolved = false;
        InvalidateVisual();
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Dispatcher.BeginInvoke(UpdateAnimationState);
    }

    private void UpdateAnimationState()
    {
        if (IsAnimated && !IsLightingAsleepNow())
        {
            _sleepTimer.Stop();
            StartRenderLoop();
        }
        else if (IsAnimated)
        {
            StopRenderLoop();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
        }
        else
        {
            StopRenderLoop();
            _sleepTimer.Stop();
            if (!IsVisible) _phase = 0;
            InvalidateVisual();
        }
    }

    public void UpdateWhitePreview(int brightness, int maximum)
    {
        _whiteOnly = true;
        _brightnessMax = Math.Clamp(maximum, 1, 5);
        Brightness = Math.Clamp(brightness, 0, _brightnessMax);
        PreviewEffect = KeyboardEffect.Custom;
        ColorRgb = 0xFFFFFF;
        Speed = ZoneCount = 1;
        ZoneColors = null;
        IsPerKey = RandomVariant = false;
        SetPerKeyEditing(null, ColorRgb, false);
    }

    public void UpdatePreview(KeyboardEffect effect, int colorRgb, int brightness, int speed, bool perKey, bool randomVariant)
    {
        _whiteOnly = false;
        _brightnessMax = 4;
        PreviewEffect = effect;
        ColorRgb = colorRgb;
        Brightness = Math.Clamp(brightness, 0, _brightnessMax);
        Speed = Math.Clamp(speed, 1, 3);
        IsPerKey = perKey;
        RandomVariant = randomVariant;
        UpdateAnimationState();
        InvalidateVisual();
    }

    public void SetPerKeyEditing(int[]? colors, int paintColor, bool editing)
    {
        PerKeyColors = colors;
        PaintColor = paintColor & 0xFFFFFF;
        EditingPerKey = editing;
        UpdateAnimationState();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!EditingPerKey || PerKeyColors is null) return;
        _painting = true;
        CaptureMouse();
        PaintAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_painting || !EditingPerKey || PerKeyColors is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndPaint(); return; }
        PaintAt(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_painting) return;
        EndPaint();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _painting = false;
        base.OnLostMouseCapture(e);
    }

    private void EndPaint()
    {
        _painting = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void PaintAt(Point point)
    {
        if (PerKeyColors is null || _scale <= 0) return;
        double x = (point.X - _offsetX) / _scale;
        double y = (point.Y - _offsetY) / _scale;
        bool changed = false;
        foreach (var key in PerKeyLayout.Keys)
        {
            if (x < key.X || x > key.X + key.Width || y < key.Y || y > key.Y + key.Height) continue;
            foreach (int led in key.Leds)
            {
                if (led < 0 || led >= LedCount) continue;
                if (PerKeyColors[led] != PaintColor)
                {
                    PerKeyColors[led] = PaintColor;
                    changed = true;
                }
            }
            break;
        }
        if (!changed) return;
        InvalidateVisual();
        PerKeyChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width)
            ? PerKeyLayout.Width
            : Math.Max(120, availableSize.Width);
        double natural = width * PerKeyLayout.Height / PerKeyLayout.Width + 12;
        double height = double.IsInfinity(availableSize.Height) ? natural : Math.Min(availableSize.Height, natural);
        return new Size(width, Math.Max(64, height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;

        double padX = Math.Max(6, w * 0.02);
        double padY = Math.Max(4, h * 0.03);
        double availW = w - padX * 2;
        double availH = h - padY * 2;
        if (availW <= 10 || availH <= 10) return;
        _scale = Math.Min(availW / PerKeyLayout.Width, availH / PerKeyLayout.Height);
        double drawnW = PerKeyLayout.Width * _scale;
        double drawnH = PerKeyLayout.Height * _scale;
        _offsetX = padX + (availW - drawnW) / 2;
        _offsetY = padY + (availH - drawnH) / 2;
        EnsureShapes(w, h);

        double time = _phase * (0.65 + 0.35 * Speed);
        bool lit = Brightness > 0;
        double brightnessScale = Brightness / (double)_brightnessMax;
        Color baseColor = ColorFromRgb(ColorRgb);
        if (!_themeResolved)
        {
            _darkTheme = IsDarkTheme();
            _themeResolved = true;
        }
        bool dark = _darkTheme;
        Color deckDim = dark ? Color.FromRgb(0x27, 0x2B, 0x33) : Color.FromRgb(0xE7, 0xEB, 0xF2);
        Color bevelColor = dark ? Color.FromRgb(0x0D, 0x0F, 0x13) : Color.FromRgb(0xC8, 0xCF, 0xDA);
        Color idleBorder = dark ? Color.FromRgb(0x3A, 0x3F, 0x49) : Color.FromRgb(0xB5, 0xBD, 0xCA);
        // Static per-key editing renders the matrix directly; Blink (custom variant) keeps
        // animating the on/off phase while using each key's matrix colour.
        int[]? perKey = EditingPerKey && PreviewEffect == KeyboardEffect.Custom ? PerKeyColors : null;

        // When the host-driven blink engine is running, mirror its actual on/off state and
        // per-LED colours so the preview never lags behind the keyboard.
        bool hwBlink = false;
        bool hwBlinkOn = false;
        int[]? hwBlinkFrame = null;
        if (PreviewEffect == KeyboardEffect.Blink && IsPerKey)
        {
            try
            {
                hwBlink = AppServices.Hardware.TryGetPerKeyBlinkFrame(out hwBlinkOn, out var frame) && frame.Length >= 120;
                if (hwBlink) hwBlinkFrame = frame;
            }
            catch { hwBlink = false; }
        }

        var shapes = _shapes;
        for (int si = 0; si < shapes.Length; si++)
        {
            ref readonly var shape = ref shapes[si];
            var leds = shape.Leds;
            Color litColor;
            double intensity;
            if (_whiteOnly)
            {
                litColor = Colors.White;
                intensity = brightnessScale;
            }
            else if (hwBlink && hwBlinkFrame is not null)
            {
                litColor = AverageKeyColor(hwBlinkFrame, leds);
                bool black = litColor.R == 0 && litColor.G == 0 && litColor.B == 0;
                intensity = (!lit || !hwBlinkOn || black) ? 0 : (0.55 + 0.45 * brightnessScale);
            }
            else if (perKey is not null)
            {
                litColor = AverageKeyColor(perKey, leds);
                intensity = (litColor.R == 0 && litColor.G == 0 && litColor.B == 0) ? 0 : (lit ? 0.55 + 0.45 * brightnessScale : 0);
            }
            else
            {
                Color zoneBase = baseColor;
                if (!IsPerKey && ZoneColors is not null && shape.Zone < ZoneColors.Length)
                    zoneBase = ColorFromRgb(ZoneColors[shape.Zone]);
                litColor = EvaluateColor(shape.Led, shape.Zone, shape.XNorm, shape.YNorm, time, zoneBase, out intensity);
                if (PreviewEffect == KeyboardEffect.Blink && !RandomVariant && IsPerKey && PerKeyColors is not null)
                {
                    litColor = AverageKeyColor(PerKeyColors, leds);
                    if (litColor.R == 0 && litColor.G == 0 && litColor.B == 0) intensity = 0;
                }
                intensity = Math.Clamp(intensity, 0, 1);
                if (!lit) intensity = 0;
            }

            if (intensity > 0.04)
            {
                var glow = Color.FromArgb((byte)(58 * intensity), litColor.R, litColor.G, litColor.B);
                dc.DrawRoundedRectangle(UiRenderCache.Brush(glow), null, shape.GlowRect, shape.GlowRadius, shape.GlowRadius);
            }
            dc.DrawRoundedRectangle(UiRenderCache.Brush(bevelColor), null, shape.BevelRect, shape.Radius, shape.Radius);

            Color faceBase = _whiteOnly ? Blend(deckDim, Colors.White, brightnessScale) :
                intensity > 0.02 ? Blend(deckDim, litColor, 0.26 + 0.70 * intensity) : deckDim;
            if (lit && !_whiteOnly) faceBase = ScaleValue(faceBase, 0.78 + 0.22 * brightnessScale);
            dc.DrawRoundedRectangle(UiRenderCache.Brush(faceBase), null, shape.FaceRect, shape.Radius, shape.Radius);
            // Glossy top highlight replaces a per-key LinearGradientBrush allocation each frame.
            dc.DrawRoundedRectangle(UiRenderCache.Brush(Color.FromArgb((byte)Math.Clamp(22 + 26 * intensity, 0, 255), 255, 255, 255)),
                null, shape.GlossRect, shape.GlossRadius, shape.GlossRadius);
            Color border = intensity > 0.02
                ? Color.FromArgb((byte)Math.Clamp(70 + 150 * intensity, 0, 255), litColor.R, litColor.G, litColor.B)
                : idleBorder;
            dc.DrawRoundedRectangle(null, UiRenderCache.Pen(border, 1), shape.FaceRect, shape.Radius, shape.Radius);
        }
    }

    private void EnsureShapes(double w, double h)
    {
        int zoneCount = Math.Clamp(ZoneCount, 1, 6);
        if (_shapes.Length > 0 && Math.Abs(_shapesWidth - w) < 0.01 &&
            Math.Abs(_shapesHeight - h) < 0.01 && _shapesZoneCount == zoneCount)
            return;
        var keys = PerKeyLayout.Keys;
        var shapes = new KeyShape[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var rect = new Rect(_offsetX + key.X * _scale, _offsetY + key.Y * _scale, key.Width * _scale, key.Height * _scale);
            double radius = Math.Min(7 * _scale, rect.Height * 0.24);
            int led = key.Leds.Length > 0 ? key.Leds[0] : 0;
            double xNorm = Math.Clamp((key.X + key.Width * 0.5) / PerKeyLayout.Width, 0, 1);
            double yNorm = Math.Clamp(led / 20.0 / 5.0, 0, 1);
            int zone = Math.Min(zoneCount - 1, (int)(xNorm * zoneCount));
            var faceRect = new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(1, rect.Width - 1), Math.Max(1, rect.Height - 3.5));
            shapes[i] = new KeyShape
            {
                GlowRect = new Rect(rect.X - 2, rect.Y - 1.5, rect.Width + 4, rect.Height + 4),
                BevelRect = new Rect(rect.X + 0.5, rect.Y + 2.5, Math.Max(1, rect.Width - 1), Math.Max(1, rect.Height - 2)),
                FaceRect = faceRect,
                GlossRect = new Rect(faceRect.X + 1, faceRect.Y + 1, Math.Max(1, faceRect.Width - 2), Math.Max(1, faceRect.Height * 0.34)),
                Radius = radius,
                GlowRadius = radius + 2,
                GlossRadius = Math.Max(1, radius * 0.7),
                Led = led,
                XNorm = xNorm,
                YNorm = yNorm,
                Zone = zone,
                Leds = key.Leds,
            };
        }
        _shapes = shapes;
        _shapesWidth = w;
        _shapesHeight = h;
        _shapesZoneCount = zoneCount;
    }

    private static Color AverageKeyColor(int[] colors, int[] leds)
    {
        if (leds.Length == 0) return Colors.Black;
        int r = 0, g = 0, b = 0, n = 0;
        foreach (int led in leds)
        {
            if (led < 0 || led >= colors.Length) continue;
            int rgb = colors[led];
            r += (rgb >> 16) & 0xFF;
            g += (rgb >> 8) & 0xFF;
            b += rgb & 0xFF;
            n++;
        }
        return n == 0 ? Colors.Black : Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    private Color EvaluateColor(int index, int zone, double xNorm, double yNorm, double time, Color baseColor, out double intensity)
    {
        double bright = Brightness <= 0 ? 0 : 0.35 + 0.65 * (Brightness / 4.0);
        int zoneCount = Math.Clamp(ZoneCount, 1, 6);
        int effIndex = IsPerKey ? index : 4096 + zone;
        double effX = IsPerKey ? xNorm : (zone + 0.5) / zoneCount;

        switch (PreviewEffect)
        {
            case KeyboardEffect.Wave:
                intensity = bright;
                return Hsv((effX * 250 + time * 95) % 360, 0.82, 1.0);
            case KeyboardEffect.Breathe:
                {
                    double pulse = 0.5 + 0.5 * Math.Sin(time * 2.4);
                    intensity = bright * (0.30 + 0.70 * pulse);
                    return RandomVariant ? Hsv((time * 45 + effX * 180) % 360, 0.82, 1.0) : baseColor;
                }
            case KeyboardEffect.Scan:
                {
                    double band = (time * 0.42) % 1.25 - 0.12;
                    double d = Math.Abs(effX - band);
                    double bandIntensity = 0.16 + 0.84 * Math.Exp(-(d * d) / 0.012);
                    intensity = bright * bandIntensity;
                    return baseColor;
                }
            case KeyboardEffect.Blink:
                {
                    double phase = (time * 1.55) % 1.0;
                    bool on = phase < 0.52;
                    intensity = on ? bright : 0.06;
                    if (!on) return baseColor;
                    return RandomVariant ? Hsv(Hash(effIndex, (int)(time * 1.25)) * 360, 0.84, 1.0) : baseColor;
                }
            case KeyboardEffect.Random:
                {
                    int tick = (int)(time * 1.4);
                    intensity = bright;
                    return Hsv(Hash(effIndex, tick) * 360, 0.82, 1.0);
                }
            case KeyboardEffect.Ripple:
                {
                    double dx = effX - 0.5;
                    double dy = yNorm - 0.4;
                    double dist = Math.Sqrt(dx * dx * 1.5 + dy * dy * 2.4);
                    double wave = 0.5 + 0.5 * Math.Sin(dist * 18 - time * 4.4);
                    intensity = bright * (0.20 + 0.80 * wave);
                    return RandomVariant ? Hsv((dist * 260 + time * 55) % 360, 0.82, 1.0) : baseColor;
                }
            case KeyboardEffect.Snake:
                {
                    double head = (time * 3.1) % Math.Max(1, IsPerKey ? 96 : 4);
                    double delta = ((head - (IsPerKey ? index : zone)) % (IsPerKey ? 96 : zoneCount) + (IsPerKey ? 96 : zoneCount)) % (IsPerKey ? 96 : zoneCount);
                    double tail = Math.Max(0, 1.0 - delta / (IsPerKey ? 11.0 : 2.6));
                    intensity = bright * (0.10 + 0.90 * tail * tail);
                    return baseColor;
                }
            case KeyboardEffect.Fn:
                {
                    bool isFn = index == 81;
                    intensity = isFn ? bright : bright * 0.12;
                    return isFn ? baseColor : Color.FromRgb(0x55, 0x5B, 0x66);
                }
            case KeyboardEffect.FadeInOut:
                {
                    double fade = 0.5 + 0.5 * Math.Sin(time * 2.0);
                    intensity = bright * (0.20 + 0.80 * fade);
                    return RandomVariant ? Hsv((time * 40 + effX * 90) % 360, 0.80, 1.0) : baseColor;
                }
            default:
                intensity = bright;
                return baseColor;
        }
    }

    private static Color ColorFromRgb(int rgb) =>
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static double Hash(int a, int b)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        uint mixed = h ^ (h >> 16);
        return (mixed & 0xFFFF) / 65535.0;
    }

    private static Color Hsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
        double m = value - c;
        double r, g, b;
        if (hue < 60) { r = c; g = x; b = 0; }
        else if (hue < 120) { r = x; g = c; b = 0; }
        else if (hue < 180) { r = 0; g = c; b = x; }
        else if (hue < 240) { r = 0; g = x; b = c; }
        else if (hue < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return Color.FromRgb((byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255), (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    private static Color Lighten(Color c, double amount) => Blend(c, Colors.White, amount);
    private static Color Darken(Color c, double amount) => Blend(c, Colors.Black, amount);
    private static Color ScaleValue(Color c, double factor) =>
        Color.FromRgb((byte)Math.Clamp(c.R * factor, 0, 255), (byte)Math.Clamp(c.G * factor, 0, 255), (byte)Math.Clamp(c.B * factor, 0, 255));

    private bool IsDarkTheme()
    {
        try
        {
            if (Application.Current?.TryFindResource("ApplicationBackgroundBrush") is SolidColorBrush brush)
            {
                Color c = brush.Color;
                return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) < 128;
            }
        }
        catch { }
        return false;
    }
}
