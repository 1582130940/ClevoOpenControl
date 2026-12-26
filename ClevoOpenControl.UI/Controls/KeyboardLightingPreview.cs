// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Flat 6-row Clevo per-key keyboard deck. Keycaps are blank rounded blocks laid out from the
/// 120-LED matrix geometry. The selected lighting effect is animated while the page is visible
/// and the window is active; per-key editing supports click/drag painting.
/// </summary>
public sealed class KeyboardLightingPreview : Grid
{
    private const int LedCount = 120;

    private sealed class KeyVisual
    {
        public Rectangle Face { get; init; } = null!;
        public SolidColorBrush FillBrush { get; init; } = null!;
        public SolidColorBrush StrokeBrush { get; init; } = null!;
        public int Led { get; init; }
        public int[] Leds { get; init; } = Array.Empty<int>();
        public double XNorm { get; init; }
        public double YNorm { get; init; }
        public int Zone { get; set; }
        public Color LastFill { get; set; } = Color.FromArgb(0, 0, 0, 0);
        public Color LastStroke { get; set; } = Color.FromArgb(0, 0, 0, 0);
    }

    private readonly Border _deck = new() { IsHitTestVisible = false, BorderThickness = new Thickness(1) };
    private readonly SolidColorBrush _deckFillBrush = new();
    private readonly SolidColorBrush _deckStrokeBrush = new();
    private readonly Canvas _keyCanvas = new() { IsHitTestVisible = false };
    private readonly PreviewAnimation _animation;
    private readonly int[] _blinkBuffer = new int[LedCount];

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
    private Color _lastDeckFill = Color.FromArgb(0, 0, 0, 0);
    private Color _lastDeckStroke = Color.FromArgb(0, 0, 0, 0);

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
            if (ZoneColorsEqual(_zoneColors, value)) return;
            _zoneColors = value;
            OnVisualStateChanged();
        }
    }

    private static bool ZoneColorsEqual(int[]? left, int[]? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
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
        UseLayoutRounding = true;
        _deck.Background = _deckFillBrush;
        _deck.BorderBrush = _deckStrokeBrush;
        _deck.HorizontalAlignment = HorizontalAlignment.Stretch;
        _deck.VerticalAlignment = VerticalAlignment.Stretch;
        _keyCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _keyCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_deck);
        Children.Add(_keyCanvas);

        _animation = PreviewAnimation.ForLighting(this, () => IsAnimated, () => _speed, Render);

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

    /// <summary>Natural preview height for a given width, including the outer padding.</summary>
    public static double NaturalHeight(double width) => Math.Max(64, width * PerKeyLayout.Height / PerKeyLayout.Width + 12);

    /// <summary>Re-renders the preview from the current state (kept for callers that invalidate manually).</summary>
    public void InvalidateVisual()
    {
        _animation.Refresh();
        UpdateVisuals();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ThemeApplied -= OnThemeApplied;
        ThemeService.ThemeApplied += OnThemeApplied;
        UpdateVisuals();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ThemeService.ThemeApplied -= OnThemeApplied;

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
        _animation.Refresh();
        UpdateVisuals();
    }

    private bool IsAnimated =>
        !_whiteOnly && _brightness > 0 && _previewEffect is not (KeyboardEffect.Custom or KeyboardEffect.Fn);

    public void UpdateWhitePreview(int brightness, int maximum)
    {
        _whiteOnly = true;
        _brightnessMax = SettingRanges.KeyboardBrightnessMax.Clamp(maximum);
        _brightness = Math.Clamp(brightness, SettingRanges.KeyboardBrightness.Min, _brightnessMax);
        _previewEffect = KeyboardEffect.Custom;
        _colorRgb = 0xFFFFFF;
        _speed = 1;
        _zoneCount = 1;
        _zoneColors = null;
        _isPerKey = false;
        _randomVariant = false;
        _editingPerKey = false;
        _perKeyColors = null;
        _paintColor = _colorRgb;
        OnVisualStateChanged();
    }

    public void UpdatePreview(KeyboardEffect effect, int colorRgb, int brightness, int speed, bool perKey, bool randomVariant)
    {
        _whiteOnly = false;
        _brightnessMax = 4;
        _previewEffect = effect;
        _colorRgb = colorRgb;
        _brightness = Math.Clamp(brightness, SettingRanges.KeyboardBrightness.Min, _brightnessMax);
        _speed = SettingRanges.KeyboardSpeed.Clamp(speed);
        _isPerKey = perKey;
        _randomVariant = randomVariant;
        OnVisualStateChanged();
    }

    public void SetPerKeyEditing(int[]? colors, int paintColor, bool editing)
    {
        paintColor &= 0xFFFFFF;
        if (_editingPerKey == editing && _paintColor == paintColor && PerKeyColorsEqual(_perKeyColors, colors)) return;
        _perKeyColors = colors;
        _paintColor = paintColor;
        _editingPerKey = editing;
        OnVisualStateChanged();
    }

    private static bool PerKeyColorsEqual(int[]? a, int[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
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
        Render(CurrentTime);
        PerKeyChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width)
            ? PerKeyLayout.Width
            : Math.Max(120, availableSize.Width);
        double natural = NaturalHeight(width);
        double height = double.IsInfinity(availableSize.Height) ? natural : Math.Min(availableSize.Height, natural);
        var desired = new Size(width, Math.Max(64, height));
        base.MeasureOverride(desired);
        return desired;
    }

    private double CurrentTime => _animation.IsRunning ? _animation.Phase : (_speed - 1) * 0.4;

    private void UpdateVisuals()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20)
        {
            _keyCanvas.Visibility = Visibility.Collapsed;
            _deck.Visibility = Visibility.Collapsed;
            return;
        }

        double padX = Math.Max(6, w * 0.022);
        double padY = Math.Max(5, h * 0.038);
        double availW = w - padX * 2;
        double availH = h - padY * 2;
        if (availW <= 10 || availH <= 10)
        {
            _keyCanvas.Visibility = Visibility.Collapsed;
            _deck.Visibility = Visibility.Collapsed;
            return;
        }
        _keyCanvas.Visibility = Visibility.Visible;
        _deck.Visibility = Visibility.Visible;

        _scale = Math.Min(availW / PerKeyLayout.Width, availH / PerKeyLayout.Height);
        double drawnW = PerKeyLayout.Width * _scale;
        double drawnH = PerKeyLayout.Height * _scale;
        _offsetX = padX + (availW - drawnW) / 2;
        _offsetY = padY + (availH - drawnH) / 2;
        // Keep the deck nested inside the card corner radius without collapsing into a
        // tiny, harsh corner that makes the 1 px border look doubled at fractional DPI.
        double corner = Math.Clamp(h * 0.04, 4, 8);
        _deck.CornerRadius = new CornerRadius(corner);
        EnsureVisuals(w, h);
        Render(CurrentTime);
    }

    private void EnsureVisuals(double w, double h)
    {
        int zoneCount = Math.Clamp(_zoneCount, 1, 6);
        var keys = PerKeyLayout.Keys;
        if (_visuals.Length != keys.Length)
        {
            _keyCanvas.Children.Clear();
            _visuals = new KeyVisual[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                var key = keys[i];
                int led = key.Leds.Length > 0 ? key.Leds[0] : 0;
                var fillBrush = new SolidColorBrush();
                var strokeBrush = new SolidColorBrush();
                var face = new Rectangle
                {
                    IsHitTestVisible = false,
                    StrokeThickness = 1,
                    Fill = fillBrush,
                    Stroke = strokeBrush,
                };
                _keyCanvas.Children.Add(face);
                _visuals[i] = new KeyVisual
                {
                    Face = face,
                    FillBrush = fillBrush,
                    StrokeBrush = strokeBrush,
                    Led = led,
                    Leds = key.Leds,
                    XNorm = Math.Clamp((key.X + key.Width * 0.5) / PerKeyLayout.Width, 0, 1),
                    YNorm = Math.Clamp(led / 20.0 / 5.0, 0, 1),
                };
            }
        }
        if (_visuals.Length == keys.Length && Math.Abs(_shapesWidth - w) < 0.01 &&
            Math.Abs(_shapesHeight - h) < 0.01 && _shapesZoneCount == zoneCount)
            return;
        _shapesWidth = w;
        _shapesHeight = h;
        _shapesZoneCount = zoneCount;
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var visual = _visuals[i];
            var rect = new Rect(_offsetX + key.X * _scale, _offsetY + key.Y * _scale, key.Width * _scale, key.Height * _scale);
            double radius = Math.Min(8 * _scale, rect.Height * 0.24);
            Canvas.SetLeft(visual.Face, rect.X);
            Canvas.SetTop(visual.Face, rect.Y);
            visual.Face.Width = Math.Max(1, rect.Width);
            visual.Face.Height = Math.Max(1, rect.Height);
            visual.Face.RadiusX = radius;
            visual.Face.RadiusY = radius;
            visual.Zone = Math.Min(zoneCount - 1, (int)(visual.XNorm * zoneCount));
        }
    }

    private void Render(double time)
    {
        if (_visuals.Length == 0) return;
        if (!_themeResolved)
        {
            _darkTheme = IsDarkTheme();
            _themeResolved = true;
        }
        bool dark = _darkTheme;
        Color deckFill = dark ? Color.FromArgb(255, 20, 23, 28) : Color.FromArgb(255, 233, 237, 243);
        Color deckStroke = dark ? Color.FromArgb(255, 44, 50, 60) : Color.FromArgb(255, 208, 216, 227);
        Color idleKey = dark ? Color.FromArgb(255, 35, 40, 49) : Color.FromArgb(255, 255, 255, 255);
        Color idleStroke = dark ? Color.FromArgb(255, 53, 60, 72) : Color.FromArgb(255, 197, 205, 217);
        if (deckFill != _lastDeckFill)
        {
            _deckFillBrush.Color = deckFill;
            _lastDeckFill = deckFill;
        }
        if (deckStroke != _lastDeckStroke)
        {
            _deckStrokeBrush.Color = deckStroke;
            _lastDeckStroke = deckStroke;
        }

        bool lit = _brightness > 0;
        double brightnessScale = _brightness / (double)Math.Max(1, _brightnessMax);
        double bright = lit ? 0.30 + 0.70 * brightnessScale : 0;
        Color baseColor = ColorFromRgb(_colorRgb);
        int[]? perKey = _editingPerKey && _previewEffect == KeyboardEffect.Custom ? _perKeyColors : null;

        bool hwBlink = false;
        bool hwBlinkOn = false;
        int[]? hwBlinkFrame = null;
        if (_previewEffect == KeyboardEffect.Blink && _isPerKey)
        {
            try
            {
                hwBlink = AppServices.Hardware.TryCopyPerKeyBlinkFrame(_blinkBuffer, out hwBlinkOn);
                if (hwBlink) hwBlinkFrame = _blinkBuffer;
            }
            catch { hwBlink = false; }
        }
        bool customBlinkMatrix = _previewEffect == KeyboardEffect.Blink && !_randomVariant && _isPerKey && _perKeyColors is not null;

        foreach (var visual in _visuals)
        {
            Color color = baseColor;
            double pattern = 0;
            if (_whiteOnly)
            {
                color = Color.FromArgb(255, 255, 255, 255);
                pattern = 1.0;
            }
            else if (hwBlink && hwBlinkFrame is not null)
            {
                color = AverageKeyColor(hwBlinkFrame, visual.Leds);
                pattern = (!lit || !hwBlinkOn || IsBlack(color)) ? 0 : 1.0;
            }
            else if (perKey is not null)
            {
                color = AverageKeyColor(perKey, visual.Leds);
                pattern = (!lit || IsBlack(color)) ? 0 : 1.0;
            }
            else
            {
                Color zoneBase = baseColor;
                if (!_isPerKey && _zoneColors is not null && visual.Zone < _zoneColors.Length)
                    zoneBase = ColorFromRgb(_zoneColors[visual.Zone]);
                color = EvaluateColor(visual.Led, visual.Zone, visual.XNorm, visual.YNorm, time, zoneBase, out pattern);
                if (customBlinkMatrix)
                {
                    color = AverageKeyColor(_perKeyColors!, visual.Leds);
                    if (IsBlack(color)) pattern = 0;
                }
            }
            pattern = Math.Clamp(pattern, 0, 1);
            double intensity = _whiteOnly ? (lit ? brightnessScale : 0) : bright * pattern;
            Color fill, stroke;
            if (intensity <= 0.02)
            {
                fill = idleKey;
                stroke = idleStroke;
            }
            else
            {
                double t = _whiteOnly ? 0.12 + 0.88 * brightnessScale
                    : dark ? 0.26 + 0.74 * intensity : 0.22 + 0.70 * intensity;
                fill = Blend(idleKey, color, t);
                stroke = ScaleValue(fill, dark ? 0.80 : 0.84);
            }
            if (fill != visual.LastFill)
            {
                visual.FillBrush.Color = fill;
                visual.LastFill = fill;
            }
            if (stroke != visual.LastStroke)
            {
                visual.StrokeBrush.Color = stroke;
                visual.LastStroke = stroke;
            }
        }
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

    private static bool IsBlack(Color color) => color.R == 0 && color.G == 0 && color.B == 0;

    private Color EvaluateColor(int index, int zone, double xNorm, double yNorm, double time, Color baseColor, out double intensity)
    {
        int zoneCount = Math.Clamp(_zoneCount, 1, 6);
        int effIndex = _isPerKey ? index : 4096 + zone;
        double effX = _isPerKey ? xNorm : (zone + 0.5) / zoneCount;

        switch (_previewEffect)
        {
            case KeyboardEffect.Wave:
                intensity = 1.0;
                return Hsv((effX * 250 + time * 95) % 360, 0.78, 0.92);
            case KeyboardEffect.Breathe:
                {
                    double pulse = 0.5 + 0.5 * Math.Sin(time * 2.4);
                    intensity = 0.22 + 0.78 * pulse;
                    return _randomVariant ? Hsv((time * 45 + effX * 180) % 360, 0.78, 0.92) : baseColor;
                }
            case KeyboardEffect.Scan:
                {
                    double band = (time * 0.42) % 1.25 - 0.12;
                    double d = Math.Abs(effX - band);
                    intensity = 0.10 + 0.90 * Math.Exp(-(d * d) / 0.012);
                    return baseColor;
                }
            case KeyboardEffect.Blink:
                {
                    double phase = (time * 1.55) % 1.0;
                    bool on = phase < 0.52;
                    intensity = on ? 1.0 : 0.0;
                    if (!on) return baseColor;
                    return _randomVariant ? Hsv(Hash(effIndex, (int)(time * 1.25)) * 360, 0.80, 0.92) : baseColor;
                }
            case KeyboardEffect.Random:
                {
                    int tick = (int)(time * 1.4);
                    intensity = 1.0;
                    return Hsv(Hash(effIndex, tick) * 360, 0.78, 0.92);
                }
            case KeyboardEffect.Ripple:
                {
                    double dx = effX - 0.5;
                    double dy = yNorm - 0.4;
                    double dist = Math.Sqrt(dx * dx * 1.5 + dy * dy * 2.4);
                    double wave = 0.5 + 0.5 * Math.Sin(dist * 16 - time * 4.4);
                    intensity = 0.16 + 0.84 * wave;
                    return _randomVariant ? Hsv((dist * 260 + time * 55) % 360, 0.78, 0.92) : baseColor;
                }
            case KeyboardEffect.Snake:
                {
                    double span = Math.Max(1, _isPerKey ? 96 : zoneCount);
                    double head = (time * 3.1) % span;
                    double delta = ((head - (_isPerKey ? index : zone)) % span + span) % span;
                    double tail = Math.Max(0, 1.0 - delta / (_isPerKey ? 11.0 : 2.6));
                    intensity = 0.06 + 0.94 * tail * tail;
                    return baseColor;
                }
            case KeyboardEffect.Fn:
                {
                    bool isFn = PerKeyHidService.IsFnHighlightLed(index);
                    intensity = isFn ? 1.0 : 0.0;
                    return baseColor;
                }
            case KeyboardEffect.FadeInOut:
                {
                    double fade = 0.5 + 0.5 * Math.Sin(time * 2.0);
                    intensity = 0.18 + 0.82 * fade;
                    return _randomVariant ? Hsv((time * 40 + effX * 90) % 360, 0.76, 0.92) : baseColor;
                }
            default:
                intensity = 1.0;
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
            if (Application.Current is not null) return ThemeResources.IsDark(this);
        }
        catch { }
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
