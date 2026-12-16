// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class BatteryPage : UserControl
{
    private ChargeModeInfo? _chargeInfo;
    private BatteryDetailedInfo? _batteryInfo;
    private bool _loading = true;
    private bool _initialized;

    public BatteryPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; RefreshPage(); }
        };
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        RefreshPage();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await Task.Run(RefreshCoreAsync).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshPage));

    private Task RefreshCoreAsync() => Task.Run(() =>
    {
        _batteryInfo = AppServices.Hardware.Os.GetBatteryDetails();
        _chargeInfo = AppServices.Hardware.Capabilities.HasBatteryChargeMode ? AppServices.Hardware.GetChargeModeInfo() : null;
    });

    private async void RefreshPage()
    {
        try
        {
            var cap = AppServices.Hardware.Capabilities;
            if (!cap.HasBattery)
            {
                UnsupportedCard.Visibility = Visibility.Visible;
                OverviewCard.Visibility = Visibility.Collapsed;
                ChargeCard.Visibility = Visibility.Collapsed;
                return;
            }
            UnsupportedCard.Visibility = Visibility.Collapsed;
            OverviewCard.Visibility = Visibility.Visible;
            if (_batteryInfo is null) await RefreshCoreAsync();
            RenderBattery(_batteryInfo);
            RenderChargeInfo(_chargeInfo);
        }
        catch (Exception ex) { AppEnvironment.Log("Battery refresh failed", ex); }
    }

    private void RenderBattery(BatteryDetailedInfo? info)
    {
        var loc = AppServices.Loc;
        var cap = AppServices.Hardware.Capabilities;
        if (info is null)
        {
            PercentText.Text = "—";
            StatusText.Text = loc["Battery.Unknown"];
            LevelValue.Text = "—";
            return;
        }
        PercentText.Text = $"{info.Percent}%";
        StatusText.Text = info.StatusText switch
        {
            "Charging" => loc["Battery.Charging"],
            "Discharging" => loc["Battery.Discharging"],
            "FullyCharged" => loc["Battery.Full"],
            "OnAc" => loc["Battery.OnAc"],
            _ => loc["Battery.Unknown"],
        };
        LevelValue.Text = $"{info.Percent}%";
        CurrentCapValue.Text = info.CurrentCapacityMah.HasValue ? $"{info.CurrentCapacityMah.Value} mAh" : loc["Common.Dash"];
        FullCapValue.Text = info.FullChargeCapacityMah.HasValue ? $"{info.FullChargeCapacityMah.Value} mAh" : loc["Common.Dash"];
        DesignCapValue.Text = info.DesignCapacityMah.HasValue ? $"{info.DesignCapacityMah.Value} mAh" : loc["Common.Dash"];
        ChargeRateValue.Text = info.ChargeRateW.HasValue ? $"{info.ChargeRateW.Value:0.##} W" : loc["Common.Dash"];
        DischargeRateValue.Text = info.DischargeRateW.HasValue ? $"{info.DischargeRateW.Value:0.##} W" : loc["Common.Dash"];
        MaxChargeValue.Text = loc["Common.Dash"];
        MinChargeValue.Text = loc["Common.Dash"];
        SetRowVisible(ChargeRateLabel, info.ChargeRateW.HasValue);
        SetRowVisible(DischargeRateLabel, info.DischargeRateW.HasValue);
        SetRowVisible(MaxChargeLabel, false);
        SetRowVisible(MinChargeLabel, false);
    }

    private void RenderChargeInfo(ChargeModeInfo? info)
    {
        _loading = true;
        try
        {
            if (info is null || !AppServices.Hardware.Capabilities.HasBatteryChargeMode)
            {
                ChargeCard.Visibility = Visibility.Collapsed;
                return;
            }
            ChargeCard.Visibility = Visibility.Visible;

            var starts = info.AllowedStarts.Count > 0 ? info.AllowedStarts : Enumerable.Range(40, 12).Select(v => v * 5).ToList();
            var stops = info.AllowedStops.Count > 0 ? info.AllowedStops : Enumerable.Range(45, 12).Select(v => v * 5).ToList();
            CustomStartCombo.ItemsSource = starts;
            CustomStopCombo.ItemsSource = stops;
            CustomStartCombo.SelectedItem = starts.OrderBy(v => Math.Abs(v - info.StartPercent)).First();
            CustomStopCombo.SelectedItem = stops.OrderBy(v => Math.Abs(v - info.StopPercent)).First();

            if (!info.Enabled)
            {
                RbMaximum.IsChecked = true;
                CustomPanel.Visibility = Visibility.Collapsed;
            }
            else if (info.StartPercent == 70 && info.StopPercent == 80)
            {
                RbRecommended.IsChecked = true;
                CustomPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                RbCustom.IsChecked = true;
                CustomPanel.Visibility = Visibility.Visible;
            }
        }
        finally { _loading = false; }
    }

    private void ChargeMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        CustomPanel.Visibility = RbCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChargeApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        var mode = RbMaximum.IsChecked == true ? BatteryChargeMode.Maximum
            : RbRecommended.IsChecked == true ? BatteryChargeMode.Recommended
            : BatteryChargeMode.Custom;
        int start = CustomStartCombo.SelectedItem is int s ? s : 70;
        int stop = CustomStopCombo.SelectedItem is int t ? t : 80;
        if (mode == BatteryChargeMode.Custom && start >= stop)
        {
            MessageBox.Show(loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        bool ok = AppServices.Hardware.SetChargeMode(mode, start, stop, _chargeInfo);
        var settings = AppServices.Settings.Current;
        settings.BatteryChargeMode = mode;
        if (mode == BatteryChargeMode.Custom) { settings.BatteryCustomStart = start; settings.BatteryCustomStop = stop; }
        AppServices.Settings.Save();
        ResultBar.Severity = ok ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = ok ? loc["Battery.Saved"] : loc["Common.Failed"];
        ResultBar.Message = loc["Battery.Mode.Desc"];
        ResultBar.IsOpen = true;
        if (ok) _chargeInfo = AppServices.Hardware.GetChargeModeInfo();
        RenderChargeInfo(_chargeInfo);
    }

    private static void SetRowVisible(FrameworkElement element, bool visible)
    {
        if (element.Parent is not Grid grid) return;
        int row = Grid.GetRow(element);
        if (row >= 0 && row < grid.RowDefinitions.Count)
            grid.RowDefinitions[row].Height = new GridLength(visible ? 30 : 0);
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetRow(child) == row)
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Battery.Title"];
        SubtitleText.Text = loc["Battery.Subtitle"];
        RefreshButton.Content = loc["Battery.Refresh"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Battery.NotSupported"];
        OverviewTitle.Text = loc["Battery.Title"];
        LevelLabel.Text = loc["Battery.Level"];
        CurrentCapLabel.Text = loc["Battery.CurrentCapacity"];
        FullCapLabel.Text = loc["Battery.FullCapacity"];
        DesignCapLabel.Text = loc["Battery.DesignCapacity"];
        ChargeRateLabel.Text = loc["Battery.ChargeRate"];
        DischargeRateLabel.Text = loc["Battery.DischargeRate"];
        MaxChargeLabel.Text = loc["Battery.MaxChargePower"];
        MinChargeLabel.Text = loc["Battery.MinChargePower"];
        ChargeTitle.Text = loc["Battery.Mode"];
        ChargeDesc.Text = loc["Battery.Mode.Desc"];
        RbMaximumTitle.Text = loc["Battery.Mode.Maximum"];
        RbMaximumDesc.Text = loc["Battery.Mode.Maximum.Desc"];
        RbRecommendedTitle.Text = loc["Battery.Mode.Recommended"];
        RbRecommendedDesc.Text = loc["Battery.Mode.Recommended.Desc"];
        RbCustomTitle.Text = loc["Battery.Mode.Custom"];
        RbCustomDesc.Text = loc["Battery.Mode.Custom.Desc"];
        CustomStartLabel.Text = loc["Battery.CustomStart"];
        CustomStopLabel.Text = loc["Battery.CustomStop"];
        ChargeApplyButton.Content = loc["Battery.Apply"];
        RenderBattery(_batteryInfo);
    }
}
