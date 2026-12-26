// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Services;
using Microsoft.UI.Xaml.Shapes;

namespace ClevoOpenControl.Controls;

public enum VectorIconKind
{
    None = 0,
    Cpu,
    Gpu,
    Board,
    Memory,
    Battery,
    Disk,
    Fan,
    Zap,
    Power,
    GpuSwitch,
    Display,
    Audio,
    Switches,
    Lock,
    Gauge,
    Temperature,
    Keyboard,
    Lightbulb,
    Timer,
    Settings,
    Update,
    Osd,
    History,
    Wrench,
    Document,
    Info,
    Save,
    ChartLine,
    ChartSpline,
    Activity,
    Wind,
    VolumeOff,
    Sparkles,
    Layers,
    Palette,
    Bookmark,
    Code,
    Comment,
    Question,
    Heart,
    User,
    ShieldCheck,
    License,
    Link,
    Book,
    Warning,
    Window,
    MonitorCog,
    Sliders,
    Waves,
    HeartPulse,
    Shuffle,
    Scan,
    Droplet,
    Route,
    Blend,
    Paintbrush,
    BookCheck,
    Check,
    CircleCheck,
    Home,
    Pulse,
    NavHome,
    NavCooling,
    NavPower,
    NavTemperature,
    NavLighting,
    NavBattery,
    NavMisc,
    NavSettings,
    NavAbout,
    TrayShow,
    TrayExit,
    ModeQuiet,
    ModePerformance,
    ModeEntertainment,
    ModePowerSaving,
    ThemeSystem,
    ThemeDark,
    ThemeLight,
    Dismiss,
    PulseSquare,
    Color,
    Airplane,
    Camera,
    Unlock,
    Brightness,
    Touchpad,
    OsdCaps,
    OsdNum,
    OsdScroll,
    Slash,
}

/// <summary>
/// The single monochrome icon renderer for the application. Every glyph comes from one
/// normalized path table and renders on a fixed artboard (24 units for Lucide line glyphs,
/// 16 or 20 units for Fluent System Icons Regular outlines) that scales to the control's
/// 15–24 px display size, keeping optical size, padding and alignment consistent.
/// </summary>
public sealed class VectorIcon : Grid
{
    private readonly Viewbox _viewbox = new()
    {
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.Both,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };

    private readonly Path _path = new()
    {
        Stretch = Stretch.None,
        Fill = null,
        Stroke = null,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(VectorIconKind), typeof(VectorIcon),
        new PropertyMetadata(VectorIconKind.None, OnKindChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(VectorIcon),
        new PropertyMetadata(null, OnForegroundChanged));

    /// <summary>
    /// When true, the glyph ink is scaled optically to fill the control's artboard so icons
    /// with different artboard padding share the same visible size (used by the OSD badges).
    /// </summary>
    public static readonly DependencyProperty FitInkProperty = DependencyProperty.Register(
        nameof(FitInk), typeof(bool), typeof(VectorIcon),
        new PropertyMetadata(false, OnFitInkChanged));

    public VectorIcon()
    {
        Width = 16;
        Height = 16;
        IsHitTestVisible = false;
        _canvas.Children.Add(_path);
        _viewbox.Child = _canvas;
        Children.Add(_viewbox);
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            ApplyForeground();
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
        ActualThemeChanged += (_, _) => ApplyForeground();
        ApplyForeground();
        ApplyKind();
    }

    public VectorIconKind Kind
    {
        get => (VectorIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public bool FitInk
    {
        get => (bool)GetValue(FitInkProperty);
        set => SetValue(FitInkProperty, value);
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyKind();

    private static void OnForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyForeground();

    private static void OnFitInkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyKind();

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) ApplyForeground();
        else UiThread.Post(ApplyForeground);
    }

    private void ApplyKind()
    {
        // WinUI does not allow one Geometry instance to be assigned to multiple Path.Data
        // properties, so every icon parses its own geometry instead of sharing a static cache.
        _path.Data = null;
        if (VectorIconData.Get(Kind) is not { } glyph) return;
        Geometry? geometry = IconPathParser.Parse(glyph.Data, nonzero: glyph.Filled);
        if (geometry is null) return;
        double size = glyph.ViewBox;
        if (FitInk)
        {
            // Fluent artboards carry different padding per glyph (16, 20 and 24 units), so
            // the same control size yields visibly different ink sizes. Fit the ink bounds
            // into the artboard while preserving aspect ratio; the Viewbox then scales the
            // normalized artboard to the requested control size.
            try
            {
                var bounds = geometry.Bounds;
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    // Stroke glyphs use a 1.5-unit pen on a 24-unit artboard; bounds exclude the stroke.
                    double strokePad = glyph.Filled ? 0 : 0.75;
                    double width = bounds.Width + strokePad * 2;
                    double height = bounds.Height + strokePad * 2;
                    double scale = Math.Min(size / width, size / height);
                    double dx = size / 2 - (bounds.X + bounds.Width / 2) * scale;
                    double dy = size / 2 - (bounds.Y + bounds.Height / 2) * scale;
                    // Leave already-fitted glyphs untouched: applying an identity TransformGroup
                    // to some WinUI PathGeometry shapes (for example OsdNum) drops their rendering.
                    if (Math.Abs(scale - 1) > 0.0001 || Math.Abs(dx) > 0.0001 || Math.Abs(dy) > 0.0001)
                    {
                        var transform = new TransformGroup();
                        transform.Children.Add(new ScaleTransform { ScaleX = scale, ScaleY = scale });
                        transform.Children.Add(new TranslateTransform { X = dx, Y = dy });
                        geometry.Transform = transform;
                    }
                }
            }
            catch { }
        }
        _path.Data = geometry;
        _path.Width = _canvas.Width = size;
        _path.Height = _canvas.Height = size;
        if (glyph.Filled)
        {
            _path.Stretch = Stretch.None;
            _path.Fill = Foreground ?? ThemeResources.PrimaryText(this);
            _path.Stroke = null;
            _path.StrokeThickness = 0;
        }
        else
        {
            _path.Stretch = Stretch.None;
            _path.Fill = null;
            _path.StrokeThickness = 1.5;
            _path.StrokeStartLineCap = PenLineCap.Round;
            _path.StrokeEndLineCap = PenLineCap.Round;
            _path.StrokeLineJoin = PenLineJoin.Round;
            _path.Stroke = Foreground ?? ThemeResources.PrimaryText(this);
        }
    }

    private void ApplyForeground()
    {
        Brush brush = Foreground ?? ThemeResources.PrimaryText(this);
        if (VectorIconData.Get(Kind) is { Filled: true })
            _path.Fill = brush;
        else
            _path.Stroke = brush;
    }
}
