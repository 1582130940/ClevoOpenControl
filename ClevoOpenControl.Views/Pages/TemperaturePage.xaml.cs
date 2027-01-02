// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class TemperaturePage : UserControl
{
    private TelemetrySnapshot _snapshot = new();
    private string _rowSignature = string.Empty;
    private string? _appliedLanguage;
    private bool _trendRangeInitializing;
    private bool _trendToggleUpdating;
    private int _trendChannelMask = -1;
    // Default enabled: CPU (0), GPU (1), PCH (2). Others (Hotspot/VRAM/Memory/Disk) are selectable.
    private readonly HashSet<int> _trendEnabledSeries = [0, 1, 2];
    private readonly List<TrendSeries> _trendSeries = [];
    private int _corePairs = 2;
    private readonly List<(int CoreIndex, TextBlock Value)> _coreValues = [];
    private readonly List<TextBlock> _memoryValues = [];
    private readonly List<TextBlock> _diskValues = [];

    public TemperaturePage()
    {
        InitializeComponent();
        _trendRangeInitializing = true;
        try
        {
            TrendUi.InitializeRangeCombo(TemperatureTrendRangeCombo);
            TrendUi.ApplyLanguage(TemperatureTrendRangeCombo, AppServices.Loc);
            TrendUi.SelectRange(TemperatureTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        }
        finally { _trendRangeInitializing = false; }
        _trendToggleUpdating = true;
        try { TemperatureTrendToggle.IsOn = AppServices.Settings.Current.ShowTemperatureTrend; }
        finally { _trendToggleUpdating = false; }
        TemperatureTrendBody.Visibility = TemperatureTrendToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        ConfigureTrendChart();
        TemperatureTrendResetButton.Content = AppServices.Loc["Trend.ResetZoom"];
        TemperatureTrendChart.ZoomChanged += (_, _) => TemperatureTrendResetButton.IsEnabled = TemperatureTrendChart.IsZoomed;
        Loaded += (_, _) =>
        {
            UpdateTelemetry(AppServices.Telemetry?.Current ?? _snapshot);
            AppServices.Trends.Updated -= OnTrendsUpdated;
            AppServices.Trends.Updated += OnTrendsUpdated;
            UpdateTrend();
        };
        Unloaded += (_, _) => AppServices.Trends.Updated -= OnTrendsUpdated;
    }

    // -----------------------------------------------------------------
    // Live temperature / fan trend chart
    // -----------------------------------------------------------------
    private void ConfigureTrendChart()
    {
        if (TemperatureTrendChart is null) return;
        TemperatureTrendChart.LeftUnit = "°C";
        TemperatureTrendChart.LeftZeroBased = false;
        TemperatureTrendChart.RightUnit = string.Empty;
        TemperatureTrendChart.RightZeroBased = false;
        TemperatureTrendChart.LeftFixedMin = null;
        TemperatureTrendChart.LeftFixedMax = null;
        TemperatureTrendChart.RightFixedMin = null;
        TemperatureTrendChart.RightFixedMax = null;
        TemperatureTrendChart.EmptyText = AppServices.Loc["Trend.Collecting"];
    }

    private void TemperatureTrendResetButton_Click(object sender, RoutedEventArgs e) => TemperatureTrendChart.ResetZoom();

    private void OnTrendsUpdated(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(UpdateTrend); return; }
        UpdateTrend();
    }

    private void UpdateTrendChannels(bool cpu, bool gpu, bool pch, bool hotspot, bool vram, bool memory, bool disk)
    {
        int mask = (cpu ? 1 : 0) | (gpu ? 2 : 0) | (pch ? 4 : 0) | (hotspot ? 8 : 0) |
                   (vram ? 16 : 0) | (memory ? 32 : 0) | (disk ? 64 : 0);
        if (mask == _trendChannelMask) return;
        _trendChannelMask = mask;
        var all = TrendUi.TemperatureSeries(AppServices.Loc);
        var available = new List<(int Key, TrendSeries Series)>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            if ((mask & (1 << i)) != 0) available.Add((i, all[i]));
        }
        if (available.Count > 0 && !available.Any(a => _trendEnabledSeries.Contains(a.Key)))
            _trendEnabledSeries.Add(available[0].Key);

        void SyncSeries()
        {
            _trendSeries.Clear();
            foreach (var (key, series) in available)
            {
                if (_trendEnabledSeries.Contains(key)) _trendSeries.Add(series);
            }
            UpdateTrend();
        }

        TrendUi.BuildSelectableLegend(TemperatureTrendLegendPanel, TemperatureTrendSeriesButton, available, _trendEnabledSeries, SyncSeries);
        TemperatureTrendCard.Visibility = VisibleIf(available.Count != 0);
        SyncSeries();
    }

    private void UpdateTrend()
    {
        if (!IsLoaded || _trendSeries.Count == 0 || TemperatureTrendBody.Visibility != Visibility.Visible) return;
        int range = TrendUi.GetSelectedRange(TemperatureTrendRangeCombo, 60);
        var points = AppServices.Trends.GetPoints(range);
        TemperatureTrendChart.SetData(points, _trendSeries, range, AppServices.Trends.GetEvents(range));
    }

    private void TrendToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_trendToggleUpdating) return;
        bool show = TemperatureTrendToggle.IsOn;
        if (!AppServices.Settings.Update(s => s.ShowTemperatureTrend = show))
        {
            _trendToggleUpdating = true;
            try { TemperatureTrendToggle.IsOn = AppServices.Settings.Current.ShowTemperatureTrend; }
            finally { _trendToggleUpdating = false; }
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        TemperatureTrendBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) UpdateTrend();
    }

    private void TrendRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_trendRangeInitializing || TemperatureTrendRangeCombo.SelectedItem is null) return;
        int range = TrendUi.GetSelectedRange(TemperatureTrendRangeCombo, 60);
        if (!AppServices.Settings.Update(s => s.TrendRangeMinutes = range))
        {
            _trendRangeInitializing = true;
            try { TrendUi.SelectRange(TemperatureTrendRangeCombo, AppServices.Settings.Current.TrendRangeMinutes); }
            finally { _trendRangeInitializing = false; }
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        UpdateTrend();
    }

    public void OnNavigatedTo()
    {
        if (!string.Equals(_appliedLanguage, AppServices.Loc.CurrentLanguage, StringComparison.Ordinal))
            ApplyLanguage();
        UpdateTelemetry(AppServices.Telemetry?.Current ?? _snapshot);
        PageScroll.ChangeView(null, 0, null, true);
    }

    public void UpdateTelemetry(TelemetrySnapshot? snapshot)
    {
        if (snapshot is null) return;
        if (!UiThread.HasAccess) { UiThread.Post(() => UpdateTelemetry(snapshot)); return; }
        _snapshot = snapshot;
        string signature = BuildSignature(snapshot);
        if (!string.Equals(signature, _rowSignature, StringComparison.Ordinal))
            RebuildRows(snapshot);
        UpdateValues(snapshot);
    }

    // No devices and one device with a blank locator/model need different fallback labels.
    private static string BuildSignature(TelemetrySnapshot s) =>
        $"{string.Concat(s.CpuCoreTemperaturesC.Select(t => HasReading(t) ? '1' : '0'))}#{s.MemoryModules.Count}#{s.Disks.Count}#" +
        $"{string.Join("|", s.MemoryModules.Select(m => m.Locator))}#" +
        $"{string.Join("|", s.Disks.Select(d => $"{d.Model}:{HasReading(d.Temperature2C)}"))}";

    private static int ValidCoreCount(TelemetrySnapshot s) => s.CpuCoreTemperaturesC.Count(HasReading);

    private void CpuCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Wider cards use more core pairs per row, shrinking the CPU card height in maximized
        // windows and letting the masonry panel balance the remaining cards.
        int coreCount = ValidCoreCount(_snapshot);
        if (coreCount == 0) return;
        int wanted = ChooseCorePairs(e.NewSize.Width, coreCount);
        if (wanted == _corePairs) return;
        _rowSignature = string.Empty;
        RebuildRows(_snapshot);
        UpdateValues(_snapshot);
        CardsGrid.InvalidateMeasure();
    }

    private static int ChooseCorePairs(double cardWidth, int coreCount)
    {
        if (coreCount <= 1 || cardWidth < 340) return 1;
        int pairs = cardWidth >= 780 ? 4 : cardWidth >= 560 ? 3 : 2;
        return Math.Clamp(pairs, 1, coreCount);
    }

    private static void ConfigurePairColumns(Grid grid, int pairs)
    {
        grid.ColumnDefinitions.Clear();
        for (int p = 0; p < pairs; p++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            if (p < pairs - 1) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        }
    }

    private void RebuildRows(TelemetrySnapshot s)
    {
        var loc = AppServices.Loc;
        _rowSignature = BuildSignature(s);

        CpuCorePanel.Children.Clear();
        CpuCorePanel.RowDefinitions.Clear();
        _coreValues.Clear();
        var coreIndices = new List<int>();
        for (int i = 0; i < s.CpuCoreTemperaturesC.Count; i++)
            if (HasReading(s.CpuCoreTemperaturesC[i])) coreIndices.Add(i);
        int coreCount = coreIndices.Count;
        double cardWidth = CpuCard.ActualWidth > 0 ? CpuCard.ActualWidth : 460;
        _corePairs = ChooseCorePairs(cardWidth, coreCount);
        // The package row and every core row share the same column grid: one label/value pair
        // per core column, separated by 18 px. The package value therefore always aligns with
        // the first core value column, whatever the current column count.
        ConfigurePairColumns(CpuPackageGrid, Math.Max(2, _corePairs));
        ConfigurePairColumns(CpuCorePanel, _corePairs);
        int coreRows = coreCount == 0 ? 0 : (coreCount + _corePairs - 1) / _corePairs;
        for (int r = 0; r < coreRows; r++)
            CpuCorePanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 26 });
        for (int position = 0; position < coreCount; position++)
        {
            int coreIndex = coreIndices[position];
            int row = position / _corePairs;
            int pair = position % _corePairs;
            int col = pair * 3;
            var label = new TextBlock
            {
                Text = string.Format(loc["Temperature.Core"], coreIndex + 1),
                Style = ThemeResources.Style("MetricLabelStyle"),
                TextWrapping = TextWrapping.Wrap,
            };
            var value = new TextBlock { Style = ThemeResources.Style("MetricValueStyle") };
            Grid.SetRow(label, row);
            Grid.SetColumn(label, col);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, col + 1);
            CpuCorePanel.Children.Add(label);
            CpuCorePanel.Children.Add(value);
            _coreValues.Add((coreIndex, value));
        }
        CpuCorePanel.Visibility = VisibleIf(coreCount > 0);

        MemoryRowsPanel.Children.Clear();
        _memoryValues.Clear();
        if (s.MemoryModules.Count > 0)
        {
            for (int i = 0; i < s.MemoryModules.Count; i++)
            {
                var module = s.MemoryModules[i];
                string labelText = string.IsNullOrWhiteSpace(module.Locator)
                    ? string.Format(loc["Temperature.MemoryModule"], i + 1)
                    : MemoryModuleLabels.Friendly(module.Locator);
                AddTemperatureRow(MemoryRowsPanel, _memoryValues, labelText);
            }
        }
        else
        {
            AddTemperatureRow(MemoryRowsPanel, _memoryValues, loc["Temperature.MemoryTemperature"]);
        }

        DiskRowsPanel.Children.Clear();
        _diskValues.Clear();
        if (s.Disks.Count > 0)
        {
            for (int i = 0; i < s.Disks.Count; i++)
            {
                var disk = s.Disks[i];
                string labelText = string.IsNullOrWhiteSpace(disk.Model)
                    ? string.Format(loc["Temperature.Disk"], i + 1)
                    : disk.Model;
                AddTemperatureRow(DiskRowsPanel, _diskValues, labelText);
            }
        }
        else
        {
            AddTemperatureRow(DiskRowsPanel, _diskValues, loc["Temperature.DiskTemperature"]);
        }
    }

    private void AddTemperatureRow(Panel host, List<TextBlock> values, string label)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2), MinHeight = UiLayout.MetricRowHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labelBlock = new TextBlock
        {
            Text = label,
            Style = ThemeResources.Style("MetricLabelStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(labelBlock, label);
        var value = new TextBlock
        {
            Style = ThemeResources.Style("MetricValueStyle"),
            Margin = new Thickness(8, 0, 0, 0),
        };
        Grid.SetColumn(value, 1);
        row.Children.Add(labelBlock);
        row.Children.Add(value);
        host.Children.Add(row);
        values.Add(value);
    }

    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static bool HasReading(double? value) => value.HasValue && double.IsFinite(value.Value);

    // A nonblank baseboard product is firmware data, even when the OEM left a placeholder.
    internal static string BoardCaption(string? product, bool safeMode)
    {
        if (string.IsNullOrWhiteSpace(product)) return string.Empty;
        return safeMode ? SafeModeData.BoardName : product.Trim();
    }

    private static string CleanModelName(string? name)
    {
        string value = name?.Trim() ?? string.Empty;
        return value.ToUpperInvariant() switch
        {
            "—" or "-" or "N/A" or "NONE" or "UNKNOWN" or "NOT APPLICABLE" or "NOT AVAILABLE" or "NOT SPECIFIED" or
            "TO BE FILLED BY O.E.M." or "TO BE FILLED BY O.E.M" or "TO BE FILLED BY OEM" or "DEFAULT STRING" or
            "BASE BOARD PRODUCT NAME" or "BASEBOARD PRODUCT NAME" or "SYSTEM PRODUCT NAME" => string.Empty,
            _ => value,
        };
    }

    private static void ShowModel(TextBlock caption, string text)
    {
        caption.Text = text;
        caption.Visibility = VisibleIf(text.Length != 0);
    }

    private void UpdateValues(TelemetrySnapshot s)
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        bool paused = caps.HasDiscreteGpu && s.GpuPowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
        // Show only rows backed by an actual reading; missing GPU sensors stay hidden.
        bool gpuCore = !paused && HasReading(s.GpuTemperatureC);
        bool gpuHotspot = !paused && HasReading(s.GpuHotspotTemperatureC);
        bool vramTemp = !paused && HasReading(s.GpuMemoryTemperatureC);
        bool hasGpuTemps = gpuCore || gpuHotspot || vramTemp;
        bool hasGpu = caps.HasDiscreteGpu || caps.HasIntegratedGpu || hasGpuTemps;
        bool cpuPackage = HasReading(s.CpuTemperatureC);
        bool hasCores = _coreValues.Count > 0;
        bool memoryTemps = caps.HasMemoryTemperature || HasReading(s.MemoryTemperatureC) ||
                           s.MemoryModules.Any(m => HasReading(m.TemperatureC));
        bool diskTemps = caps.HasDiskTemperature || HasReading(s.DiskTemperatureC) ||
                         s.Disks.Any(d => HasReading(d.TemperatureC) || HasReading(d.Temperature2C));
        bool pchTemp = caps.HasPchTemperature || HasReading(s.PchTemperatureC);
        CpuCard.Visibility = VisibleIf(cpuPackage || hasCores);
        GpuCard.Visibility = VisibleIf(hasGpuTemps || paused);
        GpuCoreTempRow.Visibility = VisibleIf(gpuCore);
        GpuHotspotTempRow.Visibility = VisibleIf(gpuHotspot);
        GpuMemoryTempRow.Visibility = VisibleIf(vramTemp);
        MemoryCard.Visibility = VisibleIf(memoryTemps);
        StorageCard.Visibility = VisibleIf(diskTemps);
        BoardCard.Visibility = VisibleIf(pchTemp);
        // A two-column CPU card prevents AdaptiveCardPanel's single-span column clamp.
        CardsGrid.MaxColumns = Math.Clamp(CardsGrid.Children.Cast<UIElement>()
            .Where(card => card.Visibility == Visibility.Visible).Sum(card => AdaptiveCardPanel.GetSpan(card)), 1, 4);
        UpdateTrendChannels(cpuPackage || hasCores, gpuCore, pchTemp, gpuHotspot, vramTemp,
            HasReading(s.MemoryTemperatureC) || s.MemoryModules.Any(m => HasReading(m.TemperatureC)),
            HasReading(s.DiskTemperatureC) || s.Disks.Any(d => HasReading(d.TemperatureC)));

        CpuPackageValue.Text = FormatTemp(s.CpuTemperatureC, loc);
        double? maxCore = null;
        for (int i = 0; i < _coreValues.Count; i++)
        {
            var slot = _coreValues[i];
            double? temp = slot.CoreIndex < s.CpuCoreTemperaturesC.Count ? s.CpuCoreTemperaturesC[slot.CoreIndex] : null;
            slot.Value.Text = FormatTemp(temp, loc);
            if (HasReading(temp)) maxCore = maxCore.HasValue ? Math.Max(maxCore.Value, temp!.Value) : temp;
        }
        CpuPackageLabel.Visibility = CpuPackageValue.Visibility = VisibleIf(cpuPackage);
        CpuMaxCoreTempLabel.Visibility = CpuMaxCoreTempValue.Visibility = VisibleIf(maxCore.HasValue);
        CpuPackageGrid.Visibility = VisibleIf(cpuPackage || maxCore.HasValue);
        CpuMaxCoreTempValue.Text = FormatTemp(maxCore, loc);

        GpuCoreTempValue.Text = FormatTemp(gpuCore ? s.GpuTemperatureC : null, loc);
        GpuHotspotTempValue.Text = FormatTemp(gpuHotspot ? s.GpuHotspotTemperatureC : null, loc);
        GpuMemoryTempValue.Text = FormatTemp(vramTemp ? s.GpuMemoryTemperatureC : null, loc);

        // The fallback row describes the aggregate, never a specific DIMM or disk.
        for (int i = 0; i < _memoryValues.Count; i++)
            _memoryValues[i].Text = FormatTemp(s.MemoryModules.Count == 0 ? s.MemoryTemperatureC : s.MemoryModules[i].TemperatureC, loc);
        for (int i = 0; i < _diskValues.Count; i++)
        {
            if (s.Disks.Count == 0)
            {
                _diskValues[i].Text = FormatTemp(s.DiskTemperatureC, loc);
                ToolTipService.SetToolTip(_diskValues[i], null);
                continue;
            }
            var disk = s.Disks[i];
            _diskValues[i].Text = FormatDiskTemp(disk, loc);
            bool dual = HasReading(disk.TemperatureC) && HasReading(disk.Temperature2C);
            ToolTipService.SetToolTip(_diskValues[i], dual ? loc["Temperature.DiskDualTempTip"] : null);
        }

        BoardTempValue.Text = FormatTemp(s.PchTemperatureC, loc);
        var missingReasons = DiagnosticsService.GetSensorUnavailableReasons(caps, s);
        if (!hasGpu || hasGpuTemps || paused) missingReasons.Remove(loc["Sensor.Reason.Gpu"]);
        SensorHintBar.Title = loc["Sensor.Hint.Title"];
        SensorHintBar.Message = string.Join(loc["Common.ListSeparator"], missingReasons);
        SensorHintBar.IsOpen = missingReasons.Count > 0;

        bool safe = AppEnvironment.IsSafeMode || caps.IsSafeMode;
        // BoardName is the already-probed baseboard product. Neither the notebook model nor
        // the vendor alone identifies a board, and a name is not evidence of a PCH sensor.
        ShowModel(BoardNameText, pchTemp ? BoardCaption(caps.BoardName, safe) : string.Empty);
        string cpu = CleanModelName(s.CpuName);
        if (cpu.Length == 0) cpu = CleanModelName(caps.CpuName);
        ShowModel(CpuNameText, safe ? SafeModeData.CpuName : cpu);
        string gpu = CleanModelName(s.GpuName);
        if (gpu.Length == 0) gpu = CleanModelName(caps.GpuName);
        if (safe) gpu = caps.HasDiscreteGpu ? SafeModeData.GpuName : SafeModeData.IntegratedGpuName;
        if (paused)
        {
            string state = loc[s.GpuPowerState == GpuPowerState.D3Sleep ? "Gpu.State.D3" : "Gpu.State.Disabled"];
            gpu = gpu.Length == 0 ? state : $"{gpu} · {state}";
        }
        ShowModel(GpuNameText, hasGpu ? gpu : string.Empty);
        ToolTipService.SetToolTip(GpuNameText, paused && s.GpuPowerState == GpuPowerState.D3Sleep ? loc["Gpu.State.PollingPausedTip"] : null);
    }

    private static string FormatTemp(double? temp, LocalizationService loc)
    {
        if (!temp.HasValue || double.IsNaN(temp.Value) || double.IsInfinity(temp.Value))
            return loc["Common.NotAvailable"];
        return $"{temp.Value:0.#} °C";
    }

    private static string FormatDiskTemp(DiskTelemetry disk, LocalizationService loc)
    {
        if (disk.TemperatureC is double primary && disk.Temperature2C is double secondary)
            return $"{primary:0.#} / {secondary:0.#} °C";
        return FormatTemp(disk.TemperatureC ?? disk.Temperature2C, loc);
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        _appliedLanguage = loc.CurrentLanguage;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        CpuTitle.Text = loc["Temperature.CPU"];
        CpuPackageLabel.Text = loc["Temperature.Package"];
        CpuMaxCoreTempLabel.Text = loc["Temperature.MaxCore"];
        GpuTitle.Text = loc["Temperature.GPU"];
        GpuCoreTempLabel.Text = loc["Temperature.GpuCore"];
        GpuHotspotTempLabel.Text = loc["Temperature.GpuHotspot"];
        GpuMemoryTempLabel.Text = loc["Temperature.GpuMemory"];
        MemoryTitle.Text = loc["Temperature.Memory"];
        StorageTitle.Text = loc["Temperature.Storage"];
        BoardTitle.Text = loc["Temperature.Mainboard"];
        BoardTempLabel.Text = loc["Temperature.MainboardTemp"];
        TemperatureTrendTitle.Text = loc["Trend.TitleTemperature"];
        TemperatureTrendToggleLabel.Text = loc["Trend.Show"];
        _trendChannelMask = -1;
        TemperatureTrendHint.Text = loc["Trend.DragHint"];
        TemperatureTrendResetButton.Content = loc["Trend.ResetZoom"];
        TemperatureTrendResetButton.IsEnabled = TemperatureTrendChart.IsZoomed;
        TrendUi.ApplyLanguage(TemperatureTrendRangeCombo, loc);
        _trendRangeInitializing = true;
        TrendUi.SelectRange(TemperatureTrendRangeCombo, SettingRanges.TrendRangeMinutes.Clamp(AppServices.Settings.Current.TrendRangeMinutes));
        _trendRangeInitializing = false;
        ConfigureTrendChart();
        _rowSignature = string.Empty;
        RebuildRows(_snapshot);
        UpdateValues(_snapshot);
    }
}
