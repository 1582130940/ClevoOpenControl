// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Resolves the bundled Source Han Sans family for the active UI language. Simplified
/// Chinese and English use the China subset first; Traditional Chinese uses the Taiwan
/// subset first so regional glyph forms match. Both stacks keep the other region's subset
/// and system fonts as fallbacks for characters outside the primary subset.
/// </summary>
public static class UiFontService
{
    private const string SystemFallback = "Microsoft YaHei UI, Segoe UI";

    private const string DefaultSource =
        "ms-appx:///Assets/Fonts/SourceHanSansCN-VF.ttf#Source Han Sans CN VF, " +
        "ms-appx:///Assets/Fonts/SourceHanSansTW-VF.ttf#Source Han Sans TW VF, " + SystemFallback;

    private const string TraditionalSource =
        "ms-appx:///Assets/Fonts/SourceHanSansTW-VF.ttf#Source Han Sans TW VF, " +
        "ms-appx:///Assets/Fonts/SourceHanSansCN-VF.ttf#Source Han Sans CN VF, " + SystemFallback;

    private static readonly Dictionary<(Style Style, bool Traditional), Style> LocalizedStyles = new();
    private static readonly List<(object Key, Style Original, Type TargetType)> ImplicitStyles = new();
    private static readonly Lazy<FontVerticalMetrics?> DefaultMetrics = new(() => ReadBundledMetrics("SourceHanSansCN-VF.ttf"));
    private static readonly Lazy<FontVerticalMetrics?> TraditionalMetrics = new(() => ReadBundledMetrics("SourceHanSansTW-VF.ttf"));
    private static FontFamily? _defaultFont;
    private static FontFamily? _traditionalFont;
    private static bool _installed;

    public static FontFamily DefaultFont =>
        _defaultFont ??= ThemeResources.TryResource("AppFontFamily", out FontFamily font) ? font : new FontFamily(DefaultSource);

    public static FontFamily TraditionalChineseFont =>
        _traditionalFont ??= ThemeResources.TryResource("AppFontFamilyZhHant", out FontFamily font) ? font : new FontFamily(TraditionalSource);

    public static bool IsTraditionalChinese =>
        string.Equals(LocalizationService.Instance.CurrentLanguage, "zh-Hant", StringComparison.OrdinalIgnoreCase);

    public static FontFamily Current => IsTraditionalChinese ? TraditionalChineseFont : DefaultFont;

    public static bool IsUiFontFamily(FontFamily? family) =>
        family?.Source?.Contains("/Assets/Fonts/SourceHanSans", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Downward optical offset in DIPs for the active bundled font at the given size. The
    /// lift is derived from the font's vertical metrics (hhea line box vs OS/2 em box) so it
    /// scales with FontSize and never needs per-control tuning.
    /// </summary>
    public static double OpticalOffsetDip(double fontSize)
    {
        if (fontSize <= 0) return 0;
        var metrics = IsTraditionalChinese ? TraditionalMetrics.Value : DefaultMetrics.Value;
        if (metrics is not { } m) return 0;
        return FontOpticalMetrics.OffsetEm(m) * fontSize;
    }

    /// <summary>
    /// Distance from the top of a natural line box to the centre of the font's ink (baseline
    /// minus the typographic em-box centre), used to top-align icons with the first text line.
    /// </summary>
    public static double TextInkCenterFromLineTop(double fontSize)
    {
        if (fontSize <= 0) return 0;
        var metrics = IsTraditionalChinese ? TraditionalMetrics.Value : DefaultMetrics.Value;
        if (metrics is not { } m || m.UnitsPerEm <= 0) return 0;
        return (m.Ascent / (double)m.UnitsPerEm - FontOpticalMetrics.InkCenterAboveBaselineEm(m)) * fontSize;
    }

    private static FontVerticalMetrics? ReadBundledMetrics(string fileName) =>
        FontOpticalMetrics.ReadFile(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", fileName));

    /// <summary>
    /// Subscribes once to UI language changes and caches the implicit text styles so new
    /// code-created controls pick the language's font stack without a visual tree walk.
    /// </summary>
    public static void EnsureInstalled()
    {
        if (!_installed)
        {
            _installed = true;
            LocalizationService.Instance.LanguageChanged += (_, _) => Refresh();
            CaptureImplicitStyles();
        }
        Refresh();
    }

    public static void Refresh()
    {
        if (!UiThread.HasAccess) { UiThread.Post(Refresh); return; }
        var family = Current;
        InstallImplicitStyles(family);
        foreach (var window in WindowHelper.OpenWindows().ToArray())
            ApplyToWindow(window);
    }

    public static void ApplyToWindow(Window window)
    {
        if (window.Content is DependencyObject root) ApplyToTree(root);
    }

    public static void ApplyToTree(DependencyObject root)
    {
        var family = Current;
        Walk(root, family);
        OpticalText.Refresh(root);
    }

    /// <summary>
    /// Returns a language-correct wrapper for code-resolved text styles (for example
    /// MetricValueStyle used by dynamically created rows) without altering control templates.
    /// </summary>
    public static Style? LocalizeStyle(Style? style)
    {
        if (style is null || !HasUiFontSetter(style)) return style;
        bool traditional = IsTraditionalChinese;
        var key = (style, traditional);
        if (LocalizedStyles.TryGetValue(key, out var cached)) return cached;
        var localized = new Style(style.TargetType) { BasedOn = style };
        localized.Setters.Add(new Setter(FontFamilyPropertyFor(style.TargetType), Current));
        LocalizedStyles[key] = localized;
        return localized;
    }

    private static void CaptureImplicitStyles()
    {
        if (Application.Current?.Resources is not { } resources) return;
        foreach (var (key, type) in new (object Key, Type Type)[]
                 {
                     (typeof(TextBlock), typeof(TextBlock)),
                     (typeof(ToolTip), typeof(ToolTip)),
                     (typeof(Button), typeof(Button)),
                     (typeof(CheckBox), typeof(CheckBox)),
                     (typeof(RadioButton), typeof(RadioButton)),
                     (typeof(ToggleSwitch), typeof(ToggleSwitch)),
                     (typeof(ComboBox), typeof(ComboBox)),
                     (typeof(ComboBoxItem), typeof(ComboBoxItem)),
                     (typeof(TextBox), typeof(TextBox)),
                     (typeof(ContentDialog), typeof(ContentDialog)),
                     (typeof(ListBoxItem), typeof(ListBoxItem)),
                     (typeof(Slider), typeof(Slider)),
                 })
        {
            if (resources.TryGetValue(key, out var value) && value is Style style && HasUiFontSetter(style))
                ImplicitStyles.Add((key, style, type));
        }
    }

    private static void InstallImplicitStyles(FontFamily family)
    {
        if (Application.Current?.Resources is not { } resources) return;
        foreach (var (key, original, type) in ImplicitStyles)
        {
            var style = new Style(type) { BasedOn = original };
            style.Setters.Add(new Setter(FontFamilyPropertyFor(type), family));
            resources[key] = style;
        }
    }

    private static DependencyProperty FontFamilyPropertyFor(Type type) =>
        type == typeof(TextBlock) ? TextBlock.FontFamilyProperty : Control.FontFamilyProperty;

    private static bool HasUiFontSetter(Style style)
    {
        for (Style? current = style; current is not null; current = current.BasedOn)
        {
            var property = FontFamilyPropertyFor(current.TargetType);
            foreach (var setter in current.Setters)
            {
                if (setter is Setter { Property: var dp, Value: FontFamily font } && dp == property && IsUiFontFamily(font))
                    return true;
            }
        }
        return false;
    }

    private static void Walk(DependencyObject node, FontFamily family)
    {
        switch (node)
        {
            case TextBlock text when IsUiFontFamily(text.FontFamily):
                text.FontFamily = family;
                break;
            case RichTextBlock rich when IsUiFontFamily(rich.FontFamily):
                rich.FontFamily = family;
                break;
            case ContentPresenter presenter when IsUiFontFamily(presenter.FontFamily):
                presenter.FontFamily = family;
                break;
            case Control control when IsUiFontFamily(control.FontFamily):
                control.FontFamily = family;
                break;
        }
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(node, i) is DependencyObject child)
                Walk(child, family);
        }
    }
}
