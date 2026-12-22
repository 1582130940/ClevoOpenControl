// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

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
public sealed class LightBarPreview : FrameworkElement
{
    private const int SegmentCount = 12;
    private const int IdlePollIntervalMs = 500;
    private static readonly LinearGradientBrush DarkHousing = CreateHousing(true);
    private static readonly LinearGradientBrush LightHousing = CreateHousing(false);
    private readonly DispatcherTimer _sleepTimer;
    private Window? _window;
    private long _lastRenderTick;
    private bool _renderHooked;

    private static LinearGradientBrush CreateHousing(bool dark)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.35, 0),
            EndPoint = new Point(0.55, 1),
            GradientStops = dark
                ? new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(0x8A, 0x90, 0x9B), 0),
                    new GradientStop(Color.FromRgb(0x4A, 0x50, 0x5A), 0.55),
                    new GradientStop(Color.FromRgb(0x2A, 0x2E, 0x36), 1),
                }
                : new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(0xFB, 0xFC, 0xFD), 0),
                    new GradientStop(Color.FromRgb(0xDC, 0xE1, 0xE8), 0.55),
                    new GradientStop(Color.FromRgb(0xB9, 0xC1, 0xCD), 1),
                },
        };
        brush.Freeze();
        return brush;
    }
    private double _phase; // animation clock in seconds

    public LightBarEffect PreviewEffect { get; set; } = LightBarEffect.Static;
    public int ColorRgb { get; set; } = 0x0000FF;
    public int Brightness { get; set; } = 2;
    public int Speed { get; set; } = 2;

    public LightBarPreview()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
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
        Height = 58;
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
            // The light bar follows the keyboard idle timer; pause both previews while asleep.
            StopRenderLoop();
            if (!_sleepTimer.IsEnabled) _sleepTimer.Start();
            return;
        }
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastRenderTick) / (double)Stopwatch.Frequency;
        _lastRenderTick = now;
        if (dt > 0.2) dt = 0.2;
        // Apply speed to elapsed time, not to past pulses: dragging the slider won't skip colors.
        _phase += dt * (0.65 + 0.35 * Speed);
        InvalidateVisual();
    }

    private static bool IsLightingAsleepNow()
    {
        try { return AppServices.Hardware.IsLightingAsleep; }
        catch { return false; }
    }

    private bool IsAnimated =>
        SystemParameters.ClientAreaAnimation && IsVisible &&
        _window is { IsActive: true, WindowState: not WindowState.Minimized } &&
        Brightness > 0 && PreviewEffect != LightBarEffect.Static;

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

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

    public void UpdatePreview(LightBarEffect effect, int colorRgb, int brightness, int speed)
    {
        if (effect == LightBarEffect.Breathe && PreviewEffect != effect) _phase = 0;
        PreviewEffect = effect;
        ColorRgb = colorRgb;
        Brightness = Math.Clamp(brightness, 0, 4);
        Speed = Math.Clamp(speed, 1, 3);
        UpdateAnimationState();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 16) return;

        // Fit the 400x28 artwork to the available area, preserving its aspect ratio.
        double scale = Math.Min(w / 404.0, h / 34.0);
        double artW = 400 * scale, artH = 28 * scale;
        double ox = (w - artW) / 2, oy = (h - artH) / 2;
        Rect R(double x, double y, double rw, double rh) => new(ox + x * scale, oy + y * scale, rw * scale, rh * scale);

        bool dark = IsDarkTheme();
        Color shadowColor = dark ? Color.FromRgb(0x0B, 0x0C, 0x0F) : Color.FromArgb(40, 0, 0, 0);
        Color recessColor = dark ? Color.FromRgb(0x08, 0x09, 0x0C) : Color.FromRgb(0x3B, 0x43, 0x50);
        Color emptySegment = dark ? Color.FromRgb(0x1B, 0x1E, 0x24) : Color.FromRgb(0x59, 0x62, 0x70);
        Color segmentBase = dark ? Color.FromRgb(0x15, 0x18, 0x1E) : Color.FromRgb(0x2B, 0x31, 0x3C);
        // Shadow edge under the housing.
        dc.DrawRoundedRectangle(UiRenderCache.Brush(shadowColor), null, R(1, 5, 398, 21), 8 * scale, 8 * scale);
        // Metal housing (cached per theme; gradients are created once, not every frame).
        var housing = dark ? DarkHousing : LightHousing;
        Color housingBorder = dark ? Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF);
        dc.DrawRoundedRectangle(housing, UiRenderCache.Pen(housingBorder, 1), R(1, 2, 398, 21), 8 * scale, 8 * scale);
        // LED recess.
        dc.DrawRoundedRectangle(UiRenderCache.Brush(recessColor), null, R(5, 6, 390, 12), 5 * scale, 5 * scale);

        double time = _phase;
        double brightness = Brightness <= 0 ? 0 : 0.25 + 0.75 * (Brightness / 4.0);
        bool breathing = PreviewEffect == LightBarEffect.Breathe;
        var (rgb, pulse) = breathing
            ? LightBarPalette.Breathe(SystemParameters.ClientAreaAnimation ? time : 0)
            : (ColorRgb, 1.0);
        Color baseColor = ColorFromRgb(rgb);
        const double segmentWidth = 386.0 / SegmentCount;
        for (int i = 0; i < SegmentCount; i++)
        {
            double xNorm = i / (double)(SegmentCount - 1);
            double intensity = pulse;
            Color color = breathing ? baseColor : Evaluate(i, xNorm, time, baseColor, out intensity);
            intensity = Math.Clamp(intensity, 0, 1) * brightness;
            var rect = R(7 + i * segmentWidth, 7, segmentWidth - 3, 10);
            if (intensity > 0.04)
            {
                var glow = R(5.5 + i * segmentWidth, 5.5, segmentWidth, 13);
                dc.DrawRoundedRectangle(UiRenderCache.Brush(Color.FromArgb((byte)(64 * intensity), color.R, color.G, color.B)),
                    null, glow, 6 * scale, 6 * scale);
            }
            Color fill = Brightness <= 0
                ? emptySegment
                : Blend(segmentBase, color, breathing ? intensity : 0.20 + 0.80 * intensity);
            dc.DrawRoundedRectangle(UiRenderCache.Brush(fill), null, rect, 4 * scale, 4 * scale);
            if (intensity > 0.12)
            {
                var highlight = R(8 + i * segmentWidth, 8, segmentWidth - 5, 2.6);
                dc.DrawRoundedRectangle(UiRenderCache.Brush(Color.FromArgb((byte)(70 * intensity), 0xFF, 0xFF, 0xFF)),
                    null, highlight, 1.3 * scale, 1.3 * scale);
            }
        }
    }

    private Color Evaluate(int index, double xNorm, double time, Color baseColor, out double intensity)
    {
        switch (PreviewEffect)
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
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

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
        return Color.FromRgb((byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255), (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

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
