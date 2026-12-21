// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public partial class PowerPage : UserControl
{
    private readonly DispatcherTimer _livePowerTimer;
    private int _generation;
    private bool _writing;
    private bool _trendRangeInitializing;
    private int _liveRequest;
    private bool _liveBusy;
    private DchuPowerProfile? _profile;
    private ProcessorSwitchReading? _switches;
    private PolicyEditor[] _editors = [];
    private bool? _hags;
    private GpuPowerLimitInfo? _gpuInfo;
    private bool _updatingGpu;
    private int _gpuRequest;
    private int _lastGpuPowerState = (int)GpuPowerState.Unknown;

    public PowerPage()
    {
        InitializeComponent();
        _trendRangeInitializing = true;
        TrendUi.InitializeRangeCombo(PowerTrendRangeCombo);
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, AppServices.Loc);
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        PowerTrendToggle.IsChecked = AppServices.Settings.Current.ShowPowerTrend;
        PowerTrendBody.Visibility = VisibleIf(PowerTrendToggle.IsChecked == true);
        ConfigurePowerTrendChart();
        PowerTrendChart.ZoomChanged += (_, _) => PowerTrendResetButton.IsEnabled = PowerTrendChart.IsZoomed;
        _livePowerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _livePowerTimer.Tick += (_, _) =>
        {
            if (!_liveBusy && IsVisible && Window.GetWindow(this) is { IsVisible: true, WindowState: not WindowState.Minimized })
                _ = RefreshLivePowerAsync();
        };
        Loaded += (_, _) =>
        {
            AppServices.Trends.Updated += OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged += OnHardwareCapabilitiesChanged;
            if (AppServices.Telemetry is { } telemetry) telemetry.Updated += OnTelemetryUpdatedForGpu;
            _lastGpuPowerState = (int)(AppServices.Telemetry?.Current.GpuPowerState ?? GpuPowerState.Unknown);
            ReloadAll();
            _livePowerTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            ++_generation;
            _livePowerTimer.Stop();
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
            if (AppServices.Telemetry is { } telemetry) telemetry.Updated -= OnTelemetryUpdatedForGpu;
        };
    }

    public void OnNavigatedTo()
    {
        if (IsLoaded) ReloadAll();
        PageScroll.ScrollToTop();
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private bool Current(int generation) => IsLoaded && generation == _generation;

    private void OnHardwareCapabilitiesChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ReloadAll); return; }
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
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        PlCard.Visibility = VisibleIf(cap.HasPl1Pl2);
        GpuPowerRow.Visibility = VisibleIf(cap.HasGpuPower);
        TotalPowerRow.Visibility = VisibleIf(cap.HasCpuPower && cap.HasGpuPower);
        PowerTrendCard.Visibility = VisibleIf(cap.HasPowerControls);
        CpuFeatureCard.Visibility = VisibleIf(cap.HasPStateControl || cap.HasEppControl || cap.HasMaxFrequencyControl);
        PStateRow.Visibility = VisibleIf(cap.HasPStateControl);
        EppRow.Visibility = VisibleIf(cap.HasEppControl);
        MaxFreqSection.Visibility = VisibleIf(cap.HasMaxFrequencyControl);
        CpuFeatureFirstDivider.Visibility = VisibleIf(cap.HasPStateControl && (cap.HasEppControl || cap.HasMaxFrequencyControl));
        CoreUnparkRow.Visibility = VisibleIf(cap.HasCoreUnparkControl);
        PowerPanel.Visibility = Visibility.Visible;
        UnsupportedCard.Visibility = Visibility.Collapsed;
        if (cap.HasPl1Pl2)
        {
            _ = RefreshProfileAsync(keepDraft: false);
            _ = RefreshLivePowerAsync();
        }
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
        PlGrid.IsEnabled = PowerTrendCard.IsEnabled = false;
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
            PlGrid.IsEnabled = PowerTrendCard.IsEnabled = true;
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
        ResultBar.Severity = result.Success ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = result.Success ? loc["Settings.Saved"] : loc["Common.Failed"];
        ResultBar.Message = result.Success ? successMessage ?? title : string.Format(loc[result.Status switch
        {
            PowerWriteStatus.NotWritten => "Power.Write.NotWritten",
            PowerWriteStatus.Stale => "Power.Write.Stale",
            PowerWriteStatus.Restored => "Power.Write.Restored",
            _ => "Power.Write.Partial",
        }], result.Target ?? title);
        ResultBar.IsOpen = true;
        ResultBar.BringIntoView();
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

    private void PowerTrendResetButton_Click(object sender, RoutedEventArgs e) => PowerTrendChart.ResetZoom();

    private void OnTrendsUpdated(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(UpdatePowerTrend); return; }
        UpdatePowerTrend();
    }

    private void UpdatePowerTrend()
    {
        if (!IsLoaded || PowerTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        PowerTrendChart.SetData(points, TrendUi.PowerSeries(AppServices.Loc), range);
    }

    private void ShowPreferenceWarning(string detail)
    {
        ResultBar.Severity = Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = AppServices.Loc["Common.PreferenceNotSaved"];
        ResultBar.Message = detail;
        ResultBar.IsOpen = true;
        ResultBar.BringIntoView();
    }

    private void PowerTrendToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = PowerTrendToggle.IsChecked == true;
        if (!AppServices.Settings.Update(s => s.ShowPowerTrend = show))
        {
            show = AppServices.Settings.Current.ShowPowerTrend;
            PowerTrendToggle.IsChecked = show;
            ShowPreferenceWarning(PowerTrendTitle.Text);
        }
        PowerTrendBody.Visibility = VisibleIf(show);
        if (show) UpdatePowerTrend();
    }

    private void TrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_trendRangeInitializing || PowerTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(PowerTrendRangeCombo, 60);
        if (!AppServices.Settings.Update(s => s.TrendRangeMinutes = range))
        {
            _trendRangeInitializing = true;
            TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
            _trendRangeInitializing = false;
            ShowPreferenceWarning(PowerTrendTitle.Text);
        }
        UpdatePowerTrend();
    }

    // Only a readable page-6 block may seed the editor. Neither package 18, the
    // settings cache nor an MSR sample is a substitute for a rollback snapshot.
    private async Task RefreshProfileAsync(bool keepDraft)
    {
        int generation = _generation;
        var previous = _profile;
        _profile = null;
        PlInputs.IsEnabled = PlRefreshButton.IsEnabled = false;
        string na = AppServices.Loc["Common.NotAvailable"];
        DchuPl1Value.Text = DchuPl2Value.Text = DchuPl1TimeValue.Text = na;
        FwReportedPl1Value.Text = FwReportedPl2Value.Text = FwReportedPl1TimeValue.Text = na;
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
        var profile = snapshot.saved;
        DchuPl1Value.Text = profile?.Pl1 is int p1 ? $"{p1} W" : na;
        DchuPl2Value.Text = profile?.Pl2 is int p2 ? $"{p2} W" : na;
        DchuPl1TimeValue.Text = profile?.Pl1Time is float time ? $"{time:G} s" : na;
        FwReportedPl1Value.Text = snapshot.p1 > 0 ? $"{snapshot.p1} W" : na;
        FwReportedPl2Value.Text = snapshot.p2 > 0 ? $"{snapshot.p2} W" : na;
        FwReportedPl1TimeValue.Text = snapshot.timeSet ? $"{snapshot.time:G} s" : na;
        if (!keepDraft || profile is null || !profile.Matches(previous))
        {
            Pl1Box.Text = profile?.Pl1?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            Pl2Box.Text = profile?.Pl2?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            // Nonstandard or absent times remain untouched on a watts-only edit.
            int option = Array.FindIndex(HardwareService.PlTimeOptions, t => t == profile?.Pl1Time);
            Pl1TimeBox.SelectedIndex = option + 1;
        }
        _profile = profile;
        PlInputs.IsEnabled = profile is not null;
        PlRefreshButton.IsEnabled = true;
        UpdatePlApplyState();
    }

    private static bool ParseIndex(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private bool TryPlInput(out int pl1, out int pl2, out float? time, out string? error)
    {
        pl1 = pl2 = 0;
        time = null;
        error = null;
        var loc = AppServices.Loc;
        if (_profile is null) error = string.Format(loc["Power.Write.NotWritten"], "DCHU 6/32");
        else if (!ParseIndex(Pl1Box.Text, out pl1) || !ParseIndex(Pl2Box.Text, out pl2) ||
            pl1 is < HardwareService.PowerLimitMinWatts or > HardwareService.PowerLimitMaxWatts ||
            pl2 is < HardwareService.PowerLimitMinWatts or > HardwareService.PowerLimitMaxWatts)
            error = string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts);
        else if (pl1 > pl2) error = loc["Power.PlOrder"];
        else
        {
            if (Pl1TimeBox.SelectedItem is int selected && selected != _profile.Pl1Time) time = selected;
            return pl1 != _profile.Pl1 || pl2 != _profile.Pl2 || time.HasValue;
        }
        return false;
    }

    private void PlInput_TextChanged(object sender, TextChangedEventArgs e) => UpdatePlApplyState();
    private void PlTime_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePlApplyState();

    private void UpdatePlApplyState()
    {
        if (PlApplyButton is null) return;
        PlApplyButton.IsEnabled = TryPlInput(out _, out _, out _, out var error);
        PlApplyButton.ToolTip = error;
    }

    private void PlRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshProfileAsync(keepDraft: true);
        _ = RefreshLivePowerAsync();
    }

    private async void PlApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_profile is not { } expected || !TryPlInput(out int p1, out int p2, out var time, out _)) return;
        var result = await WriteAsync(() => AppServices.Hardware.SavePl1Pl2(p1, p2, time, expected),
            PlTitle.Text, AppServices.Loc["Power.PlSaved"]);
        if (result is null) return;
        _ = RefreshProfileAsync(keepDraft: !result.Value.Success);
        _ = RefreshLivePowerAsync();
    }

    private async Task RefreshLivePowerAsync()
    {
        if (!IsLoaded || !AppServices.Hardware.Capabilities.HasPl1Pl2) return;
        int generation = _generation, request = ++_liveRequest;
        _liveBusy = true;
        var hardware = AppServices.Hardware;
        try
        {
            var sample = await Task.Run(() =>
            {
                bool ok = hardware.TryReadLivePl1Pl2(out var pl1, out var pl2, out var time1, out var time2);
                bool pl4Ok = hardware.TryReadLivePl4(out var pl4);
                double? cpuW = AppServices.Telemetry?.Current.CpuPowerW;
                if (!cpuW.HasValue && hardware.TryReadCpuPower(out var packageW)) cpuW = packageW;
                return (ok, pl1, pl2, time1, time2, pl4Ok, pl4, cpuW);
            });
            if (!Current(generation) || request != _liveRequest) return;
            string na = AppServices.Loc["Common.NotAvailable"];
            LivePl1Value.Text = sample.ok ? $"{sample.pl1:0.##} W" : na;
            LivePl2Value.Text = sample.ok ? $"{sample.pl2:0.##} W" : na;
            LivePl1TimeValue.Text = sample.ok ? FormatWindow(sample.time1) : na;
            LivePl2TimeValue.Text = sample.ok ? FormatWindow(sample.time2) : na;
            LivePl4Row.Visibility = VisibleIf(sample.pl4Ok);
            LivePl4Value.Text = sample.pl4Ok ? $"{sample.pl4:0.##} W" : na;
            double? gpuW = hardware.Capabilities.HasGpuPower ? AppServices.Telemetry?.Current.GpuPowerW : null;
            PkgPowerValue.Text = FormatWatts(sample.cpuW);
            GpuPowerValue.Text = FormatWatts(gpuW);
            TotalPowerValue.Text = FormatWatts(sample.cpuW + gpuW);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Live power read failed", ex);
            if (!Current(generation) || request != _liveRequest) return;
            LivePl1Value.Text = LivePl2Value.Text = LivePl1TimeValue.Text = LivePl2TimeValue.Text =
                LivePl4Value.Text = PkgPowerValue.Text = GpuPowerValue.Text = TotalPowerValue.Text = AppServices.Loc["Common.NotAvailable"];
        }
        finally { if (request == _liveRequest) _liveBusy = false; }
    }

    private static string FormatWatts(double? watts) => watts is double w && double.IsFinite(w) && w >= 0
        ? $"{w:0.##} W" : AppServices.Loc["Common.NotAvailable"];

    private static string FormatWindow(double seconds) => !double.IsFinite(seconds) || seconds <= 0 || seconds > 128
        ? AppServices.Loc["Common.NotAvailable"] : seconds < 1 ? $"{seconds * 1000:0.##} ms" : $"{seconds:0.##} s";

    private void ShowProcessorSwitches(ProcessorSwitchReading? state)
    {
        var loc = AppServices.Loc;
        string Status(bool? value, bool mixed, string ac, string dc) => mixed
            ? string.Format(loc["Power.Policy.Mixed"], ac, dc)
            : value is bool on ? $"{loc[on ? "Osd.On" : "Osd.Off"]} · {ac}" : loc["Common.NotAvailable"];

        _switches = state;
        PStateToggle.IsChecked = state?.Dynamic;
        PStateToggle.Visibility = VisibleIf(state?.Dynamic is not null);
        PStateChoices.Visibility = VisibleIf(state?.DynamicMixed == true);
        PStateStatus.Text = Status(state?.Dynamic, state?.DynamicMixed == true,
            $"{state?.MinAc}–{state?.MaxAc}%", $"{state?.MinDc}–{state?.MaxDc}%");
        CoreUnparkToggle.IsChecked = state?.Unpark;
        CoreUnparkToggle.Visibility = VisibleIf(state?.Unpark is not null);
        CoreUnparkChoices.Visibility = VisibleIf(state?.UnparkMixed == true);
        CoreUnparkStatus.Text = Status(state?.Unpark, state?.UnparkMixed == true,
            $"{state?.UnparkAc}%", $"{state?.UnparkDc}%");
    }

    // Windows processor policy. Read-only rows can still show a readable half of
    // the pair. Keep independent drafts only while the entire baseline matches.
    private async Task RefreshPoliciesAsync(IReadOnlyList<ProcessorPolicyChange>? applied = null)
    {
        int generation = _generation;
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        CpuFeatureCard.IsEnabled = WindowsFeaturesCard.IsEnabled = false;
        _switches = null;
        _hags = null;
        try
        {
            var data = await Task.Run(() =>
            {
                bool hagsSupported = WindowsGraphicsSettingsService.IsSupported;
                bool? hags = hagsSupported && WindowsGraphicsSettingsService.TryReadHags(out bool value) ? value : null;
                var switches = WindowsProcessorPolicyService.ReadSwitches(cap.HasPStateControl, cap.HasCoreUnparkControl);
                var policies = hardware.ReadProcessorPolicies();
                return (hagsSupported, hags, switches, policies);
            });
            if (!Current(generation)) return;
            _hags = data.hags;
            HagsToggle.IsChecked = _hags;
            HagsToggle.IsEnabled = _hags.HasValue;
            ShowProcessorSwitches(data.switches);
            bool windows = data.hagsSupported || cap.HasCoreUnparkControl;
            WindowsFeaturesCard.Visibility = VisibleIf(windows);
            HagsRow.Visibility = VisibleIf(data.hagsSupported);
            WindowsFeaturesDivider.Visibility = VisibleIf(data.hagsSupported && cap.HasCoreUnparkControl);
            UnsupportedCard.Visibility = VisibleIf(!windows && !cap.HasPowerControls);
            PowerPanel.Visibility = VisibleIf(windows || cap.HasPowerControls);
            var previous = _editors;
            _editors = data.policies.Select(row =>
            {
                var draft = applied is null || applied.Any(change => change.Original == row)
                    ? null : previous.FirstOrDefault(editor => editor.Reading == row);
                var cls = cap.ProcessorClasses.FirstOrDefault(c => c.EfficiencyClass == row.EfficiencyClass);
                return new PolicyEditor(row, data.policies, cls, draft);
            }).ToArray();
            EppRows.ItemsSource = _editors.Where(e => e.Reading.Kind == ProcessorPolicyKind.Epp);
            MaxFreqRows.ItemsSource = _editors.Where(e => e.Reading.Kind == ProcessorPolicyKind.MaxFrequency);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Windows policy read failed", ex);
            if (!Current(generation)) return;
            _editors = [];
            EppRows.ItemsSource = MaxFreqRows.ItemsSource = null;
            ShowProcessorSwitches(null);
            HagsToggle.IsChecked = null;
            HagsToggle.IsEnabled = false;
        }
        finally
        {
            if (Current(generation)) CpuFeatureCard.IsEnabled = WindowsFeaturesCard.IsEnabled = true;
        }
    }

    private sealed class PolicyEditor : INotifyPropertyChanged
    {
        private readonly IReadOnlyList<ProcessorPolicyReading> _rows;
        private string _ac, _dc;
        public ProcessorPolicyReading Reading { get; }
        public string Caption { get; }
        public string AcLabel => AppServices.Loc["PowerModeWindows.Ac"];
        public string DcLabel => AppServices.Loc["PowerModeWindows.Dc"];
        public string ApplyLabel => AppServices.Loc["Common.Apply"];
        public string SyncLabel => AppServices.Loc["Power.Policy.Sync"];
        public Visibility SyncVisibility { get; }
        public string Ac { get => _ac; set => SetText(ref _ac, value, nameof(Ac), nameof(AcPosition)); }
        public string Dc { get => _dc; set => SetText(ref _dc, value, nameof(Dc), nameof(DcPosition)); }
        public int LastPosition => Reading.Range?.LastPosition ?? 0;
        public double AcPosition { get => Position(Ac, Reading.Ac); set => MoveSlider(true, value); }
        public double DcPosition { get => Position(Dc, Reading.Dc); set => MoveSlider(false, value); }
        public bool CanApply => Changes(false).Length != 0;
        public bool CanSync => SyncVisibility == Visibility.Visible && Changes(true).Length != 0;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal PolicyEditor(ProcessorPolicyReading row, IReadOnlyList<ProcessorPolicyReading> rows,
            ProcessorCoreClassInfo? cls, PolicyEditor? draft)
        {
            var loc = AppServices.Loc;
            Reading = row;
            _rows = rows;
            _ac = draft?.Ac ?? row.Ac?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
            _dc = draft?.Dc ?? row.Dc?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
            SyncVisibility = VisibleIf(row.Editable && rows.Any(other => other.Kind == row.Kind && other.Editable &&
                other.EfficiencyClass != row.EfficiencyClass));
            string name = string.Format(loc["Power.Policy.Class"], row.EfficiencyClass);
            if (cls is { CoreCount: > 0 })
            {
                string maximum = cls.MaxMhz > 0 ? cls.MaxMhz.ToString(CultureInfo.InvariantCulture) : loc["Common.Dash"];
                if (cls.IsPerformanceClass || cls.IsEfficiencyClass)
                    name = string.Format(loc[cls.IsPerformanceClass ? "Power.MaxFreq.Performance" : "Power.MaxFreq.Efficiency"],
                        cls.CoreCount, maximum);
                else if (cls.MaxMhz > 0)
                    name = string.Format(loc["Power.MaxFreq.Class"], cls.EfficiencyClass, cls.CoreCount, maximum);
                else name += $" × {cls.CoreCount}";
            }
            string unit = row.Kind == ProcessorPolicyKind.MaxFrequency ? " MHz" : string.Empty;
            Caption = row.Editable && row.Range is { } range
                ? $"{name} · {(range.AllowUnlimited ? $"0 ({loc["Power.MaxFreqUnlimited"]}) / " : "")}{range.Min}–{range.Max}{unit} · {string.Format(loc["Power.Policy.Step"], range.Step)}"
                : $"{name} · {loc["Common.NotAvailable"]}";
        }

        private int Position(string text, int? original)
        {
            if (Reading.Range is not { } range) return 0;
            if (ParseIndex(text, out int value) && range.PositionOf(value) is int position) return position;
            // Keep an invalid draft verbatim; a thumb position must not validate or round it.
            return original is int before ? range.PositionOf(before) ?? 0 : 0;
        }

        private void MoveSlider(bool ac, double position)
        {
            if (!Reading.Editable || Reading.Range is not { } range || position < 0 ||
                position > range.LastPosition || position != Math.Truncate(position)) return;
            string text = range.ValueAt((int)position).ToString(CultureInfo.InvariantCulture);
            if (ac) Ac = text;
            else Dc = text;
        }

        private void SetText(ref string field, string value, string textProperty, string positionProperty)
        {
            if (field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(textProperty));
            PropertyChanged?.Invoke(this, new(positionProperty));
            PropertyChanged?.Invoke(this, new(nameof(CanApply)));
            PropertyChanged?.Invoke(this, new(nameof(CanSync)));
        }

        internal ProcessorPolicyChange[] Changes(bool sync)
        {
            if (!ParseIndex(Ac, out int ac) || !ParseIndex(Dc, out int dc) || !Reading.Accepts(ac, dc)) return [];
            ProcessorPolicyChange[] changes = sync
                ? ProcessorPolicyChange.ForAvailableClasses(_rows, Reading.Kind, ac, dc)
                : [new(Reading, ac, dc)];
            if (changes.Any(c => !c.Original.Accepts(ac, dc)) || changes.All(c => c.Original.Ac == ac && c.Original.Dc == dc))
                return [];
            return changes;
        }
    }

    private void PolicyRefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshPoliciesAsync();
    private async void PolicyApply_Click(object sender, RoutedEventArgs e) => await ApplyPolicyAsync(sender, false);
    private async void PolicySync_Click(object sender, RoutedEventArgs e) => await ApplyPolicyAsync(sender, true);

    private async Task ApplyPolicyAsync(object sender, bool sync)
    {
        if (sender is not FrameworkElement { DataContext: PolicyEditor editor } || !_editors.Contains(editor)) return;
        var changes = editor.Changes(sync);
        if (changes.Length == 0) return;
        string title = editor.Reading.Kind == ProcessorPolicyKind.Epp ? EppTitle.Text : MaxFreqTitle.Text;
        string target = sync ? editor.SyncLabel : string.Format(AppServices.Loc["Power.Policy.Class"], editor.Reading.EfficiencyClass);
        var result = await WriteAsync(() => AppServices.Hardware.ApplyProcessorPolicies(changes), title,
            $"{title} · {target} · AC {editor.Ac} / DC {editor.Dc}");
        if (result is not null) await RefreshPoliciesAsync(result.Value.Success ? changes : []);
    }

    private async void PStateToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_switches is not { CanChangeDynamic: true } expected) return;
        bool enabled = expected.DynamicMixed ? sender == PStateOn : PStateToggle.IsChecked == true;
        PStateToggle.IsChecked = expected.Dynamic;
        if (await WriteAsync(() => AppServices.Hardware.ApplyPStates(enabled, expected), PStateTitle.Text) is not null)
            await RefreshPoliciesAsync([]);
    }

    private async void CoreUnparkToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_switches is not { CanChangeUnpark: true } expected) return;
        bool enabled = expected.UnparkMixed ? sender == CoreUnparkOn : CoreUnparkToggle.IsChecked == true;
        CoreUnparkToggle.IsChecked = expected.Unpark;
        if (await WriteAsync(() => WindowsProcessorPolicyService.ApplyCoreUnpark(enabled, expected), CoreUnparkTitle.Text) is not null)
            await RefreshPoliciesAsync([]);
    }

    private async void HagsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_hags is not bool expected) return;
        bool desired = HagsToggle.IsChecked == true;
        HagsToggle.IsChecked = expected;
        var result = await WriteAsync(() =>
        {
            if (!WindowsGraphicsSettingsService.TryReadHags(out var actual)) return new(PowerWriteStatus.NotWritten);
            if (!AppEnvironment.IsSafeMode && expected != actual) return new(PowerWriteStatus.Stale);
            return new(WindowsGraphicsSettingsService.SetHags(desired) ? PowerWriteStatus.Verified : PowerWriteStatus.Partial);
        }, HagsLabel.Text, AppServices.Loc["Settings.Hags.Restart"]);
        if (result is null) return;
        if (result.Value.Success) HagsToggle.IsChecked = _hags = desired;
        else await RefreshPoliciesAsync([]);
    }

    // NVIDIA reports the requested limit and the enforced ceiling separately.
    private void OnTelemetryUpdatedForGpu(object? sender, TelemetrySnapshot snapshot)
    {
        var previous = (GpuPowerState)Interlocked.Exchange(ref _lastGpuPowerState, (int)snapshot.GpuPowerState);
        if (previous == snapshot.GpuPowerState) return;
        if (snapshot.GpuPowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled or GpuPowerState.Active)
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsLoaded || (int)snapshot.GpuPowerState != Volatile.Read(ref _lastGpuPowerState)) return;
                if (snapshot.GpuPowerState != GpuPowerState.Active || _gpuInfo is null ||
                    previous is GpuPowerState.D3Sleep or GpuPowerState.Disabled) _ = RefreshGpuAsync();
            });
    }

    private void GpuRefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshGpuAsync();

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
        GpuLimitCard.Visibility = Visibility.Visible;
        GpuLimitCard.IsEnabled = false;
        GpuPowerLimitInfo? found = null;
        try { found = await Task.Run(() => hardware.TryGetGpuPowerLimit(out var info) ? info : null); }
        catch (Exception ex) { AppEnvironment.Log("GPU limit read failed", ex); }
        if (!Current(generation) || request != _gpuRequest) return;
        ApplyGpuLimitInfo(found);
    }

    private void ApplyGpuLimitInfo(GpuPowerLimitInfo? info)
    {
        GpuLimitCard.IsEnabled = true;
        _gpuInfo = info;
        _updatingGpu = true;
        try
        {
            bool editable = info is not null && info.MaxW - info.MinW >= 0.5;
            GpuLimitSlider.IsEnabled = GpuLimitBox.IsEnabled = editable;
            GpuDefaultButton.IsEnabled = editable && info!.DefaultW >= info.MinW && info.DefaultW <= info.MaxW;
            GpuApplyButton.IsEnabled = false;
            GpuRequestedLimitValue.Text = FormatWatts(info?.RequestedW);
            GpuCurrentLimitValue.Text = FormatWatts(info?.EnforcedW);
            GpuDefaultLimitValue.Text = FormatWatts(info?.DefaultW);
            if (info is null) { GpuLimitBox.Text = string.Empty; return; }
            GpuLimitSlider.Minimum = info.MinW;
            GpuLimitSlider.Maximum = info.MaxW;
            double value = info.RequestedW ?? info.CurrentW;
            GpuLimitSlider.Value = value;
            GpuLimitBox.Text = $"{value:0.##}";
            GpuLimitBox.ToolTip = $"{info.MinW:0.##}–{info.MaxW:0.##} W";
        }
        finally { _updatingGpu = false; }
    }

    private bool TryGpuInput(out double watts)
    {
        string text = GpuLimitBox.Text.Trim();
        const NumberStyles style = NumberStyles.AllowDecimalPoint;
        return (double.TryParse(text, style, CultureInfo.CurrentCulture, out watts) ||
                double.TryParse(text, style, CultureInfo.InvariantCulture, out watts)) &&
            double.IsFinite(watts) && watts is > 0 and <= 1000 && Math.Round(watts, 2) == watts &&
            _gpuInfo is { } info && info.MaxW - info.MinW >= 0.5 && watts >= info.MinW && watts <= info.MaxW;
    }

    private void GpuLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingGpu || GpuApplyButton is null) return;
        bool valid = TryGpuInput(out var watts);
        GpuApplyButton.IsEnabled = valid && watts != Math.Round(_gpuInfo!.RequestedW ?? _gpuInfo.CurrentW, 2);
        if (!valid) return;
        _updatingGpu = true;
        try { GpuLimitSlider.Value = watts; }
        finally { _updatingGpu = false; }
    }

    private void GpuLimitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingGpu && GpuLimitBox is not null) GpuLimitBox.Text = $"{e.NewValue:0.##}";
    }

    private async void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is not { } expected || !TryGpuInput(out var watts)) return;
        int request = ++_gpuRequest;
        GpuPowerLimitInfo? current = null;
        var result = await WriteAsync(() => AppServices.Hardware.ApplyGpuPowerLimit(watts, expected, out current),
            GpuLimitTitle.Text, $"{GpuLimitTitle.Text} · {watts:0.##} W", request);
        if (result is not null && request == _gpuRequest) ApplyGpuLimitInfo(current);
    }

    private void GpuDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is { } info) GpuLimitBox.Text = $"{info.DefaultW:0.##}";
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.PowerUnsupported"];
        PlRefreshButton.Content = PolicyRefreshButton.Content = GpuRefreshButton.Content = loc["Common.Refresh"];
        PlTitle.Text = loc["Power.Title"];
        PlDesc.Text = string.Format(loc["Power.PlDesc"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts);
        bool intel = AppServices.Hardware.Capabilities.CpuVendor == CpuVendor.Intel;
        DchuCurrentTitle.Text = loc["Power.DchuCurrent"];
        DchuCurrentTitle.ToolTip = loc[intel ? "Power.DchuCurrentTip" : "Power.DchuCurrentTip.Generic"];
        FwReportedSectionTitle.Text = loc["Power.FirmwareReported"];
        FwReportedSectionTitle.ToolTip = loc["Power.FirmwareReportedTip"];
        LiveCurrentTitle.Text = loc[intel ? "Power.LiveCurrent" : "Power.LiveCurrent.Generic"];
        LiveCurrentTitle.ToolTip = loc["Power.LiveCurrentTip"];
        LivePl4Label.Text = loc["Power.LivePl4"];
        LivePl4Row.ToolTip = loc["Power.Pl4Tip"];
        LivePl2TimeLabel.Text = loc["Power.LivePl2Time"];
        LivePl2TimeRow.ToolTip = loc["Power.Pl2TimeFixedTip"];
        PkgPowerLabel.Text = loc["Power.PkgPower"];
        LivePowerSectionTitle.Text = loc["Power.LivePowerSection"];
        GpuPowerLabel.Text = loc["Power.GpuPower"];
        TotalPowerLabel.Text = loc["Power.TotalPower"];
        Pl1Label.Text = loc["Power.LivePl1"];
        Pl2Label.Text = loc["Power.LivePl2"];
        Pl1TimeLabel.Text = loc["Power.LivePl1Time"];
        Pl1InputLabel.Text = loc["Power.Pl1Input"] + " (W)";
        Pl2InputLabel.Text = loc["Power.Pl2Input"] + " (W)";
        Pl1TimeInputLabel.Text = loc["Power.Pl1Time"] + " (s)";
        Pl1TimeBox.ItemsSource = new object[] { loc["Common.Dash"] }.Concat(HardwareService.PlTimeOptions.Cast<object>());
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
        PStateOn.Content = CoreUnparkOn.Content = loc["Osd.On"];
        PStateOff.Content = CoreUnparkOff.Content = loc["Osd.Off"];
        GpuLimitTitle.Text = loc["Power.GpuLimit"];
        GpuRequestedLimitLabel.Text = loc["Power.GpuRequestedLimit"];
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
        _trendRangeInitializing = true;
        TrendUi.ApplyLanguage(PowerTrendRangeCombo, loc);
        TrendUi.SelectRange(PowerTrendRangeCombo, Math.Clamp(AppServices.Settings.Current.TrendRangeMinutes, 15, 180));
        _trendRangeInitializing = false;
        ConfigurePowerTrendChart();
        ReloadAll();
    }
}
