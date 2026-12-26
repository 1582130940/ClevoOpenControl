// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

public enum AppButtonAppearance
{
    Default,
    Primary,
    Transparent,
    Dark,
    Light,
    Info,
    Danger,
    Success,
    Caution,
}

/// <summary>
/// Fluent-looking button that keeps the small set of appearance variants used across the app
/// without relying on template triggers or external control libraries. Hover/pressed brushes are updated in code.
/// </summary>
public sealed class AppButton : Button
{
    public static readonly DependencyProperty AppearanceProperty = DependencyProperty.Register(
        nameof(Appearance), typeof(AppButtonAppearance), typeof(AppButton),
        new PropertyMetadata(AppButtonAppearance.Default, OnAppearanceChanged));

    private bool _pointerOver;
    private bool _pressed;

    public AppButton()
    {
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            UpdateVisual();
        };
        Unloaded += (_, _) => { ThemeService.ThemeApplied -= OnThemeApplied; _pointerOver = _pressed = false; };
        ActualThemeChanged += (_, _) => UpdateVisual();
        IsEnabledChanged += (_, _) => UpdateVisual();
        PointerEntered += (_, _) => { _pointerOver = true; UpdateVisual(); };
        PointerExited += (_, _) => { _pointerOver = _pressed = false; UpdateVisual(); };
        PointerPressed += (_, _) => { _pressed = true; UpdateVisual(); };
        PointerReleased += (_, _) => { _pressed = false; UpdateVisual(); };
        PointerCaptureLost += (_, _) => { _pressed = false; UpdateVisual(); };
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) UpdateVisual();
        else UiThread.Post(UpdateVisual);
    }

    public AppButtonAppearance Appearance
    {
        get => (AppButtonAppearance)GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AppButton)d).UpdateVisual();

    private void UpdateVisual()
    {
        bool dark = ThemeResources.IsDark(this);
        Color accent = ThemeResources.AccentFillColor(this);
        Color onAccent = ThemeResources.OnAccentColor(this);
        Color primaryText = dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0x2C, 0x2C, 0x2C);
        Color fill = dark ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xFD, 0xFD, 0xFD);
        Color hover = dark ? Color.FromArgb(255, 0x38, 0x38, 0x38) : Color.FromArgb(255, 0xF4, 0xF4, 0xF4);
        Color pressed = dark ? Color.FromArgb(255, 0x22, 0x22, 0x22) : Color.FromArgb(255, 0xEC, 0xEC, 0xEC);
        Color stroke = dark ? Color.FromArgb(255, 0x45, 0x45, 0x45) : Color.FromArgb(255, 0xE5, 0xE5, 0xE5);

        Color background = fill;
        Color foreground = primaryText;
        Color border = stroke;
        switch (Appearance)
        {
            case AppButtonAppearance.Primary:
                background = _pressed ? Darken(accent, 0.88) : _pointerOver ? Lighten(accent, 1.06) : accent;
                foreground = onAccent;
                border = background;
                break;
            case AppButtonAppearance.Transparent:
                background = _pressed ? Color.FromArgb(48, 128, 128, 128) : _pointerOver ? Color.FromArgb(28, 128, 128, 128) : Colors.Transparent;
                border = Colors.Transparent;
                break;
            case AppButtonAppearance.Dark:
                background = _pressed ? Color.FromArgb(255, 0x26, 0x26, 0x26) : _pointerOver ? Color.FromArgb(255, 0x35, 0x35, 0x35) : Color.FromArgb(255, 0x2E, 0x2E, 0x2E);
                foreground = Colors.White;
                border = Color.FromArgb(255, 0x3A, 0x3A, 0x3A);
                break;
            case AppButtonAppearance.Light:
                background = _pressed ? Color.FromArgb(255, 0xD2, 0xD2, 0xD2) : _pointerOver ? Color.FromArgb(255, 0xE8, 0xE8, 0xE8) : Color.FromArgb(255, 0xE0, 0xE0, 0xE0);
                foreground = Colors.Black;
                border = Color.FromArgb(255, 0xC8, 0xC8, 0xC8);
                break;
            case AppButtonAppearance.Info:
                background = _pressed ? Color.FromArgb(255, 0x00, 0x5A, 0x9E) : _pointerOver ? Color.FromArgb(255, 0x1A, 0x86, 0xD9) : Color.FromArgb(255, 0x00, 0x78, 0xD4);
                foreground = Colors.White;
                border = background;
                break;
            case AppButtonAppearance.Danger:
                background = _pressed ? Color.FromArgb(255, 0xB1, 0x24, 0x19) : _pointerOver ? Color.FromArgb(255, 0xD1, 0x38, 0x2A) : Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
                foreground = Colors.White;
                border = background;
                break;
            case AppButtonAppearance.Success:
                background = _pressed ? Color.FromArgb(255, 0x0C, 0x6A, 0x0C) : _pointerOver ? Color.FromArgb(255, 0x12, 0x88, 0x12) : Color.FromArgb(255, 0x0F, 0x7B, 0x0F);
                foreground = Colors.White;
                border = background;
                break;
            case AppButtonAppearance.Caution:
                background = _pressed ? Color.FromArgb(255, 0xAD, 0x44, 0x0E) : _pointerOver ? Color.FromArgb(255, 0xD9, 0x58, 0x12) : Color.FromArgb(255, 0xCA, 0x50, 0x10);
                foreground = Colors.White;
                border = background;
                break;
            default:
                background = _pressed ? pressed : _pointerOver ? hover : fill;
                border = _pointerOver || _pressed ? stroke : stroke;
                break;
        }

        Background = new SolidColorBrush(background);
        Foreground = new SolidColorBrush(foreground);
        BorderBrush = new SolidColorBrush(border);
        BorderThickness = Appearance == AppButtonAppearance.Transparent ? new Thickness(0) : new Thickness(1);
        Opacity = IsEnabled ? 1 : 0.45;
    }

    private static Color Lighten(Color c, double factor) => Color.FromArgb(c.A,
        (byte)Math.Clamp(c.R * factor, 0, 255),
        (byte)Math.Clamp(c.G * factor, 0, 255),
        (byte)Math.Clamp(c.B * factor, 0, 255));

    private static Color Darken(Color c, double factor) => Color.FromArgb(c.A,
        (byte)Math.Clamp(c.R * factor, 0, 255),
        (byte)Math.Clamp(c.G * factor, 0, 255),
        (byte)Math.Clamp(c.B * factor, 0, 255));
}
