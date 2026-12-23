// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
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
/// Segmented light-bar illustration modeled after the Control Center LightStripArtwork:
/// 12 rounded LED segments inside a dark recess and a machined metal housing (400x28 viewBox).
/// Animates the selected effect, color, brightness and speed without touching hardware.
/// </summary>
public sealed class LightBarPreview : Grid
{
    private const int SegmentCount = 12;
    private const int IdlePollIntervalMs = 500;
    private const int FrameIntervalMs = 30;

    private sealed class SegmentVisual
    {
        public Rectangle Glow { get; init; } = null!;
        public Rectangle Fill { get; init; } = null!;
        public Rectangle Highlight { get; init; } = null!;
    }

    private readonly LinearGradientBrush _darkHousing = CreateHousing(true);
    private readonly LinearGradientBrush _lightHousing = CreateHousing(false);
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _shadow = new();
    private readonly Rectangle _housing = new();
    private readonly Rectangle _recess = new();
    private readonly SegmentVisual[] _segments = new SegmentVisual[SegmentCount];
    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _sleepTimer;

    private Window? _window;
    private bool _windowActivated;
    private double _phase; // animation clock in seconds
    private long _lastRenderTick;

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
        Height = 58;
        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_canvas);
        _canvas.Children.Add(_shadow);
        _canvas.Children.Add(_housing);
        _canvas.Children.Add(_recess);
        for (int i = 0; i < SegmentCount; i++)
        {
            var glow = new Rectangle { IsHitTestVisible = false };
            var fill = new Rectangle { IsHitTestVisible = false };
            var highlight = new Rectangle { IsHitTestVisible = false };
            _segments[i] = new SegmentVisual { Glow = glow, Fill = fill, Highlight = highlight };
            _canvas.Children.Add(glow);
            _canvas.Children.Add(fill);
            _canvas.Children.Add(highlight);
        }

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
        ActualThemeChanged += (_, _) => UpdateVisuals();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static LinearGradientBrush CreateHousing(bool dark)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.35, 0),
            EndPoint = new Point(0.55, 1),
        };
        if (dark)
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x8A, 0x90, 0x9B), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x4A, 0x50, 0x5A), Offset = 0.55 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x2A, 0x2E, 0x36), Offset = 1 });
        }
        else
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xFB, 0xFC, 0xFD), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xDC, 0xE1, 0xE8), Offset = 0.55 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xB9, 0xC1, 0xCD), Offset = 1 });
        }
        return brush;
    }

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

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(UpdateVisuals);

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
            // The light bar follows the keyboard idle timer; pause both previews while asleep.
            StopFrameTimer();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastRenderTick) / (double)Stopwatch.Frequency;
        _lastRenderTick = now;
        if (dt > 0.2) dt = 0.2;
        // Apply speed to elapsed time, not to past pulses: dragging the slider won't skip colors.
        _phase += dt * (0.65 + 0.35 * _speed);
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

    private bool IsAnimated =>
        IsEffectivelyVisible() && IsWindowActive &&
        _brightness > 0 && _previewEffect != LightBarEffect.Static;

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

    public void UpdatePreview(LightBarEffect effect, int colorRgb, int brightness, int speed)
    {
        if (effect == LightBarEffect.Breathe && _previewEffect != effect) _phase = 0;
        _previewEffect = effect;
        _colorRgb = colorRgb;
        _brightness = Math.Clamp(brightness, 0, 4);
        _speed = Math.Clamp(speed, 1, 3);
        UpdateAnimationState();
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 16)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        // Fit the 400x28 artwork to the available area, preserving its aspect ratio.
        double scale = Math.Min(w / 404.0, h / 34.0);
        double artW = 400 * scale, artH = 28 * scale;
        double ox = (w - artW) / 2, oy = (h - artH) / 2;
        Rect R(double x, double y, double rw, double rh) => new(ox + x * scale, oy + y * scale, rw * scale, rh * scale);

        bool dark = IsDarkTheme();
        Color shadowColor = dark ? Color.FromArgb(255, 0x0B, 0x0C, 0x0F) : Color.FromArgb(40, 0, 0, 0);
        Color recessColor = dark ? Color.FromArgb(255, 0x08, 0x09, 0x0C) : Color.FromArgb(255, 0x3B, 0x43, 0x50);
        Color emptySegment = dark ? Color.FromArgb(255, 0x1B, 0x1E, 0x24) : Color.FromArgb(255, 0x59, 0x62, 0x70);
        Color segmentBase = dark ? Color.FromArgb(255, 0x15, 0x18, 0x1E) : Color.FromArgb(255, 0x2B, 0x31, 0x3C);
        // Shadow edge under the housing.
        Place(_shadow, R(1, 5, 398, 21), 8 * scale, 8 * scale);
        _shadow.Fill = UiRenderCache.Brush(shadowColor);
        // Metal housing (gradients are created once, not every frame).
        Place(_housing, R(1, 2, 398, 21), 8 * scale, 8 * scale);
        _housing.Fill = dark ? _darkHousing : _lightHousing;
        Color housingBorder = dark ? Color.FromArgb(0x3A, 255, 255, 255) : Color.FromArgb(0x90, 255, 255, 255);
        _housing.Stroke = UiRenderCache.Brush(housingBorder);
        _housing.StrokeThickness = 1;
        // LED recess.
        Place(_recess, R(5, 6, 390, 12), 5 * scale, 5 * scale);
        _recess.Fill = UiRenderCache.Brush(recessColor);

        double time = _phase;
        double brightness = _brightness <= 0 ? 0 : 0.25 + 0.75 * (_brightness / 4.0);
        bool breathing = _previewEffect == LightBarEffect.Breathe;
        var (rgb, pulse) = breathing
            ? LightBarPalette.Breathe(time)
            : (_colorRgb, 1.0);
        Color baseColor = ColorFromRgb(rgb);
        const double segmentWidth = 386.0 / SegmentCount;
        for (int i = 0; i < SegmentCount; i++)
        {
            double xNorm = i / (double)(SegmentCount - 1);
            double intensity = pulse;
            Color color = breathing ? baseColor : Evaluate(i, xNorm, time, baseColor, out intensity);
            intensity = Math.Clamp(intensity, 0, 1) * brightness;
            var rect = R(7 + i * segmentWidth, 7, segmentWidth - 3, 10);
            var segment = _segments[i];
            if (intensity > 0.04)
            {
                segment.Glow.Visibility = Visibility.Visible;
                Place(segment.Glow, R(5.5 + i * segmentWidth, 5.5, segmentWidth, 13), 6 * scale, 6 * scale);
                segment.Glow.Fill = UiRenderCache.Brush(Color.FromArgb(
                    (byte)Math.Clamp(64 * intensity, 0, 255), color.R, color.G, color.B));
            }
            else segment.Glow.Visibility = Visibility.Collapsed;
            Color fill = _brightness <= 0
                ? emptySegment
                : Blend(segmentBase, color, breathing ? intensity : 0.20 + 0.80 * intensity);
            Place(segment.Fill, rect, 4 * scale, 4 * scale);
            segment.Fill.Fill = UiRenderCache.Brush(fill);
            if (intensity > 0.12)
            {
                segment.Highlight.Visibility = Visibility.Visible;
                Place(segment.Highlight, R(8 + i * segmentWidth, 8, segmentWidth - 5, 2.6), 1.3 * scale, 1.3 * scale);
                segment.Highlight.Fill = UiRenderCache.Brush(Color.FromArgb(
                    (byte)Math.Clamp(70 * intensity, 0, 255), 255, 255, 255));
            }
            else segment.Highlight.Visibility = Visibility.Collapsed;
        }
    }

    private Color Evaluate(int index, double xNorm, double time, Color baseColor, out double intensity)
    {
        switch (_previewEffect)
        {
            case LightBarEffect.Wave:
                {
                    double wave = 0.5 + 0.5 * Math.Sin(xNorm * 9 - time * 3.2);
                    intensity = 0.22 + 0.78 * wave;
                    return ShiftHue(baseColor, xNorm * 70 + time * 35);
                }
            case LightBarEffect.Random:
                {
                    int tick = (int)(time * 1.4);
                    intensity = 0.85;
                    return Hsv(Hash(index, tick) * 360, 0.86, 1.0);
                }
            case LightBarEffect.Scan:
                {
                    double band = (time * 0.5) % 1.3 - 0.15;
                    double d = Math.Abs(xNorm - band);
                    intensity = 0.12 + 0.88 * Math.Exp(-(d * d) / 0.012);
                    return baseColor;
                }
            case LightBarEffect.Color:
                intensity = 0.9;
                return Hsv((xNorm * 300 + time * 80) % 360, 0.86, 1.0);
            default:
                intensity = 0.95;
                return baseColor;
        }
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

    private static void Place(Rectangle rectangle, Rect rect, double radiusX, double radiusY)
    {
        Canvas.SetLeft(rectangle, rect.X);
        Canvas.SetTop(rectangle, rect.Y);
        rectangle.Width = Math.Max(0, rect.Width);
        rectangle.Height = Math.Max(0, rect.Height);
        rectangle.RadiusX = Math.Max(0, radiusX);
        rectangle.RadiusY = Math.Max(0, radiusY);
    }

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
