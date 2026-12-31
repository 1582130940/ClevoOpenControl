// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>Small helpers for resolving theme colours and brushes in code-created WinUI elements.</summary>
public static class ThemeResources
{
    public static bool IsDark(FrameworkElement? element)
    {
        // The app theme is a single explicit preference. Reading it directly avoids a stale
        // ActualTheme on elements inside a collapsed panel after a theme switch.
        try
        {
            if (Application.Current is not null)
                return ThemeService.Resolve(AppServices.Settings.Current.Theme) == ElementTheme.Dark;
        }
        catch { }
        try { return element?.ActualTheme == ElementTheme.Dark; }
        catch { return false; }
    }

    public static Color AccentColor(FrameworkElement? element)
    {
        if (TryResource("SystemAccentColor", out Color color)) return color;
        return IsDark(element) ? Color.FromArgb(255, 0x60, 0xCD, 0xFF) : Color.FromArgb(255, 0x00, 0x78, 0xD4);
    }

    private static readonly Lazy<Windows.UI.ViewManagement.UISettings> UiSettings =
        new(() => new Windows.UI.ViewManagement.UISettings());

    /// <summary>Whether Windows animations are enabled for this session (reduced motion).</summary>
    public static bool AnimationsEnabled
    {
        get
        {
            try { return UiSettings.Value.AnimationsEnabled; }
            catch { return true; }
        }
    }

    /// <summary>Fluent accent fill shade for the active theme (AccentLight2 in dark, AccentDark1 in light).</summary>
    public static Color AccentFillColor(FrameworkElement? element) =>
        AccentFillColorForTheme(IsDark(element));

    private static Color AccentFillColorForTheme(bool dark)
    {
        try
        {
            Color color = UiSettings.Value.GetColorValue(dark
                ? Windows.UI.ViewManagement.UIColorType.AccentLight2
                : Windows.UI.ViewManagement.UIColorType.AccentDark1);
            if (color.R != 0 || color.G != 0 || color.B != 0)
                return Color.FromArgb(255, color.R, color.G, color.B);
        }
        catch { }
        Color accent = AccentColor(null);
        return dark ? Scale(accent, 1.35) : Scale(accent, 0.82);
    }

    /// <summary>Foreground colour paired with <see cref="AccentFillColor"/>.</summary>
    public static Color OnAccentColor(FrameworkElement? element) =>
        IsDark(element) ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 255, 255, 255);

    private static Color Scale(Color color, double factor) => Color.FromArgb(color.A,
        (byte)Math.Clamp(color.R * factor, 0, 255),
        (byte)Math.Clamp(color.G * factor, 0, 255),
        (byte)Math.Clamp(color.B * factor, 0, 255));

    public static Brush Brush(FrameworkElement? element, string key, Color fallback)
    {
        if (element is not null && TryThemeColor(key, IsDark(element), out var color))
            return new SolidColorBrush(color);
        if (TryResource(key, out Brush brush)) return brush;
        return new SolidColorBrush(fallback);
    }

    public static Brush PrimaryText(FrameworkElement? element) =>
        Brush(element, "TextFillColorPrimaryBrush",
            IsDark(element) ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x2C, 0x2C, 0x2C));

    public static Brush SecondaryText(FrameworkElement? element) =>
        Brush(element, "TextFillColorSecondaryBrush",
            IsDark(element) ? Color.FromArgb(204, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x72, 0x72, 0x72));

    public static Brush ControlFill(FrameworkElement? element) =>
        Brush(element, "ControlFillColorDefaultBrush",
            IsDark(element) ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xFB, 0xFB, 0xFB));

    public static Style? Style(string key) => TryResource(key, out Style style) ? UiFontService.LocalizeStyle(style) : null;

    public static bool TryResource<T>(string key, out T value)
    {
        try
        {
            var resources = Application.Current?.Resources;
            if (resources is not null && resources.TryGetValue(key, out var resource) && resource is T typed)
            {
                value = typed;
                return true;
            }
        }
        catch { }
        value = default!;
        return false;
    }

    private static bool TryThemeColor(string key, bool dark, out Color color)
    {
        color = default;
        switch (key)
        {
            case "TextFillColorPrimaryBrush":
                color = dark ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x2C, 0x2C, 0x2C);
                return true;
            case "TextFillColorSecondaryBrush":
                color = dark ? Color.FromArgb(197, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x72, 0x72, 0x72);
                return true;
            case "TextFillColorTertiaryBrush":
                color = dark ? Color.FromArgb(135, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x8C, 0x8C, 0x8C);
                return true;
            case "TextFillColorDisabledBrush":
                color = dark ? Color.FromArgb(93, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0xA0, 0xA0, 0xA0);
                return true;
            case "ControlFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xFB, 0xFB, 0xFB);
                return true;
            case "ControlFillColorSecondaryBrush":
                color = dark ? Color.FromArgb(255, 0x38, 0x38, 0x38) : Color.FromArgb(255, 0xF3, 0xF3, 0xF3);
                return true;
            case "ControlFillColorTertiaryBrush":
                color = dark ? Color.FromArgb(255, 0x22, 0x22, 0x22) : Color.FromArgb(255, 0xEB, 0xEB, 0xEB);
                return true;
            case "ControlStrongFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x8A, 0x8A, 0x8A);
                return true;
            case "ControlStrokeColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x45, 0x45, 0x45) : Color.FromArgb(255, 0xEA, 0xEA, 0xEA);
                return true;
            case "ControlStrokeColorSecondaryBrush":
                color = dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3A) : Color.FromArgb(255, 0xDC, 0xDC, 0xDC);
                return true;
            case "CardBackgroundFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xFB, 0xFB, 0xFB);
                return true;
            case "CardStrokeColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3A) : Color.FromArgb(255, 0xEA, 0xEA, 0xEA);
                return true;
            case "LayerFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xF8, 0xF8, 0xF8);
                return true;
            case "SolidBackgroundFillColorBaseBrush":
            case "ApplicationBackgroundBrush":
                color = dark ? Color.FromArgb(255, 0x20, 0x20, 0x20) : Color.FromArgb(255, 0xF6, 0xF6, 0xF6);
                return true;
            case "SolidBackgroundFillColorTertiaryBrush":
            case "ContextMenuBackground":
                color = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xFB, 0xFB, 0xFB);
                return true;
            case "AccentFillColorDefaultBrush":
                color = AccentFillColorForTheme(dark);
                return true;
            case "AccentTextFillColorPrimaryBrush":
                color = dark ? Color.FromArgb(255, 0x99, 0xEB, 0xFF) : Color.FromArgb(255, 0x00, 0x5F, 0xB8);
                return true;
            case "SubtleFillColorSecondaryBrush":
                color = dark ? Color.FromArgb(24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(20, 0x00, 0x00, 0x00);
                return true;
            case "SubtleFillColorTertiaryBrush":
                color = dark ? Color.FromArgb(16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(12, 0x00, 0x00, 0x00);
                return true;
            case "SystemFillColorCriticalBrush":
                color = dark ? Color.FromArgb(255, 0xFF, 0x99, 0xA4) : Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
                return true;
            case "SystemFillColorSuccessBrush":
                color = dark ? Color.FromArgb(255, 0x6C, 0xCB, 0x5F) : Color.FromArgb(255, 0x0F, 0x7B, 0x0F);
                return true;
            case "SystemFillColorCautionBrush":
                color = dark ? Color.FromArgb(255, 0xFC, 0xE1, 0x00) : Color.FromArgb(255, 0x9D, 0x5D, 0x00);
                return true;
            case "SystemFillColorCautionBackgroundBrush":
                color = dark ? Color.FromArgb(255, 0x43, 0x35, 0x19) : Color.FromArgb(255, 0xFF, 0xF4, 0xCE);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Measures the widest single-line rendered width among a set of labels using the given
    /// style so multi-row lists align columns automatically across locales and DPI scales.
    /// </summary>
    public static double MeasureMaxTextWidth(IEnumerable<string> texts, Style? style,
        double minWidth = 0, double padding = 2)
    {
        double max = 0;
        var probe = new TextBlock { Style = style, TextWrapping = TextWrapping.NoWrap };
        var infinite = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (string text in texts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            probe.Text = text;
            probe.Measure(infinite);
            if (probe.DesiredSize.Width > max) max = probe.DesiredSize.Width;
        }
        return max > 0 ? Math.Max(minWidth, Math.Ceiling(max) + padding) : minWidth;
    }
}
