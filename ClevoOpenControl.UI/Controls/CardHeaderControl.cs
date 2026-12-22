// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Title + subtitle header used inside WPF UI CardControl rows, matching the
/// Lenovo Legion Toolkit card layout (icon / title+description / accessory control).
/// </summary>
public sealed class CardHeaderControl : StackPanel
{
    public static readonly DependencyProperty IconKindProperty = DependencyProperty.Register(
        nameof(IconKind),
        typeof(VectorIconKind),
        typeof(CardHeaderControl),
        new PropertyMetadata(VectorIconKind.None, OnIconKindChanged));

    private readonly VectorIcon _icon = new()
    {
        Width = 16,
        Height = 16,
        Margin = new Thickness(0, 1.5, 8, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _title = new()
    {
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBlock _subtitle = new()
    {
        FontSize = 12,
        Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _notice = new()
    {
        FontSize = 12,
        Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    public CardHeaderControl()
    {
        Orientation = Orientation.Vertical;
        VerticalAlignment = VerticalAlignment.Center;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        _icon.SetResourceReference(VectorIcon.ForegroundProperty, "TextFillColorSecondaryBrush");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _notice.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        var titleRow = new DockPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(_icon);
        titleRow.Children.Add(_title);
        Children.Add(titleRow);
        Children.Add(_subtitle);
        Children.Add(_notice);
    }

    public VectorIconKind IconKind
    {
        get => (VectorIconKind)GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    private static void OnIconKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CardHeaderControl header) return;
        header._icon.Kind = (VectorIconKind)e.NewValue;
        header._icon.Visibility = header._icon.Kind == VectorIconKind.None ? Visibility.Collapsed : Visibility.Visible;
    }

    public string Title
    {
        get => _title.Text;
        set => _title.Text = value ?? string.Empty;
    }

    public string Subtitle
    {
        get => _subtitle.Text;
        set
        {
            _subtitle.Text = value ?? string.Empty;
            _subtitle.Visibility = string.IsNullOrWhiteSpace(_subtitle.Text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Visible caution text shown below the subtitle when the control is unavailable.</summary>
    public string? Notice
    {
        get => _notice.Text;
        set
        {
            _notice.Text = value ?? string.Empty;
            _notice.Visibility = string.IsNullOrWhiteSpace(_notice.Text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
