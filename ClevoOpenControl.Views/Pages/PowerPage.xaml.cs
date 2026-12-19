// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public partial class PowerPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private GpuPowerLimitInfo? _gpuInfo;
    private bool _gpuLoading;
    private bool _trendRangeInitializing;
    private readonly DispatcherTimer _livePowerTimer;
    private int _liveReadBusy;
    private int _livePowerGeneration;
    private int _plAppliedPl1;
    private int _plAppliedPl2;
    private double _plAppliedTime;
    private int _lastGpuPowerState = (int)GpuPowerState.Unknown;
    private readonly List<FrequencyLimitRow> _frequencyRows = [];
    private List<ProcessorCoreClassInfo> _frequencyClasses = [];

    public PowerPage()
    {
        InitializeComponent();
        TrendUi.InitializeRangeCombo(PowerTrendRangeCombo);
        _trendRangeInitializing = true;
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, AppServices.Loc);
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        PowerTrendToggle.IsChecked = AppServices.Settings.Current.ShowPowerTrend;
        PowerTrendBody.Visibility = PowerTrendToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ConfigurePowerTrendChart();
        PowerTrendResetButton.Content = AppServices.Loc["Trend.ResetZoom"];
        PowerTrendChart.ZoomChanged += (_, _) => PowerTrendResetButton.IsEnabled = PowerTrendChart.IsZoomed;
        _livePowerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _livePowerTimer.Tick += (_, _) =>
        {
            if (IsVisible && Window.GetWindow(this) is { IsVisible: true, WindowState: not WindowState.Minimized })
                UpdateLivePowerReadout();
        };
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadAll(); }
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Trends.Updated += OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
            AppServices.Hardware.CapabilitiesChanged += OnHardwareCapabilitiesChanged;
            if (AppServices.Telemetry is { } telemetry)
            {
                telemetry.Updated -= OnTelemetryUpdatedForGpu;
                telemetry.Updated += OnTelemetryUpdatedForGpu;
            }
            _lastGpuPowerState = (int)(AppServices.Telemetry?.Current.GpuPowerState ?? GpuPowerState.Unknown);
            UpdatePowerTrend();
            _livePowerTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            _livePowerTimer.Stop();
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
            if (AppServices.Telemetry is { } telemetry) telemetry.Updated -= OnTelemetryUpdatedForGpu;
        };
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        ReloadAll();
        PageScroll.ScrollToTop();
    }

    private void OnHardwareCapabilitiesChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => OnHardwareCapabilitiesChanged(sender, e)); return; }
        if (IsLoaded) ReloadAll();
    }

    private void OnTelemetryUpdatedForGpu(object? sender, TelemetrySnapshot snapshot)
    {
        var previous = (GpuPowerState)Interlocked.Exchange(ref _lastGpuPowerState, (int)snapshot.GpuPowerState);
        if (previous is not (GpuPowerState.D3Sleep or GpuPowerState.Disabled) ||
            snapshot.GpuPowerState != GpuPowerState.Active) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ReloadGpuLimitIfNeeded); return; }
        ReloadGpuLimitIfNeeded();
    }

    private void ReloadGpuLimitIfNeeded()
    {
        if (!IsLoaded || _gpuInfo is not null || _gpuLoading) return;
        var caps = AppServices.Hardware.Capabilities;
        if (!caps.HasGpuPowerLimit || !caps.HasNvidiaGpu) return;
        ReloadGpuLimit();
    }

    private void ReloadAll()
    {
        var cap = AppServices.Hardware.Capabilities;
        _trendRangeInitializing = true;
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        _loading = true;
        try
        {
            bool hasPower = cap.HasPowerControls;
            bool hagsSupported = WindowsGraphicsSettingsService.IsSupported;
            bool coreUnpark = cap.HasCoreUnparkControl;
            bool showWindowsFeatures = hagsSupported || coreUnpark;
            bool showPanel = hasPower || showWindowsFeatures;
            PowerPanel.Visibility = showPanel ? Visibility.Visible : Visibility.Collapsed;
            UnsupportedCard.Visibility = showPanel ? Visibility.Collapsed : Visibility.Visible;
            PlCard.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            PowerStatusCard.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            PowerSavedCard.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            GpuPowerRow.Visibility = cap.HasGpuPower ? Visibility.Visible : Visibility.Collapsed;
            TotalPowerRow.Visibility = cap.HasCpuPower && cap.HasGpuPower ? Visibility.Visible : Visibility.Collapsed;
            PowerTrendCard.Visibility = hasPower ? Visibility.Visible : Visibility.Collapsed;
            WindowsFeaturesCard.Visibility = showWindowsFeatures ? Visibility.Visible : Visibility.Collapsed;
            HagsRow.Visibility = hagsSupported ? Visibility.Visible : Visibility.Collapsed;
            CoreUnparkRow.Visibility = coreUnpark ? Visibility.Visible : Visibility.Collapsed;
            WindowsFeaturesDivider.Visibility = (hagsSupported && coreUnpark) ? Visibility.Visible : Visibility.Collapsed;
            if (hagsSupported)
                HagsToggle.IsChecked = WindowsGraphicsSettingsService.TryReadHags(out var hags) && hags;
            if (coreUnpark)
                CoreUnparkToggle.IsChecked = WindowsProcessorPolicyService.TryReadCoreUnpark(out var unpark) && unpark;

            if (cap.HasPl1Pl2) ReloadPowerLimits();
            ReloadCpuFeatures();
            ReloadGpuLimit();
            UpdateLivePowerReadout();
            UpdatePowerTrend();
        }
        finally { _loading = false; }
    }

    // -----------------------------------------------------------------
    // Live trend chart (CPU / GPU power)
    // -----------------------------------------------------------------
    private void ConfigurePowerTrendChart()
    {
        if (PowerTrendChart is null) return;
        PowerTrendChart.LeftUnit = " W";
        PowerTrendChart.RightUnit = string.Empty;
        PowerTrendChart.LeftZeroBased = true;
        PowerTrendChart.LeftFixedMin = null;
        PowerTrendChart.LeftFixedMax = null;
        PowerTrendChart.EmptyText = AppServices.Loc["Trend.Collecting"];
    }

    private void PowerTrendResetButton_Click(object sender, RoutedEventArgs e) => PowerTrendChart.ResetZoom();

    private void OnTrendsUpdated(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdatePowerTrend); return; }
        UpdatePowerTrend();
    }

    private void UpdatePowerTrend()
    {
        if (PowerTrendChart is null) return;
        if (PowerTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        PowerTrendChart.SetData(points, TrendUi.PowerSeries(AppServices.Loc), range);
    }

    private void PowerTrendToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = PowerTrendToggle.IsChecked == true;
        AppServices.Settings.Current.ShowPowerTrend = show;
        AppServices.Settings.Save();
        PowerTrendBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) UpdatePowerTrend();
    }

    private void TrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_trendRangeInitializing || PowerTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        AppServices.Settings.Current.TrendRangeMinutes = range;
        AppServices.Settings.Save();
        UpdatePowerTrend();
    }

    // -----------------------------------------------------------------
    // Power limits (PL1 / PL2 / PL time) + live MSR + CPU package power
    // -----------------------------------------------------------------
    /// <summary>Reloads both the read-only status card and the editable input fields.</summary>
    private void ReloadPowerLimits()
    {
        Interlocked.Increment(ref _livePowerGeneration);
        bool previous = _loading;
        _loading = true;
        try
        {
            var loc = AppServices.Loc;
            string na = loc["Common.NotAvailable"];
            var s = AppServices.Settings.Current;
            AppServices.Hardware.TryReadDchuPowerState(out var savedPl1, out var savedPl2,
                out var savedTime1, out var savedTime2,
                out var pl1Saved, out var pl2Saved, out var time1Saved, out var time2Saved);
            DchuPl1Value.Text = pl1Saved ? $"{savedPl1} W" : na;
            DchuPl2Value.Text = pl2Saved ? $"{savedPl2} W" : na;
            DchuPl1TimeValue.Text = time1Saved ? $"{savedTime1:0.#} s" : na;
            DchuPl2TimeValue.Text = time2Saved ? $"{savedTime2:0.#} s" : na;

            bool liveOk = AppServices.Hardware.TryReadLivePl1Pl2(out var live1, out var live2, out var liveT1, out var liveT2);
            bool pl4Ok = AppServices.Hardware.TryReadLivePl4(out var livePl4);
            ApplyLivePowerReadout(liveOk, live1, live2, liveT1, liveT2, pl4Ok, livePl4);
            AppServices.Hardware.TryReadDchuPowerReported(out var reportedPl1, out var reportedPl2,
                out var reportedTime1, out var reportedTime2, out var reportedTime1Set, out var reportedTime2Set);
            FwReportedPl1Value.Text = reportedPl1 > 0 ? $"{reportedPl1} W" : na;
            FwReportedPl2Value.Text = reportedPl2 > 0 ? $"{reportedPl2} W" : na;
            FwReportedPl1TimeValue.Text = reportedTime1Set ? $"{reportedTime1:0.#} s" : na;
            FwReportedPl2TimeValue.Text = reportedTime2Set ? $"{reportedTime2:0.#} s" : na;

            int shownPl1 = pl1Saved ? savedPl1
                : liveOk ? (int)Math.Round(live1)
                : reportedPl1 > 0 ? reportedPl1
                : Math.Max(0, s.Pl1Watts);
            int shownPl2 = pl2Saved ? savedPl2
                : liveOk ? (int)Math.Round(live2)
                : reportedPl2 > 0 ? reportedPl2
                : Math.Max(0, s.Pl2Watts);
            float shownTime = time1Saved ? savedTime1
                : reportedTime1Set ? reportedTime1
                : liveOk && liveT1 > 0 ? (float)liveT1
                : 0f;

            Pl1Box.Text = shownPl1 > 0 ? shownPl1.ToString(CultureInfo.InvariantCulture) : string.Empty;
            Pl2Box.Text = shownPl2 > 0 ? shownPl2.ToString(CultureInfo.InvariantCulture) : string.Empty;
            Pl1TimeBox.Text = shownTime > 0 ? $"{shownTime:0.##}" : string.Empty;
            Pl2TimeBox.Text = na;
            _plAppliedPl1 = shownPl1;
            _plAppliedPl2 = shownPl2;
            _plAppliedTime = shownTime;
        }
        finally { _loading = previous; }
        UpdatePlApplyState();
    }

    private void PlInput_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlApplyState();

    private void UpdatePlApplyState()
    {
        if (PlApplyButton is null || Pl1Box is null || Pl2Box is null || Pl1TimeBox is null) return;
        if (_loading)
        {
            PlApplyButton.IsEnabled = false;
            return;
        }
        if (!int.TryParse(Pl1Box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl1) ||
            !int.TryParse(Pl2Box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl2) ||
            !TryParseNumber(Pl1TimeBox.Text, out var seconds))
        {
            PlApplyButton.IsEnabled = false;
            return;
        }
        bool changed = pl1 != _plAppliedPl1 || pl2 != _plAppliedPl2 || Math.Abs(seconds - _plAppliedTime) > 0.001;
        PlApplyButton.IsEnabled = AppServices.Hardware.Capabilities.HasPl1Pl2 && changed;
    }

    /// <summary>Refreshes only the read-only status values without overwriting user input.</summary>
    private void RefreshPowerStatus()
    {
        var loc = AppServices.Loc;
        string na = loc["Common.NotAvailable"];
        AppServices.Hardware.TryReadDchuPowerState(out var savedPl1, out var savedPl2,
            out var savedTime1, out var savedTime2,
            out var pl1Saved, out var pl2Saved, out var time1Saved, out var time2Saved);
        DchuPl1Value.Text = pl1Saved ? $"{savedPl1} W" : na;
        DchuPl2Value.Text = pl2Saved ? $"{savedPl2} W" : na;
        DchuPl1TimeValue.Text = time1Saved ? $"{savedTime1:0.#} s" : na;
        DchuPl2TimeValue.Text = time2Saved ? $"{savedTime2:0.#} s" : na;
        UpdateLivePowerReadout();
    }

    private void UpdateLivePowerReadout()
    {
        if (LivePl1Value is null) return;
        _ = RefreshLivePowerAsync();
    }

    /// <summary>Reads MSR values off the UI thread, then applies them on the dispatcher.</summary>
    private async Task RefreshLivePowerAsync()
    {
        if (Interlocked.Exchange(ref _liveReadBusy, 1) == 1) return;
        int generation = Volatile.Read(ref _livePowerGeneration);
        try
        {
            var hardware = AppServices.Hardware;
            double? snapshotCpuW = AppServices.Telemetry?.Current?.CpuPowerW;
            var result = await Task.Run(() =>
            {
                bool liveOk = hardware.TryReadLivePl1Pl2(out var pl1, out var pl2, out var time1, out var time2);
                bool pl4Ok = hardware.TryReadLivePl4(out var pl4);
                double? cpuW = snapshotCpuW;
                if (!cpuW.HasValue && hardware.TryReadCpuPower(out var packageW)) cpuW = packageW;
                return (liveOk, pl1, pl2, time1, time2, pl4Ok, pl4, cpuW);
            });
            if (generation != Volatile.Read(ref _livePowerGeneration)) return;
            if (LivePl1Value is null) return;
            ApplyLivePowerReadout(result.liveOk, result.pl1, result.pl2, result.time1, result.time2,
                result.pl4Ok, result.pl4);
            ApplyLivePowerValues(result.cpuW);
        }
        catch (Exception ex) { AppEnvironment.Log("Live power read failed", ex); }
        finally { Interlocked.Exchange(ref _liveReadBusy, 0); }
    }

    private void ApplyLivePowerValues(double? cpuPkg)
    {
        var loc = AppServices.Loc;
        var cap = AppServices.Hardware.Capabilities;
        PkgPowerValue.Text = FormatWatts(cpuPkg);
        double? gpuPkg = cap.HasGpuPower ? AppServices.Telemetry?.Current?.GpuPowerW : null;
        GpuPowerValue.Text = FormatWatts(gpuPkg);
        TotalPowerValue.Text = cpuPkg.HasValue && gpuPkg.HasValue
            ? $"{cpuPkg.Value + gpuPkg.Value:0.#} W"
            : loc["Common.Dash"];
    }

    private string FormatWatts(double? watts)
    {
        if (watts is null || double.IsNaN(watts.Value) || double.IsInfinity(watts.Value) || watts.Value < 0)
            return AppServices.Loc["Common.Dash"];
        return $"{watts.Value:0.#} W";
    }

    private void ApplyLivePowerReadout(bool ok, double pl1, double pl2, double plTime1, double plTime2,
        bool pl4Ok, double pl4)
    {
        if (LivePl1Value is null) return;
        string na = AppServices.Loc["Common.NotAvailable"];
        LivePl4Row.Visibility = ok && pl4Ok ? Visibility.Visible : Visibility.Collapsed;
        if (!ok)
        {
            LivePl1Value.Text = na;
            LivePl2Value.Text = na;
            LivePl1TimeValue.Text = na;
            LivePl2TimeValue.Text = na;
            return;
        }
        LivePl1Value.Text = $"{pl1:0.#} W";
        LivePl2Value.Text = $"{pl2:0.#} W";
        LivePl4Value.Text = pl4Ok ? $"{pl4:0.#} W" : na;
        LivePl1TimeValue.Text = FormatWindow(plTime1);
        LivePl2TimeValue.Text = FormatWindow(plTime2);
    }

    /// <summary>Formats a RAPL time window; sub-second windows (PL2) are shown in milliseconds.</summary>
    private string FormatWindow(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0 || seconds > 128)
            return AppServices.Loc["Common.NotAvailable"];
        if (seconds < 1) return $"{seconds * 1000:0.##} ms";
        return $"{seconds:0.#} s";
    }

    private void PlRefreshButton_Click(object sender, RoutedEventArgs e) => RefreshPowerStatus();

    private void PlApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (!int.TryParse(Pl1Box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl1) ||
            !int.TryParse(Pl2Box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl2))
        {
            FluentDialog.Warn(string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts));
            return;
        }
        if (pl1 < HardwareService.PowerLimitMinWatts || pl1 > HardwareService.PowerLimitMaxWatts ||
            pl2 < HardwareService.PowerLimitMinWatts || pl2 > HardwareService.PowerLimitMaxWatts)
        {
            FluentDialog.Warn(string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts));
            return;
        }
        if (pl1 > pl2)
        {
            FluentDialog.Warn(loc["Power.PlOrder"]);
            return;
        }
        if (!TryParseNumber(Pl1TimeBox.Text, out var secs) || secs < 1 || secs > 128)
        {
            FluentDialog.Warn(loc["Power.PlTimeRange"]);
            return;
        }
        float plTime = (float)Math.Round(secs, 2);
        PlApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetPl1Pl2(pl1, pl2, plTime); }
        catch (Exception ex)
        {
            AppEnvironment.Log("PL1/PL2 apply failed", ex);
            ok = false;
        }
        if (ok)
        {
            AppServices.Settings.Update(s => { s.Pl1Watts = pl1; s.Pl2Watts = pl2; });
            AppServices.Osd.Show(loc["Fan.PowerLimits"], $"PL1 {pl1} W · PL2 {pl2} W", OsdGlyphs.Tuning);
            ReloadPowerLimits();
        }
        else
        {
            FluentDialog.Warn(loc["Common.Failed"]);
            UpdatePlApplyState();
        }
    }

    // -----------------------------------------------------------------
    // CPU power policy switches (Windows P-state range and EPP)
    // -----------------------------------------------------------------
    private void ShowResult(bool success, string title, string message)
    {
        ResultBar.Severity = success ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    private void HagsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool desired = HagsToggle.IsChecked == true;
        HagsToggle.IsEnabled = false;
        bool ok;
        try { ok = WindowsGraphicsSettingsService.SetHags(desired); }
        catch (Exception ex) { AppEnvironment.Log("HAGS update failed", ex); ok = false; }
        finally { HagsToggle.IsEnabled = true; }
        if (ok)
        {
            ShowResult(true, AppServices.Loc["Settings.Saved"], AppServices.Loc["Settings.Hags.Restart"]);
        }
        else
        {
            ShowResult(false, AppServices.Loc["Common.Failed"], string.Empty);
            if (WindowsGraphicsSettingsService.TryReadHags(out var actual))
            {
                _loading = true;
                HagsToggle.IsChecked = actual;
                _loading = false;
            }
        }
    }

    private void ReloadCpuFeatures()
    {
        var cap = AppServices.Hardware.Capabilities;
        bool hasFrequency = cap.HasMaxFrequencyControl && cap.ProcessorClasses.Count > 0;
        bool any = cap.HasPStateControl || cap.HasEppControl || hasFrequency;
        CpuFeatureCard.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;
        PStateRow.Visibility = cap.HasPStateControl ? Visibility.Visible : Visibility.Collapsed;
        EppRow.Visibility = cap.HasEppControl ? Visibility.Visible : Visibility.Collapsed;
        EppDesc.Text = string.Format(AppServices.Loc[IsIntelPlatform ? "Power.EppDesc" : "Power.EppDesc.Generic"], cap.EppMax);
        MaxFreqSection.Visibility = hasFrequency ? Visibility.Visible : Visibility.Collapsed;
        CpuFeatureFirstDivider.Visibility = cap.HasPStateControl && (cap.HasEppControl || hasFrequency) ? Visibility.Visible : Visibility.Collapsed;
        bool previous = _loading;
        _loading = true;
        try
        {
            if (cap.HasPStateControl)
                PStateToggle.IsChecked = AppServices.Hardware.TryReadPStates(out var ss) && ss;
            if (cap.HasEppControl)
            {
                int eppMin = cap.EppMin;
                int eppMax = Math.Max(cap.EppMax, eppMin);
                int eppStep = Math.Max(1, cap.EppIncrement);
                EppSlider.Minimum = eppMin;
                EppSlider.Maximum = eppMax;
                EppSlider.TickFrequency = eppStep;
                EppSlider.SmallChange = eppStep;
                EppSlider.LargeChange = Math.Max(eppStep, (eppMax - eppMin) / 10);
                EppBox.MaxLength = Math.Max(3, eppMax.ToString(CultureInfo.InvariantCulture).Length);
                int epp = AppServices.Hardware.TryReadEpp(out var ac, out var dc) ? ac : eppMin;
                epp = SnapEpp(epp, eppMin, eppMax, eppStep);
                EppSlider.Value = epp;
                EppBox.Text = epp.ToString(CultureInfo.InvariantCulture);
            }
            if (hasFrequency)
            {
                BuildFrequencyRows(cap);
                for (int i = 0; i < _frequencyClasses.Count && i < _frequencyRows.Count; i++)
                {
                    var cls = _frequencyClasses[i];
                    int mhz = AppServices.Hardware.TryReadMaxFrequency(cls.EfficiencyClass, out var freq) ? freq : 0;
                    _frequencyRows[i].SetValue(mhz);
                }
            }
        }
        finally { _loading = previous; }
    }

    private void BuildFrequencyRows(HardwareCapabilities cap)
    {
        MaxFreqRows.Children.Clear();
        _frequencyRows.Clear();
        _frequencyClasses = cap.ProcessorClasses.ToList();
        foreach (var cls in _frequencyClasses)
        {
            var row = new FrequencyLimitRow();
            row.Configure(FrequencyRowTitle(cls), AppServices.Loc["Common.Apply"], cls.MaxMhz);
            var captured = cls;
            row.ApplyRequested += (_, _) => ApplyMaxFrequency(captured);
            MaxFreqRows.Children.Add(row);
            _frequencyRows.Add(row);
        }
    }

    private string FrequencyRowTitle(ProcessorCoreClassInfo cls)
    {
        var loc = AppServices.Loc;
        if (cls.IsPerformanceClass)
            return string.Format(loc["Power.MaxFreq.Performance"], cls.CoreCount, cls.MaxMhz);
        if (cls.IsEfficiencyClass)
            return string.Format(loc["Power.MaxFreq.Efficiency"], cls.CoreCount, cls.MaxMhz);
        if (_frequencyClasses.Count <= 1)
            return string.Format(loc["Power.MaxFreq.All"], cls.MaxMhz);
        return string.Format(loc["Power.MaxFreq.Class"], cls.EfficiencyClass, cls.CoreCount, cls.MaxMhz);
    }

    private static int SnapEpp(int value, int min, int max, int increment)
    {
        increment = Math.Max(1, increment);
        value = Math.Clamp(value, min, max);
        int steps = (int)Math.Round((value - min) / (double)increment, MidpointRounding.AwayFromZero);
        int snapped = min + steps * increment;
        if (snapped > max) snapped -= increment;
        return Math.Clamp(snapped, min, max);
    }

    private void ApplyMaxFrequency(ProcessorCoreClassInfo cls)
    {
        if (_loading) return;
        int index = _frequencyClasses.FindIndex(c => c.EfficiencyClass == cls.EfficiencyClass);
        if (index < 0 || index >= _frequencyRows.Count) return;
        var row = _frequencyRows[index];
        int value = row.ValueMhz;
        bool ok;
        try { ok = AppServices.Hardware.SetMaxFrequency(cls.EfficiencyClass, value); }
        catch (Exception ex) { AppEnvironment.Log("Max frequency update failed", ex); ok = false; }
        if (ok)
        {
            string text = value == 0 ? AppServices.Loc["Power.MaxFreqUnlimited"] : $"{value} MHz";
            AppServices.Osd.Show(FrequencyRowTitle(cls), text, OsdGlyphs.Tuning);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        ReloadCpuFeatures();
    }

    private void CoreUnparkToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = CoreUnparkToggle.IsChecked == true;
        CoreUnparkToggle.IsEnabled = false;
        bool ok;
        try { ok = WindowsProcessorPolicyService.SetCoreUnpark(enabled); }
        catch (Exception ex)
        {
            AppEnvironment.Log("Core unpark update failed", ex);
            ok = false;
        }
        finally { CoreUnparkToggle.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Power.CoreUnpark"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"], OsdGlyphs.Tuning, disabled: !enabled);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            if (WindowsProcessorPolicyService.TryReadCoreUnpark(out var actual)) CoreUnparkToggle.IsChecked = actual;
        }
    }

    private void PStateToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = PStateToggle.IsChecked == true;
        PStateToggle.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetPStates(enabled); }
        finally { PStateToggle.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc[PStateTitleKey()], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"], OsdGlyphs.Tuning, disabled: !enabled);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            if (AppServices.Hardware.TryReadPStates(out var actual)) PStateToggle.IsChecked = actual;
        }
    }

    private void EppSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || EppBox is null) return;
        EppBox.Text = $"{Math.Round(e.NewValue):0}";
    }

    private void EppBox_LostFocus(object sender, RoutedEventArgs e) => CommitEppBox();

    private void EppBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitEppBox();
        e.Handled = true;
    }

    private void CommitEppBox()
    {
        if (EppBox is null) return;
        var cap = AppServices.Hardware.Capabilities;
        int min = cap.EppMin;
        int max = Math.Max(cap.EppMax, min);
        int step = Math.Max(1, cap.EppIncrement);
        if (int.TryParse(EppBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            value = SnapEpp(value, min, max, step);
            EppSlider.Value = value;
            EppBox.Text = value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            EppBox.Text = $"{Math.Round(EppSlider.Value):0}";
        }
    }

    private void EppApplyButton_Click(object sender, RoutedEventArgs e)
    {
        CommitEppBox();
        int value = (int)Math.Round(EppSlider.Value);
        EppApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetEpp(value); }
        finally { EppApplyButton.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc[EppTitleKey()], $"EPP {value}", OsdGlyphs.Tuning);
            ReloadCpuFeatures();
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadCpuFeatures();
        }
    }

    // -----------------------------------------------------------------
    // GPU board power limit
    // -----------------------------------------------------------------
    private void ReloadGpuLimit(bool refresh = false)
    {
        var cap = AppServices.Hardware.Capabilities;
        if (!cap.HasGpuPowerLimit)
        {
            _gpuInfo = null;
            GpuLimitCard.Visibility = Visibility.Collapsed;
            return;
        }
        // Reading the limit may spawn nvidia-smi, so only the first load (and an explicit
        // refresh after applying) runs off the UI thread.
        if (_gpuInfo is not null && !refresh)
        {
            ApplyGpuLimitInfo();
            return;
        }
        if (AppEnvironment.IsSafeMode)
        {
            _gpuInfo = AppServices.Hardware.TryGetGpuPowerLimit(out var mock) ? mock : null;
            ApplyGpuLimitInfo();
            return;
        }
        _ = LoadGpuLimitAsync();
    }

    private async Task LoadGpuLimitAsync()
    {
        if (_gpuLoading) return;
        _gpuLoading = true;
        try
        {
            GpuPowerLimitInfo? info = null;
            bool ok = await Task.Run(() =>
            {
                GpuPowerLimitInfo? found = null;
                bool result = AppServices.Hardware.TryGetGpuPowerLimit(out found);
                info = found;
                return result;
            });
            _gpuInfo = ok ? info : null;
            ApplyGpuLimitInfo();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU power limit read failed", ex);
            _gpuInfo = null;
            ApplyGpuLimitInfo();
        }
        finally { _gpuLoading = false; }
    }

    private void ApplyGpuLimitInfo()
    {
        bool show = _gpuInfo is not null;
        GpuLimitCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _gpuInfo is null) return;
        bool previous = _loading;
        _loading = true;
        try
        {
            // Locked firmware limits report min == max; keep the readings visible but disable editing.
            bool editable = _gpuInfo.MaxW - _gpuInfo.MinW >= 0.5;
            GpuLimitSlider.Minimum = _gpuInfo.MinW;
            GpuLimitSlider.Maximum = _gpuInfo.MaxW;
            double current = Math.Clamp(_gpuInfo.CurrentW, _gpuInfo.MinW, _gpuInfo.MaxW);
            GpuLimitSlider.Value = current;
            GpuLimitSlider.IsEnabled = editable;
            GpuLimitBox.IsEnabled = editable;
            GpuLimitBox.Text = $"{current:0.#}";
            GpuDefaultButton.IsEnabled = editable;
            GpuApplyButton.IsEnabled = false;
            GpuCurrentLimitValue.Text = $"{_gpuInfo.CurrentW:0.#} W";
            GpuDefaultLimitValue.Text = $"{_gpuInfo.DefaultW:0.#} W";
        }
        finally { _loading = previous; }
        UpdateGpuLimitApplyState();
    }

    private void UpdateGpuLimitApplyState()
    {
        if (GpuApplyButton is null || GpuLimitSlider is null) return;
        bool editable = _gpuInfo is not null && _gpuInfo.MaxW - _gpuInfo.MinW >= 0.5;
        double selected = Math.Round(GpuLimitSlider.Value, 1);
        if (GpuLimitBox is not null)
        {
            if (!TryParseNumber(GpuLimitBox.Text, out var typed))
            {
                GpuApplyButton.IsEnabled = false;
                return;
            }
            selected = Math.Round(Math.Clamp(typed, GpuLimitSlider.Minimum, GpuLimitSlider.Maximum), 1);
        }
        double current = _gpuInfo is null ? 0 : Math.Round(_gpuInfo.CurrentW, 1);
        GpuApplyButton.IsEnabled = editable && Math.Abs(selected - current) >= 0.05;
    }

    private void GpuLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateGpuLimitApplyState();
    }

    private void GpuLimitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GpuLimitBox is null) return;
        GpuLimitBox.Text = $"{e.NewValue:0.#}";
        if (!_loading) UpdateGpuLimitApplyState();
    }

    private void GpuLimitBox_LostFocus(object sender, RoutedEventArgs e) => CommitGpuLimitBox();

    private void GpuLimitBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitGpuLimitBox();
        e.Handled = true;
    }

    private void CommitGpuLimitBox()
    {
        if (GpuLimitBox is null) return;
        if (TryParseNumber(GpuLimitBox.Text, out var watts))
        {
            watts = Math.Round(Math.Clamp(watts, GpuLimitSlider.Minimum, GpuLimitSlider.Maximum), 1);
            GpuLimitSlider.Value = watts;
            GpuLimitBox.Text = $"{watts:0.#}";
        }
        else
        {
            GpuLimitBox.Text = $"{GpuLimitSlider.Value:0.#}";
        }
        UpdateGpuLimitApplyState();
    }

    private static bool TryParseNumber(string text, out double value)
    {
        text = text.Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
               double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private async void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null || _gpuInfo.MaxW - _gpuInfo.MinW < 0.5) return;
        CommitGpuLimitBox();
        double watts = Math.Round(GpuLimitSlider.Value, 1);
        if (Math.Abs(watts - Math.Round(_gpuInfo.CurrentW, 1)) < 0.05)
        {
            UpdateGpuLimitApplyState();
            return;
        }
        GpuApplyButton.IsEnabled = false;
        bool ok;
        try { ok = await Task.Run(() => AppServices.Hardware.SetGpuPowerLimit(watts)); }
        catch (Exception ex) { AppEnvironment.Log("GPU power limit apply failed", ex); ok = false; }
        if (ok)
        {
            ReloadGpuLimit(refresh: true);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadGpuLimit(refresh: true);
        }
    }

    private void GpuDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null) return;
        GpuLimitSlider.Value = _gpuInfo.DefaultW;
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.PowerUnsupported"];
        PowerStatusTitle.Text = loc["Power.StatusTitle"];
        PlRefreshButton.Content = loc["Common.Refresh"];

        PlTitle.Text = loc["Power.Title"];
        PlDesc.Text = string.Format(loc["Power.PlDesc"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts);
        bool isIntel = AppServices.Hardware.Capabilities.CpuVendor == CpuVendor.Intel;
        string dchuTip = loc[isIntel ? "Power.DchuCurrentTip" : "Power.DchuCurrentTip.Generic"];
        DchuCurrentTitle.Text = loc["Power.DchuCurrent"];
        DchuCurrentTitle.ToolTip = dchuTip;
        PowerSavedCard.ToolTip = dchuTip;
        DchuPl1Label.Text = loc["Power.DchuPl1"];
        DchuPl2Label.Text = loc["Power.DchuPl2"];
        DchuPl1TimeLabel.Text = loc["Power.DchuPl1Time"];
        DchuPl2TimeLabel.Text = loc["Power.DchuPl2Time"];
        DchuPl2TimeValue.ToolTip = loc["Power.Pl2TimeFixedTip"];
        LiveCurrentTitle.Text = loc[isIntel ? "Power.LiveCurrent" : "Power.LiveCurrent.Generic"];
        LiveCurrentTitle.ToolTip = loc["Power.LiveCurrentTip"];
        PowerStatusCard.ToolTip = loc["Power.LiveCurrentTip"];
        LivePl1Label.Text = loc["Power.LivePl1"];
        LivePl2Label.Text = loc["Power.LivePl2"];
        LivePl4Label.Text = loc["Power.LivePl4"];
        LivePl4Row.ToolTip = loc["Power.Pl4Tip"];
        LivePl1TimeLabel.Text = loc["Power.LivePl1Time"];
        LivePl2TimeLabel.Text = loc["Power.LivePl2Time"];
        PkgPowerLabel.Text = loc["Power.PkgPower"];
        LivePowerSectionTitle.Text = loc["Power.LivePowerSection"];
        GpuPowerLabel.Text = loc["Power.GpuPower"];
        TotalPowerLabel.Text = loc["Power.TotalPower"];
        FwReportedSectionTitle.Text = loc["Power.FirmwareReported"];
        FwReportedSectionTitle.ToolTip = loc["Power.FirmwareReportedTip"];
        FwReportedPl1Label.Text = loc["Power.DefaultPl1"];
        FwReportedPl2Label.Text = loc["Power.DefaultPl2"];
        FwReportedPl1TimeLabel.Text = loc["Power.DefaultPl1Time"];
        FwReportedPl2TimeLabel.Text = loc["Power.DefaultPl2Time"];
        FwReportedPl2TimeValue.ToolTip = loc["Power.Pl2TimeFixedTip"];
        Pl1Label.Text = loc["Power.Pl1Input"];
        Pl2Label.Text = loc["Power.Pl2Input"];
        Pl1TimeLabel.Text = loc["Power.Pl1Time"];
        Pl2TimeLabel.Text = loc["Power.Pl2Time"];
        Pl2TimeBox.Text = loc["Common.NotAvailable"];
        Pl2TimeBox.ToolTip = loc["Power.Pl2TimeFixedTip"];
        PlApplyButton.Content = loc["Controls.Pl.Apply"];

        CpuFeatureTitle.Text = loc["Power.CpuFeatures"];
        PStateTitle.Text = loc[PStateTitleKey()];
        PStateDesc.Text = loc[IsIntelPlatform ? "Power.PStateDesc" : "Power.PStateDesc.Generic"];
        EppTitle.Text = loc[EppTitleKey()];
        EppDesc.Text = string.Format(loc[IsIntelPlatform ? "Power.EppDesc" : "Power.EppDesc.Generic"],
            AppServices.Hardware.Capabilities.EppMax);
        MaxFreqTitle.Text = loc["Power.MaxFreq"];
        MaxFreqDesc.Text = loc["Power.MaxFreqDesc"];
        CoreUnparkTitle.Text = loc["Power.CoreUnpark"];
        CoreUnparkDesc.Text = loc["Power.CoreUnparkDesc"];
        EppApplyButton.Content = loc["Common.Apply"];

        GpuLimitTitle.Text = loc["Power.GpuLimit"];
        GpuCurrentLimitLabel.Text = loc["Power.GpuCurrentLimit"];
        GpuDefaultLimitLabel.Text = loc["Power.GpuDefaultLimit"];
        GpuApplyButton.Content = loc["Common.Apply"];
        GpuDefaultButton.Content = loc["Power.GpuDefault"];
        PowerTrendTitle.Text = loc["Trend.TitlePower"];
        PowerTrendToggleLabel.Text = loc["Trend.Show"];
        PowerTrendCpuLegend.Text = loc["Trend.CpuPower"];
        PowerTrendGpuLegend.Text = loc["Trend.GpuPower"];
        PowerTrendHint.Text = loc["Trend.DragHint"];
        PowerTrendResetButton.Content = loc["Trend.ResetZoom"];
        PowerTrendResetButton.IsEnabled = PowerTrendChart.IsZoomed;
        WindowsFeaturesTitle.Text = loc["Settings.WindowsFeatures"];
        HagsLabel.Text = loc["Settings.Hags"];
        HagsDesc.Text = loc["Settings.Hags.Desc"];
        CoreUnparkTitle.Text = loc["Power.CoreUnpark"];
        CoreUnparkDesc.Text = loc["Power.CoreUnparkDesc"];
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, loc);
        _trendRangeInitializing = true;
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        ConfigurePowerTrendChart();

        if (!_initialized) return;
        ReloadAll();
    }

    private static bool IsIntelPlatform =>
        AppServices.Hardware.Capabilities.CpuVendor == CpuVendor.Intel;

    private static string PStateTitleKey() =>
        IsIntelPlatform ? "Power.PState" : "Power.PState.Generic";

    private static string EppTitleKey() =>
        IsIntelPlatform ? "Power.Epp" : "Power.Epp.Generic";
}
