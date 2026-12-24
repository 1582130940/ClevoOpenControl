// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

public enum FluentIconKind
{
    None,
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
    ModePowerSaving
}

/// <summary>
/// Filled Fluent System Icons glyph rendered from its original 20/24-unit outline.
/// The sidebar and tray menu use the same icon shapes as the original WPF UI.
/// </summary>
public sealed class FluentIcon : Grid
{
    private readonly Path _path = new()
    {
        Stretch = Stretch.Uniform,
        Fill = null,
        Stroke = null,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(FluentIconKind), typeof(FluentIcon),
        new PropertyMetadata(FluentIconKind.None, OnKindChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(FluentIcon),
        new PropertyMetadata(null, OnForegroundChanged));

    public FluentIcon()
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

    public FluentIconKind Kind
    {
        get => (FluentIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FluentIcon)d).ApplyKind();

    private static void OnForegroundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FluentIcon)d).ApplyForeground();

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) ApplyForeground();
        else UiThread.Post(ApplyForeground);
    }

    private void ApplyKind()
    {
        Geometry? geometry = null;
        if (Kind != FluentIconKind.None)
        {
            string data = FluentIconData.Get(Kind);
            if (!string.IsNullOrEmpty(data))
            {
                try { geometry = XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry; }
                catch { geometry = null; }
            }
        }
        _path.Data = geometry;
    }

    private void ApplyForeground() => _path.Fill = Foreground ?? ThemeResources.PrimaryText(this);
}
