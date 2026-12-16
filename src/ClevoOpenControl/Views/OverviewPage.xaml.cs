// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class OverviewPage : UserControl
{
    private TelemetrySnapshot _snapshot = new();
    private bool _initialized;

    public OverviewPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { if (!_initialized) { _initialized = true; ApplyLanguage(); BindTelemetry(_snapshot); } };
    }

    public void OnNavigatedTo()
    {
        ApplyLanguage();
        BindTelemetry(_snapshot);
    }

    public void BindTelemetry(TelemetrySnapshot snapshot)
    {
        _snapshot = snapshot;
        UpdateTelemetry(snapshot);
    }

    public async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        try { await AppServices.Telemetry.PollOnceAsync(); }
        catch (Exception ex) { AppEnvironment.Log("Manual telemetry refresh failed", ex); }
    }

    public void UpdateTelemetry(TelemetrySnapshot s)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => UpdateTelemetry(s)); return; }
        _snapshot = s;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;

        CpuNameText.Text = string.IsNullOrWhiteSpace(s.CpuName) ? caps.CpuName : s.CpuName;
        GpuNameText.Text = string.IsNullOrWhiteSpace(s.GpuName) ? caps.GpuName : s.GpuName;
        CpuUsageValue.Text = Percent(s.CpuUsagePercent);
        CpuFreqValue.Text = s.CpuFrequencyMhz.HasValue ? $"{s.CpuFrequencyMhz.Value:0} MHz" : loc["Common.Dash"];
        CpuFanValue.Text = s.CpuFanRpm.HasValue ? $"{s.CpuFanRpm.Value} RPM" : loc["Common.Dash"];
        CpuTempValue.Text = Temp(s.CpuTemperatureC);
        CpuPowerValue.Text = Watt(s.CpuPowerW);

        GpuUsageValue.Text = Percent(s.GpuUsagePercent);
        GpuClockValue.Text = s.GpuClockMhz.HasValue ? $"{s.GpuClockMhz.Value:0} MHz" : loc["Common.Dash"];
        GpuFanValue.Text = s.GpuFanRpm.HasValue ? $"{s.GpuFanRpm.Value} RPM" : loc["Common.Dash"];
        GpuTempValue.Text = Temp(s.GpuTemperatureC);
        GpuPowerValue.Text = Watt(s.GpuPowerW);
        GpuVramValue.Text = s.GpuMemoryUsedMb.HasValue
            ? $"{(s.GpuMemoryTotalMb.HasValue ? $"{s.GpuMemoryUsedMb.Value:0} / {s.GpuMemoryTotalMb.Value:0} MB" : $"{s.GpuMemoryUsedMb.Value:0} MB")}"
            : loc["Common.Dash"];

        NpuCard.Visibility = caps.HasNpu ? Visibility.Visible : Visibility.Collapsed;
        NpuNameText.Text = caps.NpuName ?? string.Empty;
        NpuUsageValue.Text = s.NpuUsagePercent.HasValue ? Percent(s.NpuUsagePercent) : loc["Common.Dash"];
        NpuUsageLabel.Visibility = caps.HasNpuUsage ? Visibility.Visible : Visibility.Collapsed;
        NpuUsageValue.Visibility = caps.HasNpuUsage ? Visibility.Visible : Visibility.Collapsed;

        PchTempValue.Text = Temp(s.PchTemperatureC);
        SetRowVisible(PchTempLabel, s.PchTemperatureC.HasValue);
        BatteryStatusValue.Text = LocalizedBatteryStatus(s.BatteryStatus);
        BatteryLevelValue.Text = s.BatteryPercent.HasValue ? $"{s.BatteryPercent.Value:0}%" : loc["Common.Dash"];
        SetRowVisible(BatteryStatusLabel, caps.HasBattery);
        SetRowVisible(BatteryLevelLabel, caps.HasBattery);

        MemoryUsageValue.Text = Percent(s.MemoryUsagePercent);
        MemoryTempValue.Text = Temp(s.MemoryTemperatureC);
        SetRowVisible(MemoryTempLabel, s.MemoryTemperatureC.HasValue);

        DiskUsageValue.Text = Percent(s.DiskUsagePercent);
        DiskTempValue.Text = Temp(s.DiskTemperatureC);
        SetRowVisible(DiskTempLabel, s.DiskTemperatureC.HasValue);

        SetRowVisible(CpuTempLabel, s.CpuTemperatureC.HasValue);
        SetRowVisible(CpuPowerLabel, s.CpuPowerW.HasValue);
        SetRowVisible(GpuTempLabel, s.GpuTemperatureC.HasValue);
        SetRowVisible(GpuPowerLabel, s.GpuPowerW.HasValue);
    }

    private string LocalizedBatteryStatus(string status)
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

    private static string Percent(double? v) => v.HasValue ? $"{v.Value:0.#}%" : "—";
    private static string Temp(double? v) => v.HasValue ? $"{v.Value:0.#} °C" : "—";
    private static string Watt(double? v) => v.HasValue ? $"{v.Value:0.#} W" : "—";

    private static void SetRowVisible(FrameworkElement element, bool visible)
    {
        if (element.Parent is not Grid grid) return;
        int row = Grid.GetRow(element);
        if (row >= 0 && row < grid.RowDefinitions.Count)
            grid.RowDefinitions[row].Height = new GridLength(visible ? 30 : 0);
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // Also hide the value column cell in the same row.
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetRow(child) == row && !ReferenceEquals(child, element))
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Overview.Title"];
        SubtitleText.Text = loc["Overview.Subtitle"];
        RefreshButton.Content = loc["Overview.Refresh"];
        CpuTitle.Text = loc["Overview.CPU"];
        GpuTitle.Text = loc["Overview.GPU"];
        NpuTitle.Text = loc["Overview.NPU"];
        BoardBatteryTitle.Text = loc["Overview.BoardBattery"];
        MemoryTitle.Text = loc["Overview.Memory"];
        DiskTitle.Text = loc["Overview.Disk"];
        CpuUsageLabel.Text = loc["Overview.Usage"];
        CpuFreqLabel.Text = loc["Overview.Frequency"];
        CpuFanLabel.Text = loc["Overview.FanSpeed"];
        CpuTempLabel.Text = loc["Overview.Temperature"];
        CpuPowerLabel.Text = loc["Overview.Power"];
        GpuUsageLabel.Text = loc["Overview.Usage"];
        GpuClockLabel.Text = loc["Overview.Clock"];
        GpuFanLabel.Text = loc["Overview.FanSpeed"];
        GpuTempLabel.Text = loc["Overview.Temperature"];
        GpuPowerLabel.Text = loc["Overview.Power"];
        GpuVramLabel.Text = loc["Overview.Vram"];
        NpuUsageLabel.Text = loc["Overview.Usage"];
        PchTempLabel.Text = loc["Overview.PchTemp"];
        BatteryStatusLabel.Text = loc["Overview.BatteryStatus"];
        BatteryLevelLabel.Text = loc["Overview.BatteryLevel"];
        MemoryUsageLabel.Text = loc["Overview.MemoryUsage"];
        MemoryTempLabel.Text = loc["Overview.Temperature"];
        DiskUsageLabel.Text = loc["Overview.DiskUsage"];
        DiskTempLabel.Text = loc["Overview.Temperature"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UpdateTelemetry(_snapshot);
    }
}
