// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Custom title bar for dialog windows, matching the main window's title bar layout:
/// app icon and title on the left, a single caption close button on the right.
/// </summary>
public partial class DialogTitleBar : UserControl
{
    private readonly string _closeText;
    private string _closeDisabledToolTip = string.Empty;

    public DialogTitleBar()
    {
        InitializeComponent();
        var loc = LocalizationService.Instance;
        ToolTipService.SetToolTip(MinimizeButton,
            loc.TryGet("Window.Minimize", out var minimize) ? minimize : "Minimize");
        _closeText = loc.TryGet("Window.Close", out var close) ? close : "Close";
        ToolTipService.SetToolTip(CloseButton, _closeText);
    }

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value ?? string.Empty;
    }

    public bool ShowMinimize
    {
        get => MinimizeButton.Visibility == Visibility.Visible;
        set => MinimizeButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Text shown on the caption close button when it is disabled.</summary>
    public string CloseDisabledToolTip
    {
        get => _closeDisabledToolTip;
        set
        {
            _closeDisabledToolTip = value ?? string.Empty;
            UpdateCloseToolTip();
        }
    }

    /// <summary>Enables or disables the caption close button without hiding it.</summary>
    public bool CloseEnabled
    {
        get => CloseButton.IsEnabled;
        set
        {
            CloseButton.IsEnabled = value;
            UpdateCloseToolTip();
        }
    }

    private void UpdateCloseToolTip()
    {
        ToolTipService.SetToolTip(CloseButton, CloseEnabled || string.IsNullOrWhiteSpace(_closeDisabledToolTip)
            ? _closeText
            : _closeDisabledToolTip);
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (WindowHelper.FindWindow(this) is { } window)
        {
            e.Handled = true;
            WindowHelper.DragMove(window);
        }
    }

    private void Root_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (WindowHelper.FindWindow(this) is { } window)
        {
            e.Handled = true;
            WindowHelper.ShowSystemMenu(window);
        }
    }

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowHelper.FindWindow(this) is { } window) WindowHelper.Minimize(window);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) =>
        WindowHelper.FindWindow(this)?.Close();
}
