// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>The seven swatches in light-bar palette ID order, shared by the picker and preview.</summary>
public static class LightBarPalette
{
    public static ReadOnlySpan<int> Colors => [0xFF0000, 0xFFFF00, 0x80FF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0x8000FF];

    // Preview timing only. Breathe has no HID color parameter. Start at a visible peak and
    // change the whole strip to the next swatch at the dark point between pulses.
    internal const double BreathPeriod = 2 * Math.PI / 2.4;
    internal static (int Rgb, double Intensity) Breathe(double time)
    {
        double cycle = time / BreathPeriod + 0.5;
        double step = Math.Floor(cycle);
        return (Colors[(int)(step % Colors.Length)], 0.5 - 0.5 * Math.Cos((cycle - step) * 2 * Math.PI));
    }
}

/// <summary>
/// Flat segmented light-bar preview: twelve rounded LED segments inside a recessed track.
/// Animates the selected effect, color, brightness and speed while the page is visible and
/// the window is active, without touching hardware.
/// </summary>
public sealed class LightBarPreview : Grid
{
    private const int SegmentCount = 12;

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _track = new() { IsHitTestVisible = false, StrokeThickness = 1 };
    private readonly SolidColorBrush _trackFillBrush = new();
    private readonly SolidColorBrush _trackStrokeBrush = new();
    private readonly Rectangle[] _segments = new Rectangle[SegmentCount];
    private readonly SolidColorBrush[] _segmentBrushes = new SolidColorBrush[SegmentCount];
    private readonly Color[] _lastFill = new Color[SegmentCount];
    private readonly PreviewAnimation _animation;
    private double _layoutWidth = -1, _layoutHeight = -1;
    private bool _themeResolved;
    private bool _darkTheme;
    private Color _lastTrackFill = Color.FromArgb(0, 0, 0, 0);
    private Color _lastTrackStroke = Color.FromArgb(0, 0, 0, 0);

    private LightBarEffect _previewEffect = LightBarEffect.Static;
    private int _colorRgb = 0x0000FF;
    private int _brightness = 2;
    private int _speed = 2;

    public LightBarEffect PreviewEffect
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

    public LightBarPreview()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        UseLayoutRounding = true;
        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        _track.Fill = _trackFillBrush;
        _track.Stroke = _trackStrokeBrush;
        Children.Add(_canvas);
        _canvas.Children.Add(_track);
        for (int i = 0; i < SegmentCount; i++)
        {
            var brush = new SolidColorBrush();
            var segment = new Rectangle { IsHitTestVisible = false, Fill = brush };
            _segmentBrushes[i] = brush;
            _segments[i] = segment;
            _canvas.Children.Add(segment);
        }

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
    }

    private const double SegmentHeightRatio = 0.6016; // original 18 / 29.92 segment artwork

    // Use the same frame padding that KeyboardLightingPreview applies to its keycaps.
    private static (double InsetX, double InsetY, double Gap) FrameMetrics(double width)
    {
        double w = Math.Max(1, width);
        double padX = Math.Max(6, w * 0.022);
        double keyboardHeight = w * PerKeyLayout.Height / PerKeyLayout.Width + 12;
        double padY = Math.Max(5, keyboardHeight * 0.038);
        double scale = Math.Min(Math.Max(0, w - padX * 2) / PerKeyLayout.Width,
            Math.Max(0, keyboardHeight - padY * 2) / PerKeyLayout.Height);
        return (padX + 4.433 * scale, padY + 3.334 * scale, Math.Max(2, w * 0.0095));
    }

    /// <summary>Compact natural height for a given preview width, including top/bottom breathing room.</summary>
    public static double NaturalHeight(double width)
    {
        double w = Math.Max(120, width);
        var (insetX, insetY, gap) = FrameMetrics(w);
        double segmentWidth = Math.Max(6, (w - insetX * 2 - (SegmentCount - 1) * gap) / SegmentCount);
        return Math.Max(28, segmentWidth * SegmentHeightRatio + insetY * 2);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 404 : Math.Max(40, availableSize.Width);
        double natural = NaturalHeight(width);
        double height = double.IsInfinity(availableSize.Height) ? natural : Math.Min(availableSize.Height, natural);
        var desired = new Size(width, Math.Max(28, height));
        base.MeasureOverride(desired);
        return desired;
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
        _layoutWidth = -1;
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
        _brightness > 0 && _previewEffect != LightBarEffect.Static;

    public void UpdatePreview(LightBarEffect effect, int colorRgb, int brightness, int speed)
    {
        _previewEffect = effect;
        _colorRgb = colorRgb;
        _brightness = SettingRanges.LightBarBrightness.Clamp(brightness);
        _speed = SettingRanges.LightBarSpeed.Clamp(speed);
        OnVisualStateChanged();
    }

    private double CurrentTime => _animation.IsRunning ? _animation.Phase : (_speed - 1) * 0.35;

    private void UpdateVisuals()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 16)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        if (Math.Abs(w - _layoutWidth) > 0.01 || Math.Abs(h - _layoutHeight) > 0.01)
        {
            _layoutWidth = w;
            _layoutHeight = h;
            LayoutGeometry(w, h);
        }
        Render(CurrentTime);
    }

    private void LayoutGeometry(double w, double h)
    {
        var (insetX, insetY, gap) = FrameMetrics(w);
        // Match OverlayCornerRadius (8 px) so the light-bar frame aligns with the keyboard deck.
        double trackRadius = Math.Min(8, h * 0.4);
        Place(_track, new Rect(0, 0, Math.Max(0, w), Math.Max(0, h)), trackRadius, trackRadius);

        double segmentWidth = Math.Max(4, (w - insetX * 2 - (SegmentCount - 1) * gap) / SegmentCount);
        double segmentHeight = Math.Min(segmentWidth * SegmentHeightRatio, Math.Max(4, h - insetY * 2));
        segmentHeight = Math.Max(4, segmentHeight);
        // Keep inner segment corners concentric with the 8 px frame and keyboard keycaps.
        double segmentRadius = Math.Min(4, segmentHeight * 0.24);
        double y = Math.Max(0, (h - segmentHeight) / 2);
        for (int i = 0; i < SegmentCount; i++)
        {
            double x = insetX + i * (segmentWidth + gap);
            Place(_segments[i], new Rect(x, y, segmentWidth, segmentHeight), segmentRadius, segmentRadius);
        }
    }

    private void Render(double time)
    {
        if (!_themeResolved)
        {
            _darkTheme = IsDarkTheme();
            _themeResolved = true;
        }
        bool dark = _darkTheme;
        Color trackFill = dark ? Color.FromArgb(255, 20, 23, 28) : Color.FromArgb(255, 233, 237, 243);
        Color trackStroke = dark ? Color.FromArgb(255, 44, 50, 60) : Color.FromArgb(255, 208, 216, 227);
        Color emptySegment = dark ? Color.FromArgb(255, 35, 40, 49) : Color.FromArgb(255, 211, 218, 228);
        if (trackFill != _lastTrackFill)
        {
            _trackFillBrush.Color = trackFill;
            _lastTrackFill = trackFill;
        }
        if (trackStroke != _lastTrackStroke)
        {
            _trackStrokeBrush.Color = trackStroke;
            _lastTrackStroke = trackStroke;
        }

        bool lit = _brightness > 0;
        double brightness = lit ? 0.35 + 0.65 * (_brightness / 4.0) : 0;
        bool breathing = _previewEffect == LightBarEffect.Breathe;
        var (paletteRgb, pulse) = breathing ? LightBarPalette.Breathe(time) : (_colorRgb, 1.0);
        Color baseColor = ColorFromRgb(paletteRgb);
        for (int i = 0; i < SegmentCount; i++)
        {
            double xNorm = i / (double)(SegmentCount - 1);
            Color color = baseColor;
            double pattern = pulse;
            if (!breathing) pattern = Evaluate(i, xNorm, time, baseColor, out color);
            double intensity = Math.Clamp(pattern, 0, 1) * brightness;
            Color fill = intensity <= 0.02
                ? emptySegment
                : Blend(emptySegment, color, breathing ? intensity
                    : dark ? 0.24 + 0.76 * intensity : 0.20 + 0.72 * intensity);
            if (fill != _lastFill[i])
            {
                _segmentBrushes[i].Color = fill;
                _lastFill[i] = fill;
            }
        }
    }

    private double Evaluate(int index, double xNorm, double time, Color baseColor, out Color color)
    {
        switch (_previewEffect)
        {
            case LightBarEffect.Wave:
                {
                    double wave = 0.5 + 0.5 * Math.Sin(xNorm * 9 - time * 3.2);
                    color = ShiftHue(baseColor, xNorm * 70 + time * 35);
                    return 0.18 + 0.82 * wave;
                }
            case LightBarEffect.Random:
                {
                    color = Hsv(Hash(index, (int)(time * 1.4)) * 360, 0.80, 0.92);
                    return 0.90;
                }
            case LightBarEffect.Scan:
                {
                    double band = (time * 0.5) % 1.3 - 0.15;
                    double d = Math.Abs(xNorm - band);
                    color = baseColor;
                    return 0.10 + 0.90 * Math.Exp(-(d * d) / 0.012);
                }
            case LightBarEffect.Color:
                {
                    color = Hsv((xNorm * 300 + time * 80) % 360, 0.80, 0.92);
                    return 0.95;
                }
            default:
                color = baseColor;
                return 0.95;
        }
    }

    private static void Place(Rectangle rectangle, Rect rect, double radiusX, double radiusY)
    {
        Canvas.SetLeft(rectangle, rect.X);
        Canvas.SetTop(rectangle, rect.Y);
        rectangle.Width = Math.Max(0, rect.Width);
        rectangle.Height = Math.Max(0, rect.Height);
        rectangle.RadiusX = Math.Max(0, radiusX);
        rectangle.RadiusY = Math.Max(0, radiusY);
    }

    private static Color ColorFromRgb(int rgb) =>
        Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static Color ShiftHue(Color color, double degrees)
    {
        double max = Math.Max(color.R, Math.Max(color.G, color.B)) / 255.0;
        double min = Math.Min(color.R, Math.Min(color.G, color.B)) / 255.0;
        double delta = max - min;
        if (delta < 0.001) return color;
        double hue;
        if (max == color.R / 255.0) hue = 60 * (((color.G - color.B) / 255.0 / delta) % 6);
        else if (max == color.G / 255.0) hue = 60 * (((color.B - color.R) / 255.0 / delta) + 2);
        else hue = 60 * (((color.R - color.G) / 255.0 / delta) + 4);
        double sat = max <= 0 ? 0 : delta / max;
        return Hsv(hue + degrees, sat, max);
    }

    private static double Hash(int a, int b)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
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
