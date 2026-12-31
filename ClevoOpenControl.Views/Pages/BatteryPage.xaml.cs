// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed class BatteryPercentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is null ? string.Empty : $"{value}%";

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        DependencyProperty.UnsetValue;
}

public partial class BatteryPage : UserControl
{
    private ChargeModeInfo? _chargeInfo;
    private BatteryDetailedInfo? _batteryInfo;
    private bool _loading = true;
    private readonly BatteryPageRequests _requests = new();
    private bool _chargeReadFailed;
    private bool _trendRangeInitializing;
    private bool _updatingTrendToggle;
    private bool _chargeOptionsEnabled = true;
    private bool _customModeAvailable = true;
    private bool _recommendedModeAvailable = true;

    public BatteryPage()
    {
        InitializeComponent();
        TrendUi.InitializeRangeCombo(BatteryTrendRangeCombo);
        _trendRangeInitializing = true;
        TrendUi.ApplyLanguage(BatteryTrendRangeCombo, AppServices.Loc);
        TrendUi.SelectRange(BatteryTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        bool showTrend = AppServices.Settings.Current.ShowBatteryTrend;
        SetTrendToggle(showTrend);
        BatteryTrendBody.Visibility = showTrend ? Visibility.Visible : Visibility.Collapsed;
        ConfigureTrendChart();
        BatteryTrendResetButton.Content = AppServices.Loc["Trend.ResetZoom"];
        BatteryTrendChart.ZoomChanged += (_, _) => BatteryTrendResetButton.IsEnabled = BatteryTrendChart.IsZoomed;
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Trends.Updated += OnTrendsUpdated;
            UpdateTrend();
            RequestRefresh();
        };
        Unloaded += (_, _) =>
        {
            _requests.Unload();
            ResultBar.IsOpen = false;
            ThemeService.ThemeApplied -= OnThemeApplied;
            AppServices.Trends.Updated -= OnTrendsUpdated;
        };
    }

    private void SetTrendToggle(bool show)
    {
        if (BatteryTrendToggle.IsOn == show) return;
        bool previous = _updatingTrendToggle;
        _updatingTrendToggle = true;
        try { BatteryTrendToggle.IsOn = show; }
        finally { _updatingTrendToggle = previous; }
    }

    // -----------------------------------------------------------------
    // Live battery trend chart
    // -----------------------------------------------------------------
    private void ConfigureTrendChart()
    {
        if (BatteryTrendChart is null) return;
        BatteryTrendChart.LeftUnit = "%";
        BatteryTrendChart.RightUnit = " W";
        BatteryTrendChart.LeftZeroBased = true;
        BatteryTrendChart.RightZeroBased = true;
        BatteryTrendChart.LeftFixedMin = 0;
        BatteryTrendChart.LeftFixedMax = 100;
        BatteryTrendChart.RightFixedMin = null;
        BatteryTrendChart.RightFixedMax = null;
        BatteryTrendChart.EmptyText = AppServices.Loc["Trend.Collecting"];
    }

    private void BatteryTrendResetButton_Click(object sender, RoutedEventArgs e) => BatteryTrendChart.ResetZoom();

    private void OnTrendsUpdated(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(UpdateTrend); return; }
        UpdateTrend();
    }

    private void UpdateTrend()
    {
        if (BatteryTrendChart is null) return;
        if (BatteryTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(BatteryTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        BatteryTrendChart.SetData(points, TrendUi.BatterySeries(AppServices.Loc), range,
            AppServices.Trends.GetEvents(range));
    }

    private void TrendToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingTrendToggle) return;
        bool show = BatteryTrendToggle.IsOn;
        if (!AppServices.Settings.Update(s => s.ShowBatteryTrend = show))
        {
            SetTrendToggle(AppServices.Settings.Current.ShowBatteryTrend);
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        BatteryTrendBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) UpdateTrend();
    }

    private void TrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_trendRangeInitializing || BatteryTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(BatteryTrendRangeCombo, 60);
        if (!AppServices.Settings.Update(s => s.TrendRangeMinutes = range))
        {
            _trendRangeInitializing = true;
            try { TrendUi.SelectRange(BatteryTrendRangeCombo, AppServices.Settings.Current.TrendRangeMinutes); }
            finally { _trendRangeInitializing = false; }
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        UpdateTrend();
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (_batteryInfo is null) return;
        if (!UiThread.HasAccess)
        {
            UiThread.Post(() => RenderBattery(_batteryInfo));
            return;
        }
        RenderBattery(_batteryInfo);
    }

    public void OnNavigatedTo()
    {
        _trendRangeInitializing = true;
        TrendUi.SelectRange(BatteryTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        UpdateTrend();
        RequestRefresh();
    }

    private void RequestRefresh()
    {
        // Navigation can precede Loaded; in that case Loaded starts the read.
        if (IsLoaded && _requests.RequestRefresh() is { } request) _ = RefreshPageAsync(request);
    }

    private void FinishRequest(CancellationToken request)
    {
        if (_requests.Finish(request) is { } next)
        {
            _ = RefreshPageAsync(next);
            return;
        }
        if (!IsLoaded || request.IsCancellationRequested || _requests.IsBusy) return;
        SetChargeOptionsEnabled(true);
        UpdateChargeApplyState();
    }

    private async Task RefreshPageAsync(CancellationToken request)
    {
        try
        {
            if (_batteryInfo is null && _chargeInfo is null)
            {
                SetChargeOptionsEnabled(false);
                ChargeApplyButton.IsEnabled = false;
            }
            var cap = AppServices.Hardware.Capabilities;
            if (!cap.HasBattery)
            {
                _batteryInfo = null;
                _chargeInfo = null;
                UnsupportedCard.Visibility = Visibility.Visible;
                BatteryPanel.Visibility = Visibility.Collapsed;
                ChargeCard.Visibility = Visibility.Collapsed;
                AdaptiveCardPanel.SetSpan(BatteryTrendCard, 2);
                return;
            }
            UnsupportedCard.Visibility = Visibility.Collapsed;
            BatteryPanel.Visibility = Visibility.Visible;

            var (battery, charge, chargeFailed) = await Task.Run(() =>
            {
                ChargeModeInfo? c = null;
                bool failed = false;
                if (cap.HasBatteryChargeMode || cap.HasReadOnlyChargeThresholds)
                {
                    c = AppServices.Hardware.GetChargeModeInfo();
                    failed = c is null;
                }
                request.ThrowIfCancellationRequested();
                if (AppEnvironment.IsSafeMode)
                    return (SafeModeData.CreateBatteryDetails(), c, failed);
                var b = AppServices.Hardware.Os.GetBatteryDetails();
                return (b, c, failed);
            }, request);
            if (!IsLoaded || !_requests.CanPublish(request)) return;
            _batteryInfo = battery;
            _chargeInfo = charge;
            _chargeReadFailed = chargeFailed;
            RenderBattery(_batteryInfo);
            RenderChargeInfo(_chargeInfo);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppEnvironment.Log("Battery refresh failed", ex);
            if (!IsLoaded || !_requests.CanPublish(request)) return;
            _batteryInfo = null;
            _chargeInfo = null;
            _chargeReadFailed = true;
            RenderBattery(null);
            RenderChargeInfo(null);
        }
        finally { FinishRequest(request); }
    }

    private double _levelPercent;

    private void LevelBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateLevelBarWidth();

    private void UpdateLevelBarWidth()
    {
        double width = LevelBar.ActualWidth;
        LevelBarFill.Width = width > 0 ? Math.Round(width * Math.Clamp(_levelPercent, 0, 100) / 100.0) : 0;
    }

    internal void RenderBattery(BatteryDetailedInfo? info)
    {
        var loc = AppServices.Loc;
        if (info is null)
        {
            PercentText.Text = loc["Common.Dash"];
            StatusText.Text = loc["Battery.Unknown"];
            LevelValue.Text = loc["Common.Dash"];
            _levelPercent = 0;
            UpdateLevelBarWidth();
            BatteryGauge.Visibility = LevelBar.Visibility = Visibility.Collapsed;
            BatteryGauge.Level = 0;
            BatteryGauge.Charging = false;
            CurrentCapValue.Text = loc["Common.Dash"];
            FullCapValue.Text = loc["Common.Dash"];
            DesignCapValue.Text = loc["Common.Dash"];
            ChargeRateValue.Text = loc["Common.Dash"];
            DischargeRateValue.Text = loc["Common.Dash"];
            BatteryVoltageValue.Text = loc["Common.Dash"];
            BatteryHealthValue.Text = loc["Common.Dash"];
            ToolTipService.SetToolTip(BatteryHealthValue, null);
            BatteryCyclesValue.Text = loc["Common.Dash"];
            BatteryManufactureValue.Text = loc["Common.Dash"];
            BatteryDeviceText.Text = loc["Battery.Title"];
            BatteryManufacturerValue.Text = loc["Common.Dash"];
            BatteryDeviceNameValue.Text = loc["Common.Dash"];
            BatterySerialValue.Text = loc["Common.Dash"];
            BatteryUniqueIdValue.Text = loc["Common.Dash"];
            BatteryChemistryValue.Text = loc["Common.Dash"];
            BatteryWearValue.Text = loc["Common.Dash"];
            BatteryHealthRow.Visibility = Visibility.Collapsed;
            BatteryCycleRow.Visibility = Visibility.Collapsed;
            BatteryElectricalRow.Visibility = Visibility.Collapsed;
            BatteryIdentityRow.Visibility = Visibility.Collapsed;
            BatterySerialRow.Visibility = Visibility.Collapsed;
            return;
        }
        PercentText.Text = info.Percent.HasValue ? $"{info.Percent}%" : loc["Common.Dash"];
        BatteryGauge.Visibility = LevelBar.Visibility = info.Percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
        bool charging = info.StatusText == "Charging";
        BatteryGauge.Level = info.Percent ?? 0;
        BatteryGauge.Charging = charging;
        string brushKey = charging ? "SystemFillColorSuccessBrush" : info.Percent <= 15 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush";
        Color fallback = charging
            ? Color.FromArgb(255, 0x0F, 0x7B, 0x0F)
            : info.Percent <= 15
                ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C)
                : ThemeResources.IsDark(LevelBar) ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0x2C, 0x2C, 0x2C);
        LevelBarFill.Background = ThemeResources.Brush(LevelBar, brushKey, fallback);
        StatusText.Text = info.StatusText switch
        {
            "Charging" => loc["Battery.Charging"],
            "Discharging" => loc["Battery.Discharging"],
            "FullyCharged" => loc["Battery.Full"],
            "OnAc" => loc["Battery.OnAc"],
            _ => loc["Battery.Unknown"],
        };
        BatteryDeviceText.Text = FormatBatteryName(info, loc);
        LevelValue.Text = PercentText.Text;
        _levelPercent = info.Percent ?? 0;
        UpdateLevelBarWidth();
        CurrentCapValue.Text = FormatCapacity(info.CurrentCapacityWh, info.CurrentCapacityMah, loc);
        FullCapValue.Text = FormatCapacity(info.FullChargeCapacityWh, info.FullChargeCapacityMah, loc);
        DesignCapValue.Text = FormatCapacity(info.DesignCapacityWh, info.DesignCapacityMah, loc);
        ChargeRateValue.Text = info.ChargeRateW.HasValue ? $"{info.ChargeRateW.Value:0.##} W" : loc["Common.Dash"];
        DischargeRateValue.Text = info.DischargeRateW.HasValue ? $"{info.DischargeRateW.Value:0.##} W" : loc["Common.Dash"];
        BatteryVoltageValue.Text = info.VoltageV.HasValue ? $"{info.VoltageV.Value:0.##} V" : loc["Common.Dash"];
        BatteryHealthRow.Visibility = Visibility.Visible;
        BatteryCycleRow.Visibility = Visibility.Visible;
        string? healthStateText = info.HealthState == BatteryHealthState.Unknown
            ? null
            : loc[HealthStateKey(info.HealthState)];
        BatteryHealthValue.Text = info.HealthPercent.HasValue
            ? (healthStateText is null
                ? $"{info.HealthPercent.Value:0.#}%"
                : $"{info.HealthPercent.Value:0.#}% · {healthStateText}")
            : healthStateText ?? loc["Common.Dash"];
        string healthTip = info.HealthPercent.HasValue
            ? string.Format(loc["Battery.HealthTip"], info.FullChargeCapacityWh ?? 0, info.DesignCapacityWh ?? 0)
            : loc["Battery.HealthUnavailable"];
        if (healthStateText is not null)
            healthTip += "\n" + string.Format(loc["Battery.HealthStateTip"], healthStateText);
        ToolTipService.SetToolTip(BatteryHealthValue, healthTip);
        BatteryCyclesValue.Text = info.CycleCount.HasValue ? info.CycleCount.Value.ToString() : loc["Common.Dash"];
        ToolTipService.SetToolTip(BatteryCyclesValue, info.CycleCount.HasValue ? loc["Battery.CycleTip"] : loc["Battery.CycleUnavailable"]);
        BatteryManufactureValue.Text = info.ManufactureDate.HasValue
            ? info.ManufactureDate.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : loc["Common.Dash"];
        ToolTipService.SetToolTip(BatteryManufactureValue, info.ManufactureDate.HasValue ? null : loc["Battery.ManufactureUnavailable"]);
        string? deviceName = string.IsNullOrWhiteSpace(info.DeviceName) ? info.Model : info.DeviceName;
        bool hasManufacturer = !string.IsNullOrWhiteSpace(info.Manufacturer);
        bool hasDeviceName = !string.IsNullOrWhiteSpace(deviceName);
        BatteryManufacturerValue.Text = hasManufacturer ? info.Manufacturer!.Trim() : loc["Common.Dash"];
        BatteryDeviceNameValue.Text = hasDeviceName ? deviceName!.Trim() : loc["Common.Dash"];
        SetDetailRow(BatteryIdentityRow, hasManufacturer, hasDeviceName);

        bool hasSerial = !string.IsNullOrWhiteSpace(info.SerialNumber);
        bool hasUniqueId = !string.IsNullOrWhiteSpace(info.UniqueId);
        BatterySerialValue.Text = hasSerial ? info.SerialNumber!.Trim() : loc["Common.Dash"];
        BatteryUniqueIdValue.Text = hasUniqueId ? info.UniqueId!.Trim() : loc["Common.Dash"];
        SetDetailRow(BatterySerialRow, hasSerial, hasUniqueId);

        string? chemistryText = FormatBatteryChemistry(info, loc);
        bool hasChemistry = chemistryText is not null;
        BatteryChemistryValue.Text = chemistryText ?? loc["Common.Dash"];
        BatteryWearValue.Text = info.HealthPercent.HasValue
            ? $"{SettingRanges.Percent.Clamp(100.0 - info.HealthPercent.Value):0.#}%"
            : loc["Common.Dash"];
        SetDetailRow(BatteryElectricalRow, info.VoltageV.HasValue, hasChemistry);
    }

    private static string FormatBatteryName(BatteryDetailedInfo info, LocalizationService loc)
    {
        string? manufacturer = string.IsNullOrWhiteSpace(info.Manufacturer) ? null : info.Manufacturer.Trim();
        string? device = string.IsNullOrWhiteSpace(info.DeviceName) ? info.Model?.Trim() : info.DeviceName.Trim();
        if (string.IsNullOrWhiteSpace(device)) device = null;
        if (manufacturer is not null && device is not null &&
            !device.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase))
            return $"{manufacturer} {device}";
        return device ?? manufacturer ?? loc["Battery.Title"];
    }

    private static string? FormatBatteryChemistry(BatteryDetailedInfo info, LocalizationService loc)
    {
        string? raw = string.IsNullOrWhiteSpace(info.Chemistry) ? null : info.Chemistry.Trim();
        if (raw is not null)
        {
            string code = raw.ToUpperInvariant();
            string? key = code switch
            {
                "LION" or "LIION" or "LI-ION" => "Battery.Chemistry.LithiumIon",
                "LIPO" or "LIP" or "LIPOLY" => "Battery.Chemistry.LithiumPolymer",
                "NIMH" or "NI-MH" => "Battery.Chemistry.NickelMetalHydride",
                "NICD" or "NI-CD" => "Battery.Chemistry.NickelCadmium",
                "PBAC" or "PB-AC" or "LEAD" => "Battery.Chemistry.LeadAcid",
                "ZNAIR" or "ZINC" => "Battery.Chemistry.ZincAir",
                "LIFE" or "LIFEPO4" or "LFPO" => "Battery.Chemistry.LithiumIronPhosphate",
                _ => null,
            };
            if (key is not null) return loc[key];
            return raw;
        }
        if (info.ChemistryCode is int numeric)
        {
            string key = numeric switch
            {
                1 => "Battery.Chemistry.Other",
                2 => "Battery.Chemistry.Unknown",
                3 => "Battery.Chemistry.LeadAcid",
                4 => "Battery.Chemistry.NickelCadmium",
                5 => "Battery.Chemistry.NickelMetalHydride",
                6 => "Battery.Chemistry.LithiumIon",
                7 => "Battery.Chemistry.ZincAir",
                8 => "Battery.Chemistry.LithiumPolymer",
                9 => "Battery.Chemistry.LithiumIronPhosphate",
                _ => "Battery.Chemistry.Unknown",
            };
            return loc[key];
        }
        return null;
    }

    private static string HealthStateKey(BatteryHealthState state) => state switch
    {
        BatteryHealthState.Healthy => "Battery.HealthState.Healthy",
        BatteryHealthState.Deteriorated => "Battery.HealthState.Deteriorated",
        BatteryHealthState.Replace => "Battery.HealthState.Replace",
        _ => "Battery.HealthState.Unknown",
    };

    private static string FormatCapacity(double? wh, long? mah, LocalizationService loc)
    {
        if (wh.HasValue && wh.Value > 0) return $"{wh.Value:0.0} Wh";
        if (mah.HasValue && mah.Value > 0) return $"{mah.Value} mAh";
        return loc["Common.Dash"];
    }

    internal void RenderChargeInfo(ChargeModeInfo? info)
    {
        _loading = true;
        ChargeApplyButton.IsEnabled = false;
        try
        {
            var caps = AppServices.Hardware.Capabilities;
            if (!caps.HasBattery || (!caps.HasBatteryChargeMode && !caps.HasReadOnlyChargeThresholds))
            {
                ChargeCard.Visibility = ChargeOptionsPanel.Visibility = Visibility.Collapsed;
                if (ChargeLegacyNote is not null) ChargeLegacyNote.Visibility = Visibility.Collapsed;
                AdaptiveCardPanel.SetSpan(BatteryTrendCard, 2);
                return;
            }
            ChargeCard.Visibility = Visibility.Visible;
            AdaptiveCardPanel.SetSpan(BatteryTrendCard, 1);
            if (info is null)
            {
                ChargeOptionsPanel.Visibility = Visibility.Collapsed;
                ChargeUnavailableText.Visibility = Visibility.Visible;
                ChargeUnavailableText.Text = _chargeReadFailed ? AppServices.Loc["Battery.ReadFailed"] : AppServices.Loc["Battery.NotSupported"];
                if (ChargeLegacyNote is not null) ChargeLegacyNote.Visibility = Visibility.Collapsed;
                return;
            }
            if (info.IsReadOnly)
            {
                ChargeOptionsPanel.Visibility = ChargeLegacyNote.Visibility = Visibility.Collapsed;
                ChargeUnavailableText.Visibility = Visibility.Visible;
                ChargeUnavailableText.Text = string.Format(AppServices.Loc["Battery.LegacyReadOnly"], info.StartPercent, info.StopPercent);
                return;
            }
            ChargeOptionsPanel.Visibility = Visibility.Visible;
            ChargeUnavailableText.Visibility = Visibility.Collapsed;
            if (ChargeLegacyNote is not null)
            {
                ChargeLegacyNote.Text = AppServices.Loc["Battery.ChargeLegacyNote"];
                ChargeLegacyNote.Visibility = info.IsLegacy ? Visibility.Visible : Visibility.Collapsed;
            }

            var starts = info.AllowedStarts.ToList();
            var stops = info.AllowedStops.ToList();
            CustomStartCombo.ItemsSource = starts;
            CustomStopCombo.ItemsSource = stops;
            if (starts.Count > 0)
                CustomStartCombo.SelectedItem = starts.OrderBy(v => Math.Abs(v - info.StartPercent)).First();
            if (stops.Count > 0)
                CustomStopCombo.SelectedItem = stops.OrderBy(v => Math.Abs(v - info.StopPercent)).First();

            if (!info.Enabled)
            {
                RbMaximum.IsChecked = true;
            }
            else if (info.StartPercent == 70 && info.StopPercent == 80 && starts.Contains(70) && stops.Contains(80))
            {
                RbRecommended.IsChecked = true;
            }
            else
            {
                RbCustom.IsChecked = true;
            }
            _customModeAvailable = starts.Count > 0 && stops.Count > 0;
            _recommendedModeAvailable = starts.Contains(70) && stops.Contains(80);
            ApplyChargeControlStates();
        }
        finally
        {
            _loading = false;
            UpdateChargeApplyState();
        }
    }

    private void SetChargeOptionsEnabled(bool enabled)
    {
        _chargeOptionsEnabled = enabled;
        ApplyChargeControlStates();
    }

    private void ApplyChargeControlStates()
    {
        if (RbMaximum is null || RbRecommended is null || RbCustom is null ||
            CustomPanel is null || CustomStartCombo is null || CustomStopCombo is null) return;
        RbMaximum.IsEnabled = _chargeOptionsEnabled;
        RbRecommended.IsEnabled = _chargeOptionsEnabled && _recommendedModeAvailable;
        RbCustom.IsEnabled = _chargeOptionsEnabled && _customModeAvailable;
        bool custom = RbCustom.IsChecked == true;
        CustomPanel.IsHitTestVisible = custom;
        CustomStartCombo.IsEnabled = _chargeOptionsEnabled && custom;
        CustomStopCombo.IsEnabled = _chargeOptionsEnabled && custom;
    }

    private void UpdateCustomPanelState() => ApplyChargeControlStates();

    private void UpdateChargeApplyState()
    {
        if (ChargeApplyButton is null) return;
        if (_loading || _requests.IsBusy || _chargeInfo is null || ChargeOptionsPanel.Visibility != Visibility.Visible)
        {
            ChargeApplyButton.IsEnabled = false;
            return;
        }
        var info = _chargeInfo;
        var starts = info.AllowedStarts;
        var stops = info.AllowedStops;
        bool hasRecommended = starts.Contains(70) && stops.Contains(80);
        var currentMode = !info.Enabled ? BatteryChargeMode.Maximum
            : info.StartPercent == 70 && info.StopPercent == 80 && hasRecommended
                ? BatteryChargeMode.Recommended
                : BatteryChargeMode.Custom;
        var selectedMode = RbMaximum.IsChecked == true ? BatteryChargeMode.Maximum
            : RbRecommended.IsChecked == true ? BatteryChargeMode.Recommended
            : BatteryChargeMode.Custom;
        bool customValid = selectedMode != BatteryChargeMode.Custom ||
                           (CustomStartCombo.SelectedItem is int start &&
                            CustomStopCombo.SelectedItem is int stop &&
                            start < stop && starts.Contains(start) && stops.Contains(stop));
        bool customChanged = selectedMode == BatteryChargeMode.Custom &&
                             currentMode == BatteryChargeMode.Custom &&
                             (CustomStartCombo.SelectedItem is not int s || s != info.StartPercent ||
                              CustomStopCombo.SelectedItem is not int t || t != info.StopPercent);
        bool changed = selectedMode != currentMode || customChanged;
        ChargeApplyButton.IsEnabled = changed && customValid;
    }

    private void ChargeMode_Checked(object sender, RoutedEventArgs e)
    {
        UpdateCustomPanelState();
        // The embedded ComboBox template's drop-down toggle also raises Checked.
        if (!_loading && ReferenceEquals(e.OriginalSource, sender)) UpdateChargeApplyState();
    }

    private void CustomThreshold_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RbCustom.IsChecked != true || !CustomStartCombo.IsEnabled) return;
        if (CustomStartCombo.SelectedItem is int start && CustomStopCombo.SelectedItem is int stop && start >= stop)
        {
            // Keep stop above start if the user picks an invalid pair.
            var stops = (CustomStopCombo.ItemsSource as IEnumerable<int>)?.ToList() ?? [];
            var next = stops.FirstOrDefault(v => v > start);
            if (next != 0) CustomStopCombo.SelectedItem = next;
        }
        UpdateChargeApplyState();
    }

    private async void ChargeApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (_chargeInfo is null)
        {
            ShowResult(false, loc["Common.Failed"], loc["Battery.ReadFailed"]);
            return;
        }
        var mode = RbMaximum.IsChecked == true ? BatteryChargeMode.Maximum
            : RbRecommended.IsChecked == true ? BatteryChargeMode.Recommended
            : BatteryChargeMode.Custom;
        int start = CustomStartCombo.SelectedItem is int s ? s : 70;
        int stop = CustomStopCombo.SelectedItem is int t ? t : 80;
        if (mode == BatteryChargeMode.Custom)
        {
            if (!_chargeInfo.AllowedStarts.Contains(start) || !_chargeInfo.AllowedStops.Contains(stop) || start >= stop)
            {
                ShowResult(false, loc["Common.Failed"], loc["Battery.InvalidRange"]);
                return;
            }
        }
        if (!IsLoaded || _chargeInfo.IsReadOnly || _requests.TryBeginWrite() is not { } request) return;
        var displayed = _chargeInfo;
        SetChargeOptionsEnabled(false);
        ChargeApplyButton.IsEnabled = false;
        try
        {
            var result = await Task.Run(() => AppServices.Hardware.ApplyChargeMode(mode, start, stop, displayed, request), request);
            if (!IsLoaded || !_requests.CanPublish(request)) return;
            _chargeInfo = result.Current;
            _chargeReadFailed = _chargeInfo is null;
            string message = result.Success ? string.Empty : loc[result.Rollback switch
            {
                ChargeRollback.StateOnly => "Battery.RestoredStateOnly",
                ChargeRollback.Complete => "Battery.Restored",
                ChargeRollback.Failed => "Battery.RollbackFailed",
                _ => result.PreferenceNotSaved ? "Common.PreferenceNotSaved" : "Battery.ApplyFailed",
            }];
            ShowResult(result.Success, result.Success || result.PreferenceNotSaved
                ? loc["Battery.Saved"] : loc["Common.Failed"], message);
            RenderChargeInfo(_chargeInfo);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppEnvironment.Log("Charge update failed", ex);
            if (!IsLoaded || !_requests.CanPublish(request)) return;
            ShowResult(false, loc["Common.Failed"], loc["Battery.ApplyFailed"]);
            RequestRefresh();
        }
        finally { FinishRequest(request); }
    }

    private void ShowResult(bool success, string title, string message)
    {
        ResultBar.Severity = success ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    // Optional rows have two metric cells separated by a gutter. A lone cell uses the entire row.
    private static void SetDetailRow(Grid row, bool hasLeft, bool hasRight)
    {
        row.Visibility = hasLeft || hasRight ? Visibility.Visible : Visibility.Collapsed;
        var left = (FrameworkElement)row.Children[0];
        var right = (FrameworkElement)row.Children[1];
        left.Visibility = hasLeft ? Visibility.Visible : Visibility.Collapsed;
        right.Visibility = hasRight ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(left, hasRight ? 1 : 3);
        Grid.SetColumn(right, hasLeft ? 2 : 0);
        Grid.SetColumnSpan(right, hasLeft ? 1 : 3);
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Sensor.Reason.Battery"];
        LevelLabel.Text = loc["Battery.Level"];
        CurrentCapLabel.Text = loc["Battery.CurrentCapacity"];
        FullCapLabel.Text = loc["Battery.FullCapacity"];
        DesignCapLabel.Text = loc["Battery.DesignCapacity"];
        ChargeRateLabel.Text = loc["Battery.ChargeRate"];
        DischargeRateLabel.Text = loc["Battery.DischargeRate"];
        BatteryVoltageLabel.Text = loc["Battery.Voltage"];
        BatteryHealthLabel.Text = loc["Battery.Health"];
        BatteryCyclesLabel.Text = loc["Battery.CycleCount"];
        BatteryManufactureLabel.Text = loc["Battery.ManufactureDate"];
        BatteryManufacturerLabel.Text = loc["Battery.Manufacturer"];
        BatteryDeviceNameLabel.Text = loc["Battery.DeviceName"];
        BatterySerialLabel.Text = loc["Battery.SerialNumber"];
        BatteryUniqueIdLabel.Text = loc["Battery.UniqueId"];
        BatteryChemistryLabel.Text = loc["Battery.Chemistry"];
        BatteryWearLabel.Text = loc["Battery.Wear"];
        ChargeTitle.Text = loc["Battery.Mode"];
        ChargeLegacyNote.Text = loc["Battery.ChargeLegacyNote"];
        ChargeUnavailableText.Text = _chargeInfo is { IsReadOnly: true } ro
            ? string.Format(loc["Battery.LegacyReadOnly"], ro.StartPercent, ro.StopPercent) : loc["Battery.ReadFailed"];
        RbMaximumTitle.Text = loc["Battery.Mode.Maximum"];
        RbMaximumDesc.Text = loc["Battery.Mode.Maximum.Desc"];
        RbRecommendedTitle.Text = loc["Battery.Mode.Recommended"];
        RbRecommendedDesc.Text = loc["Battery.Mode.Recommended.Desc"];
        RbCustomTitle.Text = loc["Battery.Mode.Custom"];
        RbCustomDesc.Text = loc["Battery.Mode.Custom.Desc"];
        CustomStartLabel.Text = loc["Battery.CustomStart"];
        CustomStopLabel.Text = loc["Battery.CustomStop"];
        ChargeApplyButton.Content = loc["Common.Apply"];
        BatteryTrendTitle.Text = loc["Trend.TitleBattery"];
        BatteryTrendToggleLabel.Text = loc["Trend.Show"];
        TrendBatteryLevelLegend.Text = loc["Trend.BatteryLevel"];
        TrendChargeLegend.Text = loc["Trend.ChargePower"];
        TrendDischargeLegend.Text = loc["Trend.DischargePower"];
        BatteryTrendHint.Text = loc["Trend.DragHint"];
        BatteryTrendResetButton.Content = loc["Trend.ResetZoom"];
        BatteryTrendResetButton.IsEnabled = BatteryTrendChart.IsZoomed;
        TrendUi.ApplyLanguage(BatteryTrendRangeCombo, loc);
        _trendRangeInitializing = true;
        TrendUi.SelectRange(BatteryTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        ConfigureTrendChart();
        RenderBattery(_batteryInfo);
        UpdateTrend();
    }
}
