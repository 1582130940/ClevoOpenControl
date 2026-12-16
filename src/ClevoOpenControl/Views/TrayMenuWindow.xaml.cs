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
    public event EventHandler<FanMode>? FanModeRequested;
    public event EventHandler<bool>? ActiveFanControlRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    private PowerMode _mode = PowerMode.Entertainment;
    private FanMode _fanMode = FanMode.Auto;
    private bool _fanExpanded;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Deactivated += (_, _) => Close();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (AppServices.Telemetry is not null)
        {
            AppServices.Telemetry.Updated += OnTelemetryUpdated;
            RefreshTelemetry(AppServices.Telemetry.Current);
        }
        RefreshTexts();
        RefreshState();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (AppServices.Telemetry is not null) AppServices.Telemetry.Updated -= OnTelemetryUpdated;
        base.OnClosed(e);
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => RefreshTelemetry(snapshot)); return; }
        RefreshTelemetry(snapshot);
    }

    public void ShowAt(double screenX, double screenY)
    {
        Show();
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = screenX / dpi.DpiScaleX;
        double y = screenY / dpi.DpiScaleY;
        double width = ActualWidth > 0 ? ActualWidth : 348;
        double height = ActualHeight > 0 ? ActualHeight : 420;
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
        TrayCpuLabel.Text = loc["Overview.CPU"];
        TrayGpuLabel.Text = loc["Overview.GPU"];
        TrayPchLabel.Text = loc["Overview.PchTemp"];
        TrayBatteryLabel.Text = loc["Overview.BatteryLevel"];
        ModeHeader.Text = loc["Tray.SwitchMode"];
        FanHeaderText.Text = loc["Tray.FanCurve"];
        ActiveFanText.Text = loc["Tray.SmartFan"];
        ShowText.Text = loc["Tray.Show"];
        ExitText.Text = loc["Tray.Exit"];
        TrayPchLabel.Visibility = caps.HasPchTemperature ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshState()
    {
        try
        {
            _mode = AppServices.Hardware.GetPowerMode();
            _fanMode = AppServices.Hardware.GetFanMode();
        }
        catch { }
        BuildModeRows();
        BuildFanRows();
        ActiveFanCheck.Opacity = AppServices.Settings.Current.ActiveFanControl ? 1 : 0;
        FanOptionsPanel.Visibility = _fanExpanded ? Visibility.Visible : Visibility.Collapsed;
        FanChevron.Text = _fanExpanded ? "\uE70E" : "\uE70D";
    }

    private void BuildModeRows()
    {
        ModePanel.Children.Clear();
        foreach (var mode in new[] { PowerMode.Performance, PowerMode.Entertainment, PowerMode.Quiet })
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

    private void BuildFanRows()
    {
        FanOptionsPanel.Children.Clear();
        var loc = AppServices.Loc;
        var options = new List<FanMode> { FanMode.Auto };
        switch (_mode)
        {
            case PowerMode.Performance:
                options.Add(FanMode.Max);
                options.Add(FanMode.Custom);
                if (AppServices.Hardware.Capabilities.HasFanTurbo) options.Add(FanMode.MaxQ);
                break;
            case PowerMode.Entertainment:
                options.Add(FanMode.Silent);
                options.Add(FanMode.Max);
                options.Add(FanMode.Custom);
                break;
            default:
                options.Add(FanMode.Max);
                options.Add(FanMode.Custom);
                break;
        }
        if (!options.Contains(_fanMode)) options.Add(_fanMode);
        foreach (var fanMode in options)
        {
            var captured = fanMode;
            var row = CreateRow(loc[$"FanMode.{fanMode}"], _fanMode == fanMode);
            row.MouseLeftButtonUp += (_, _) =>
            {
                FanModeRequested?.Invoke(this, captured);
                _fanMode = captured;
                BuildFanRows();
                FanCurrentText.Text = loc[$"FanMode.{captured}"];
            };
            FanOptionsPanel.Children.Add(row);
        }
        FanCurrentText.Text = loc[$"FanMode.{_fanMode}"];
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
            Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0xCD, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = selected ? 1 : 0,
        };
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(check);
        grid.Children.Add(label);
        return new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 7, 8, 7),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Style = (Style)FindResource("TrayRowStyle"),
        };
    }

    private void RefreshTelemetry(TelemetrySnapshot? s)
    {
        var loc = AppServices.Loc;
        if (s is null)
        {
            TrayCpuText.Text = TrayGpuText.Text = TrayPchText.Text = TrayBatteryText.Text = loc["Common.Dash"];
            return;
        }
        TrayCpuText.Text = $"{Temp(s.CpuTemperatureC)} · {Percent(s.CpuUsagePercent)} · {Rpm(s.CpuFanRpm)}";
        TrayGpuText.Text = $"{Temp(s.GpuTemperatureC)} · {Watt(s.GpuPowerW)}";
        TrayPchText.Text = Temp(s.PchTemperatureC);
        TrayBatteryText.Text = s.BatteryPercent.HasValue ? $"{s.BatteryPercent.Value:0}% · {LocalizedBattery(s.BatteryStatus)}" : loc["Common.Dash"];
    }

    private static string Temp(double? v) => v.HasValue ? $"{v.Value:0}°C" : "—";
    private static string Percent(double? v) => v.HasValue ? $"{v.Value:0}%" : "—";
    private static string Watt(double? v) => v.HasValue ? $"{v.Value:0.#}W" : "—";
    private static string Rpm(int? v) => v.HasValue ? $"{v.Value}RPM" : "—";

    private static string LocalizedBattery(string status)
    {
        var loc = AppServices.Loc;
        return status switch
        {
            "Charging" => loc["Battery.Charging"],
            "Discharging" => loc["Battery.Discharging"],
            "FullyCharged" => loc["Battery.Full"],
            "OnAc" => loc["Battery.OnAc"],
            _ => loc["Battery.Unknown"],
        };
    }

    private void FanHeaderRow_Click(object sender, MouseButtonEventArgs e)
    {
        _fanExpanded = !_fanExpanded;
        FanOptionsPanel.Visibility = _fanExpanded ? Visibility.Visible : Visibility.Collapsed;
        FanChevron.Text = _fanExpanded ? "\uE70E" : "\uE70D";
    }

    private void ActiveFanRow_Click(object sender, MouseButtonEventArgs e)
    {
        bool next = !AppServices.Settings.Current.ActiveFanControl;
        ActiveFanControlRequested?.Invoke(this, next);
        ActiveFanCheck.Opacity = next ? 1 : 0;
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
