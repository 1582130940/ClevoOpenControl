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
    private readonly TextBlock _title = new()
    {
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
    };

    private readonly TextBlock _subtitle = new()
    {
        FontSize = 11.5,
        Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _notice = new()
    {
        FontSize = 11.5,
        Margin = new Thickness(0, 2, 0, 0),
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
    };

    public CardHeaderControl()
    {
        Orientation = Orientation.Vertical;
        VerticalAlignment = VerticalAlignment.Center;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _notice.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        Children.Add(_title);
        Children.Add(_subtitle);
        Children.Add(_notice);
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
