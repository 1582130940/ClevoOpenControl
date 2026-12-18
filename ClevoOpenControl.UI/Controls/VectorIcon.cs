// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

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
}

/// <summary>
/// Line icon rendered from a 24x24 viewBox with a uniform 2 px round stroke so every
/// card header, subsection header and button icon shares the same optical size and alignment.
/// </summary>
public sealed class VectorIcon : IconElement
{
    private static readonly Dictionary<VectorIconKind, Geometry> GeometryCache = new();

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(VectorIconKind),
        typeof(VectorIcon),
        new FrameworkPropertyMetadata(VectorIconKind.None, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public VectorIcon()
    {
        Width = 16;
        Height = 16;
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
    }

    public VectorIconKind Kind
    {
        get => (VectorIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    private static Geometry? GetGeometry(VectorIconKind kind)
    {
        if (kind == VectorIconKind.None) return null;
        if (GeometryCache.TryGetValue(kind, out var existing)) return existing;
        string data = VectorIconData.Get(kind);
        if (string.IsNullOrEmpty(data)) return null;
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        GeometryCache[kind] = geometry;
        return geometry;
    }

    protected override UIElement InitializeChildren() => new Grid { IsHitTestVisible = false };

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsNaN(Width) ? 16 : Width;
        double height = double.IsNaN(Height) ? 16 : Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var geometry = GetGeometry(Kind);
        if (geometry is null) return;

        double requested = Math.Min(
            double.IsNaN(Width) ? 16 : Width,
            double.IsNaN(Height) ? 16 : Height);
        double box = Math.Min(requested, Math.Min(width, height));
        if (box <= 0) return;

        var brush = Foreground ?? Brushes.Black;
        double scale = box / 24.0;
        var pen = new Pen(brush, 2.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        drawingContext.PushTransform(new TranslateTransform((width - box) / 2, (height - box) / 2));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, geometry);
        drawingContext.Pop();
        drawingContext.Pop();
    }
}
