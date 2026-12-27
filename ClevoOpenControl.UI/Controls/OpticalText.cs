// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Optically centres text on its row's centre line using vertical metrics read from the
/// active bundled font. Source Han Sans has asymmetric hhea and typographic metrics, so a
/// line box centred by WinUI paints its ink below the geometric centre; the lift is
/// calculated from the font tables and scales with FontSize instead of hard-coded offsets.
/// </summary>
public static class OpticalText
{
    public static readonly DependencyProperty CenterProperty = DependencyProperty.RegisterAttached(
        "Center", typeof(bool), typeof(OpticalText), new PropertyMetadata(false, OnCenterChanged));

    private static readonly DependencyProperty FontSizeTokenProperty = DependencyProperty.RegisterAttached(
        "FontSizeToken", typeof(long), typeof(OpticalText), new PropertyMetadata(0L));

    // WinUI returns an identity MatrixTransform from UIElement.RenderTransform when no
    // transform was assigned, so the applied transform must be tracked here instead of
    // inspecting RenderTransform for null/TranslateTransform.
    private static readonly ConditionalWeakTable<FrameworkElement, TranslateTransform> AppliedTransforms = new();

    public static void SetCenter(DependencyObject element, bool value) => element.SetValue(CenterProperty, value);
    public static bool GetCenter(DependencyObject element) => (bool)element.GetValue(CenterProperty);

    private static void OnCenterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if ((bool)e.NewValue)
        {
            element.Loaded -= OnLoaded;
            element.Loaded += OnLoaded;
            long token = 0;
            if (element is TextBlock text)
                token = text.RegisterPropertyChangedCallback(TextBlock.FontSizeProperty, OnFontSizeChanged);
            else if (element is ContentPresenter presenter)
                token = presenter.RegisterPropertyChangedCallback(ContentPresenter.FontSizeProperty, OnFontSizeChanged);
            else if (element is RichTextBlock rich)
                token = rich.RegisterPropertyChangedCallback(RichTextBlock.FontSizeProperty, OnFontSizeChanged);
            element.SetValue(FontSizeTokenProperty, token);
            Apply(element);
            return;
        }
        element.Loaded -= OnLoaded;
        UnregisterFontSizeCallback(element);
        if (AppliedTransforms.TryGetValue(element, out _))
        {
            AppliedTransforms.Remove(element);
            element.ClearValue(UIElement.RenderTransformProperty);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element) Apply(element);
    }

    private static void OnFontSizeChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is FrameworkElement element) Apply(element);
    }

    private static void UnregisterFontSizeCallback(FrameworkElement element)
    {
        long token = (long)element.GetValue(FontSizeTokenProperty);
        if (token == 0) return;
        if (element is TextBlock text)
            text.UnregisterPropertyChangedCallback(TextBlock.FontSizeProperty, token);
        else if (element is ContentPresenter presenter)
            presenter.UnregisterPropertyChangedCallback(ContentPresenter.FontSizeProperty, token);
        else if (element is RichTextBlock rich)
            rich.UnregisterPropertyChangedCallback(RichTextBlock.FontSizeProperty, token);
        element.SetValue(FontSizeTokenProperty, 0L);
    }

    private static void Apply(FrameworkElement element)
    {
        if (!GetCenter(element)) return;
        double fontSize = element switch
        {
            TextBlock text => text.FontSize,
            ContentPresenter presenter => presenter.FontSize,
            RichTextBlock rich => rich.FontSize,
            _ => 0,
        };
        if (fontSize <= 0) return;
        double y = -UiFontService.OpticalOffsetDip(fontSize);
        if (AppliedTransforms.TryGetValue(element, out var applied))
        {
            applied.Y = y;
            return;
        }
        if (element.RenderTransform is TranslateTransform declared)
        {
            declared.Y = y;
            return;
        }
        var translate = new TranslateTransform { Y = y };
        element.RenderTransform = translate;
        AppliedTransforms.Add(element, translate);
    }

    /// <summary>Re-applies the optical lift after a language/font change.</summary>
    public static void Refresh(DependencyObject root)
    {
        if (root is FrameworkElement element && GetCenter(element)) Apply(element);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is DependencyObject child)
                Refresh(child);
        }
    }
}
