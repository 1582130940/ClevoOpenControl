// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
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
    Network,
    Bluetooth,
    Clock,
    Tv,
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
/// The single icon renderer for the application. Monochrome glyphs come from one normalized
/// path table and render on a fixed artboard (24 units for Lucide line glyphs, 14–20 units
/// for Fluent System Icons outlines) that scales to the control's display size. Colored SVG
/// assets use Microsoft's SVG path: <see cref="SvgImageSource"/> displayed by an
/// <see cref="Image"/>, which supports secure static mode and keeps the artwork's own
/// colors; <see cref="Foreground"/> only tints the path glyphs.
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

    // SvgImageSource decodes at the size assigned by layout when RasterizePixelWidth/Height
    // stay NaN, preserving the SVG aspect ratio and matching the control's explicit size.
    private readonly Image _svgImage = new()
    {
        Stretch = Stretch.Uniform,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Visibility = Visibility.Collapsed,
    };

    private SvgImageSource? _svgSource;
    private string? _svgKey;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(VectorIconKind), typeof(VectorIcon),
        new PropertyMetadata(VectorIconKind.None, OnKindChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(VectorIcon),
        new PropertyMetadata(null, OnForegroundChanged));

    /// <summary>
    /// When true, the path glyph ink is scaled optically to fill the control's artboard so
    /// icons with different artboard padding share the same visible size (used by the OSD
    /// badges). SVG images keep their own viewBox padding.
    /// </summary>
    public static readonly DependencyProperty FitInkProperty = DependencyProperty.Register(
        nameof(FitInk), typeof(bool), typeof(VectorIcon),
        new PropertyMetadata(false, OnFitInkChanged));

    /// <summary>
    /// Optional SVG asset URI, for example <c>ms-appx:///Assets/Icons/name.svg</c> or a path
    /// relative to the app package root. When set it takes precedence over <see cref="Kind"/>
    /// and renders through <see cref="SvgImageSource"/>; the SVG keeps its original colors.
    /// </summary>
    public static readonly DependencyProperty SvgSourceProperty = DependencyProperty.Register(
        nameof(SvgSource), typeof(string), typeof(VectorIcon),
        new PropertyMetadata(null, OnSvgSourceChanged));

    public VectorIcon()
    {
        Width = 16;
        Height = 16;
        IsHitTestVisible = false;
        _canvas.Children.Add(_path);
        _viewbox.Child = _canvas;
        Children.Add(_viewbox);
        Children.Add(_svgImage);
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

    public string? SvgSource
    {
        get => (string?)GetValue(SvgSourceProperty);
        set => SetValue(SvgSourceProperty, value);
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyKind();

    private static void OnForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyForeground();

    private static void OnFitInkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyKind();

    private static void OnSvgSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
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
        IconGlyph? glyph = VectorIconData.Get(Kind);
        string? svgSource = string.IsNullOrWhiteSpace(SvgSource) ? glyph?.SvgSource : SvgSource;
        if (!string.IsNullOrWhiteSpace(svgSource))
        {
            ApplySvg(svgSource);
            return;
        }
        ClearSvg();
        _viewbox.Visibility = Visibility.Visible;
        if (glyph is not { } glyphInfo) return;
        Geometry? geometry = IconPathParser.Parse(glyphInfo.Data, nonzero: glyphInfo.Filled);
        if (geometry is null) return;
        double size = glyphInfo.ViewBox;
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
                    double strokePad = glyphInfo.Filled ? 0 : 0.75;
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
        if (glyphInfo.Filled)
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

    private void ApplySvg(string source)
    {
        if (!string.Equals(_svgKey, source, StringComparison.Ordinal)) ClearSvg();
        _viewbox.Visibility = Visibility.Collapsed;
        _svgImage.Visibility = Visibility.Visible;
        if (string.Equals(_svgKey, source, StringComparison.Ordinal)) return;
        _svgKey = source;
        Uri? uri = ResolveSvgUri(source);
        if (uri is null)
        {
            AppEnvironment.LogOnce($"svg-icon:{source}", $"Invalid SVG icon source: {source}");
            return;
        }
        try
        {
            // Attach OpenFailed before UriSource starts the asynchronous decode.
            var svg = new SvgImageSource();
            svg.OpenFailed += OnSvgOpenFailed;
            svg.UriSource = uri;
            _svgSource = svg;
            _svgImage.Source = svg;
        }
        catch (Exception ex)
        {
            AppEnvironment.LogOnce($"svg-icon:{source}", $"SVG icon source failed: {source}", ex);
        }
    }

    private void ClearSvg()
    {
        _svgKey = null;
        if (_svgSource is not null)
        {
            _svgSource.OpenFailed -= OnSvgOpenFailed;
            _svgSource = null;
        }
        _svgImage.Source = null;
        _svgImage.Visibility = Visibility.Collapsed;
    }

    private void OnSvgOpenFailed(SvgImageSource sender, SvgImageSourceFailedEventArgs args) =>
        AppEnvironment.LogOnce($"svg-icon:{_svgKey}", $"SVG icon open failed: {_svgKey} ({args.Status})");

    private static Uri? ResolveSvgUri(string source)
    {
        string value = source.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absolute))
            return absolute.Scheme is "ms-appx" or "ms-appdata" ? absolute : null;
        string relative = value.Replace('\\', '/').TrimStart('/');
        return relative.Length > 0 && Uri.TryCreate("ms-appx:///" + relative, UriKind.Absolute, out Uri? appRelative)
            ? appRelative : null;
    }

    private void ApplyForeground()
    {
        if (VectorIconData.Get(Kind) is not { } glyph || glyph.IsSvg) return;
        Brush brush = Foreground ?? ThemeResources.PrimaryText(this);
        if (glyph.Filled)
            _path.Fill = brush;
        else
            _path.Stroke = brush;
    }
}
