// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed record ParkingOption(CoreParkingReading Reading, string Caption, string Status)
{
    public bool IsOn => Reading.Preset == true;
    // The processor switch shows the centered dash whenever an enabled switch has no
    // preset: mixed AC/DC or a custom equal pair.
    public bool IsMixed => Reading.Editable && Reading.Preset is null;
}

public sealed record AspmOption(PcieAspmPreference Preference, string Caption)
{
    public override string ToString() => Caption;
}

public partial class PowerPage : UserControl
{
    private readonly HashSet<TextBox> _focusedInputs = new();
    private int _generation;
    private int _policyRequest;
    private bool _writing;
    private bool _policiesBusy;
    private bool _trendRangeInitializing;
    private bool _syncingToggles;
    private int _liveRequest;
    private bool _liveBusy;
    private int _limitReasonsRequest;
    private bool _limitReasonsBusy;
    private bool _profileRefreshing;
    private long _nextLimitReasonsReadMs;
    private LimitReasonsSnapshot? _limitReasons;
    private DchuPowerProfile? _profile;
    private ProcessorSwitchReading? _switches;
    private ProcessorPolicyEditor[] _editors = [];
    private int? _reportedPl1, _reportedPl2;
    private float? _reportedPl1Time;
    private double? _registerPl1, _registerPl2, _registerPl1Time;
    private bool? _hags;
    private PcieAspmReading? _aspm;
    private bool _aspmInitializing;
    private GpuPowerLimitInfo? _gpuInfo;
    private bool _updatingGpu;
    private int _gpuRequest;
    private int _lastGpuPowerState = (int)GpuPowerState.Unknown;
    private long _nextRegisterReadMs;

    private sealed class LivePowerTile
    {
        public required StackPanel Root { get; init; }
        public required TextBlock Label { get; init; }
        public required TextBlock Value { get; init; }
    }

    private static readonly (string Key, string LabelKey)[] LivePowerKeys =
    [
        ("pkg", "Power.PkgPower"),
        ("ia", "Power.CpuIaPower"),
        ("gt", "Power.CpuGtPower"),
        ("dram", "Power.CpuDramPower"),
        ("gpu", "Power.GpuPower"),
        ("aux", "Power.GpuAuxPower"),
        ("total", "Power.TotalPower"),
    ];

    private readonly Dictionary<string, LivePowerTile> _livePowerTiles = new();

    public PowerPage()
    {
        InitializeComponent();
        PopulateAspmOptions();
        _trendRangeInitializing = true;
        TrendUi.InitializeRangeCombo(PowerTrendRangeCombo);
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, AppServices.Loc);
        TrendUi.SelectRange(PowerTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        SetToggle(PowerTrendToggle, AppServices.Settings.Current.ShowPowerTrend);
        PowerTrendBody.Visibility = VisibleIf(PowerTrendToggle.IsOn);
        ConfigurePowerTrendChart();
        PowerTrendChart.ZoomChanged += (_, _) => PowerTrendResetButton.IsEnabled = PowerTrendChart.IsZoomed;
        Loaded += (_, _) =>
        {
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Trends.Updated += OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
            AppServices.Hardware.CapabilitiesChanged += OnHardwareCapabilitiesChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            _lastGpuPowerState = (int)(AppServices.Telemetry?.Current.GpuPowerState ?? GpuPowerState.Unknown);
            ReloadAll();
        };
        Unloaded += (_, _) =>
        {
            ++_generation;
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
        };
    }

    private void SetToggle(ToggleSwitch toggle, bool isOn)
    {
        bool previous = _syncingToggles;
        _syncingToggles = true;
        try { toggle.IsOn = isOn; }
        finally { _syncingToggles = previous; }
    }

    public void OnNavigatedTo()
    {
        if (IsLoaded) ReloadAll();
        PageScroll.ChangeView(null, 0d, null, true);
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private bool Current(int generation) => IsLoaded && generation == _generation;

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => OnThemeApplied(sender, e)); return; }
        if (IsLoaded && _limitReasons is { HasAny: true }) ShowLimitReasons(_limitReasons);
    }

    private bool _policiesLoaded;

    private void OnHardwareCapabilitiesChanged(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => OnHardwareCapabilitiesChanged(sender, e)); return; }
        _profile = null;
        _gpuInfo = null;
        _policiesLoaded = false;
        ReloadAll();
    }

    private void ReloadAll()
    {
        if (!IsLoaded) return;
        ++_generation;
        ResultBar.IsOpen = false;
        // A write cannot be cancelled mid-transaction. A new page must wait for it
        // before taking a baseline, but must not show the old page's notification.
        if (_writing) return;
        var cap = AppServices.Hardware.Capabilities;
        _trendRangeInitializing = true;
        TrendUi.SelectRange(PowerTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        ShowPowerChannels(cap);
        CpuFeatureCard.Visibility = VisibleIf(cap.HasPStateControl || cap.HasEppControl || cap.HasMaxFrequencyControl);
        PStateRow.Visibility = VisibleIf(cap.HasPStateControl);
        EppRow.Visibility = VisibleIf(cap.HasEppControl);
        MaxFreqSection.Visibility = VisibleIf(cap.HasMaxFrequencyControl);
        CoreUnparkRow.Visibility = VisibleIf(cap.HasCoreUnparkControl);
        AspmRow.Visibility = VisibleIf(cap.HasPcieAspmControl);
        PowerPanel.Visibility = Visibility.Visible;
        UnsupportedCard.Visibility = Visibility.Collapsed;
        if (cap.HasPl1Pl2) _ = RefreshProfileAsync(keepDraft: false);
        ShowLivePower(AppServices.Telemetry?.Current);
        _nextRegisterReadMs = Environment.TickCount64 + TelemetryCadence.PowerRegisterPollMs;
        if (cap.HasPl1Pl2) _ = RefreshRegisterLimitsAsync();
        _ = RefreshLimitReasonsAsync();
        _ = RefreshPoliciesAsync();
        _ = RefreshGpuAsync();
        UpdatePowerTrend();
    }

    private async Task<PowerWriteResult?> WriteAsync(Func<PowerWriteResult> write, string title,
        string? successMessage = null, int? gpuRequest = null)
    {
        if (_writing || !IsLoaded) return null;
        int generation = _generation;
        _writing = true;
        PowerCardsHost.IsEnabled = false;
        PowerTrendCardHost.IsEnabled = false;
        PowerTrendCard.IsHitTestVisible = false;
        ResultBar.IsOpen = false;
        PowerWriteResult result;
        try { result = await Task.Run(write); }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Power update failed: {title}", ex);
            // The transport may already have modified the target.
            result = new(PowerWriteStatus.Partial);
        }
        finally
        {
            _writing = false;
            PowerCardsHost.IsEnabled = true;
            PowerTrendCardHost.IsEnabled = true;
            PowerTrendCard.IsHitTestVisible = true;
        }
        if (!Current(generation))
        {
            ReloadAll();
            return null;
        }
        if (gpuRequest.HasValue && gpuRequest != _gpuRequest) return null;
        if (result.PreferenceNotSaved)
        {
            ShowPreferenceWarning(successMessage ?? title);
            return result;
        }
        var loc = AppServices.Loc;
        ResultBar.Severity = result.Success ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        ResultBar.Title = result.Success ? loc["Settings.Saved"] : loc["Common.Failed"];
        ResultBar.Message = result.Success ? successMessage ?? title : string.Format(loc[result.Status switch
        {
            PowerWriteStatus.NotWritten => "Power.Write.NotWritten",
            PowerWriteStatus.Stale => "Power.Write.Stale",
            PowerWriteStatus.Restored => "Power.Write.Restored",
            _ => "Power.Write.Partial",
        }], WriteTarget(title, result.Target));
        ResultBar.IsOpen = true;
        ResultBar.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        return result;
    }

    // Live trend chart (CPU / GPU power)
    private void ConfigurePowerTrendChart()
    {
        PowerTrendChart.LeftUnit = " W";
        PowerTrendChart.RightUnit = string.Empty;
        PowerTrendChart.LeftZeroBased = true;
        PowerTrendChart.LeftFixedMin = null;
        PowerTrendChart.LeftFixedMax = null;
        PowerTrendChart.EmptyText = AppServices.Loc["Trend.Collecting"];
    }

    private void PowerTrendResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_writing) return;
        PowerTrendChart.ResetZoom();
    }

    private void OnTrendsUpdated(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(UpdatePowerTrend); return; }
        UpdatePowerTrend();
    }

    private TrendSeries[] _powerSeries = [];
    private int _powerChannelMask = -1;
    private readonly HashSet<int> _powerEnabledSeries = [0, 1, 2, 3, 4, 5];

    internal void ShowPowerChannels(HardwareCapabilities caps)
    {
        var snap = AppServices.Telemetry?.Current;
        bool cpu = caps.HasCpuPower;
        bool ia = cpu && snap?.CpuIAPowerW is double iaW && double.IsFinite(iaW);
        bool gt = cpu && snap?.CpuGtPowerW is double gtW && double.IsFinite(gtW);
        bool dram = cpu && snap?.CpuDramPowerW is double dramW && double.IsFinite(dramW);
        bool gpu = caps.HasGpuPower && caps.HasDiscreteGpu;
        bool gpuAux = gpu && snap?.GpuAuxPowerW is double auxW && double.IsFinite(auxW);
        bool hasChannels = cpu || gpu;
        bool showLimitReasons = _limitReasons is { HasAny: true };
        PowerGroup.Visibility = VisibleIf(caps.HasPl1Pl2 || (caps.HasPowerReadings && hasChannels) || showLimitReasons);
        PowerStatusCard.Visibility = PlCard.Visibility = VisibleIf(caps.HasPl1Pl2);
        LimitReasonsCard.Visibility = VisibleIf(showLimitReasons);
        LivePowerCard.Visibility = PowerTrendCard.Visibility = VisibleIf(caps.HasPowerReadings && hasChannels);

        int mask = (cpu ? 1 : 0) | (ia ? 2 : 0) | (gt ? 4 : 0) | (dram ? 8 : 0) | (gpu ? 16 : 0) | (gpuAux ? 32 : 0);
        if (mask == _powerChannelMask) return;
        _powerChannelMask = mask;
        RebuildPowerTrendSeries(mask);
    }

    private void RebuildPowerTrendSeries(int mask)
    {
        var all = TrendUi.PowerSeries(AppServices.Loc);
        var available = new List<(int Key, TrendSeries Series)>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            if ((mask & (1 << i)) != 0) available.Add((i, all[i]));
        }
        // Keep enabled set aligned with available channels; if empty, default all available on.
        if (!available.Any(a => _powerEnabledSeries.Contains(a.Key)))
        {
            foreach (var a in available) _powerEnabledSeries.Add(a.Key);
        }
        TrendUi.BuildSelectableLegend(PowerTrendLegendPanel, PowerTrendSeriesButton, available, _powerEnabledSeries, () =>
        {
            _powerSeries = available.Where(a => _powerEnabledSeries.Contains(a.Key)).Select(a => a.Series).ToArray();
            UpdatePowerTrend();
        });
        _powerSeries = available.Where(a => _powerEnabledSeries.Contains(a.Key)).Select(a => a.Series).ToArray();
    }

    private void UpdatePowerTrend()
    {
        if (!IsLoaded || _powerSeries.Length == 0 || PowerTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        PowerTrendChart.SetData(points, _powerSeries, range, AppServices.Trends.GetEvents(range));
    }

    private void ShowPreferenceWarning(string detail)
    {
        ResultBar.Severity = InfoBarSeverity.Warning;
        ResultBar.Title = AppServices.Loc["Common.PreferenceNotSaved"];
        ResultBar.Message = detail;
        ResultBar.IsOpen = true;
        ResultBar.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void PowerTrendToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles || _writing) return;
        bool show = PowerTrendToggle.IsOn;
        if (!AppServices.Settings.Update(s => s.ShowPowerTrend = show))
        {
            show = AppServices.Settings.Current.ShowPowerTrend;
            SetToggle(PowerTrendToggle, show);
            ShowPreferenceWarning(PowerTrendTitle.Text);
        }
        PowerTrendBody.Visibility = VisibleIf(show);
        if (show) UpdatePowerTrend();
    }

    private void TrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_trendRangeInitializing || _writing || PowerTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        if (!AppServices.Settings.Update(s => s.TrendRangeMinutes = range))
        {
            _trendRangeInitializing = true;
            TrendUi.SelectRange(PowerTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
            _trendRangeInitializing = false;
            ShowPreferenceWarning(PowerTrendTitle.Text);
        }
        UpdatePowerTrend();
    }

    // Only a readable page-6 block may seed the editor. Neither package 18, the
    // settings cache nor an MSR sample is a substitute for a rollback snapshot.
    private async Task RefreshProfileAsync(bool keepDraft)
    {
        if (_profileRefreshing) return;
        _profileRefreshing = true;
        int generation = _generation;
        var previous = _profile;
        try
        {
            if (previous is null)
            {
                Pl1Box.IsEnabled = Pl2Box.IsEnabled = Pl1TimeBox.IsEnabled = false;
                PlApplyButton.IsEnabled = false;
                _reportedPl1 = _reportedPl2 = null;
                _reportedPl1Time = null;
                _registerPl1 = _registerPl2 = _registerPl1Time = null;
                UpdateLimitHints();
                string na = AppServices.Loc["Common.NotAvailable"];
                DchuPl1Value.Text = DchuPl2Value.Text = DchuPl1TimeValue.Text = na;
                FwReportedPl1Value.Text = FwReportedPl2Value.Text = FwReportedPl1TimeValue.Text = na;
            }
            var hardware = AppServices.Hardware;
            var snapshot = await Task.Run(() =>
            {
                DchuPowerProfile? saved = null;
                int p1 = 0, p2 = 0;
                float time = 0;
                bool timeSet = false;
                try { saved = hardware.ReadDchuPowerProfile(); }
                catch (Exception ex) { AppEnvironment.Log("DCHU page 6 read failed", ex); }
                try { hardware.TryReadDchuPowerReported(out p1, out p2, out time, out _, out timeSet, out _); }
                catch (Exception ex) { AppEnvironment.Log("DCHU package 18 read failed", ex); }
                return (saved, p1, p2, time, timeSet);
            });
            if (!Current(generation)) return;
            ShowProfile(snapshot.saved, (snapshot.p1, snapshot.p2, snapshot.time, snapshot.timeSet), keepDraft ? previous : null);
        }
        finally
        {
            _profileRefreshing = false;
        }
    }

    internal void ShowProfile(DchuPowerProfile? profile, (int Pl1, int Pl2, float Time, bool TimeSet) reported,
        DchuPowerProfile? previous = null)
    {
        string na = AppServices.Loc["Common.NotAvailable"];
        DchuPl1Value.Text = profile?.Pl1 is int p1 ? $"{p1} W" : na;
        DchuPl2Value.Text = profile?.Pl2 is int p2 ? $"{p2} W" : na;
        DchuPl1TimeValue.Text = profile?.Pl1Time is float time ? $"{time:G} s" : na;
        FwReportedPl1Value.Text = reported.Pl1 > 0 ? $"{reported.Pl1} W" : na;
        FwReportedPl2Value.Text = reported.Pl2 > 0 ? $"{reported.Pl2} W" : na;
        FwReportedPl1TimeValue.Text = reported.TimeSet ? $"{reported.Time:G} s" : na;
        if (profile is null || !profile.Matches(previous))
        {
            Pl1Box.Text = profile?.Pl1?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            Pl2Box.Text = profile?.Pl2?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            // Nonstandard or absent times remain untouched on a watts-only edit.
            Pl1TimeBox.Text = SupportedTime(profile?.Pl1Time)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }
        _profile = profile;
        _reportedPl1 = reported.Pl1;
        _reportedPl2 = reported.Pl2;
        _reportedPl1Time = reported.TimeSet ? reported.Time : null;
        UpdateLimitHints();
        Pl1Box.IsEnabled = Pl2Box.IsEnabled = Pl1TimeBox.IsEnabled = profile is not null;
        UpdatePlApplyState();
    }

    private static int? SupportedTime(double? seconds) =>
        seconds is double value && HardwareService.PlTimeOptions.Any(t => t == value) ? (int)value : null;

    private static string PlRangeTip => AppServices.Loc.Format("Power.PlRange",
        HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts);
    private static string PlTimeTip => AppServices.Loc.Format("Power.PlTimeOptions", string.Join(", ", HardwareService.PlTimeOptions));

    // Hints never enter Text, the page-6 snapshot or the save request.
    private void UpdateLimitHints()
    {
        var loc = AppServices.Loc;
        string wattsTip = $"{PlRangeTip} {loc["Power.PlOrder"]}";
        void Hint(TextBlock hint, TextBox box, int? reported, double? register)
        {
            bool firmware = reported is >= HardwareService.PowerLimitMinWatts and <= HardwareService.PowerLimitMaxWatts;
            double? watts = firmware ? reported : register;
            bool valid = watts is >= HardwareService.PowerLimitMinWatts and <= HardwareService.PowerLimitMaxWatts;
            hint.Text = valid ? $"{watts:0.##}" : loc["Common.Dash"];
            string source = firmware ? FwReportedSectionTitle.Text : LiveCurrentTitle.Text;
            ToolTipService.SetToolTip(box, valid && box.Text.Length == 0 ? loc.Format("Power.PlHint", source, hint.Text) + "\n" + wattsTip : wattsTip);
            hint.Visibility = box.Text.Length == 0 && !_focusedInputs.Contains(box) ? Visibility.Visible : Visibility.Collapsed;
        }
        Hint(Pl1Hint, Pl1Box, _reportedPl1, _registerPl1);
        Hint(Pl2Hint, Pl2Box, _reportedPl2, _registerPl2);

        // A cleared time leaves the saved value intact; otherwise prefer a report over a live sample.
        int? saved = SupportedTime(_profile?.Pl1Time), reportedTime = SupportedTime(_reportedPl1Time);
        int? time = saved ?? reportedTime ?? SupportedTime(_registerPl1Time);
        string timeSource = saved.HasValue ? DchuCurrentTitle.Text : reportedTime.HasValue ? FwReportedSectionTitle.Text : LiveCurrentTitle.Text;
        Pl1TimeHint.Text = time?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.Dash"];
        ToolTipService.SetToolTip(Pl1TimeBox, time.HasValue && Pl1TimeBox.Text.Length == 0
            ? loc.Format("Power.PlTimeHint", timeSource, Pl1TimeHint.Text) + "\n" + PlTimeTip : PlTimeTip);
        Pl1TimeHint.Visibility = Pl1TimeBox.Text.Length == 0 && !_focusedInputs.Contains(Pl1TimeBox) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlInput_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) _focusedInputs.Add(box);
        UpdateLimitHints();
    }

    private void PlInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) _focusedInputs.Remove(box);
        UpdateLimitHints();
    }

    private static bool ParseIndex(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    internal bool TryPlInput(out int pl1, out int pl2, out float? time, out string? error)
    {
        pl1 = pl2 = 0;
        time = null;
        error = null;
        var loc = AppServices.Loc;
        if (_profile is null) error = string.Format(loc["Power.Write.NotWritten"], "DCHU 6/32");
        else if (!ParseIndex(Pl1Box.Text, out pl1) || !ParseIndex(Pl2Box.Text, out pl2) ||
            pl1 is < HardwareService.PowerLimitMinWatts or > HardwareService.PowerLimitMaxWatts ||
            pl2 is < HardwareService.PowerLimitMinWatts or > HardwareService.PowerLimitMaxWatts)
            error = PlRangeTip;
        else if (pl1 > pl2) error = loc["Power.PlOrder"];
        else
        {
            if (!string.IsNullOrWhiteSpace(Pl1TimeBox.Text))
            {
                if (!ParseIndex(Pl1TimeBox.Text, out int seconds) || !HardwareService.PlTimeOptions.Contains(seconds))
                {
                    error = PlTimeTip;
                    return false;
                }
                if (seconds != _profile.Pl1Time) time = seconds;
            }
            return pl1 != _profile.Pl1 || pl2 != _profile.Pl2 || time.HasValue;
        }
        return false;
    }

    private void PlInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (PlApplyButton is null) return;
        UpdateLimitHints();
        UpdatePlApplyState();
    }

    private void UpdatePlApplyState()
    {
        bool valid = TryPlInput(out _, out _, out _, out var error);
        PlApplyButton.IsEnabled = valid;
        bool hasInput = Pl1Box.Text.Length > 0 || Pl2Box.Text.Length > 0 || Pl1TimeBox.Text.Length > 0;
        string visibleError = hasInput ? (error ?? string.Empty) : string.Empty;
        ToolTipService.SetToolTip(PlApplyButton, error);
        if (PlErrorText is not null)
        {
            PlErrorText.Text = visibleError;
            PlErrorText.Visibility = string.IsNullOrWhiteSpace(visibleError) ? Visibility.Collapsed : Visibility.Visible;
        }
        AutomationProperties.SetHelpText(Pl1Box, visibleError);
        AutomationProperties.SetHelpText(Pl2Box, visibleError);
        AutomationProperties.SetHelpText(Pl1TimeBox, visibleError);
    }

    private void PlRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_writing) return;
        _ = RefreshProfileAsync(keepDraft: true);
        _ = RefreshRegisterLimitsAsync();
        _ = RefreshLimitReasonsAsync();
    }

    private async void PlApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is not { } expected || !TryPlInput(out int p1, out int p2, out var time, out _)) return;
        var result = await WriteAsync(() => AppServices.Hardware.SavePl1Pl2(p1, p2, time, expected),
            PlTitle.Text, AppServices.Loc["Power.PlSaved"]);
        if (result is null) return;
        _ = RefreshProfileAsync(keepDraft: !result.Value.Success);
        _ = RefreshRegisterLimitsAsync();
    }

    /// <summary>
    /// Live power tiles follow the shared telemetry snapshot; only the read-only MSR
    /// register limits need a slower independent refresh.
    /// </summary>
    public void UpdateTelemetry(TelemetrySnapshot? snapshot)
    {
        if (snapshot is null || snapshot.IsBackground) return;
        if (!UiThread.HasAccess) { UiThread.Post(() => UpdateTelemetry(snapshot)); return; }
        if (!IsLoaded) return;
        ShowLivePower(snapshot);
        ShowPowerChannels(AppServices.Hardware.Capabilities);
        HandleGpuPowerState(snapshot);
        long now = Environment.TickCount64;
        if (now >= _nextLimitReasonsReadMs)
        {
            _nextLimitReasonsReadMs = now + TelemetryCadence.LimitReasonsPollMs;
            if (!_limitReasonsBusy)
                _ = RefreshLimitReasonsAsync();
        }
        if (now >= _nextRegisterReadMs)
        {
            _nextRegisterReadMs = now + TelemetryCadence.PowerRegisterPollMs;
            if (!_liveBusy && AppServices.Hardware.Capabilities.HasPl1Pl2)
                _ = RefreshRegisterLimitsAsync();
        }
    }

    private async Task RefreshLimitReasonsAsync()
    {
        if (!IsLoaded) return;
        var hardware = AppServices.Hardware;
        bool gpuAsleep = AppServices.Telemetry?.Current.GpuPowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
        int generation = _generation, request = ++_limitReasonsRequest;
        _limitReasonsBusy = true;
        try
        {
            var result = await Task.Run(() =>
                hardware.TryReadLimitReasons(gpuAsleep, out var snap) ? snap : (LimitReasonsSnapshot?)null);
            if (!Current(generation) || request != _limitReasonsRequest) return;
            ShowLimitReasons(result);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Limit reasons read failed", ex);
            if (!Current(generation) || request != _limitReasonsRequest) return;
            ShowLimitReasons(null);
        }
        finally { if (request == _limitReasonsRequest) _limitReasonsBusy = false; }
    }

    internal void ShowLimitReasons(LimitReasonsSnapshot? snapshot)
    {
        _limitReasons = snapshot;
        ShowPowerChannels(AppServices.Hardware.Capabilities);
        if (snapshot is not { HasAny: true } snap) return;

        var loc = AppServices.Loc;
        string none = loc["Power.LimitNone"];
        var normalBrush = ThemeResources.SecondaryText(this);
        var activeBrush = ThemeResources.Brush(this, "SystemFillColorCautionBrush",
            Windows.UI.Color.FromArgb(255, 0x9D, 0x5D, 0x00));

        LimitCoreRow.Visibility = VisibleIf(snap.HasCpu);
        LimitRingRow.Visibility = VisibleIf(snap.HasCpu);
        LimitGtRow.Visibility = VisibleIf(snap.HasCpu && snap.HasGt);
        LimitProchotRow.Visibility = VisibleIf(snap.HasCpu && snap.ProchotTempC.HasValue);
        if (snap.HasCpu)
        {
            var core = LimitReasonsSnapshot.FormatIntelReasons(snap.CoreActive, snap.PackageThermalActive, snap.PackagePowerActive);
            LimitCoreValue.Text = core.Count > 0 ? string.Join(" · ", core) : none;
            LimitCoreValue.Foreground = core.Count > 0 ? activeBrush : normalBrush;

            var ring = LimitReasonsSnapshot.FormatIntelReasons(snap.RingActive);
            LimitRingValue.Text = ring.Count > 0 ? string.Join(" · ", ring) : none;
            LimitRingValue.Foreground = ring.Count > 0 ? activeBrush : normalBrush;

            if (snap.HasGt)
            {
                var gt = LimitReasonsSnapshot.FormatIntelGtReasons(snap.GtActive);
                LimitGtValue.Text = gt.Count > 0 ? string.Join(" · ", gt) : none;
                LimitGtValue.Foreground = gt.Count > 0 ? activeBrush : normalBrush;
            }

            if (snap.ProchotTempC is int prochotTemp)
            {
                bool thermalHit = (snap.CoreActive & 0x0003u) != 0 || snap.PackageThermalActive;
                LimitProchotValue.Text = $"{prochotTemp} °C";
                LimitProchotValue.Foreground = thermalHit ? activeBrush : normalBrush;
            }
        }

        LimitGpuRow.Visibility = VisibleIf(snap.HasGpu);
        if (snap.HasGpu)
        {
            if (snap.GpuAsleep)
            {
                LimitGpuValue.Text = loc["Power.LimitGpuAsleep"];
                LimitGpuValue.Foreground = normalBrush;
            }
            else
            {
                var gpu = LimitReasonsSnapshot.FormatNvidiaReasons(snap.GpuThrottleReasons);
                LimitGpuValue.Text = gpu.Count > 0 ? string.Join(" · ", gpu) : none;
                LimitGpuValue.Foreground = gpu.Count > 0 ? activeBrush : normalBrush;
            }
        }
    }

    private async Task RefreshRegisterLimitsAsync()
    {
        if (!IsLoaded) return;
        _nextRegisterReadMs = Environment.TickCount64 + TelemetryCadence.PowerRegisterPollMs;
        if (!AppServices.Hardware.Capabilities.HasPl1Pl2)
        {
            ShowRegisterLimits(null, null, null, null, null);
            return;
        }
        int generation = _generation, request = ++_liveRequest;
        _liveBusy = true;
        var hardware = AppServices.Hardware;
        try
        {
            var sample = await Task.Run(() =>
            {
                bool ok = hardware.TryReadLivePl1Pl2(out var pl1, out var pl2, out var time1, out var time2);
                bool pl4Ok = hardware.TryReadLivePl4(out var pl4);
                return (ok, pl1, pl2, time1, time2, pl4Ok, pl4);
            });
            if (!Current(generation) || request != _liveRequest) return;
            ShowRegisterLimits(sample.ok ? sample.pl1 : null, sample.ok ? sample.pl2 : null,
                sample.ok ? sample.time1 : null, sample.ok ? sample.time2 : null, sample.pl4Ok ? sample.pl4 : null);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Live power limit read failed", ex);
            if (!Current(generation) || request != _liveRequest) return;
            ShowRegisterLimits(null, null, null, null, null);
        }
        finally { if (request == _liveRequest) _liveBusy = false; }
    }

    internal void ShowRegisterLimits(double? pl1, double? pl2, double? time1, double? time2, double? pl4)
    {
        if (pl1 != _registerPl1 || pl2 != _registerPl2 || time1 != _registerPl1Time)
        {
            (_registerPl1, _registerPl2, _registerPl1Time) = (pl1, pl2, time1);
            UpdateLimitHints();
        }
        LivePl1Value.Text = FormatWatts(pl1);
        LivePl2Value.Text = FormatWatts(pl2);
        LivePl1TimeValue.Text = FormatWindow(time1 ?? 0);
        bool showPl2Time = time2 is > 0 and <= PowerLimits.PlTimeMaxSeconds;
        bool showPl4 = pl4 is > 0 && double.IsFinite(pl4.Value);
        RegisterOnlyDivider.Visibility = VisibleIf(showPl2Time || showPl4);
        LivePl2TimeRow.Visibility = VisibleIf(showPl2Time);
        LivePl2TimeValue.Text = FormatWindow(time2 ?? 0);
        LivePl4Row.Visibility = VisibleIf(showPl4);
        LivePl4Value.Text = FormatWatts(pl4);
    }

    internal void ShowLivePower(TelemetrySnapshot? sample, double? cpuFallback = null)
    {
        EnsureLivePowerTiles();
        double? cpu = sample?.CpuPowerW ?? cpuFallback;
        bool gpuAsleep = sample?.GpuPowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
        double? gpu = gpuAsleep ? null : sample?.GpuPowerW;
        SetLivePowerTile("pkg", cpu);
        SetLivePowerTile("ia", sample?.CpuIAPowerW);
        SetLivePowerTile("gt", sample?.CpuGtPowerW);
        SetLivePowerTile("dram", sample?.CpuDramPowerW);
        SetLivePowerTile("gpu", gpu);
        SetLivePowerTile("aux", gpuAsleep ? null : sample?.GpuAuxPowerW);
        double? total = cpu.HasValue && gpu.HasValue ? cpu.Value + gpu.Value : null;
        SetLivePowerTile("total", total);
    }

    private void EnsureLivePowerTiles()
    {
        if (_livePowerTiles.Count > 0) return;
        var loc = AppServices.Loc;
        foreach (var (key, labelKey) in LivePowerKeys)
        {
            var root = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
            var label = new TextBlock
            {
                Text = loc[labelKey],
                Style = Resources.ContainsKey("PowerLabel") ? Resources["PowerLabel"] as Style : null,
            };
            var value = new TextBlock
            {
                Style = Resources.ContainsKey("PowerValue") ? Resources["PowerValue"] as Style : null,
            };
            root.Children.Add(label);
            root.Children.Add(value);
            LivePowerGrid.Children.Add(root);
            _livePowerTiles[key] = new LivePowerTile { Root = root, Label = label, Value = value };
        }
    }

    private void UpdateLivePowerTileLabels()
    {
        EnsureLivePowerTiles();
        var loc = AppServices.Loc;
        foreach (var (key, labelKey) in LivePowerKeys)
            if (_livePowerTiles.TryGetValue(key, out var tile)) tile.Label.Text = loc[labelKey];
    }

    private void SetLivePowerTile(string key, double? watts)
    {
        if (!_livePowerTiles.TryGetValue(key, out var tile)) return;
        bool show = watts is double w && double.IsFinite(w) && w >= 0;
        if (!show)
        {
            tile.Root.Visibility = Visibility.Collapsed;
            return;
        }
        tile.Value.Text = FormatWatts(watts);
        tile.Root.Visibility = Visibility.Visible;
    }

    private static bool IsDttServiceRunning()
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("esif_uf");
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return running;
        }
        catch { return false; }
    }

    private static string FormatWatts(double? watts) => watts is double w && double.IsFinite(w) && w >= 0
        ? $"{w:0.##} W" : AppServices.Loc["Common.NotAvailable"];

    private static string FormatWindow(double seconds) => !double.IsFinite(seconds) || seconds <= 0 || seconds > PowerLimits.PlTimeMaxSeconds
        ? AppServices.Loc["Common.NotAvailable"] : seconds < 1 ? $"{seconds * 1000:0.##} ms" : $"{seconds:0.##} s";

    internal static string WriteTarget(string title, string? target)
    {
        if (target is null || target == "Windows") return title;
        if (!target.StartsWith("CPMINCORES", StringComparison.Ordinal) &&
            !target.StartsWith("PROCTHROTTLE", StringComparison.Ordinal)) return target;
        var source = target.Split(' ').LastOrDefault(part => part is "AC" or "DC");
        return source is null ? title : $"{title} · {AppServices.Loc[source == "AC" ? "PowerModeWindows.Ac" : "PowerModeWindows.Dc"]}";
    }

    internal void ShowProcessorSwitches(ProcessorSwitchReading? state)
    {
        var loc = AppServices.Loc;
        string Status(bool known, bool mixed, bool? preset, string ac, string dc) => !known ? loc["Common.NotAvailable"]
            : mixed ? loc.Format("Power.Policy.Mixed", ac, dc)
            : loc.Format(preset.HasValue ? "Power.Policy.Both" : "Power.Policy.Custom", ac);
        static string Range(int? min, int? max) => min is null || max is null ? "—" : min == max ? $"{min}%" : $"{min}–{max}%";

        _switches = state;
        PStateToggle.IsEnabled = state?.CanChangeDynamic == true;
        SetToggle(PStateToggle, state?.DynamicPreset == true);
        ToggleSwitchMixed.SetIsMixed(PStateToggle,
            state is { CanChangeDynamic: true, DynamicPreset: null });
        PStateStatus.Text = Status(state?.CanChangeDynamic == true, state?.DynamicMixed == true, state?.DynamicPreset,
            Range(state?.MinAc, state?.MaxAc), Range(state?.MinDc, state?.MaxDc));
        var classes = AppServices.Hardware.Capabilities.ProcessorClasses;
        string Percent(int? value) => value.HasValue ? $"{value}%" : loc["Common.NotAvailable"];
        CoreUnparkRows.ItemsSource = state?.Parking.Select(row =>
        {
            var cls = classes.FirstOrDefault(c => c.EfficiencyClass == row.EfficiencyClass);
            string caption = ProcessorPolicyEditor.ClassLabel(loc, cls, classes.Count <= 1);
            string status = row.Editable ? Status(true, row.Mixed, row.Preset, Percent(row.Ac), Percent(row.Dc))
                : $"{loc["PowerModeWindows.Ac"]} {Percent(row.Ac)} · {loc["PowerModeWindows.Dc"]} {Percent(row.Dc)}";
            return new ParkingOption(row, caption, status);
        }).ToArray();
    }

    // Windows processor policy. Read-only rows can still show a readable half of
    // the pair. Keep independent drafts only while the entire baseline matches.
    private async Task RefreshPoliciesAsync(IReadOnlyList<ProcessorPolicyChange>? applied = null)
    {
        int generation = _generation;
        int request = ++_policyRequest;
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        _policiesBusy = true;
        if (!_policiesLoaded)
        {
            CpuFeatureCard.IsHitTestVisible = false;
            WindowsFeaturesCard.IsHitTestVisible = false;
        }
        bool aspmSupported = cap.HasPcieAspmControl;
        try
        {
            var data = await Task.Run(() =>
            {
                bool hagsSupported = WindowsGraphicsSettingsService.IsSupported;
                bool? hags = hagsSupported && WindowsGraphicsSettingsService.TryReadHags(out bool value) ? value : null;
                var switches = WindowsProcessorPolicyService.ReadSwitches(cap);
                var policies = hardware.ReadProcessorPolicies();
                PcieAspmReading? aspm = aspmSupported && hardware.TryReadPcieAspm(out var reading) ? reading : null;
                return (hagsSupported, hags, switches, policies, aspm);
            });
            if (!Current(generation) || request != _policyRequest) return;
            _hags = data.hags;
            SetToggle(HagsToggle, _hags == true);
            HagsToggle.IsEnabled = _hags.HasValue;
            ShowProcessorSwitches(data.switches);
            ShowAspm(data.aspm);
            bool parking = data.switches.Parking.Count > 0;
            CoreUnparkRow.Visibility = VisibleIf(parking);
            AspmRow.Visibility = VisibleIf(aspmSupported);
            AspmDivider.Visibility = VisibleIf(aspmSupported && (data.hagsSupported || parking));
            bool windows = data.hagsSupported || parking || aspmSupported;
            WindowsFeaturesCard.Visibility = VisibleIf(windows);
            HagsRow.Visibility = VisibleIf(data.hagsSupported);
            WindowsFeaturesDivider.Visibility = VisibleIf(data.hagsSupported && parking);
            bool available = windows || cap.HasPowerControls || cap.HasPowerReadings || _limitReasons is { HasAny: true };
            UnsupportedCard.Visibility = VisibleIf(!available);
            PowerPanel.Visibility = VisibleIf(available);
            ShowPolicyEditors(data.policies, cap, applied);
            _policiesLoaded = true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Windows policy read failed", ex);
            if (!Current(generation) || request != _policyRequest) return;
            ShowPolicyEditors([], cap, null);
            ShowProcessorSwitches(null);
            ShowAspm(null);
            SetToggle(HagsToggle, false);
            HagsToggle.IsEnabled = false;
            bool parking = cap.HasCoreUnparkControl;
            CoreUnparkRow.Visibility = VisibleIf(parking);
            AspmRow.Visibility = VisibleIf(aspmSupported);
            AspmDivider.Visibility = VisibleIf(aspmSupported && parking);
            HagsRow.Visibility = Visibility.Collapsed;
            WindowsFeaturesDivider.Visibility = Visibility.Collapsed;
            WindowsFeaturesCard.Visibility = VisibleIf(parking || aspmSupported);
            bool available = parking || aspmSupported || cap.HasPowerControls || cap.HasPowerReadings || _limitReasons is { HasAny: true };
            UnsupportedCard.Visibility = VisibleIf(!available);
            PowerPanel.Visibility = VisibleIf(available);
        }
        finally
        {
            if (request == _policyRequest)
            {
                _policiesBusy = false;
                CpuFeatureCard.IsHitTestVisible = true;
                WindowsFeaturesCard.IsHitTestVisible = true;
            }
        }
    }

    internal void ShowPolicyEditors(IReadOnlyList<ProcessorPolicyReading> policies, HardwareCapabilities caps,
        IReadOnlyList<ProcessorPolicyChange>? applied)
    {
        bool epp = caps.HasEppControl;
        bool frequency = caps.HasMaxFrequencyControl;
        CpuFeatureFirstDivider.Visibility = VisibleIf(caps.HasPStateControl && (epp || frequency));
        FrequencyDivider.Visibility = VisibleIf(epp && frequency);
        var previous = _editors;
        foreach (var editor in previous) editor.PropertyChanged -= PolicyChanged;
        _editors = policies.Where(row => row.Kind == ProcessorPolicyKind.Epp ||
            caps.ProcessorClasses.Any(c => c.EfficiencyClass == row.EfficiencyClass && c.MaxMhz > 0)).Select(row =>
        {
            var draft = applied is null || applied.Any(change => change.Original == row)
                ? null : previous.FirstOrDefault(editor => editor.Reading == row);
            var cls = caps.ProcessorClasses.FirstOrDefault(c => c.EfficiencyClass == row.EfficiencyClass);
            return new ProcessorPolicyEditor(row, cls, AppServices.Loc, draft,
                singleClass: caps.ProcessorClasses.Count <= 1, hasBattery: caps.HasBattery);
        }).ToArray();
        foreach (var editor in _editors) editor.PropertyChanged += PolicyChanged;
        EppRows.ItemsSource = _editors.Where(e => e.Reading.Kind == ProcessorPolicyKind.Epp).ToArray();
        MaxFreqRows.ItemsSource = _editors.Where(e => e.Reading.Kind == ProcessorPolicyKind.MaxFrequency).ToArray();
        MaxFreqDesc.Text = AppServices.Loc[policies.Any(row => row.Kind == ProcessorPolicyKind.MaxFrequency && row.Range?.AllowUnlimited == true)
            ? "Power.MaxFreqDesc" : "Power.MaxFreqRestricted"];
        UpdatePolicyButtons();
    }

    private void PolicyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProcessorPolicyEditor.Ac) or nameof(ProcessorPolicyEditor.Dc))
            UpdatePolicyButtons();
    }

    private void UpdatePolicyButtons()
    {
        EppApplyButton.IsEnabled = ProcessorPolicyEditor.Changes(_editors, ProcessorPolicyKind.Epp).Length != 0;
        MaxFreqApplyButton.IsEnabled = ProcessorPolicyEditor.Changes(_editors, ProcessorPolicyKind.MaxFrequency).Length != 0;
    }

    private void PolicyRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_writing || _policiesBusy) return;
        _ = RefreshPoliciesAsync();
    }

    private async void PolicyApply_Click(object sender, RoutedEventArgs e)
    {
        if (_policiesBusy) return;
        bool epp = ReferenceEquals(sender, EppApplyButton);
        var changes = ProcessorPolicyEditor.Changes(_editors, epp ? ProcessorPolicyKind.Epp : ProcessorPolicyKind.MaxFrequency);
        if (changes.Length == 0) return;
        string title = epp ? EppTitle.Text : MaxFreqTitle.Text;
        var result = await WriteAsync(() => AppServices.Hardware.ApplyProcessorPolicies(changes), title);
        if (result is not null) await RefreshPoliciesAsync(result.Value.Success ? changes : []);
    }

    // Only a toggle request changes the preset. A mixed or custom baseline reads as Off
    // in WinUI, so the first click still selects On. Keep showing the verified state until re-read.
    internal static bool NextProcessorPreset(bool? preset) => preset != true;

    private async void PStateToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles || _policiesBusy || _switches is not { CanChangeDynamic: true } expected) return;
        if (PStateToggle.IsOn == (expected.DynamicPreset == true)) return;
        SetToggle(PStateToggle, expected.DynamicPreset == true);
        bool enabled = NextProcessorPreset(expected.DynamicPreset);
        if (await WriteAsync(() => AppServices.Hardware.ApplyPStates(enabled, expected), PStateTitle.Text) is not null)
            await RefreshPoliciesAsync([]);
    }

    private async void CoreUnparkToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles || _policiesBusy || sender is not ToggleSwitch { DataContext: ParkingOption option } toggle) return;
        var row = option.Reading;
        if (toggle.IsOn == (row.Preset == true)) return;
        SetToggle(toggle, row.Preset == true);
        if (_switches is not { } state || !row.Editable || !state.Parking.Contains(row)) return;
        bool enabled = NextProcessorPreset(row.Preset);
        if (await WriteAsync(() => AppServices.Hardware.ApplyCoreUnpark(enabled, state.Scheme, row),
            $"{CoreUnparkTitle.Text} · {option.Caption}") is not null)
            await RefreshPoliciesAsync([]);
    }

    private async void HagsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingToggles || _policiesBusy || _hags is not bool expected) return;
        bool desired = HagsToggle.IsOn;
        if (desired == expected) return;
        SetToggle(HagsToggle, expected);
        var result = await WriteAsync(() =>
        {
            if (!WindowsGraphicsSettingsService.TryReadHags(out var actual)) return new(PowerWriteStatus.NotWritten);
            if (!AppEnvironment.IsSafeMode && expected != actual) return new(PowerWriteStatus.Stale);
            return new(WindowsGraphicsSettingsService.SetHags(desired) ? PowerWriteStatus.Verified : PowerWriteStatus.Partial);
        }, HagsLabel.Text, AppServices.Loc["Settings.Hags.Restart"]);
        if (result is null) return;
        if (result.Value.Success)
        {
            _hags = desired;
            SetToggle(HagsToggle, desired);
        }
        else await RefreshPoliciesAsync([]);
    }

    // NVIDIA reports the requested limit and the enforced ceiling separately.
    private void HandleGpuPowerState(TelemetrySnapshot snapshot)
    {
        var previous = (GpuPowerState)Interlocked.Exchange(ref _lastGpuPowerState, (int)snapshot.GpuPowerState);
        if (previous == snapshot.GpuPowerState) return;
        if (snapshot.GpuPowerState is not (GpuPowerState.D3Sleep or GpuPowerState.Disabled or GpuPowerState.Active)) return;
        if (snapshot.GpuPowerState != GpuPowerState.Active || _gpuInfo is null ||
            previous is GpuPowerState.D3Sleep or GpuPowerState.Disabled) _ = RefreshGpuAsync();
    }

    private void GpuRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_writing) return;
        _ = RefreshGpuAsync();
    }

    private void PopulateAspmOptions()
    {
        var loc = AppServices.Loc;
        var selected = AppServices.Settings.Current.PcieAspm;
        var options = new[]
        {
            new AspmOption(PcieAspmPreference.Auto, loc["Power.Aspm.Auto"]),
            new AspmOption(PcieAspmPreference.Off, loc["Power.Aspm.Off"]),
            new AspmOption(PcieAspmPreference.Moderate, loc["Power.Aspm.Moderate"]),
            new AspmOption(PcieAspmPreference.Maximum, loc["Power.Aspm.Maximum"]),
        };
        _aspmInitializing = true;
        try
        {
            AspmCombo.ItemsSource = options;
            AspmCombo.SelectedItem = options.FirstOrDefault(option => option.Preference == selected) ?? options[0];
        }
        finally { _aspmInitializing = false; }
    }

    private void SelectAspm(PcieAspmPreference preference)
    {
        if (AspmCombo.ItemsSource is not IEnumerable<AspmOption> options) return;
        _aspmInitializing = true;
        try { AspmCombo.SelectedItem = options.FirstOrDefault(option => option.Preference == preference); }
        finally { _aspmInitializing = false; }
    }

    private void ShowAspm(PcieAspmReading? reading)
    {
        _aspm = reading;
        var loc = AppServices.Loc;
        AspmStatus.Text = reading is { } value && value.Ac is int ac && value.Dc is int dc
            ? loc.Format("Power.AspmStatus", ac, dc)
            : loc["Common.NotAvailable"];
    }

    private async void AspmCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_aspmInitializing || _writing || _policiesBusy || AspmCombo.SelectedItem is not AspmOption option) return;
        var feature = AppServices.Features.PcieAspm;
        var previous = AppServices.Settings.Current.PcieAspm;
        if (option.Preference == previous) return;
        var result = await WriteAsync(() => feature.SetState(option.Preference), AspmTitle.Text);
        if (result is null) return;
        if (!result.Value.Success) SelectAspm(AppServices.Settings.Current.PcieAspm);
        await RefreshPoliciesAsync([]);
    }

    private async Task RefreshGpuAsync()
    {
        int generation = _generation, request = ++_gpuRequest;
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        if (!cap.HasGpuPowerLimit || !cap.HasNvidiaGpu ||
            (GpuPowerState)Volatile.Read(ref _lastGpuPowerState) is GpuPowerState.D3Sleep or GpuPowerState.Disabled)
        {
            _gpuInfo = null;
            GpuLimitCard.Visibility = Visibility.Collapsed;
            return;
        }
        // Keep the card collapsed while the first read is in flight; only configurable
        // dynamic-TDP hardware may reveal it.
        if (_gpuInfo is null)
        {
            GpuLimitCard.Visibility = Visibility.Collapsed;
            GpuLimitCard.IsHitTestVisible = false;
            GpuLimitSlider.IsEnabled = GpuLimitBox.IsEnabled = GpuDefaultButton.IsEnabled = GpuApplyButton.IsEnabled = false;
        }
        GpuPowerLimitInfo? found = null;
        try { found = await Task.Run(() => hardware.TryGetGpuPowerLimit(out var info) ? info : null); }
        catch (Exception ex) { AppEnvironment.Log("GPU limit read failed", ex); }
        if (!Current(generation) || request != _gpuRequest) return;
        ApplyGpuLimitInfo(found);
    }

    internal void ApplyGpuLimitInfo(GpuPowerLimitInfo? info)
    {
        _gpuInfo = info is { IsConfigurable: true } ? info : null;
        _updatingGpu = true;
        try
        {
            if (_gpuInfo is not { } limit)
            {
                GpuLimitCard.Visibility = Visibility.Collapsed;
                GpuLimitCard.IsHitTestVisible = true;
                GpuLimitSlider.IsEnabled = GpuLimitBox.IsEnabled = GpuDefaultButton.IsEnabled = GpuApplyButton.IsEnabled = false;
                GpuRequestedLimitRow.Visibility = Visibility.Collapsed;
                GpuRequestedLimitValue.Text = string.Empty;
                GpuCurrentLimitValue.Text = GpuMaxLimitValue.Text = GpuDefaultLimitValue.Text = string.Empty;
                GpuLimitBox.Text = string.Empty;
                ToolTipService.SetToolTip(GpuLimitSlider, null);
                ToolTipService.SetToolTip(GpuLimitBox, null);
                return;
            }
            GpuLimitCard.Visibility = Visibility.Visible;
            GpuLimitCard.IsHitTestVisible = true;
            GpuLimitSlider.IsEnabled = GpuLimitBox.IsEnabled = true;
            GpuDefaultButton.IsEnabled = limit.CanReset;
            GpuApplyButton.IsEnabled = false;
            double current = limit.ActiveW;
            bool showRequested = limit.HasDistinctRequest;
            GpuRequestedLimitRow.Visibility = VisibleIf(showRequested);
            GpuRequestedLimitValue.Text = showRequested ? FormatWatts(limit.RequestedW) : string.Empty;
            // The active ceiling is what the GPU enforces right now; Maximum is the
            // highest dynamic TDP value the driver exposes.
            GpuCurrentLimitValue.Text = FormatWatts(current);
            GpuMaxLimitValue.Text = FormatWatts(limit.MaxW);
            GpuDefaultLimitValue.Text = FormatWatts(limit.DefaultW);
            string tip = $"{limit.MinW:0.##}–{limit.MaxW:0.##} W";
            ToolTipService.SetToolTip(GpuLimitSlider, tip);
            ToolTipService.SetToolTip(GpuLimitBox, tip);
            GpuLimitSlider.Minimum = limit.MinW;
            GpuLimitSlider.Maximum = limit.MaxW;
            GpuLimitSlider.Value = current;
            GpuLimitBox.Text = $"{current:0.##}";
        }
        finally { _updatingGpu = false; }
    }

    private bool TryGpuInput(out double watts)
    {
        string text = GpuLimitBox.Text.Trim();
        const NumberStyles style = NumberStyles.AllowDecimalPoint;
        return (double.TryParse(text, style, CultureInfo.CurrentCulture, out watts) ||
                double.TryParse(text, style, CultureInfo.InvariantCulture, out watts)) &&
            double.IsFinite(watts) && watts is > 0 and <= PowerLimits.GpuMaxWatts && Math.Round(watts, 2) == watts &&
            _gpuInfo is { } info && info.IsConfigurable && watts >= info.MinW && watts <= info.MaxW;
    }

    private void GpuLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingGpu || GpuApplyButton is null) return;
        bool valid = TryGpuInput(out var watts);
        GpuApplyButton.IsEnabled = valid && _gpuInfo is { } info && info.DiffersFromCurrent(watts);
        if (!valid) return;
        _updatingGpu = true;
        try { GpuLimitSlider.Value = watts; }
        finally { _updatingGpu = false; }
    }

    private void GpuLimitSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_updatingGpu && GpuLimitBox is not null) GpuLimitBox.Text = $"{e.NewValue:0.##}";
    }

    private async void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is not { } expected || !TryGpuInput(out var watts)) return;
        await ApplyGpuLimitAsync(watts, expected);
    }

    private async Task ApplyGpuLimitAsync(double watts, GpuPowerLimitInfo expected)
    {
        int request = ++_gpuRequest;
        GpuPowerLimitInfo? current = null;
        var result = await WriteAsync(() => AppServices.Hardware.ApplyGpuPowerLimit(watts, expected, out current),
            GpuLimitTitle.Text, $"{GpuLimitTitle.Text} · {watts:0.##} W", request);
        if (result is not null && request == _gpuRequest && current is not null) ApplyGpuLimitInfo(current);
    }

    private void GpuDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        // Reset moves the draft back to the default limit; Apply
        // commits it through the verified write path.
        if (_writing || _gpuInfo is not { } info) return;
        double value = Math.Clamp(info.DefaultW, info.MinW, info.MaxW);
        if (Math.Abs(GpuLimitSlider.Value - value) >= 0.005)
            GpuLimitSlider.Value = value;
        else
            GpuLimitBox.Text = $"{value:0.##}";
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.PowerUnsupported"];
        PlRefreshButton.Content = PolicyRefreshButton.Content = GpuRefreshButton.Content = loc["Common.Refresh"];
        LimitReasonsTitle.Text = loc["Power.LimitReasons"];
        LimitCoreLabel.Text = loc["Power.LimitCore"];
        LimitRingLabel.Text = loc["Power.LimitRing"];
        LimitGtLabel.Text = loc["Power.LimitGt"];
        LimitGpuLabel.Text = loc["Power.LimitGpu"];
        LimitProchotLabel.Text = loc["Power.LimitProchot"];
        ShowLimitReasons(_limitReasons);
        PowerStatusTitle.Text = loc["Power.StatusTitle"];
        PlTitle.Text = loc["Power.Title"];
        PlDttNote.Text = loc["Power.DttActiveNote"];
        bool dttRunning = AppServices.Hardware.Capabilities.HasDtt && IsDttServiceRunning();
        PlDttNote.Visibility = VisibleIf(dttRunning);
        bool intel = AppServices.Hardware.Capabilities.CpuVendor == CpuVendor.Intel;
        DchuCurrentTitle.Text = loc["Power.DchuCurrent"];
        ToolTipService.SetToolTip(DchuCurrentTitle, loc[intel ? "Power.DchuCurrentTip" : "Power.DchuCurrentTip.Generic"]);
        FwReportedSectionTitle.Text = loc["Power.FirmwareReported"];
        ToolTipService.SetToolTip(FwReportedSectionTitle, loc["Power.FirmwareReportedTip"]);
        LiveCurrentTitle.Text = loc[intel ? "Power.LiveCurrent" : "Power.LiveCurrent.Generic"];
        ToolTipService.SetToolTip(LiveCurrentTitle, loc["Power.LiveCurrentTip"]);
        LivePl4Label.Text = loc["Power.LivePl4"];
        ToolTipService.SetToolTip(LivePl4Row, loc["Power.Pl4Tip"]);
        LivePl2TimeLabel.Text = loc["Power.LivePl2Time"];
        ToolTipService.SetToolTip(LivePl2TimeRow, loc["Power.Pl2TimeFixedTip"]);
        LivePowerSectionTitle.Text = loc["Power.LivePowerSection"];
        UpdateLivePowerTileLabels();
        PlSourceLabel.Text = loc["Power.PlSource"];
        Pl1Label.Text = loc["Power.LivePl1"] + " (W)";
        Pl2Label.Text = loc["Power.LivePl2"] + " (W)";
        Pl1TimeLabel.Text = loc["Power.LivePl1Time"] + " (s)";
        UpdateLimitHints();
        PlApplyButton.Content = loc["Controls.Pl.Apply"];
        CpuFeatureTitle.Text = loc["Power.CpuFeatures"];
        PStateTitle.Text = loc[intel ? "Power.PState" : "Power.PState.Generic"];
        PStateDesc.Text = loc[intel ? "Power.PStateDesc" : "Power.PStateDesc.Generic"];
        EppTitle.Text = loc[intel ? "Power.Epp" : "Power.Epp.Generic"];
        EppDesc.Text = loc[intel ? "Power.EppDesc" : "Power.EppDesc.Generic"];
        MaxFreqTitle.Text = loc["Power.MaxFreq"];
        MaxFreqDesc.Text = loc["Power.MaxFreqDesc"];
        CoreUnparkTitle.Text = loc["Power.CoreUnpark"];
        CoreUnparkDesc.Text = loc["Power.CoreUnparkDesc"];
        ShowProcessorSwitches(_switches);
        GpuLimitTitle.Text = loc["Power.GpuLimit"];
        GpuRequestedLimitLabel.Text = loc["Power.GpuRequestedLimit"];
        GpuCurrentLimitLabel.Text = loc["Power.GpuCurrentLimit"];
        GpuMaxLimitLabel.Text = loc["Power.GpuMaxLimit"];
        GpuDefaultLimitLabel.Text = loc["Power.GpuDefaultLimit"];
        EppApplyButton.Content = MaxFreqApplyButton.Content = GpuApplyButton.Content = loc["Common.Apply"];
        GpuDefaultButton.Content = loc["Power.GpuDefault"];
        PowerTrendTitle.Text = loc["Trend.TitlePower"];
        PowerTrendToggleLabel.Text = loc["Trend.Show"];
        _powerChannelMask = -1;
        ShowPowerChannels(AppServices.Hardware.Capabilities);
        PowerTrendHint.Text = loc["Trend.DragHint"];
        PowerTrendResetButton.Content = loc["Trend.ResetZoom"];
        PowerTrendResetButton.IsEnabled = PowerTrendChart.IsZoomed;
        WindowsFeaturesTitle.Text = loc["Settings.WindowsFeatures"];
        HagsLabel.Text = loc["Settings.Hags"];
        HagsDesc.Text = loc["Settings.Hags.Desc"];
        AspmTitle.Text = loc["Power.Aspm"];
        AspmDesc.Text = loc["Power.AspmDesc"];
        PopulateAspmOptions();
        ShowAspm(_aspm);
        _trendRangeInitializing = true;
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, loc);
        TrendUi.SelectRange(PowerTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        ConfigurePowerTrendChart();
        ReloadAll();
    }
}
