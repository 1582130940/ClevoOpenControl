// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed record FanReading(string Name, string? Rpm, string Duty);

public partial class CoolingPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private bool _syncingToggles;
    private int _revision;
    private readonly SemaphoreSlim _operations = new(1, 1);
    internal sealed record CoolingSnapshot(PowerMode? Power, FanMode? Fan, FanLayout Layout,
        Dictionary<int, FanCurve> Curves, bool? Noiseless, bool? Turbo, int? Offset, bool SavedOnly,
        bool SoftwareRunning = false, bool ActiveRunning = false, bool HandedBack = false, bool AntiDust = false);

    private PowerMode? _powerMode;
    private FanMode? _fanMode;
    private bool _savedOnly;
    private bool _softwareRunning;
    private bool _handedBack;
    private FanLayout _layout;
    private AdaptiveCardPanel? _fanReadingsPanel;
    private Dictionary<int, FanCurve> _fanCurves = new();
    private int _selectedSlot;
    private int _missingCurves;
    private readonly ObservableCollection<FanPointRow> _fanRows = new();
    private bool _drawingPreview;
    private int _dragIndex = -1;
    private int _hoverIndex = -1;
    private double _plotLeft, _plotTop, _plotW, _plotH, _plotMinTemp, _plotMaxTemp;
    private double? _liveChannelTempC;
    private bool _curveSmoothed;
    private bool _curveDirty;
    private bool _smoothHintShown;
    private bool _applyingCurveChange;
    private int _appliedFanOffset;
    private bool _fanTrendRangeInitializing;
    private bool _fanTrendToggleUpdating;
    private int _fanTrendMask = -1;
    private readonly HashSet<int> _fanTrendEnabled = [0, 1, 2, 3];
    private readonly List<TrendSeries> _fanTrendSeries = [];
    private const string FanCurveFileSchema = "coc.fan-curves.v1";
    private bool IsLegacyFan => _layout.IsLegacy;
    private int CurvePointCount => IsLegacyFan ? FanCurve.LegacyPointCount : FanCurve.PointCount;

    public CoolingPage()
    {
        InitializeComponent();
        FanOffsetLegendLine.StrokeDashArray = new DoubleCollection { 3, 2 };
        FanPointsItems.ItemsSource = _fanRows;
        _fanTrendRangeInitializing = true;
        try
        {
            TrendUi.InitializeRangeCombo(FanTrendRangeCombo);
            TrendUi.ApplyLanguage(FanTrendRangeCombo, AppServices.Loc);
            TrendUi.SelectRange(FanTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        }
        finally { _fanTrendRangeInitializing = false; }
        _fanTrendToggleUpdating = true;
        try { FanTrendToggle.IsOn = AppServices.Settings.Current.ShowFanTrend; }
        finally { _fanTrendToggleUpdating = false; }
        FanTrendBody.Visibility = FanTrendToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        ConfigureFanTrendChart();
        FanTrendResetButton.Content = AppServices.Loc["Trend.ResetZoom"];
        FanTrendChart.ZoomChanged += (_, _) => FanTrendResetButton.IsEnabled = FanTrendChart.IsZoomed;
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            AppServices.Hardware.FanAutoRestoreStateChanged -= OnFanRestoreStateChanged;
            AppServices.Hardware.FanAutoRestoreStateChanged += OnFanRestoreStateChanged;
            AppServices.Hardware.FullDutyStatusChanged -= OnFullDutyChanged;
            AppServices.Hardware.FullDutyStatusChanged += OnFullDutyChanged;
            AppServices.Hardware.AntiDustStateChanged -= OnAntiDustStateChanged;
            AppServices.Hardware.AntiDustStateChanged += OnAntiDustStateChanged;
            AppServices.Trends.Updated -= OnFanTrendsUpdated;
            AppServices.Trends.Updated += OnFanTrendsUpdated;
            if (AppServices.FanController is { } controller)
            {
                controller.ActiveChanged -= OnFanRestoreStateChanged;
                controller.ActiveChanged += OnFanRestoreStateChanged;
            }
            UpdateRestoreWarning();
            _initialized = true;
            ReloadAll();
            RefreshFanTrendChannels();
        };
        Unloaded += (_, _) =>
        {
            ++_revision;
            ThemeService.ThemeApplied -= OnThemeApplied;
            AppServices.Hardware.FanAutoRestoreStateChanged -= OnFanRestoreStateChanged;
            AppServices.Hardware.FullDutyStatusChanged -= OnFullDutyChanged;
            AppServices.Hardware.AntiDustStateChanged -= OnAntiDustStateChanged;
            AppServices.Trends.Updated -= OnFanTrendsUpdated;
            if (AppServices.FanController is { } controller) controller.ActiveChanged -= OnFanRestoreStateChanged;
        };
    }

    private void SetToggle(ToggleSwitch toggle, bool isOn)
    {
        bool previous = _syncingToggles;
        _syncingToggles = true;
        try { toggle.IsOn = isOn; }
        finally { _syncingToggles = previous; }
    }

    private void OnFullDutyChanged(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        if (!IsLoaded || _loading || _fanMode is not (FanMode.Max or FanMode.MaxQ)) return;
        _savedOnly = AppServices.Hardware.FullDutyUnverified;
        ShowFanSelection();
        UpdateFanControlInterlocks(_fanMode);
    });

    // The scheduler can raise this event on a worker thread while holding the hardware gate.
    private void OnFanRestoreStateChanged(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        if (!IsLoaded) return;
        UpdateRestoreWarning();
        if (_loading) return;
        // Re-read the live mode after the scheduler stops so the next Custom selection
        // is validated against hardware state instead of a stale saved selection.
        if (!_curveDirty)
        {
            ReloadAll();
            return;
        }
        bool running = AppServices.FanController?.IsActive == true;
        SetToggle(ActiveFanToggle, running && _fanMode == FanMode.Custom);
        if (_softwareRunning && !running)
        {
            _softwareRunning = false;
            _savedOnly = true;
            SetToggle(FanOffsetToggle, false);
            UpdateFanOffsetEditorState(false);
            RefreshFanOffsetPreview();
            UpdateFanCurveNote();
        }
        ShowFanSelection();
        UpdateFanCurveEditingState();
        UpdateFanControlInterlocks(_fanMode);
    });

    private void UpdateRestoreWarning()
    {
        bool pending = AppServices.Hardware.FanAutoRestorePending;
        FanRestoreBar.Title = AppServices.Loc[pending ? "Fan.RestoreFailed" : "Fan.Curve.Incomplete"];
        FanRestoreBar.IsOpen = pending || AppServices.Hardware.FanLayout.IsIncomplete;
    }

    private void WarnFanFailure()
    {
        UpdateRestoreWarning();
        FluentDialog.Warn(AppServices.Loc[AppServices.Hardware.FanAutoRestorePending ? "Fan.RestoreFailed" : "Common.Failed"]);
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UpdateFanCurvePreview();

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        ReloadAll();
        PageScroll.ChangeView(null, 0d, null, true);
    }

    private static CoolingSnapshot ReadCooling()
    {
        var hw = AppServices.Hardware;
        var caps = hw.Capabilities;
        PowerMode? power = hw.TryGetPowerMode(out var profile) ? profile : null;
        FanMode? mode = hw.TryGetFanMode(out var fan, out bool savedOnly, out bool handedBack) ? fan : null;
        var layout = hw.FanLayout;
        Dictionary<int, FanCurve> curves = [];
        if (power.HasValue && layout.CurveMask != 0 && !AppServices.TryGetFanCurvesForMode(profile, out curves))
            curves.Clear();
        bool running = mode == FanMode.Custom && (AppEnvironment.IsSafeMode
            ? layout.CanSchedule && AppServices.Settings.Current.ActiveFanControl && curves.Count > 0
            : AppServices.FanController?.IsActive == true);
        return new(power, mode, layout, curves,
            caps.HasNoiselessMode && hw.TryReadNoiselessMode(out var quiet) ? quiet : null,
            caps.HasTurboFanSwitch && hw.TryReadTurboFan(out var turbo) ? turbo : null,
            caps.HasFanOffsetControl && hw.TryReadFanOffset(out var offset) ? offset : null, savedOnly,
            running && hw.UsingSoftwareCurve, running, handedBack, hw.AntiDustActive);
    }

    private bool _hasSnapshot;

    private async void ReloadAll()
    {
        if (!IsLoaded) return;
        int revision = ++_revision;
        _loading = true;
        if (!_hasSnapshot) CoolingPanel.IsEnabled = false;
        await _operations.WaitAsync();
        try
        {
            if (revision != _revision) return;
            var cap = AppServices.Hardware.Capabilities;
            bool hasCooling = cap.HasCoolingControls;
            if (!hasCooling) _hasSnapshot = false;
            CoolingPanel.Visibility = hasCooling ? Visibility.Visible : Visibility.Collapsed;
            UnsupportedCard.Visibility = hasCooling ? Visibility.Collapsed : Visibility.Visible;
            UpdateRestoreWarning();
            if (!hasCooling) return;
            var snapshot = await Task.Run(ReadCooling);
            if (revision != _revision || !IsLoaded) return;
            ShowCooling(snapshot);
            _hasSnapshot = true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Cooling refresh failed", ex);
            if (revision == _revision) WarnFanFailure();
        }
        finally
        {
            _operations.Release();
            if (revision == _revision) { _loading = false; CoolingPanel.IsEnabled = true; }
        }
    }

    private async Task<bool> ChangeAsync(Func<bool> change, bool refresh = true, Func<string>? failure = null)
    {
        if (_loading || !IsLoaded || !_operations.Wait(0)) return false;
        int revision = _revision;
        CoolingPanel.IsEnabled = false;
        _loading = true;
        bool ok = false;
        try { ok = await Task.Run(change); }
        catch (Exception ex) { AppEnvironment.Log("Cooling change failed", ex); }
        finally
        {
            _operations.Release();
            if (revision == _revision) { CoolingPanel.IsEnabled = true; _loading = false; }
        }
        if (revision != _revision || !IsLoaded) return false;
        if (!ok)
        {
            if (failure is null || AppServices.Hardware.FanAutoRestorePending) WarnFanFailure();
            else FluentDialog.Warn(failure());
        }
        if (refresh || !ok) ReloadAll();
        return ok;
    }

    internal void ShowCooling(CoolingSnapshot snapshot)
    {
        ReloadFanOptions(snapshot);
        ReloadFanExtras(snapshot);
        ShowFanReadings(AppServices.Telemetry?.Current);
    }

    public void ShowFanReadings(TelemetrySnapshot? snapshot)
    {
        UpdateLiveChannelTemperature(snapshot);
        var loc = AppServices.Loc;
        FanReading[] readings = snapshot?.FanChannels is not { Count: > 0 } channels ? [] : channels
            .Select(c => new FanReading(loc[$"Controls.Fan.Fan{c.Slot + 1}"],
                c.Rpm is int rpm ? $"{rpm} RPM" : null, $"{c.Duty}%"))
            .ToArray();
        if (FanReadings.ItemsSource is FanReading[] previous && readings.SequenceEqual(previous)) return;
        bool countChanged = readings.Length != FanReadings.Items.Count;
        FanReadings.ItemsSource = readings;
        FanReadingsCard.Visibility = readings.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (countChanged) UpdateFanReadingColumns();
    }

    private void UpdateLiveChannelTemperature(TelemetrySnapshot? snapshot)
    {
        double? next = _selectedSlot switch
        {
            0 => snapshot?.CpuTemperatureC,
            1 or 2 => snapshot?.GpuTemperatureC,
            3 => snapshot?.PchTemperatureC,
            _ => null,
        };
        if (next is not null && !double.IsFinite(next.Value)) next = null;
        bool changed = (_liveChannelTempC is null) != (next is null) ||
            (_liveChannelTempC is double a && next is double b && Math.Abs(a - b) >= 0.5);
        _liveChannelTempC = next;
        if (changed && _dragIndex < 0) UpdateFanCurvePreview();
    }

    private void FanReadingsPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _fanReadingsPanel = FanReadings.ItemsPanelRoot as AdaptiveCardPanel
            ?? FindDescendant<AdaptiveCardPanel>(FanReadings)
            ?? _fanReadingsPanel;
        UpdateFanReadingColumns();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    // The reported slots can change without a resize. Keep four readings in pairs until all four fit.
    private void UpdateFanReadingColumns()
    {
        if (_fanReadingsPanel is not { } panel) return;
        int fit = AdaptiveCardPanel.ComputeColumnCount(panel.ActualWidth, panel.Spacing, panel.MinColumnWidth, 4);
        panel.MaxColumns = FanReadings.Items.Count == 4 && fit < 4 ? 2 : 4;
    }

    private void ShowFanSelection()
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            FanOptionBuilder.Select(FanModeCombo, FanModePlaceholder, _fanMode,
                AppServices.FanSelectionPending(_powerMode, _fanMode, _savedOnly, _handedBack));
        }
        finally { _loading = previous; }
    }

    private void ReloadFanOptions(CoolingSnapshot snapshot)
    {
        var loc = AppServices.Loc;
        var cap = AppServices.Hardware.Capabilities;
        _layout = snapshot.Layout;
        _powerMode = snapshot.Power;
        _fanMode = snapshot.Fan;
        _savedOnly = snapshot.SavedOnly;
        _handedBack = snapshot.HandedBack && _fanMode == FanMode.Auto && _savedOnly;
        _softwareRunning = snapshot.SoftwareRunning && _fanMode == FanMode.Custom && !_savedOnly &&
            (AppEnvironment.IsSafeMode || AppServices.FanController?.IsActive == true);
        var power = _powerMode.GetValueOrDefault();
        var options = _powerMode.HasValue ? FanOptionBuilder.Build(power, loc, cap) : new List<FanOption>();
        _missingCurves = _powerMode.HasValue ? AppServices.Settings.Read(s => s.MissingFanCurves(power, _layout)) : 0;
        UpdateRepairCard();
        if (_layout.CurveMask == 0 || _missingCurves != 0) options.RemoveAll(o => o.Mode == FanMode.Custom);
        bool previous = _loading;
        _loading = true;
        try
        {
            FanModeCard.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            FanModeCombo.ItemsSource = options;
            ShowFanSelection();
            FanModeCombo.IsEnabled = _powerMode.HasValue && _fanMode.HasValue;
            ActiveFanCard.Visibility = _layout.CanSchedule ? Visibility.Visible : Visibility.Collapsed;
            SetToggle(ActiveFanToggle, _fanMode == FanMode.Custom && !_savedOnly &&
                (_softwareRunning || (AppEnvironment.IsSafeMode ? snapshot.ActiveRunning : AppServices.FanController?.IsActive == true)));
            bool multiFanSchedule = _layout.CanSchedule && FanLayout.Slots(_layout.ManualMask).Count() >= 2;
            CrossFanCard.Visibility = multiFanSchedule ? Visibility.Visible : Visibility.Collapsed;
            SetToggle(CrossFanToggle, AppServices.Settings.Current.CrossFanAssist);
            NoiselessCard.Visibility = cap.HasNoiselessMode ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasNoiselessMode)
                SetToggle(NoiselessToggle, snapshot.Noiseless == true);
            LoadCurvesForPowerMode(snapshot.Curves);
        }
        finally { _loading = previous; }
        UpdateOptionCardVisibility();
        UpdateFanControlInterlocks(_fanMode);
        UpdateFanCurveEditingState();
    }

    private void UpdateOptionCardVisibility()
    {
        bool offsetVis = FanOffsetCard.Visibility == Visibility.Visible;
        bool activeVis = ActiveFanCard.Visibility == Visibility.Visible;
        bool crossVis = CrossFanCard.Visibility == Visibility.Visible;
        ActiveFanDivider.Visibility = offsetVis && activeVis ? Visibility.Visible : Visibility.Collapsed;
        CrossFanDivider.Visibility = (offsetVis || activeVis) && crossVis ? Visibility.Visible : Visibility.Collapsed;
        CustomOptionsCard.Visibility = offsetVis || activeVis || crossVis ? Visibility.Visible : Visibility.Collapsed;

        bool noiselessVis = NoiselessCard.Visibility == Visibility.Visible;
        bool turboVis = TurboFanCard.Visibility == Visibility.Visible;
        AutoOptionsDivider.Visibility = noiselessVis && turboVis ? Visibility.Visible : Visibility.Collapsed;
        AutoOptionsCard.Visibility = noiselessVis || turboVis ? Visibility.Visible : Visibility.Collapsed;
    }

    // A hotkey, tray command or capability re-probe may have changed the target since display.
    private bool TryGetDisplayedModes(out PowerMode power, out FanMode fan)
    {
        var hw = AppServices.Hardware;
        fan = default;
        return hw.TryGetPowerMode(out power) && power == _powerMode &&
               hw.TryGetFanMode(out fan) && fan == _fanMode && hw.FanLayout == _layout;
    }

    // Local editing stays available on firmware without a readable D7 bitmap. Only an
    // explicit, newly verified Custom selection can send the saved curves to the EC.
    private bool LocalOnly => _fanMode == FanMode.Custom && _powerMode.HasValue &&
        (_savedOnly || AppServices.PendingCustomMode == _powerMode);

    private void UpdateFanCurveEditingState()
    {
        bool editable = _fanMode == FanMode.Custom && _powerMode.HasValue && _fanCurves.ContainsKey(_selectedSlot);
        bool canSelectCustom = _powerMode is { } power && _fanMode.HasValue && _missingCurves == 0 &&
            _fanCurves.Count > 0 && !_curveDirty && HardwareService.IsFanModeAllowed(power, FanMode.Custom);
        ActiveFanToggle.IsEnabled = ActiveFanToggle.IsOn || (_layout.CanSchedule && canSelectCustom);
        CrossFanToggle.IsEnabled = _layout.CanSchedule;
        FanOffsetToggle.IsEnabled = FanOffsetToggle.IsOn || canSelectCustom;
        FanImportButton.IsEnabled = editable && (!LocalOnly || AppServices.FanController?.IsActive != true);
        if (FanPointsItems is not null) FanPointsItems.IsEnabled = editable;
        if (FanApplyButton is not null) FanApplyButton.IsEnabled = editable && _curveDirty &&
            (!LocalOnly || AppServices.FanController?.IsActive != true);
        if (FanResetButton is not null) FanResetButton.IsEnabled = editable;
        if (FanSmoothButton is not null)
        {
            FanSmoothButton.Visibility = IsLegacyFan ? Visibility.Collapsed : Visibility.Visible;
            FanSmoothButton.IsEnabled = editable && !_curveSmoothed && !IsLegacyFan;
        }
        if (FanCurveHint is not null)
        {
            FanCurveHint.Text = AppServices.Loc[LocalOnly ? "Fan.Curve.LocalOnly" : "Fan.Curve.CustomOnly"];
            FanCurveHint.Visibility = editable && !LocalOnly ? Visibility.Collapsed : Visibility.Visible;
        }
        if (FanCurveSmoothHint is not null)
        {
            bool showSmoothHint = editable && _curveSmoothed && _smoothHintShown && !IsLegacyFan;
            FanCurveSmoothHint.Visibility = showSmoothHint ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ReloadFanExtras(CoolingSnapshot snapshot)
    {
        var cap = AppServices.Hardware.Capabilities;
        bool previous = _loading;
        _loading = true;
        try
        {
            FanModeGroup.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            FanExtrasGroup.Visibility = cap.HasNoiselessMode || cap.HasTurboFanSwitch || cap.HasFanOffsetControl ||
                cap.HasAntiDustFan ? Visibility.Visible : Visibility.Collapsed;
            FanOffsetCard.Visibility = cap.HasFanOffsetControl && _layout.CurveMask != 0
                ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasFanOffsetControl)
            {
                var settings = AppServices.Settings.Current;
                bool custom = _fanMode == FanMode.Custom && !LocalOnly;
                int offset = SettingRanges.FanOffsetPercent.Clamp((custom && !_softwareRunning ? snapshot.Offset : null)
                    ?? settings.FanOffsetPercent);
                bool enabled = custom && (settings.FanOffsetEnabled || (!_softwareRunning && snapshot.Offset > 0));
                _appliedFanOffset = offset;
                SetToggle(FanOffsetToggle, enabled);
                FanOffsetSlider.Value = offset;
                FanOffsetBox.Text = offset.ToString(CultureInfo.InvariantCulture);
                UpdateFanOffsetEditorState(enabled);
            }
            TurboFanCard.Visibility = cap.HasTurboFanSwitch ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasTurboFanSwitch)
                SetToggle(TurboFanToggle, snapshot.Turbo == true);
            AntiDustCard.Visibility = cap.HasAntiDustFan ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasAntiDustFan)
                ApplyAntiDustState(snapshot.AntiDust);
        }
        finally { _loading = previous; }
        UpdateOptionCardVisibility();
        RefreshFanOffsetPreview();
        UpdateFanControlInterlocks(_fanMode);
    }

    private void OnAntiDustStateChanged(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        if (!IsLoaded) return;
        ApplyAntiDustState(AppServices.Hardware.AntiDustActive);
    });

    private void ApplyAntiDustState(bool active)
    {
        bool previous = _syncingToggles;
        _syncingToggles = true;
        try { AntiDustToggle.IsOn = active; }
        finally { _syncingToggles = previous; }
        AntiDustHeader.Notice = active ? AppServices.Loc["Fan.AntiDust.Running"] : null;
    }

    private void UpdateFanOffsetEditorState(bool enabled)
    {
        if (FanOffsetEditor is null) return;
        FanOffsetEditor.IsEnabled = enabled;
        UpdateFanOffsetApplyState();
    }

    private void UpdateFanOffsetApplyState()
    {
        if (FanOffsetApplyButton is null || FanOffsetSlider is null) return;
        bool active = FanOffsetToggle?.IsOn == true && FanOffsetEditor?.IsEnabled == true;
        int selected = (int)Math.Round(FanOffsetSlider.Value);
        if (FanOffsetBox is not null)
        {
            if (!int.TryParse(FanOffsetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out selected))
            {
                FanOffsetApplyButton.IsEnabled = false;
                return;
            }
            selected = SettingRanges.FanOffsetPercent.Clamp(selected);
        }
        FanOffsetApplyButton.IsEnabled = active && selected != _appliedFanOffset;
    }

    private void FanOffsetBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateFanOffsetApplyState();
    }

    private int CurrentFanOffsetPreview =>
        FanOffsetCard.Visibility == Visibility.Visible && FanOffsetToggle?.IsOn == true ? (int)Math.Round(FanOffsetSlider?.Value ?? 0) : 0;

    private void RefreshFanOffsetPreview()
    {
        if (_fanRows is null) return;
        int offset = CurrentFanOffsetPreview;
        bool active = offset > 0;
        if (FanOffsetLegend is not null) FanOffsetLegend.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in _fanRows) row.OffsetPercent = offset;
        if (FanOffsetLegendText is not null)
            FanOffsetLegendText.Text = string.Format(AppServices.Loc["Controls.Fan.OffsetCurve"], offset);
        UpdateFanCurvePreview();
    }

    private async void FanOffsetToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles || FanOffsetCard.Visibility != Visibility.Visible) return;
        bool enabled = FanOffsetToggle.IsOn;
        var result = FanModeResult.Applied;
        bool ChangeOffset()
        {
            var hw = AppServices.Hardware;
            if (!TryGetDisplayedModes(out var power, out var mode) || !hw.Capabilities.HasFanOffsetControl) return false;
            bool software = _softwareRunning;
            if (enabled && (mode != FanMode.Custom || LocalOnly))
            {
                result = AppServices.ChangeFanMode(power, FanMode.Custom, mode);
                if (result is not (FanModeResult.Applied or FanModeResult.SoftwareControl)) return false;
                software = result == FanModeResult.SoftwareControl;
            }
            else if (mode != FanMode.Custom || LocalOnly) return false;
            int offset = enabled ? SettingRanges.FanOffsetPercent.Clamp(AppServices.Settings.Current.FanOffsetPercent) : 0;
            if (software)
            {
                if (!hw.UsingSoftwareCurve || !hw.CanStartSoftwareCurve(power)) return false;
            }
            else if ((!enabled || offset > 0) && !hw.SetFanOffset(offset, power)) return false;
            return AppServices.Settings.Update(s => { s.FanOffsetEnabled = enabled; s.FanOffsetPercent = offset; });
        }
        if (await ChangeAsync(ChangeOffset, failure: () => result is FanModeResult.Applied or FanModeResult.SoftwareControl
            ? AppServices.Loc["Common.Failed"] : AppServices.FanChangeMessage(result)))
            AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], AppServices.Loc[enabled ? "Osd.On" : "Osd.Off"],
                OsdGlyphs.FanOffset, disabled: !enabled);
    }

    private void FanOffsetSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (FanOffsetBox is null) return;
        FanOffsetBox.Text = $"{Math.Round(e.NewValue):0}";
        if (!_loading)
        {
            RefreshFanOffsetPreview();
            UpdateFanOffsetApplyState();
        }
    }

    private void FanOffsetBox_LostFocus(object sender, RoutedEventArgs e) => CommitFanOffsetBox();

    private void FanOffsetBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        CommitFanOffsetBox();
        e.Handled = true;
    }

    private void CommitFanOffsetBox()
    {
        if (FanOffsetBox is null) return;
        if (FanOffsetToggle?.IsOn != true)
        {
            FanOffsetBox.Text = $"{Math.Round(FanOffsetSlider.Value):0}";
            return;
        }
        if (int.TryParse(FanOffsetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            value = SettingRanges.FanOffsetPercent.Clamp(value);
            FanOffsetSlider.Value = value;
            FanOffsetBox.Text = value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            FanOffsetBox.Text = $"{Math.Round(FanOffsetSlider.Value):0}";
        }
        UpdateFanOffsetApplyState();
    }

    private async void FanOffsetApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || FanOffsetToggle?.IsOn != true) return;
        CommitFanOffsetBox();
        int percent = (int)Math.Round(FanOffsetSlider.Value);
        if (await ChangeAsync(() => TryGetDisplayedModes(out var power, out var mode) && mode == FanMode.Custom &&
            !LocalOnly && (_softwareRunning ? AppServices.Hardware.UsingSoftwareCurve && AppServices.Hardware.CanStartSoftwareCurve(power)
                : AppServices.Hardware.SetFanOffset(percent, power)) &&
            AppServices.Settings.Update(s => { s.FanOffsetEnabled = true; s.FanOffsetPercent = percent; })))
            AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], $"{percent}%", OsdGlyphs.FanOffset);
    }

    private async void TurboFanToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles) return;
        bool enabled = TurboFanToggle.IsOn;
        var hw = AppServices.Hardware;
        if (await ChangeAsync(() =>
        {
            if (enabled && hw.TryReadNoiselessMode(out var quiet) && quiet && !hw.SetNoiselessMode(false)) return false;
            return (!enabled || EnsureAutomaticFanMode()) && hw.SetTurboFan(enabled);
        })) AppServices.Osd.Show(AppServices.Loc["Fan.TurboFan"], AppServices.Loc[enabled ? "Osd.On" : "Osd.Off"],
            OsdGlyphs.FanMode, disabled: !enabled);
    }

    private async void AntiDustToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles) return;
        bool start = AntiDustToggle.IsOn;
        var hw = AppServices.Hardware;
        var feature = AppServices.Features.AntiDust;
        bool ok = await ChangeAsync(() =>
        {
            if (!start) return feature.SetState(false).Success;
            if (AppServices.FanController?.IsActive == true && !AppServices.FanController.TryDeactivate())
                return false;
            if (hw.TryReadTurboFan(out bool turbo) && turbo && !hw.SetTurboFan(false)) return false;
            return feature.SetState(true).Success;
        }, failure: () => AppServices.Loc["Fan.AntiDust.Failed"]);
        if (ok) AppServices.Osd.Show(AppServices.Loc["Fan.AntiDust"], AppServices.Loc[start ? "Osd.On" : "Osd.Off"],
            OsdGlyphs.FanMode, disabled: !start);
    }

    private void UpdateRepairCard()
    {
        FanRepairCard.Visibility = _missingCurves != 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_missingCurves == 0) return;
        var loc = AppServices.Loc;
        string slots = string.Join(loc["Common.ListSeparator"], FanLayout.Slots(_missingCurves)
            .Select(slot => loc[$"Controls.Fan.Fan{slot + 1}"]));
        FanRepairText.Text = string.Format(loc["Fan.Curve.Missing"], slots);
        FanRepairButton.Content = loc[_layout.IsSoftwareOnly ? "Fan.Curve.UseTemplate" : "Fan.Curve.ReadFirmware"];
    }

    private async void FanRepairButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _missingCurves == 0 || _powerMode is not { } power) return;
        var layout = _layout;
        int revision = _revision, missing = _missingCurves;
        var loc = AppServices.Loc;
        if (!await FluentDialog.ConfirmAsync((string)FanRepairButton.Content, FanRepairText.Text) ||
            revision != _revision || !IsLoaded) return;
        if (await ChangeAsync(() =>
        {
            var hw = AppServices.Hardware;
            if (hw.FanLayout != layout || !hw.TryGetPowerMode(out var actual) || actual != power) return false;
            var source = layout.IsSoftwareOnly ? null : hw.ReadFanCurves();
            if (hw.FanLayout != layout || !hw.TryGetPowerMode(out actual) || actual != power) return false;
            bool Repair(AppSettings s) => s.RepairFanCurves(power, layout, missing, source);
            return AppEnvironment.IsSafeMode ? Repair(AppServices.Settings.Current) : AppServices.Settings.TryCommit(Repair);
        })) FluentDialog.Info(loc["Fan.Curve.Repaired"]);
    }

    private void LoadCurvesForPowerMode(Dictionary<int, FanCurve> curves)
    {
        _fanCurves = curves;
        if (_powerMode is null || _layout.CurveMask == 0 || curves.Count == 0)
        {
            _fanCurves.Clear();
            _fanRows.Clear();
            FanSelectorCombo.ItemsSource = null;
            FanCard.Visibility = Visibility.Collapsed;
            ActiveFanToggle.IsEnabled = ActiveFanToggle.IsOn;
            return;
        }

        FanCard.Visibility = Visibility.Visible;
        ActiveFanToggle.IsEnabled = _fanMode.HasValue || ActiveFanToggle.IsOn;
        var slots = FanLayout.Slots(_layout.CurveMask).ToArray();
        if (!_fanCurves.ContainsKey(_selectedSlot)) _selectedSlot = slots[0];
        FanSelectorCombo.ItemsSource = slots.ToDictionary(slot => slot, slot => AppServices.Loc[$"Controls.Fan.Fan{slot + 1}"]);
        FanSelectorCombo.SelectedValue = _selectedSlot;
        ShowFanCurve(_selectedSlot);
        UpdateFanCurveNote();
    }

    private void UpdateFanCurveNote()
    {
        if (FanCurveNote is null) return;
        var loc = AppServices.Loc;
        FanApplyButton.Content = loc[_softwareRunning ? "Common.Apply" : LocalOnly || _layout.IsSoftwareOnly ? "Fan.Curve.SaveSoftware" : "Controls.Fan.Apply"];
        FanCurveNote.Text = _layout.IsSoftwareOnly ? loc["Fan.Curve.SoftwareOnly"]
            : IsLegacyFan ? loc["Fan.Curve.LegacyNote"] + " " + loc["Fan.Curve.LegacyActiveFloor"]
            : loc["Fan.Curve.CCNote"];
        if (FanResetButton is not null)
            ToolTipService.SetToolTip(FanResetButton, loc[IsLegacyFan ? "Fan.Curve.LegacyResetTip" : "Controls.Fan.ResetTip"]);
    }

    private void ShowFanCurve(int slot)
    {
        if (!_fanCurves.TryGetValue(slot, out var curve)) return;
        _selectedSlot = slot;
        _dragIndex = -1;
        _hoverIndex = -1;
        UpdateLiveChannelTemperature(AppServices.Telemetry?.Current);
        _fanRows.Clear();
        // The built-in template is already smooth; the Smooth button stays disabled until an edit.
        _curveSmoothed = !IsLegacyFan && curve.IsBuiltInTemplate();
        _curveDirty = false;
        _smoothHintShown = false;
        int pointCount = CurvePointCount;
        FanCurveCanvas.Height = IsLegacyFan ? 208 : Grid.GetRow(FanPointsPanel) == 1 ? 248 : 384;
        for (int i = 0; i < pointCount; i++)
        {
            var p = curve.Points.ElementAtOrDefault(i) ?? new FanCurvePoint();
            // Compatibility fallback: command 14 never carries T1/T4, so keep them read-only.
            bool readOnly = IsLegacyFan && (i == 0 || i == pointCount - 1);
            var row = new FanPointRow
            {
                Index = i + 1,
                Temperature = p.Temperature,
                Duty = p.Duty,
                OffsetPercent = CurrentFanOffsetPreview,
                IsReadOnly = readOnly,
                TemperatureLabel = AppServices.Loc["Controls.Fan.Temp"],
                DutyLabel = AppServices.Loc["Controls.Fan.Duty"],
            };
            row.Changed += (_, _) =>
            {
                if (!_applyingCurveChange)
                {
                    _curveSmoothed = false;
                    _curveDirty = true;
                    _smoothHintShown = false;
                    UpdateFanCurveEditingState();
                }
                UpdateFanCurvePreview();
            };
            _fanRows.Add(row);
        }
        FanCurveSmoothHint.Visibility = Visibility.Collapsed;
        UpdateFanCurveEditingState();
        RefreshFanOffsetPreview();
    }

    private FanCurve BuildCurveFromRows()
    {
        var curve = new FanCurve(_fanRows.Select(row => new FanCurvePoint
        {
            Temperature = SettingRanges.FanCurveTemperature.Clamp(row.Temperature),
            Duty = SettingRanges.FanCurveDuty.Clamp(row.Duty),
        }).ToList());
        return IsLegacyFan ? curve : curve.Normalized();
    }

    private void FanChartLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool stack = e.NewSize.Width < 550;
        FanChartGap.Width = new GridLength(stack ? 0 : 14);
        FanEditorColumn.Width = new GridLength(stack ? 0 : 284);
        Grid.SetRow(FanPointsPanel, stack ? 1 : 0);
        Grid.SetColumn(FanPointsPanel, stack ? 0 : 2);
        FanPointsPanel.Margin = new Thickness(0, stack ? 8 : 0, 0, 0);
        FanCurveCanvas.Height = IsLegacyFan ? 208 : stack ? 248 : 384;
    }

    private void FanCurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFanCurvePreview();

    private void UpdateFanCurvePreview()
    {
        if (_drawingPreview || FanCurveCanvas is null) return;
        double width = FanCurveCanvas.ActualWidth;
        double height = FanCurveCanvas.ActualHeight;
        if (width < 80 || height < 80) return;
        _drawingPreview = true;
        try
        {
            FanCurveCanvas.Children.Clear();
            if (_fanRows.Count != CurvePointCount) return;
            var curve = BuildCurveFromRows();
            bool legacy = IsLegacyFan;
            var points = curve.Points
                .Where(p => !legacy || p.Temperature > 0)
                .OrderBy(p => p.Temperature)
                .ToList();
            if (points.Count == 0) return;
            double EvaluateAt(double temperature) => legacy
                ? curve.EvaluateLegacyLinear(temperature)
                : curve.Evaluate(temperature);
            double minTemp = Math.Min(30, points.Min(p => p.Temperature));
            double maxTemp = Math.Max(100, points.Max(p => p.Temperature));
            if (maxTemp - minTemp < 10) maxTemp = minTemp + 10;

            const double left = 54, top = 18, right = 24, bottom = 34;
            double plotW = width - left - right;
            double plotH = height - top - bottom;
            if (plotW <= 10 || plotH <= 10) return;
            _plotLeft = left;
            _plotTop = top;
            _plotW = plotW;
            _plotH = plotH;
            _plotMinTemp = minTemp;
            _plotMaxTemp = maxTemp;

            var accent = ThemeResources.AccentFillColor(FanCurveCanvas);
            var labelBrush = ThemeResources.Brush(FanCurveCanvas, "TextFillColorSecondaryBrush",
                ThemeResources.IsDark(FanCurveCanvas) ? Color.FromArgb(204, 255, 255, 255) : Color.FromArgb(204, 0, 0, 0));
            var surfaceBrush = ThemeResources.Brush(FanCurveCanvas, "CardBackgroundFillColorDefaultBrush",
                ThemeResources.IsDark(FanCurveCanvas) ? Color.FromArgb(255, 0x2B, 0x2B, 0x2B) : Color.FromArgb(255, 255, 255, 255));
            var gridBrush = ThemeResources.Brush(FanCurveCanvas, "ControlStrokeColorDefaultBrush",
                ThemeResources.IsDark(FanCurveCanvas) ? Color.FromArgb(255, 0x45, 0x45, 0x45) : Color.FromArgb(255, 0xEA, 0xEA, 0xEA));
            var verticalGridBrush = gridBrush;
            var axisBrush = ThemeResources.Brush(FanCurveCanvas, "ControlStrongFillColorDefaultBrush",
                ThemeResources.IsDark(FanCurveCanvas) ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x8A, 0x8A, 0x8A));
            var accentLine = new SolidColorBrush(accent);
            var fillBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
            };
            fillBrush.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(86, accent.R, accent.G, accent.B) });
            fillBrush.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(8, accent.R, accent.G, accent.B) });

            double X(double t) => left + (t - minTemp) / (maxTemp - minTemp) * plotW;
            double Y(double d) => top + (1.0 - SettingRanges.FanCurveDuty.Clamp(d) / 100.0) * plotH;

            foreach (int pct in new[] { 0, 25, 50, 75, 100 })
            {
                double y = Y(pct);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = left,
                    Y1 = y,
                    X2 = left + plotW,
                    Y2 = y,
                    Stroke = gridBrush,
                    StrokeThickness = 1,
                });
                AddCanvasText($"{pct}%", 6, y - 8, labelBrush, 12);
            }
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = left,
                Y1 = top + plotH,
                X2 = left + plotW,
                Y2 = top + plotH,
                Stroke = axisBrush,
                StrokeThickness = 1,
            });

            // Keep every tick but reserve measured label bounds; don't add synthetic
            // end labels on top of the first and last points on a narrow plot.
            double lastLabelRight = double.NegativeInfinity;
            foreach (var p in points)
            {
                double x = X(p.Temperature);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = top,
                    X2 = x,
                    Y2 = top + plotH,
                    Stroke = verticalGridBrush,
                    StrokeThickness = 1,
                });
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = top + plotH,
                    X2 = x,
                    Y2 = top + plotH + 4,
                    Stroke = axisBrush,
                    StrokeThickness = 1,
                });
                var label = new TextBlock { Text = $"{p.Temperature}°C", Foreground = labelBrush, FontSize = 11 };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double labelWidth = label.DesiredSize.Width;
                double start = Math.Clamp(x - labelWidth / 2, 0, Math.Max(0, width - labelWidth));
                if (start < lastLabelRight + 6) continue;
                Canvas.SetLeft(label, start);
                Canvas.SetTop(label, top + plotH + 9);
                FanCurveCanvas.Children.Add(label);
                lastLabelRight = start + labelWidth;
            }

            const int samples = 180;
            var areaGeometry = new PathGeometry();
            var areaFigure = new PathFigure
            {
                StartPoint = new Point(X(minTemp), Y(EvaluateAt(minTemp))),
                IsClosed = true,
                IsFilled = true,
            };
            var areaSegment = new PolyLineSegment();
            for (int i = 1; i <= samples; i++)
            {
                double t = minTemp + (maxTemp - minTemp) * i / samples;
                areaSegment.Points.Add(new Point(X(t), Y(EvaluateAt(t))));
            }
            areaSegment.Points.Add(new Point(X(maxTemp), top + plotH));
            areaSegment.Points.Add(new Point(X(minTemp), top + plotH));
            areaFigure.Segments.Add(areaSegment);
            areaGeometry.Figures.Add(areaFigure);
            FanCurveCanvas.Children.Add(new Path
            {
                Data = areaGeometry,
                Fill = fillBrush,
                Stretch = Stretch.None,
                Width = width,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            });

            var linePoints = new PointCollection();
            for (int i = 0; i <= samples; i++)
            {
                double t = minTemp + (maxTemp - minTemp) * i / samples;
                linePoints.Add(new Point(X(t), Y(EvaluateAt(t))));
            }
            FanCurveCanvas.Children.Add(new Polyline
            {
                Points = linePoints,
                Stroke = accentLine,
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.None,
                Width = width,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            });

            int offset = CurrentFanOffsetPreview;
            if (offset > 0)
            {
                var offsetBrush = ThemeResources.Brush(FanCurveCanvas, "SystemFillColorCautionBrush",
                    Color.FromArgb(255, 0xCA, 0x50, 0x10));
                var offsetPoints = new PointCollection();
                for (int i = 0; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    offsetPoints.Add(new Point(X(t), Y(SettingRanges.FanCurveDuty.Clamp(EvaluateAt(t) + offset))));
                }
                FanCurveCanvas.Children.Add(new Polyline
                {
                    Points = offsetPoints,
                    Stroke = offsetBrush,
                    StrokeThickness = 2.5,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stretch = Stretch.None,
                    Width = width,
                    Height = height,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                });
            }

            if (_liveChannelTempC is double liveTemp && liveTemp >= minTemp && liveTemp <= maxTemp)
            {
                double liveX = X(liveTemp);
                var liveBrush = ThemeResources.Brush(FanCurveCanvas, "SystemFillColorCautionBrush",
                    Color.FromArgb(255, 0xCA, 0x50, 0x10));
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = liveX,
                    Y1 = top,
                    X2 = liveX,
                    Y2 = top + plotH,
                    Stroke = liveBrush,
                    StrokeThickness = 1.5,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    Opacity = 0.85,
                });
            }

            bool canDrag = IsCurveEditable;
            for (int i = 0; i < _fanRows.Count; i++)
            {
                var row = _fanRows[i];
                if (legacy && row.Temperature <= 0) continue;
                int temp = SettingRanges.FanCurveTemperature.Clamp(row.Temperature);
                int duty = SettingRanges.FanCurveDuty.Clamp(row.Duty);
                double cx = X(temp);
                double cy = Y(duty);
                bool activeNode = canDrag && !row.IsReadOnly && (i == _dragIndex || i == _hoverIndex);
                if (activeNode)
                {
                    var halo = new Ellipse
                    {
                        Width = 20,
                        Height = 20,
                        Fill = new SolidColorBrush(Color.FromArgb(56, accent.R, accent.G, accent.B)),
                    };
                    Canvas.SetLeft(halo, cx - 10);
                    Canvas.SetTop(halo, cy - 10);
                    FanCurveCanvas.Children.Add(halo);
                }
                string tip = offset > 0
                    ? $"{temp}°C · {duty}% → {SettingRanges.FanCurveDuty.Clamp(duty + offset)}%"
                    : $"{temp}°C · {duty}%";
                double size = activeNode ? 13 : 10;
                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = activeNode ? surfaceBrush : accentLine,
                    Stroke = activeNode ? accentLine : surfaceBrush,
                    StrokeThickness = activeNode ? 3 : 2,
                };
                ToolTipService.SetToolTip(dot, tip);
                Canvas.SetLeft(dot, cx - size / 2);
                Canvas.SetTop(dot, cy - size / 2);
                FanCurveCanvas.Children.Add(dot);

                if (activeNode)
                {
                    var pillText = new TextBlock
                    {
                        Text = $"{temp}°C / {duty}%",
                        FontSize = 11,
                        Foreground = ThemeResources.PrimaryText(FanCurveCanvas),
                    };
                    var pill = new Border
                    {
                        Background = surfaceBrush,
                        BorderBrush = accentLine,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 2, 6, 2),
                        Child = pillText,
                    };
                    pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double px = Math.Clamp(cx - pill.DesiredSize.Width / 2, left, Math.Max(left, left + plotW - pill.DesiredSize.Width));
                    double py = cy - pill.DesiredSize.Height - 12;
                    if (py < 2) py = cy + 12;
                    Canvas.SetLeft(pill, px);
                    Canvas.SetTop(pill, py);
                    FanCurveCanvas.Children.Add(pill);
                }
            }
        }
        finally { _drawingPreview = false; }
    }

    private bool IsCurveEditable =>
        !_loading && _fanMode == FanMode.Custom && _powerMode.HasValue && _fanCurves.ContainsKey(_selectedSlot) &&
        (!LocalOnly || AppServices.FanController?.IsActive != true);

    private int HitTestCurvePoint(Point pos)
    {
        if (_plotW <= 10 || _plotH <= 10 || _fanRows.Count != CurvePointCount) return -1;
        bool legacy = IsLegacyFan;
        int best = -1;
        double bestDistSq = 18 * 18;
        for (int i = 0; i < _fanRows.Count; i++)
        {
            var row = _fanRows[i];
            if (row.IsReadOnly || (legacy && row.Temperature <= 0)) continue;
            double cx = _plotLeft + (SettingRanges.FanCurveTemperature.Clamp(row.Temperature) - _plotMinTemp) / (_plotMaxTemp - _plotMinTemp) * _plotW;
            double cy = _plotTop + (1.0 - SettingRanges.FanCurveDuty.Clamp(row.Duty) / 100.0) * _plotH;
            double dx = pos.X - cx;
            double dy = pos.Y - cy;
            double distSq = dx * dx + dy * dy;
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                best = i;
            }
        }
        return best;
    }

    private void ApplyDraggedPoint(int index, Point pos)
    {
        if (index < 0 || index >= _fanRows.Count || _plotW <= 10 || _plotH <= 10) return;
        var row = _fanRows[index];
        if (row.IsReadOnly) return;

        int rawTemp = (int)Math.Round(_plotMinTemp + (pos.X - _plotLeft) / _plotW * (_plotMaxTemp - _plotMinTemp));
        int rawDuty = (int)Math.Round((1.0 - (pos.Y - _plotTop) / _plotH) * 100.0);

        int minTemp = SettingRanges.FanCurveTemperature.Min;
        int maxTemp = SettingRanges.FanCurveTemperature.Max;
        int minDuty = IsLegacyFan ? 0 : FanCurve.MinDutyPercent;
        int maxDuty = SettingRanges.FanCurveDuty.Max;

        if (index > 0)
        {
            var prev = _fanRows[index - 1];
            if (!IsLegacyFan || prev.Temperature > 0)
                minTemp = Math.Max(minTemp, prev.Temperature + 1);
            minDuty = Math.Max(minDuty, prev.Duty);
        }
        if (index < _fanRows.Count - 1)
        {
            var next = _fanRows[index + 1];
            if (!IsLegacyFan || next.Temperature > 0)
                maxTemp = Math.Min(maxTemp, next.Temperature - 1);
            if (!IsLegacyFan || !next.IsReadOnly)
                maxDuty = Math.Min(maxDuty, next.Duty);
        }

        int clampedTemp = minTemp <= maxTemp ? Math.Clamp(rawTemp, minTemp, maxTemp) : row.Temperature;
        int clampedDuty = minDuty <= maxDuty ? Math.Clamp(rawDuty, minDuty, maxDuty) : row.Duty;
        if (row.Temperature == clampedTemp && row.Duty == clampedDuty) return;
        row.Temperature = clampedTemp;
        row.Duty = clampedDuty;
    }

    private void FanCurveCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsCurveEditable) return;
        var pos = e.GetCurrentPoint(FanCurveCanvas).Position;
        int hit = HitTestCurvePoint(pos);
        if (hit < 0) return;
        _dragIndex = hit;
        _hoverIndex = hit;
        FanCurveCanvas.CapturePointer(e.Pointer);
        ApplyDraggedPoint(hit, pos);
        UpdateFanCurvePreview();
        e.Handled = true;
    }

    private void FanCurveCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!IsCurveEditable)
        {
            if (_hoverIndex >= 0 || _dragIndex >= 0) { _hoverIndex = _dragIndex = -1; UpdateFanCurvePreview(); }
            return;
        }
        var pos = e.GetCurrentPoint(FanCurveCanvas).Position;
        if (_dragIndex >= 0)
        {
            ApplyDraggedPoint(_dragIndex, pos);
            UpdateFanCurvePreview();
            e.Handled = true;
            return;
        }
        int hit = HitTestCurvePoint(pos);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            UpdateFanCurvePreview();
        }
    }

    private void FanCurveCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        FanCurveCanvas.ReleasePointerCapture(e.Pointer);
        UpdateFanCurvePreview();
        e.Handled = true;
    }

    private void FanCurveCanvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        UpdateFanCurvePreview();
    }

    private void FanCurveCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_dragIndex >= 0 || _hoverIndex < 0) return;
        _hoverIndex = -1;
        UpdateFanCurvePreview();
    }

    private void AddCanvasText(string text, double x, double y, Brush brush, double fontSize)
    {
        var block = new TextBlock { Text = text, Foreground = brush, FontSize = fontSize };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        FanCurveCanvas.Children.Add(block);
    }

    private async void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        FanModePlaceholder.Visibility = Visibility.Collapsed;
        await SelectFanModeAsync(option.Mode);
    }

    private async Task SelectFanModeAsync(FanMode selected, bool enableActive = false)
    {
        if (_powerMode is not { } power || _fanMode is not { } previous) { ReloadAll(); return; }
        var result = FanModeResult.Rejected;
        bool ok = await ChangeAsync(() =>
        {
            result = AppServices.ChangeFanMode(power, selected, previous, enableActive);
            return result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.SoftwareControl or FanModeResult.Unconfirmed;
        }, failure: () => AppServices.FanChangeMessage(result));
        if (ok && result is (FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.SoftwareControl))
            AppServices.Osd.Show(AppServices.Loc["Controls.FanMode"], AppServices.Loc[$"FanMode.{selected}"], OsdGlyphs.FanMode);
    }

    /// <summary>
    /// Keeps the reason hints visible without blocking the controls. Enabling Noiseless or
    /// Turbo fan or changing the fan mode automatically turns off conflicting overlays first.
    /// </summary>
    private void UpdateFanControlInterlocks(FanMode? mode)
    {
        if (NoiselessToggle is null || TurboFanToggle is null || NoiselessWarning is null || TurboFanWarning is null) return;
        var loc = AppServices.Loc;
        bool auto = mode == FanMode.Auto;
        bool noiselessOn = NoiselessToggle.IsOn;
        bool turboOn = TurboFanToggle.IsOn;

        string? noiselessTip = turboOn ? loc["Fan.Noiseless.TurboOn"]
            : !auto ? loc["Fan.Mode.EnablingSwitchesAuto"]
            : null;
        NoiselessToggle.IsEnabled = true;
        ToolTipService.SetToolTip(NoiselessToggle, noiselessTip);
        NoiselessWarning.Visibility = noiselessTip is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(NoiselessWarning, noiselessTip);
        NoiselessHeader.Notice = noiselessTip;

        string? turboTip = noiselessOn ? loc["Fan.TurboFan.NoiselessOn"]
            : !auto ? loc["Fan.Mode.EnablingSwitchesAuto"]
            : null;
        TurboFanToggle.IsEnabled = true;
        ToolTipService.SetToolTip(TurboFanToggle, turboTip);
        TurboFanWarning.Visibility = turboTip is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(TurboFanWarning, turboTip);
        TurboFanHeader.Notice = turboTip;

        bool inactive = mode == FanMode.Custom && _layout.CanSchedule && !ActiveFanToggle.IsOn &&
            AppServices.Settings.Current.ActiveFanControl && (!AppEnvironment.IsSafeMode || LocalOnly);
        FanModeHeader.Subtitle = loc[_handedBack ? "Fan.Mode.HandedBack" : _softwareRunning ? "Fan.Mode.SoftwareRunning"
            : AppServices.Hardware.Capabilities.HasLegacyClevoEc ? "Fan.Mode.DescLegacy" : "Fan.Mode.Desc"];
        FanModeHeader.Notice = AppServices.FanSelectionNotice(_powerMode, mode, _savedOnly, turboOn || noiselessOn, _handedBack);
        ActiveFanHeader.Notice = inactive ? loc["Fan.Mode.Inactive"] : null;
        string? tip = mode == FanMode.Custom ? null : loc["Fan.Mode.EnablingSwitchesCustom"];
        ToolTipService.SetToolTip(ActiveFanToggle, tip);
        ToolTipService.SetToolTip(FanOffsetToggle, tip);
    }

    private bool EnsureAutomaticFanMode()
    {
        if (!TryGetDisplayedModes(out var power, out var mode)) return false;
        var hw = AppServices.Hardware;
        if (mode == FanMode.Auto && !hw.FanAutoRestorePending && !hw.HasManualFanOverride &&
            hw.TryGetFanMode(out var current, out bool savedOnly, out bool handedBack) && current == FanMode.Auto &&
            (!savedOnly || handedBack)) return true;
        if (AppServices.FanController is { IsActive: true } controller && !controller.TryDeactivate()) return false;
        if (hw.ChangeFanMode(power, FanMode.Auto) is not (FanModeResult.Applied or FanModeResult.HandedBack)) return false;
        AppServices.ClearPendingCustom();
        return true;
    }

    private async void NoiselessToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles) return;
        bool enabled = NoiselessToggle.IsOn;
        var hw = AppServices.Hardware;
        if (await ChangeAsync(() =>
        {
            if (enabled && hw.TryReadTurboFan(out var turbo) && turbo && !hw.SetTurboFan(false)) return false;
            return (!enabled || EnsureAutomaticFanMode()) && hw.SetNoiselessMode(enabled);
        })) AppServices.Osd.Show(AppServices.Loc["Fan.Noiseless"], AppServices.Loc[enabled ? "Osd.On" : "Osd.Off"],
            OsdGlyphs.FanMode, disabled: !enabled);
    }

    private void FanSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && FanSelectorCombo.SelectedItem is KeyValuePair<int, string> selected) ShowFanCurve(selected.Key);
    }

    private async void FanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _fanRows.Count != CurvePointCount) return;
        var edits = new Dictionary<int, FanCurve> { [_selectedSlot] = BuildCurveFromRows() };
        await ChangeAsync(() => TryApplyCurveEdits(edits));
    }

    // Apply commits the editor draft to hardware; import only loads the draft for review.
    // Never publish a draft, a missing physical channel, or endpoints taken from a file
    // instead of the live EC response.
    private bool TryApplyCurveEdits(IReadOnlyDictionary<int, FanCurve> edits)
    {
        var hw = AppServices.Hardware;
        if (!TryGetDisplayedModes(out var power, out var mode) || mode != FanMode.Custom ||
            !AppServices.TryGetFanCurvesForMode(power, out var current))
        {
            return false;
        }

        var requested = new Dictionary<int, FanCurve>();
        foreach (int slot in FanLayout.Slots(_layout.CurveMask))
        {
            if (!edits.TryGetValue(slot, out var draft)) continue;
            var curve = IsLegacyFan ? draft.WithLegacyEndpoints(current[slot]) : draft.Normalized();
            if (curve is null)
            {
                return false;
            }
            requested.Add(slot, curve);
        }
        if (requested.Count == 0)
        {
            return false;
        }

        if (LocalOnly)
        {
            // Never promote a cache-only edit to a hardware write during an asynchronous refresh.
            if (!TryGetDisplayedModes(out var actual, out var selected) || actual != power || selected != FanMode.Custom ||
                hw.FanAutoRestorePending || AppServices.FanController?.IsActive == true) return false;
            if (!AppServices.Settings.Update(s =>
            {
                if (IsLegacyFan) s.SetLegacyFanCurves(requested);
                else s.SetFanCurves(power, requested);
            })) return false;
            AppServices.MarkCustomPending(power);
            return true;
        }
        bool software = _softwareRunning;
        if (software && (!hw.UsingSoftwareCurve || !hw.CanStartSoftwareCurve(power))) return false;
        var applied = requested;
        if (!software && !_layout.IsSoftwareOnly && (!hw.TryWriteFanCurves(requested, out applied, power) ||
            applied.Count != requested.Count))
        {
            return false;
        }
        foreach (var (slot, curve) in applied) current[slot] = curve;
        bool active = !AppEnvironment.IsSafeMode && _layout.CanSchedule && AppServices.Settings.Current.ActiveFanControl;
        if (software && !active) return false;
        if (active && AppServices.FanController?.TryActivate(current, power, software) != true)
        {
            return false;
        }
        if (!AppServices.Settings.Update(s =>
        {
            if (IsLegacyFan) s.SetLegacyFanCurves(applied);
            else s.SetFanCurves(power, applied);
        }))
        {
            if (active && AppServices.FanController?.TryDeactivate() == false)
                AppEnvironment.Log("Fan control release failed after curve save failed");
            return false;
        }
        return true;
    }

    /// <summary>Load only the editable template values; the legacy endpoints come from the EC.</summary>
    private async void FanResetButton_Click(object sender, RoutedEventArgs e)
    {
        FanCurve? defaults = null;
        int slot = _selectedSlot;
        if (!await ChangeAsync(() =>
        {
            if (!TryGetDisplayedModes(out _, out var mode) || mode != FanMode.Custom) return false;
            if (!IsLegacyFan) defaults = new FanCurve();
            else if (AppServices.Hardware.ReadFanCurves()?.TryGetValue(slot, out var live) == true)
                defaults = new FanCurve(FanCurve.CreateLegacyDefaultPoints()).WithLegacyEndpoints(live);
            return defaults is not null;
        }, refresh: false) || defaults is null) return;
        _applyingCurveChange = true;
        try
        {
            for (int i = 0; i < _fanRows.Count && i < defaults.Points.Count; i++)
            {
                _fanRows[i].Temperature = defaults.Points[i].Temperature;
                _fanRows[i].Duty = defaults.Points[i].Duty;
            }
        }
        finally { _applyingCurveChange = false; }
        // The built-in template is the final smooth curve; smoothing it again would flatten it.
        _curveSmoothed = !IsLegacyFan;
        _curveDirty = true;
        _smoothHintShown = false;
        UpdateFanCurveEditingState();
        UpdateFanCurvePreview();
    }

    private void FanSmoothButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsLegacyFan || _fanMode != FanMode.Custom || _curveSmoothed) return;
        var curve = BuildCurveFromRows();
        curve.SmoothDuties();
        _applyingCurveChange = true;
        try
        {
            for (int i = 0; i < _fanRows.Count && i < curve.Points.Count; i++)
                _fanRows[i].Duty = curve.Points[i].Duty;
        }
        finally { _applyingCurveChange = false; }
        _curveSmoothed = true;
        _curveDirty = true;
        _smoothHintShown = true;
        UpdateFanCurveEditingState();
        UpdateFanCurvePreview();
    }

    private async void FanExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = IsLegacyFan ? "coc-fan-curves-legacy" : $"coc-fan-curves-{_powerMode}",
                DefaultFileExtension = ".json",
            };
            picker.FileTypeChoices.Add(AppServices.Loc["Common.JsonFileType"], new List<string> { ".json" });
            if (WindowHelper.FindWindow(this) is not { } window)
            {
                if (IsLoaded) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
                return;
            }
            InitializeWithWindow.Initialize(picker, WindowHelper.GetHwnd(window));
            int revision = _revision;
            var file = await picker.PickSaveFileAsync();
            if (file is null || revision != _revision || !IsLoaded) return;
            if (_powerMode is not { } power) { WarnFanFailure(); return; }
            string path = file.Path;
            var layout = _layout;
            var snapshot = CaptureCurveDrafts();
            if (await ChangeAsync(() => ExportCurves(path, layout, power, snapshot), refresh: false))
                FluentDialog.Info(AppServices.Loc["Fan.Curve.Exported"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan curve export failed", ex);
            if (IsLoaded) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
    }

    private Dictionary<int, FanCurve> CaptureCurveDrafts()
    {
        var snapshot = new Dictionary<int, FanCurve>();
        foreach (int slot in FanLayout.Slots(_layout.CurveMask))
        {
            if (!_fanCurves.TryGetValue(slot, out var curve)) continue;
            if (slot == _selectedSlot && _fanRows.Count == CurvePointCount) curve = BuildCurveFromRows();
            snapshot[slot] = new FanCurve(curve.Points
                .Select(p => new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty }).ToList());
        }
        return snapshot;
    }

    private static bool ExportCurves(string path, FanLayout layout, PowerMode power, IReadOnlyDictionary<int, FanCurve> snapshot)
    {
        var fans = new Dictionary<string, object?>();
        foreach (int slot in FanLayout.Slots(layout.CurveMask))
        {
            if (!snapshot.TryGetValue(slot, out var draft)) continue;
            var curve = layout.IsLegacy ? draft : draft.Normalized() ?? draft;
            fans[slot.ToString(CultureInfo.InvariantCulture)] = curve.Points
                .Select(p => new { temperature = p.Temperature, duty = p.Duty }).ToList();
        }
        if (fans.Count == 0) return false;
        var payload = new
        {
            schema = FanCurveFileSchema,
            powerMode = layout.IsLegacy ? "Global" : power.ToString(),
            pointCount = layout.IsLegacy ? FanCurve.LegacyPointCount : FanCurve.PointCount,
            fans,
        };
        AppFile.WriteAllTextAtomic(path, JsonSerializer.Serialize(payload, AppJson.Options));
        return true;
    }

    private async void FanImportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".json");
            if (WindowHelper.FindWindow(this) is not { } window)
            {
                if (IsLoaded) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
                return;
            }
            InitializeWithWindow.Initialize(picker, WindowHelper.GetHwnd(window));
            int revision = _revision;
            var file = await picker.PickSingleFileAsync();
            if (file is null || revision != _revision || !IsLoaded) return;
            string path = file.Path;
            int count = CurvePointCount;
            bool legacy = IsLegacyFan;
            FanImportButton.IsEnabled = false;
            var imported = await Task.Run(() =>
            {
                if (AppFile.TryReadText(path, out string json, AppFile.MaxImportBytes, checkReparse: false) != FileReadStatus.Ok)
                    return null;
                if (TryParseFanCurvesFile(json, count, legacy, out var curves, out var error))
                    return curves;
                AppEnvironment.Log("Fan curve import rejected: " + error);
                return null;
            });
            if (revision != _revision || !IsLoaded) return;
            if (imported is null) { FluentDialog.Warn(AppServices.Loc["Fan.Curve.ImportInvalid"]); return; }
            if (!LoadImportedCurves(imported)) { FluentDialog.Warn(AppServices.Loc["Fan.Curve.ImportInvalid"]); return; }
            FluentDialog.Info(AppServices.Loc["Fan.Curve.Imported"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan curve import failed", ex);
            if (IsLoaded) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        finally { if (IsLoaded) UpdateFanCurveEditingState(); }
    }

    private bool LoadImportedCurves(IReadOnlyDictionary<int, FanCurve> imported)
    {
        if (!TryGetDisplayedModes(out var power, out var mode) || mode != FanMode.Custom ||
            !AppServices.TryGetFanCurvesForMode(power, out var current)) return false;
        var accepted = new Dictionary<int, FanCurve>();
        foreach (int slot in FanLayout.Slots(_layout.CurveMask))
        {
            if (!imported.TryGetValue(slot, out var draft) || !current.TryGetValue(slot, out var live)) continue;
            var curve = IsLegacyFan ? draft.WithLegacyEndpoints(live) : draft.Normalized();
            if (curve is not null) accepted[slot] = curve;
        }
        if (accepted.Count == 0) return false;
        foreach (var (slot, curve) in accepted) _fanCurves[slot] = curve;
        _selectedSlot = accepted.Keys.First();
        FanSelectorCombo.SelectedValue = _selectedSlot;
        ShowFanCurve(_selectedSlot);
        _curveDirty = true;
        _smoothHintShown = false;
        UpdateFanCurveEditingState();
        UpdateFanCurvePreview();
        return true;
    }

    private static bool TryParseFanCurvesFile(string json, int expectedPointCount, bool legacy,
        out Dictionary<int, FanCurve> curves, out string error)
    {
        curves = new Dictionary<int, FanCurve>();
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "root is not an object"; return false; }
            if (root.TryGetProperty("schema", out var schema) &&
                (schema.ValueKind != JsonValueKind.String || !string.Equals(schema.GetString(), FanCurveFileSchema, StringComparison.Ordinal)))
            {
                error = "unknown schema";
                return false;
            }
            if (!root.TryGetProperty("fans", out var fans) || fans.ValueKind != JsonValueKind.Object)
            {
                error = "missing fans object";
                return false;
            }
            int maxFanIndex = legacy ? 2 : 3;
            int minDuty = legacy ? 0 : FanCurve.MinDutyPercent;
            foreach (var fan in fans.EnumerateObject())
            {
                if (!int.TryParse(fan.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ||
                    index < 0 || index > maxFanIndex)
                {
                    error = "invalid fan index " + fan.Name;
                    return false;
                }
                if (fan.Value.ValueKind != JsonValueKind.Array) { error = "fan curve is not an array"; return false; }
                var points = new List<FanCurvePoint>();
                foreach (var item in fan.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !TryGetJsonInt(item, "temperature", out int temperature) ||
                        !TryGetJsonInt(item, "duty", out int duty))
                    {
                        error = "invalid point";
                        return false;
                    }
                    if (!SettingRanges.FanCurveTemperature.Contains(temperature) ||
                        !SettingRanges.FanCurveDuty.Contains(duty) || duty < minDuty)
                    {
                        error = "point out of range";
                        return false;
                    }
                    points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
                }
                if (points.Count != expectedPointCount)
                {
                    error = $"curve must contain {expectedPointCount} points";
                    return false;
                }
                if (legacy)
                {
                    // File endpoints may belong to another machine. Only the live EC bounds matter.
                    if (points[1].Temperature <= 0 || points[2].Temperature <= points[1].Temperature)
                    {
                        error = "legacy temperatures must rise across the middle points";
                        return false;
                    }
                    if (points[2].Duty < points[1].Duty)
                    {
                        error = "duty values must be non-decreasing";
                        return false;
                    }
                }
                else
                {
                    for (int i = 1; i < points.Count; i++)
                        if (points[i].Temperature <= points[i - 1].Temperature)
                        {
                            error = "temperatures must be strictly increasing";
                            return false;
                        }
                    for (int i = 1; i < points.Count; i++)
                        if (points[i].Duty < points[i - 1].Duty)
                        {
                            error = "duty values must be non-decreasing";
                            return false;
                        }
                }
                curves[index] = new FanCurve(points);
            }
            if (curves.Count == 0) { error = "no fan curves found"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetJsonInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        foreach (var property in obj.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out value);
        return false;
    }

    private async void ActiveFanToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles) return;
        bool enabled = ActiveFanToggle.IsOn;
        if (enabled)
        {
            await SelectFanModeAsync(FanMode.Custom, enableActive: true);
            return;
        }
        await ChangeAsync(() => (AppEnvironment.IsSafeMode || AppServices.FanController.TryDeactivate()) &&
            AppServices.Settings.Update(s => s.ActiveFanControl = false));
    }

    private async void CrossFanToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingToggles) return;
        bool enabled = CrossFanToggle.IsOn;
        await ChangeAsync(() =>
        {
            if (!AppServices.Settings.Update(s => s.CrossFanAssist = enabled)) return false;
            if (!AppEnvironment.IsSafeMode && AppServices.FanController?.IsActive == true &&
                _powerMode is { } power && AppServices.TryGetFanCurvesForMode(power, out var curves))
            {
                return AppServices.FanController.TryActivate(curves, power, _softwareRunning);
            }
            return true;
        });
    }

    public void RefreshFanSelection()
    {
        // Do not discard an uncommitted curve when Windows returns from sleep.
        if (!_loading && !_curveDirty) ReloadAll();
    }

    /// <summary>Refreshes the page when the power mode changed from F3, tray or the dashboard.</summary>
    public void OnPowerModeChangedExternally()
    {
        if (!UiThread.HasAccess) { UiThread.Post(OnPowerModeChangedExternally); return; }
        if (!_initialized) return;
        ReloadAll();
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.CoolingUnsupported"];
        FanOffsetHeader.Title = loc["Fan.Offset"];
        FanOffsetHeader.Subtitle = loc["Fan.Offset.Desc"];
        FanOffsetApplyButton.Content = loc["Common.Apply"];
        TurboFanHeader.Title = loc["Fan.TurboFan"];
        TurboFanHeader.Subtitle = loc["Fan.TurboFan.Desc"];
        AntiDustHeader.Title = loc["Fan.AntiDust"];
        AntiDustHeader.Subtitle = loc["Fan.AntiDust.Hint"];
        FanModeHeader.Title = loc["Controls.FanMode"];
        FanModeHeader.Subtitle = loc["Fan.Mode.Desc"];
        NoiselessHeader.Title = loc["Fan.Noiseless"];
        NoiselessHeader.Subtitle = loc["Fan.Noiseless.Hint"];
        ActiveFanHeader.Title = loc["Controls.Fan.Active"];
        ActiveFanHeader.Subtitle = loc["Controls.Fan.ActiveNote"];
        CrossFanHeader.Title = loc["Fan.CrossAssist"];
        CrossFanHeader.Subtitle = loc["Fan.CrossAssist.Desc"];
        FanCurveTitle.Text = loc["Controls.Fan.Curve"];
        UpdateRepairCard();
        FanCurveHint.Text = loc["Fan.Curve.CustomOnly"];
        FanCurveSmoothHint.Text = loc["Fan.Curve.Smoothed"];
        AutomationProperties.SetName(FanSelectorCombo, loc["Controls.Fan.Fan"]);
        AutomationProperties.SetName(FanModeCombo, loc["Controls.FanMode"]);
        AutomationProperties.SetName(FanOffsetToggle, loc["Fan.Offset"]);
        AutomationProperties.SetName(FanOffsetSlider, loc["Fan.Offset"]);
        AutomationProperties.SetName(FanOffsetBox, $"{loc["Fan.Offset"]} (%)");
        AutomationProperties.SetName(ActiveFanToggle, loc["Controls.Fan.Active"]);
        AutomationProperties.SetName(CrossFanToggle, loc["Fan.CrossAssist"]);
        AutomationProperties.SetName(NoiselessToggle, loc["Fan.Noiseless"]);
        AutomationProperties.SetName(TurboFanToggle, loc["Fan.TurboFan"]);
        AutomationProperties.SetName(AntiDustToggle, loc["Fan.AntiDust"]);
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];
        FanActualHeader.Text = loc["Controls.Fan.Actual"];
        FanBaseLegendText.Text = loc["Controls.Fan.BaseCurve"];
        FanOffsetLegendText.Text = string.Format(loc["Controls.Fan.OffsetCurve"], Math.Max(0, CurrentFanOffsetPreview));
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        UpdateFanCurveNote();
        FanSmoothButton.Content = loc["Controls.Fan.Smooth"];
        FanImportButton.Content = loc["Fan.Curve.Import"];
        ToolTipService.SetToolTip(FanImportButton, loc["Fan.Curve.ImportTip"]);
        FanExportButton.Content = loc["Fan.Curve.Export"];
        ToolTipService.SetToolTip(FanExportButton, loc["Fan.Curve.ExportTip"]);
        FanTrendTitle.Text = loc["Trend.TitleFan"];
        FanTrendToggleLabel.Text = loc["Trend.Show"];
        FanTrendHint.Text = loc["Trend.DragHint"];
        FanTrendResetButton.Content = loc["Trend.ResetZoom"];
        FanTrendResetButton.IsEnabled = FanTrendChart.IsZoomed;
        TrendUi.ApplyLanguage(FanTrendRangeCombo, loc);
        _fanTrendRangeInitializing = true;
        TrendUi.SelectRange(FanTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _fanTrendRangeInitializing = false;
        ConfigureFanTrendChart();
        _fanTrendMask = -1;
        RefreshFanTrendChannels();

        if (!_initialized) return;
        ReloadAll();
    }

    private void ConfigureFanTrendChart()
    {
        if (FanTrendChart is null) return;
        FanTrendChart.LeftUnit = " RPM";
        FanTrendChart.LeftZeroBased = true;
        FanTrendChart.RightUnit = string.Empty;
        FanTrendChart.RightZeroBased = false;
        FanTrendChart.LeftFixedMin = null;
        FanTrendChart.LeftFixedMax = null;
        FanTrendChart.RightFixedMin = null;
        FanTrendChart.RightFixedMax = null;
        FanTrendChart.EmptyText = AppServices.Loc["Trend.Collecting"];
    }

    private void FanTrendResetButton_Click(object sender, RoutedEventArgs e) => FanTrendChart.ResetZoom();

    private void OnFanTrendsUpdated(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(RefreshFanTrendChannels); return; }
        RefreshFanTrendChannels();
    }

    private void RefreshFanTrendChannels()
    {
        var caps = AppServices.Hardware.Capabilities;
        var snap = AppServices.Telemetry?.Current;
        bool cpu = caps.HasCpuFan || snap?.CpuFanRpm is not null;
        bool gpu = (caps.HasGpuFan && caps.HasDiscreteGpu) || snap?.GpuFanRpm is not null;
        bool gpu2 = snap?.GpuFan2Rpm is not null || (caps.FanChannelMask & 4) != 0;
        bool sys = caps.HasSystemFan || snap?.SystemFanRpm is not null || (caps.FanChannelMask & 8) != 0;
        int mask = (cpu ? 1 : 0) | (gpu ? 2 : 0) | (gpu2 ? 4 : 0) | (sys ? 8 : 0);
        if (mask != _fanTrendMask)
        {
            _fanTrendMask = mask;
            var all = TrendUi.FanSeries(AppServices.Loc);
            var available = new List<(int Key, TrendSeries Series)>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if ((mask & (1 << i)) != 0) available.Add((i, all[i]));
            }
            if (available.Count > 0 && !available.Any(a => _fanTrendEnabled.Contains(a.Key)))
            {
                foreach (var a in available) _fanTrendEnabled.Add(a.Key);
            }
            void Sync()
            {
                _fanTrendSeries.Clear();
                foreach (var (key, series) in available)
                {
                    if (_fanTrendEnabled.Contains(key)) _fanTrendSeries.Add(series);
                }
                UpdateFanTrend();
            }
            TrendUi.BuildSelectableLegend(FanTrendLegendPanel, FanTrendSeriesButton, available, _fanTrendEnabled, Sync);
            FanTrendCard.Visibility = available.Count != 0 ? Visibility.Visible : Visibility.Collapsed;
            Sync();
            return;
        }
        UpdateFanTrend();
    }

    private void UpdateFanTrend()
    {
        if (!IsLoaded || _fanTrendSeries.Count == 0 || FanTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(FanTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        FanTrendChart.SetData(points, _fanTrendSeries, range, AppServices.Trends.GetEvents(range));
    }

    private void FanTrendToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_fanTrendToggleUpdating) return;
        bool show = FanTrendToggle.IsOn;
        if (!AppServices.Settings.Update(s => s.ShowFanTrend = show))
        {
            _fanTrendToggleUpdating = true;
            try { FanTrendToggle.IsOn = AppServices.Settings.Current.ShowFanTrend; }
            finally { _fanTrendToggleUpdating = false; }
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        FanTrendBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) UpdateFanTrend();
    }

    private void FanTrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fanTrendRangeInitializing || FanTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(FanTrendRangeCombo, 60);
        if (!AppServices.Settings.Update(s => s.TrendRangeMinutes = range))
        {
            _fanTrendRangeInitializing = true;
            try { TrendUi.SelectRange(FanTrendRangeCombo, AppServices.Settings.Current.TrendRangeMinutes); }
            finally { _fanTrendRangeInitializing = false; }
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        UpdateFanTrend();
    }
}
