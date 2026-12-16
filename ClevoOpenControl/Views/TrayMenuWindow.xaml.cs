// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class TrayMenuWindow : Window
{
    public event EventHandler<PowerMode>? PowerModeRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    private PowerMode _mode = PowerMode.Entertainment;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Deactivated += (_, _) => Close();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshTexts();
        RefreshState();
    }

    public void ShowAt(double screenX, double screenY)
    {
        Show();
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = screenX / dpi.DpiScaleX;
        double y = screenY / dpi.DpiScaleY;
        double width = ActualWidth > 0 ? ActualWidth : 296;
        double height = ActualHeight > 0 ? ActualHeight : 300;
        var work = SystemParameters.WorkArea;
        Left = Math.Min(Math.Max(work.Left + 4, x - width + 12), Math.Max(work.Left + 4, work.Right - width - 4));
        Top = Math.Min(Math.Max(work.Top + 4, y - height - 8), Math.Max(work.Top + 4, work.Bottom - height - 4));
        Activate();
        Focus();
    }

    private void RefreshTexts()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        HeaderTitle.Text = AppEnvironment.AppName;
        HeaderVersion.Text = AppEnvironment.VersionOnly;
        HeaderModel.Text = string.IsNullOrWhiteSpace(caps.Model) ? loc["Common.Dash"] : caps.Model;
        ModeHeader.Text = loc["Tray.SwitchMode"];
        ShowText.Text = loc["Tray.Show"];
        ExitText.Text = loc["Tray.Exit"];
    }

    private void RefreshState()
    {
        try { _mode = AppServices.Hardware.GetPowerMode(); }
        catch { }
        BuildModeRows();
    }

    private void BuildModeRows()
    {
        ModePanel.Children.Clear();
        var modes = new List<PowerMode> { PowerMode.Performance, PowerMode.Entertainment };
        if (AppServices.Hardware.Capabilities.HasPowerSavingMode) modes.Add(PowerMode.PowerSaving);
        modes.Add(PowerMode.Quiet);
        foreach (var mode in modes)
        {
            var captured = mode;
            var row = CreateRow(AppServices.Loc[$"Mode.{mode}"], _mode == mode);
            row.MouseLeftButtonUp += (_, _) =>
            {
                PowerModeRequested?.Invoke(this, captured);
                Close();
            };
            ModePanel.Children.Add(row);
        }
    }

    private Border CreateRow(string text, bool selected)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var check = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 11,
            Foreground = (Brush)FindResource("AccentTextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = selected ? 1 : 0,
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = (Brush)FindResource("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(check);
        grid.Children.Add(label);
        return new Border
        {
            Child = grid,
            CornerRadius = this.FindResource("ControlCornerRadius") is CornerRadius radius ? radius : new CornerRadius(4),
            Padding = new Thickness(8, 7, 8, 7),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Style = (Style)FindResource("TrayRowStyle"),
        };
    }

    private void ShowRow_Click(object sender, MouseButtonEventArgs e)
    {
        ShowRequested?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void ExitRow_Click(object sender, MouseButtonEventArgs e)
    {
        Close();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
