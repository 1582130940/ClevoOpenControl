// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>Small helpers for resolving theme colours and brushes in code-created WinUI elements.</summary>
public static class ThemeResources
{
    public static bool IsDark(FrameworkElement? element) =>
        element?.ActualTheme == ElementTheme.Dark;

    public static Color AccentColor(FrameworkElement? element)
    {
        if (TryResource("SystemAccentColor", out Color color)) return color;
        return IsDark(element) ? Color.FromArgb(255, 0x60, 0xCD, 0xFF) : Color.FromArgb(255, 0x00, 0x78, 0xD4);
    }

    public static Brush Brush(FrameworkElement? element, string key, Color fallback)
    {
        if (element is not null && TryThemeColor(key, IsDark(element), out var color))
            return new SolidColorBrush(color);
        if (TryResource(key, out Brush brush)) return brush;
        return new SolidColorBrush(fallback);
    }

    public static Brush PrimaryText(FrameworkElement? element) =>
        Brush(element, "TextFillColorPrimaryBrush",
            IsDark(element) ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x1A, 0x1A, 0x1A));

    public static Brush SecondaryText(FrameworkElement? element) =>
        Brush(element, "TextFillColorSecondaryBrush",
            IsDark(element) ? Color.FromArgb(204, 0xFF, 0xFF, 0xFF) : Color.FromArgb(204, 0x1A, 0x1A, 0x1A));

    public static Brush ControlFill(FrameworkElement? element) =>
        Brush(element, "ControlFillColorDefaultBrush",
            IsDark(element) ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xF9, 0xF9, 0xF9));

    public static Style? Style(string key) => TryResource(key, out Style style) ? style : null;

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
                color = dark ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
                return true;
            case "TextFillColorSecondaryBrush":
                color = dark ? Color.FromArgb(204, 0xFF, 0xFF, 0xFF) : Color.FromArgb(204, 0x1A, 0x1A, 0x1A);
                return true;
            case "TextFillColorTertiaryBrush":
                color = dark ? Color.FromArgb(153, 0xFF, 0xFF, 0xFF) : Color.FromArgb(153, 0x1A, 0x1A, 0x1A);
                return true;
            case "ControlFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2D, 0x2D, 0x2D) : Color.FromArgb(255, 0xF9, 0xF9, 0xF9);
                return true;
            case "ControlFillColorSecondaryBrush":
                color = dark ? Color.FromArgb(255, 0x38, 0x38, 0x38) : Color.FromArgb(255, 0xF0, 0xF0, 0xF0);
                return true;
            case "ControlFillColorTertiaryBrush":
                color = dark ? Color.FromArgb(255, 0x22, 0x22, 0x22) : Color.FromArgb(255, 0xE5, 0xE5, 0xE5);
                return true;
            case "ControlStrongFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x8A, 0x8A, 0x8A);
                return true;
            case "ControlStrokeColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x45, 0x45, 0x45) : Color.FromArgb(255, 0xD5, 0xD5, 0xD5);
                return true;
            case "ControlStrokeColorSecondaryBrush":
                color = dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3A) : Color.FromArgb(255, 0xC8, 0xC8, 0xC8);
                return true;
            case "CardBackgroundFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xF9, 0xF9, 0xF9);
                return true;
            case "CardStrokeColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3A) : Color.FromArgb(255, 0xE5, 0xE5, 0xE5);
                return true;
            case "LayerFillColorDefaultBrush":
                color = dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 0xF7, 0xF7, 0xF7);
                return true;
            case "SolidBackgroundFillColorBaseBrush":
            case "ApplicationBackgroundBrush":
                color = dark ? Color.FromArgb(255, 0x20, 0x20, 0x20) : Color.FromArgb(255, 0xF3, 0xF3, 0xF3);
                return true;
            case "SolidBackgroundFillColorTertiaryBrush":
            case "ContextMenuBackground":
                color = dark ? Color.FromArgb(255, 0x28, 0x28, 0x28) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
                return true;
            case "AccentFillColorDefaultBrush":
                color = AccentColor(null);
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
                color = dark ? Color.FromArgb(255, 0xFF, 0x6B, 0x6B) : Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
                return true;
            case "SystemFillColorSuccessBrush":
                color = dark ? Color.FromArgb(255, 0x6C, 0xCB, 0x5F) : Color.FromArgb(255, 0x0F, 0x7B, 0x0F);
                return true;
            case "SystemFillColorCautionBrush":
                color = dark ? Color.FromArgb(255, 0xF5, 0xB9, 0x42) : Color.FromArgb(255, 0xCA, 0x50, 0x10);
                return true;
            case "SystemFillColorCautionBackgroundBrush":
                color = dark ? Color.FromArgb(51, 0xF5, 0xB9, 0x42) : Color.FromArgb(31, 0xCA, 0x50, 0x10);
                return true;
            default:
                return false;
        }
    }
}
