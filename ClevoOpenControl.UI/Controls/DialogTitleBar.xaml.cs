// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        MinimizeButton.ToolTip = loc.TryGet("Window.Minimize", out var minimize) ? minimize : "Minimize";
        _closeText = loc.TryGet("Window.Close", out var close) ? close : "Close";
        CloseButton.ToolTip = _closeText;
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
        CloseButton.ToolTip = CloseEnabled || string.IsNullOrWhiteSpace(_closeDisabledToolTip)
            ? _closeText
            : _closeDisabledToolTip;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { Window.GetWindow(this)?.DragMove(); } catch { /* drag canceled */ }
    }

    private void Root_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var window = Window.GetWindow(this);
        if (window is null) return;
        try
        {
            var point = PointToScreen(e.GetPosition(this));
            SystemCommands.ShowSystemMenu(window, point);
        }
        catch { }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) window.WindowState = WindowState.Minimized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}
