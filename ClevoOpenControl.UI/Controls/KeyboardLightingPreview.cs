// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Illustrated 6-row Clevo per-key keyboard deck. Keycaps are blank blocks laid out from the
/// 120-LED matrix geometry (no printed legends). Supports animated lighting effects and, when
/// per-key editing is active, click/drag painting of individual key colors.
/// </summary>
public sealed class KeyboardLightingPreview : Grid
{
    private const int LedCount = 120;
    private const int IdlePollIntervalMs = 500;
    private const int FrameIntervalMs = 30;

    private sealed class KeyVisual
    {
        public Rectangle Glow { get; init; } = null!;
        public Rectangle Bevel { get; init; } = null!;
        public Rectangle Face { get; init; } = null!;
        public Rectangle Gloss { get; init; } = null!;
        public int Led { get; init; }
        public double XNorm { get; init; }
        public double YNorm { get; init; }
        public int Zone { get; init; }
        public int[] Leds { get; init; } = Array.Empty<int>();
    }

    private readonly Canvas _keyCanvas = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _sleepTimer;

    private Window? _window;
    private bool _windowActivated;
    private double _phase; // animation clock in seconds
    private long _lastRenderTick;
    private double _scale = 1;
    private double _offsetX;
    private double _offsetY;
    private bool _painting;
    private Pointer? _capturedPointer;
    private KeyVisual[] _visuals = Array.Empty<KeyVisual>();
    private double _shapesWidth;
    private double _shapesHeight;
    private int _shapesZoneCount = -1;
    private bool _themeResolved;
    private bool _darkTheme;

    private bool _whiteOnly;
    private int _brightnessMax = 4;
    private KeyboardEffect _previewEffect = KeyboardEffect.Custom;
    private int _colorRgb = 0x0000FF;
    private int _brightness = 2;
    private int _speed = 2;
    private bool _isPerKey = true;
    private bool _randomVariant;
    private int _zoneCount = 4;
    private int[]? _zoneColors;
    private bool _editingPerKey;
    private int _paintColor = 0x0000FF;
    private int[]? _perKeyColors;

    public KeyboardEffect PreviewEffect
    {
        get => _previewEffect;
        set
        {
            if (_previewEffect == value) return;
            _previewEffect = value;
            OnVisualStateChanged();
        }
    }

    public int ColorRgb
    {
        get => _colorRgb;
        set
        {
            if (_colorRgb == value) return;
            _colorRgb = value;
            OnVisualStateChanged();
        }
    }

    public int Brightness
    {
        get => _brightness;
        set
        {
            if (_brightness == value) return;
            _brightness = value;
            OnVisualStateChanged();
        }
    }

    public int Speed
    {
        get => _speed;
        set
        {
            if (_speed == value) return;
            _speed = value;
            OnVisualStateChanged();
        }
    }

    public bool IsPerKey
    {
        get => _isPerKey;
        set
        {
            if (_isPerKey == value) return;
            _isPerKey = value;
            OnVisualStateChanged();
        }
    }

    public bool RandomVariant
    {
        get => _randomVariant;
        set
        {
            if (_randomVariant == value) return;
            _randomVariant = value;
            OnVisualStateChanged();
        }
    }

    public int ZoneCount
    {
        get => _zoneCount;
        set
        {
            if (_zoneCount == value) return;
            _zoneCount = value;
            OnVisualStateChanged();
        }
    }

    public int[]? ZoneColors
    {
        get => _zoneColors;
        set
        {
            _zoneColors = value;
            OnVisualStateChanged();
        }
    }

    /// <summary>When true, renders and edits <see cref="PerKeyColors"/> instead of an animated effect.</summary>
    public bool EditingPerKey
    {
        get => _editingPerKey;
        set
        {
            if (_editingPerKey == value) return;
            _editingPerKey = value;
            OnVisualStateChanged();
        }
    }

    public int PaintColor
    {
        get => _paintColor;
        set
        {
            if (_paintColor == value) return;
            _paintColor = value;
            OnVisualStateChanged();
        }
    }

    public int[]? PerKeyColors
    {
        get => _perKeyColors;
        set
        {
            _perKeyColors = value;
            OnVisualStateChanged();
        }
    }

    public event EventHandler? PerKeyChanged;

    public KeyboardLightingPreview()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _keyCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _keyCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_keyCanvas);

        _frameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FrameIntervalMs) };
        _frameTimer.Tick += (_, _) => OnFrameTick();
        _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdlePollIntervalMs) };
        _sleepTimer.Tick += (_, _) => OnSleepTick();

        RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateAnimationState());
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateVisuals();
        };
        ActualThemeChanged += (_, _) =>
        {
            _themeResolved = false;
            UpdateVisuals();
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        PointerCanceled += OnPointerCanceled;
    }

    /// <summary>Re-renders the preview from the current state (kept for callers that invalidate manually).</summary>
    public void InvalidateVisual() => UpdateVisuals();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        _window = WindowHelper.FindWindow(this);
        if (_window is not null)
        {
            _windowActivated = true;
            _window.Activated += OnWindowActivated;
            _window.VisibilityChanged += OnWindowVisibilityChanged;
        }
        ThemeService.ThemeApplied -= OnThemeApplied;
        ThemeService.ThemeApplied += OnThemeApplied;
        UpdateAnimationState();
        UpdateVisuals();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        ThemeService.ThemeApplied -= OnThemeApplied;
        StopFrameTimer();
        _sleepTimer.Stop();
    }

    private void DetachWindow()
    {
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
            _window.VisibilityChanged -= OnWindowVisibilityChanged;
        }
        _window = null;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _windowActivated = args.WindowActivationState != WindowActivationState.Deactivated;
        UiThread.Post(UpdateAnimationState);
    }

    private void OnWindowVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) =>
        UiThread.Post(UpdateAnimationState);

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        _themeResolved = false;
        UpdateVisuals();
    });

    private void UpdateClip()
    {
        double w = ActualWidth, h = ActualHeight;
        Clip = w > 0 && h > 0 ? new RectangleGeometry { Rect = new Rect(0, 0, w, h) } : null;
    }

    private void OnVisualStateChanged()
    {
        UpdateVisuals();
        if (IsLoaded) UpdateAnimationState();
    }

    private void StartFrameTimer()
    {
        if (_frameTimer.IsEnabled) return;
        _lastRenderTick = Stopwatch.GetTimestamp();
        _frameTimer.Start();
    }

    private void StopFrameTimer() => _frameTimer.Stop();

    private void OnFrameTick()
    {
        if (!IsAnimated) { UpdateAnimationState(); return; }
        if (IsLightingAsleepNow())
        {
            // Pause the preview together with the keyboard/light bar sleep timer and poll slowly.
            StopFrameTimer();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastRenderTick) / (double)Stopwatch.Frequency;
        _lastRenderTick = now;
        if (dt > 0.2) dt = 0.2;
        _phase += dt;
        UpdateVisuals();
    }

    private void OnSleepTick()
    {
        if (!IsLoaded)
        {
            _sleepTimer.Stop();
            return;
        }
        if (IsAnimated && !IsLightingAsleepNow())
        {
            _sleepTimer.Stop();
            StartFrameTimer();
        }
    }

    private static bool IsLightingAsleepNow()
    {
        try { return AppServices.Hardware.IsLightingAsleep; }
        catch { return false; }
    }

    /// <summary>Only dynamic effects redraw each frame; static/custom/off states stay idle.</summary>
    private bool IsAnimated =>
        !_whiteOnly && IsEffectivelyVisible() && IsWindowActive &&
        (!_editingPerKey || _previewEffect == KeyboardEffect.Blink) && _brightness > 0 &&
        _previewEffect is not (KeyboardEffect.Custom or KeyboardEffect.Fn);

    private bool IsWindowActive =>
        _window is null || (_windowActivated && _window.Visible && !WindowHelper.IsMinimized(_window));

    private bool IsEffectivelyVisible()
    {
        if (!IsLoaded || Visibility != Visibility.Visible) return false;
        DependencyObject? current = VisualTreeHelper.GetParent(this);
        while (current is not null)
        {
            if (current is UIElement element && element.Visibility != Visibility.Visible) return false;
            current = VisualTreeHelper.GetParent(current);
        }
        return true;
    }

    private void UpdateAnimationState()
    {
        if (IsAnimated && !IsLightingAsleepNow())
        {
            _sleepTimer.Stop();
            StartFrameTimer();
        }
        else if (IsAnimated)
        {
            StopFrameTimer();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
        }
        else
        {
            StopFrameTimer();
            if (IsLoaded)
            {
                if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
            }
            else _sleepTimer.Stop();
            if (!IsEffectivelyVisible()) _phase = 0;
            UpdateVisuals();
        }
    }

    public void UpdateWhitePreview(int brightness, int maximum)
    {
        _whiteOnly = true;
        _brightnessMax = Math.Clamp(maximum, 1, 5);
        _brightness = Math.Clamp(brightness, 0, _brightnessMax);
        _previewEffect = KeyboardEffect.Custom;
        _colorRgb = 0xFFFFFF;
        _speed = 1;
        _zoneCount = 1;
        _zoneColors = null;
        _isPerKey = false;
        _randomVariant = false;
        SetPerKeyEditing(null, _colorRgb, false);
    }

    public void UpdatePreview(KeyboardEffect effect, int colorRgb, int brightness, int speed, bool perKey, bool randomVariant)
    {
        _whiteOnly = false;
        _brightnessMax = 4;
        _previewEffect = effect;
        _colorRgb = colorRgb;
        _brightness = Math.Clamp(brightness, 0, _brightnessMax);
        _speed = Math.Clamp(speed, 1, 3);
        _isPerKey = perKey;
        _randomVariant = randomVariant;
        UpdateAnimationState();
        UpdateVisuals();
    }

    public void SetPerKeyEditing(int[]? colors, int paintColor, bool editing)
    {
        _perKeyColors = colors;
        _paintColor = paintColor & 0xFFFFFF;
        _editingPerKey = editing;
        UpdateAnimationState();
        UpdateVisuals();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_editingPerKey || _perKeyColors is null) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        _painting = true;
        CapturePointer(e.Pointer);
        _capturedPointer = e.Pointer;
        PaintAt(point.Position);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_painting || !_editingPerKey || _perKeyColors is null) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) { EndPaint(); return; }
        PaintAt(point.Position);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_painting) return;
        EndPaint();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _painting = false;
        _capturedPointer = null;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _painting = false;
        _capturedPointer = null;
    }

    private void EndPaint()
    {
        _painting = false;
        var pointer = _capturedPointer;
        _capturedPointer = null;
        if (pointer is not null) ReleasePointerCapture(pointer);
    }

    private void PaintAt(Point point)
    {
        if (_perKeyColors is null || _scale <= 0) return;
        double x = (point.X - _offsetX) / _scale;
        double y = (point.Y - _offsetY) / _scale;
        bool changed = false;
        foreach (var key in PerKeyLayout.Keys)
        {
            if (x < key.X || x > key.X + key.Width || y < key.Y || y > key.Y + key.Height) continue;
            foreach (int led in key.Leds)
            {
                if (led < 0 || led >= LedCount) continue;
                if (_perKeyColors[led] != _paintColor)
                {
                    _perKeyColors[led] = _paintColor;
                    changed = true;
                }
            }
            break;
        }
        if (!changed) return;
        UpdateVisuals();
        PerKeyChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width)
            ? PerKeyLayout.Width
            : Math.Max(120, availableSize.Width);
        double natural = width * PerKeyLayout.Height / PerKeyLayout.Width + 12;
        double height = double.IsInfinity(availableSize.Height) ? natural : Math.Min(availableSize.Height, natural);
        var desired = new Size(width, Math.Max(64, height));
        base.MeasureOverride(desired);
        return desired;
    }

    private void UpdateVisuals()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20)
        {
            _keyCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        double padX = Math.Max(6, w * 0.02);
        double padY = Math.Max(4, h * 0.03);
        double availW = w - padX * 2;
        double availH = h - padY * 2;
        if (availW <= 10 || availH <= 10)
        {
            _keyCanvas.Visibility = Visibility.Collapsed;
            return;
        }
        _keyCanvas.Visibility = Visibility.Visible;

        _scale = Math.Min(availW / PerKeyLayout.Width, availH / PerKeyLayout.Height);
        double drawnW = PerKeyLayout.Width * _scale;
        double drawnH = PerKeyLayout.Height * _scale;
        _offsetX = padX + (availW - drawnW) / 2;
        _offsetY = padY + (availH - drawnH) / 2;
        EnsureVisuals(w, h);

        double time = _phase * (0.65 + 0.35 * _speed);
        bool lit = _brightness > 0;
        double brightnessScale = _brightness / (double)_brightnessMax;
        Color baseColor = ColorFromRgb(_colorRgb);
        if (!_themeResolved)
        {
            _darkTheme = IsDarkTheme();
            _themeResolved = true;
        }
        bool dark = _darkTheme;
        Color deckDim = dark ? Color.FromArgb(255, 0x27, 0x2B, 0x33) : Color.FromArgb(255, 0xE7, 0xEB, 0xF2);
        Color bevelColor = dark ? Color.FromArgb(255, 0x0D, 0x0F, 0x13) : Color.FromArgb(255, 0xC8, 0xCF, 0xDA);
        Color idleBorder = dark ? Color.FromArgb(255, 0x3A, 0x3F, 0x49) : Color.FromArgb(255, 0xB5, 0xBD, 0xCA);
        // Static per-key editing renders the matrix directly; Blink (custom variant) keeps
        // animating the on/off phase while using each key's matrix color.
        int[]? perKey = _editingPerKey && _previewEffect == KeyboardEffect.Custom ? _perKeyColors : null;

        // When the host-driven blink engine is running, mirror its actual on/off state and
        // per-LED colors so the preview never lags behind the keyboard.
        bool hwBlink = false;
        bool hwBlinkOn = false;
        int[]? hwBlinkFrame = null;
        if (_previewEffect == KeyboardEffect.Blink && _isPerKey)
        {
            try
            {
                hwBlink = AppServices.Hardware.TryGetPerKeyBlinkFrame(out hwBlinkOn, out var frame) && frame.Length >= 120;
                if (hwBlink) hwBlinkFrame = frame;
            }
            catch { hwBlink = false; }
        }

        var visuals = _visuals;
        for (int si = 0; si < visuals.Length; si++)
        {
            var visual = visuals[si];
            var leds = visual.Leds;
            Color litColor;
            double intensity;
            if (_whiteOnly)
            {
                litColor = Color.FromArgb(255, 255, 255, 255);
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
                if (!_isPerKey && _zoneColors is not null && visual.Zone < _zoneColors.Length)
                    zoneBase = ColorFromRgb(_zoneColors[visual.Zone]);
                litColor = EvaluateColor(visual.Led, visual.Zone, visual.XNorm, visual.YNorm, time, zoneBase, out intensity);
                if (_previewEffect == KeyboardEffect.Blink && !_randomVariant && _isPerKey && _perKeyColors is not null)
                {
                    litColor = AverageKeyColor(_perKeyColors, leds);
                    if (litColor.R == 0 && litColor.G == 0 && litColor.B == 0) intensity = 0;
                }
                intensity = Math.Clamp(intensity, 0, 1);
                if (!lit) intensity = 0;
            }

            if (intensity > 0.04)
            {
                var glow = Color.FromArgb((byte)Math.Clamp(58 * intensity, 0, 255), litColor.R, litColor.G, litColor.B);
                visual.Glow.Visibility = Visibility.Visible;
                visual.Glow.Fill = UiRenderCache.Brush(glow);
            }
            else visual.Glow.Visibility = Visibility.Collapsed;
            visual.Bevel.Fill = UiRenderCache.Brush(bevelColor);

            Color faceBase = _whiteOnly
                ? Blend(deckDim, Color.FromArgb(255, 255, 255, 255), brightnessScale)
                : intensity > 0.02 ? Blend(deckDim, litColor, 0.26 + 0.70 * intensity) : deckDim;
            if (lit && !_whiteOnly) faceBase = ScaleValue(faceBase, 0.78 + 0.22 * brightnessScale);
            visual.Face.Fill = UiRenderCache.Brush(faceBase);
            // Glossy top highlight replaces a per-key LinearGradientBrush allocation each frame.
            visual.Gloss.Fill = UiRenderCache.Brush(Color.FromArgb(
                (byte)Math.Clamp(22 + 26 * intensity, 0, 255), 255, 255, 255));
            Color border = intensity > 0.02
                ? Color.FromArgb((byte)Math.Clamp(70 + 150 * intensity, 0, 255), litColor.R, litColor.G, litColor.B)
                : idleBorder;
            visual.Face.Stroke = UiRenderCache.Brush(border);
        }
    }

    private void EnsureVisuals(double w, double h)
    {
        int zoneCount = Math.Clamp(_zoneCount, 1, 6);
        if (_visuals.Length > 0 && Math.Abs(_shapesWidth - w) < 0.01 &&
            Math.Abs(_shapesHeight - h) < 0.01 && _shapesZoneCount == zoneCount)
            return;
        var keys = PerKeyLayout.Keys;
        var visuals = new KeyVisual[keys.Length];
        _keyCanvas.Children.Clear();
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
            var glowRect = new Rect(rect.X - 2, rect.Y - 1.5, rect.Width + 4, rect.Height + 4);
            var bevelRect = new Rect(rect.X + 0.5, rect.Y + 2.5, Math.Max(1, rect.Width - 1), Math.Max(1, rect.Height - 2));
            var glossRect = new Rect(faceRect.X + 1, faceRect.Y + 1, Math.Max(1, faceRect.Width - 2), Math.Max(1, faceRect.Height * 0.34));
            double glowRadius = radius + 2;
            double glossRadius = Math.Max(1, radius * 0.7);

            var glow = CreateRect(glowRect, glowRadius, glowRadius);
            var bevel = CreateRect(bevelRect, radius, radius);
            var face = CreateRect(faceRect, radius, radius);
            face.StrokeThickness = 1;
            var gloss = CreateRect(glossRect, glossRadius, glossRadius);
            _keyCanvas.Children.Add(glow);
            _keyCanvas.Children.Add(bevel);
            _keyCanvas.Children.Add(face);
            _keyCanvas.Children.Add(gloss);
            visuals[i] = new KeyVisual
            {
                Glow = glow,
                Bevel = bevel,
                Face = face,
                Gloss = gloss,
                Led = led,
                XNorm = xNorm,
                YNorm = yNorm,
                Zone = zone,
                Leds = key.Leds,
            };
        }
        _visuals = visuals;
        _shapesWidth = w;
        _shapesHeight = h;
        _shapesZoneCount = zoneCount;
    }

    private static Rectangle CreateRect(Rect rect, double radiusX, double radiusY)
    {
        var shape = new Rectangle
        {
            RadiusX = radiusX,
            RadiusY = radiusY,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(shape, rect.X);
        Canvas.SetTop(shape, rect.Y);
        shape.Width = rect.Width;
        shape.Height = rect.Height;
        return shape;
    }

    private static Color AverageKeyColor(int[] colors, int[] leds)
    {
        if (leds.Length == 0) return Color.FromArgb(255, 0, 0, 0);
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
        return n == 0 ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, (byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    private Color EvaluateColor(int index, int zone, double xNorm, double yNorm, double time, Color baseColor, out double intensity)
    {
        double bright = _brightness <= 0 ? 0 : 0.35 + 0.65 * (_brightness / 4.0);
        int zoneCount = Math.Clamp(_zoneCount, 1, 6);
        int effIndex = _isPerKey ? index : 4096 + zone;
        double effX = _isPerKey ? xNorm : (zone + 0.5) / zoneCount;

        switch (_previewEffect)
        {
            case KeyboardEffect.Wave:
                intensity = bright;
                return Hsv((effX * 250 + time * 95) % 360, 0.82, 1.0);
            case KeyboardEffect.Breathe:
                {
                    double pulse = 0.5 + 0.5 * Math.Sin(time * 2.4);
                    intensity = bright * (0.30 + 0.70 * pulse);
                    return _randomVariant ? Hsv((time * 45 + effX * 180) % 360, 0.82, 1.0) : baseColor;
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
                    return _randomVariant ? Hsv(Hash(effIndex, (int)(time * 1.25)) * 360, 0.84, 1.0) : baseColor;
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
                    return _randomVariant ? Hsv((dist * 260 + time * 55) % 360, 0.82, 1.0) : baseColor;
                }
            case KeyboardEffect.Snake:
                {
                    double head = (time * 3.1) % Math.Max(1, _isPerKey ? 96 : 4);
                    double delta = ((head - (_isPerKey ? index : zone)) % (_isPerKey ? 96 : zoneCount) + (_isPerKey ? 96 : zoneCount)) % (_isPerKey ? 96 : zoneCount);
                    double tail = Math.Max(0, 1.0 - delta / (_isPerKey ? 11.0 : 2.6));
                    intensity = bright * (0.10 + 0.90 * tail * tail);
                    return baseColor;
                }
            case KeyboardEffect.Fn:
                {
                    bool isFn = index == 81;
                    intensity = isFn ? bright : bright * 0.12;
                    return isFn ? baseColor : Color.FromArgb(255, 0x55, 0x5B, 0x66);
                }
            case KeyboardEffect.FadeInOut:
                {
                    double fade = 0.5 + 0.5 * Math.Sin(time * 2.0);
                    intensity = bright * (0.20 + 0.80 * fade);
                    return _randomVariant ? Hsv((time * 40 + effX * 90) % 360, 0.80, 1.0) : baseColor;
                }
            default:
                intensity = bright;
                return baseColor;
        }
    }

    private static Color ColorFromRgb(int rgb) =>
        Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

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
        return Color.FromArgb(255,
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    private static Color ScaleValue(Color c, double factor) =>
        Color.FromArgb(255,
            (byte)Math.Clamp(c.R * factor, 0, 255),
            (byte)Math.Clamp(c.G * factor, 0, 255),
            (byte)Math.Clamp(c.B * factor, 0, 255));

    private bool IsDarkTheme()
    {
        try
        {
            if (ActualTheme != ElementTheme.Default) return ActualTheme == ElementTheme.Dark;
            if (ThemeResources.TryResource("ApplicationBackgroundBrush", out Brush background) &&
                background is SolidColorBrush brush)
            {
                Color c = brush.Color;
                return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) < 128;
            }
        }
        catch { }
        return false;
    }
}
