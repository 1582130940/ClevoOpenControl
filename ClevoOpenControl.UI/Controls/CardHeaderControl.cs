// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Text;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Title + subtitle header used inside card rows, matching the
/// Lenovo Legion Toolkit card layout (icon / title+description / accessory control).
/// </summary>
public sealed class CardHeaderControl : Grid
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
        Margin = IconLayout.TitleIconMargin,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _title = new()
    {
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransform = new TranslateTransform { Y = -1 },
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
        VerticalAlignment = VerticalAlignment.Center;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_title, 1);
        titleRow.Children.Add(_icon);
        titleRow.Children.Add(_title);
        Children.Add(titleRow);
        Grid.SetRow(_subtitle, 1);
        Grid.SetRow(_notice, 2);
        Children.Add(_subtitle);
        Children.Add(_notice);

        ActualThemeChanged += (_, _) => ApplyBrushes();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            ApplyBrushes();
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
        ApplyBrushes();
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) ApplyBrushes();
        else UiThread.Post(ApplyBrushes);
    }

    private void ApplyBrushes()
    {
        _icon.Foreground = ThemeResources.SecondaryText(this);
        _title.Foreground = ThemeResources.PrimaryText(this);
        _subtitle.Foreground = ThemeResources.SecondaryText(this);
        _notice.Foreground = ThemeResources.Brush(this, "SystemFillColorCautionBrush",
            Windows.UI.Color.FromArgb(255, 0xCA, 0x50, 0x10));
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
