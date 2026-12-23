// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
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
}

/// <summary>
/// Line icon rendered from a 24x24 viewBox with a uniform 2 px round stroke so every
/// card header, subsection header and button icon shares the same optical size and alignment.
/// Implemented with a WinUI Path child so no custom drawing surface is required.
/// </summary>
public sealed class VectorIcon : Grid
{
    private readonly Path _path = new()
    {
        Stretch = Stretch.Uniform,
        StrokeThickness = 2,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Fill = null,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(VectorIconKind), typeof(VectorIcon),
        new PropertyMetadata(VectorIconKind.None, OnKindChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(VectorIcon),
        new PropertyMetadata(null, OnForegroundChanged));

    public VectorIcon()
    {
        Width = 16;
        Height = 16;
        IsHitTestVisible = false;
        Children.Add(_path);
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

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyKind();

    private static void OnForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((VectorIcon)d).ApplyForeground();

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) ApplyForeground();
        else UiThread.Post(ApplyForeground);
    }

    private void ApplyKind()
    {
        // WinUI does not allow one Geometry instance to be assigned to multiple Path.Data
        // properties, so every icon parses its own geometry instead of sharing a static cache.
        Geometry? geometry = null;
        if (Kind != VectorIconKind.None)
        {
            string data = VectorIconData.Get(Kind);
            if (!string.IsNullOrEmpty(data))
            {
                try { geometry = XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry; }
                catch { geometry = null; }
            }
        }
        _path.Data = geometry;
    }

    private void ApplyForeground()
    {
        _path.Stroke = Foreground ?? ThemeResources.PrimaryText(this);
    }
}
