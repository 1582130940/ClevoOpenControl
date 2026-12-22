// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Views;

namespace ClevoOpenControl.Tests;

internal static class UiCapabilityTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Detached capability tests require the safe-mode STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = AppServices.Loc;
        var language = loc.CurrentLanguage;
        var caps = AppServices.Hardware.Capabilities;
        var previous = (caps.HasBattery, caps.HasFanControl, caps.HasDiscreteGpu, caps.HasIntegratedGpu,
            caps.HasNvidiaGpu, caps.HasEppControl, caps.HasMaxFrequencyControl, caps.HasCoreUnparkControl, caps.ProcessorClasses, caps.HasDchu,
            caps.HasPowerModes, caps.PowerModesKnown, caps.PowerModeMask, caps.AcpiQueryFailed, caps.AcpiDevices);
        try
        {
            foreach (string code in new[] { "zh-TW", "zh-CN", "en" })
            {
                loc.ApplyPreference(code);
                var misc = new MiscPage();
                misc.ApplyLanguage();
                Layout(misc, 932);
                double Top(FrameworkElement item) => item.TranslatePoint(new Point(), misc).Y;
                var version = (TextBlock)misc.EcVersionLabel.Parent;
                double above = Top(misc.FirmwareDivider) - Top(version) - version.ActualHeight;
                double below = Top(misc.MappingTitle) - Top(misc.FirmwareDivider) - misc.FirmwareDivider.ActualHeight;
                Check(above >= 10 && Math.Abs(above - below) <= 1 && misc.FirmwareTitle.FontSize == misc.MappingTitle.FontSize &&
                    version.FontSize == misc.RemapNote.FontSize &&
                    Math.Abs((Top(version) - Top(misc.FirmwareTitle)) - (Top(misc.RemapNote) - Top(misc.MappingTitle))) <= 1,
                    "The refresh button changed the firmware title-to-value spacing");
                Processor(caps);
                Cooling(caps);
                Display(caps);
                Battery(caps);
            }
        }
        finally
        {
            (caps.HasBattery, caps.HasFanControl, caps.HasDiscreteGpu, caps.HasIntegratedGpu,
                caps.HasNvidiaGpu, caps.HasEppControl, caps.HasMaxFrequencyControl, caps.HasCoreUnparkControl, caps.ProcessorClasses, caps.HasDchu,
                caps.HasPowerModes, caps.PowerModesKnown, caps.PowerModeMask, caps.AcpiQueryFailed, caps.AcpiDevices) = previous;
            loc.ApplyPreference(language);
        }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "Unexpected window or hardware transport");
    }

    private static void Processor(HardwareCapabilities caps)
    {
        var loc = AppServices.Loc;
        var page = new PowerPage();
        page.ApplyLanguage();
        page.CpuFeatureCard.Visibility = page.MaxFreqSection.Visibility = page.EppRow.Visibility = Visibility.Visible;
        var single = ProcessorFrequencyService.DescribeClasses([(0, 6, 2400)], true, 4500, 3400);
        Check(single is [{ CoreCount: 6, IsPerformanceClass: false, IsEfficiencyClass: false, MaxMhz: 4500 }],
            "A single class must not acquire P/E labels or another class's limit");
        caps.HasEppControl = caps.HasMaxFrequencyControl = true;
        caps.HasBattery = false;
        caps.ProcessorClasses = single;
        page.ShowPolicyEditors(WindowsProcessorPolicyService.ReadPolicies(caps), caps, null);
        Layout(page, 932);
        var editor = page.EppRows.Items.Cast<ProcessorPolicyEditor>().Single();
        Check(editor.Caption == loc.Format("Power.Policy.Ceiling", loc.Format("Power.Policy.Cores", 6), 4500) &&
            !editor.HasBattery && page.MaxFreqRows.Items.Count == 1 && Shown(page.FrequencyDivider),
            "A single class needs one physical count, one row per policy and no leading rule");
        editor.Ac = "40";
        editor.Dc = "80";
        var change = ProcessorPolicyEditor.Changes([editor], ProcessorPolicyKind.Epp).Single();
        Check(change.Ac == 40 && change.Dc == editor.Reading.Dc, "A hidden battery input must not be applied");
        caps.HasBattery = true;
        caps.ProcessorClasses = ProcessorFrequencyService.DescribeClasses([(0, 8, 1800), (1, 4, 2400)], true, 4700, 0);
        page.ShowPolicyEditors(WindowsProcessorPolicyService.ReadPolicies(caps), caps, null);
        Layout(page, 992);
        var rows = page.EppRows.Items.Cast<ProcessorPolicyEditor>().ToList();
        Check(rows.Count == 2 && rows[0].Caption.Contains("4700") &&
            !rows[1].Caption.Contains("MHz") && page.MaxFreqRows.Items.Count == 1,
            "Missing E-core turbo limit must neither borrow a clock nor create a dead frequency row");
        caps.HasCoreUnparkControl = true;
        page.ShowProcessorSwitches(WindowsProcessorPolicyService.ReadSwitches(caps));
        var parking = page.CoreUnparkRows.Items.Cast<PowerPage.ParkingOption>().ToArray();
        Check(parking.Length == 2 && parking[0].Caption == loc.Format("Power.MaxFreq.Performance", 4) &&
            parking[1].Caption == loc.Format("Power.MaxFreq.Efficiency", 8), "Parking labels lost their actual P/E classes");
        caps.ProcessorClasses = ProcessorFrequencyService.DescribeClasses([(0, 8, 3200)], false, 4500, 3500);
        caps.HasMaxFrequencyControl = false;
        page.ShowPolicyEditors(WindowsProcessorPolicyService.ReadPolicies(caps), caps, null);
        Check(!Shown(page.FrequencyDivider) && page.MaxFreqRows.Items.Count == 0 &&
            page.EppRows.Items.Cast<ProcessorPolicyEditor>().Single().Caption == loc.Format("Power.Policy.Cores", 8),
            "A nominal-only processor must keep EPP without a made-up maximum");
        caps.ProcessorClasses = ProcessorFrequencyService.DescribeClasses([], true, 5000, 3000);
        page.ShowPolicyEditors(WindowsProcessorPolicyService.ReadPolicies(caps), caps, null);
        Check(page.EppRows.Items.Cast<ProcessorPolicyEditor>().Single().Caption == loc["Power.Policy.Processor"],
            "An unreadable topology must not invent a physical count");
        void CheckPowerStack(params Border[] cards)
        {
            Layout(page, 932);
            double gap = (double)page.FindResource("CardSpacing"), top = 0;
            foreach (var card in cards)
            {
                Check(Shown(card) && card.ActualHeight > 0 && Math.Abs(card.TranslatePoint(new Point(), page.PowerGroup).Y - top) <= 1,
                    $"Unexpected order or gap before {card.Name}");
                top += card.ActualHeight + gap;
            }
            Check(Math.Abs(page.PowerGroup.ActualHeight - (top - gap)) <= 1, "Hidden power cards left trailing space");
        }
        page.ShowPowerChannels(new() { HasCpuPower = true });
        page.ShowLivePower(new() { CpuPowerW = 21 });
        CheckPowerStack(page.LivePowerCard);
        Check(Shown(page.LivePowerCard) && !Shown(page.PowerStatusCard) && !Shown(page.PlCard) &&
            Shown(page.PowerTrendCpuItem) && !Shown(page.PowerTrendGpuItem) &&
            page.PkgPowerValue.Text == "21 W", "A machine without PL controls lost its live power or showed limit inputs");
        page.ShowPowerChannels(new() { HasPl1Pl2 = true, HasDiscreteGpu = true, HasCpuPower = true, HasGpuPower = true });
        page.ShowLivePower(new() { CpuPowerW = 15, GpuPowerW = 42, GpuPowerState = GpuPowerState.D3Sleep });
        CheckPowerStack(page.LivePowerCard, page.PowerStatusCard, page.PlCard);
        Check(Shown(page.TotalPowerRow) && page.TotalPowerValue.Text == loc["Common.NotAvailable"] &&
            page.GpuPowerValue.Text == loc["Common.NotAvailable"], "An asleep GPU contributed stale power to the total");
        page.ShowPowerChannels(new() { HasPl1Pl2 = true });
        CheckPowerStack(page.PowerStatusCard, page.PlCard);
        Check(!Shown(page.LivePowerCard) && !Shown(page.PowerTrendCard), "PL-only layout retained live power");
        page.ShowPowerChannels(new() { HasDiscreteGpu = true, HasGpuPower = true });
        CheckPowerStack(page.LivePowerCard);
        Check(Shown(page.GpuPowerRow) && !Shown(page.PkgPowerRow) && !Shown(page.TotalPowerRow), "GPU-only layout retained CPU rows");
        page.ShowPowerChannels(new() { HasGpuPower = true });
        Check(!Shown(page.PowerTrendCard) && !Shown(page.PowerGroup), "Power chart without eligible sensors");
    }

    private static void Battery(HardwareCapabilities caps)
    {
        var previous = (caps.HasBattery, caps.HasBatteryChargeMode, caps.HasReadOnlyChargeThresholds);
        try
        {
            caps.HasBattery = caps.HasReadOnlyChargeThresholds = true;
            caps.HasBatteryChargeMode = false;
            var page = new BatteryPage();
            page.ApplyLanguage();
            page.RenderBattery(new() { DeviceName = "Battery", UniqueId = "Example" });
            page.RenderChargeInfo(new() { IsReadOnly = true, StartPercent = 60, StopPercent = 80 });
            Layout(page, 480);
            Check(!Shown(page.BatteryGauge) && !Shown(page.LevelBar) && Shown(page.BatteryIdentityRow) && Shown(page.BatterySerialRow) &&
                Grid.GetColumnSpan(page.BatteryIdentityRow.Children[1]) == 3 && Grid.GetColumn(page.BatterySerialRow.Children[1]) == 0 &&
                !Shown(page.ChargeApplyButton) && Shown(page.ChargeUnavailableText) && !Shown(page.ChargeOptionsPanel),
                "Read-only charge, unknown percentage or sparse identity was not laid out correctly");
            caps.HasBatteryChargeMode = true;
            caps.HasReadOnlyChargeThresholds = false;
            page.RenderBattery(new() { Percent = 50 });
            page.ChargeOptionsPanel.IsEnabled = false;
            page.RenderChargeInfo(new()
            {
                Enabled = true,
                StartPercent = 55,
                StopPercent = 100,
                AllowedStarts = [55, 60, 70],
                AllowedStops = [80, 90, 100]
            });
            page.ChargeOptionsPanel.IsEnabled = true;
            Rect ThresholdBounds(ComboBox combo)
            {
                var bounds = new Rect(combo.TranslatePoint(new Point(), page.RbCustom), combo.RenderSize);
                Check(page.RbCustom.IsAncestorOf(combo) && new Rect(new Point(), page.RbCustom.RenderSize).Contains(bounds) &&
                    bounds.Width >= 90 && bounds.Height > 0 && combo.IsEnabled && combo.IsHitTestVisible && combo.Focusable && combo.IsTabStop,
                    "Charge threshold is outside Custom, clipped or inaccessible");
                return bounds;
            }
            Layout(page, 480);
            Check(Shown(page.BatteryGauge) && !Shown(page.BatteryIdentityRow) && !Shown(page.BatterySerialRow) &&
                page.RbCustom.IsChecked == true && Equals(page.CustomStartCombo.SelectedItem, 55) && Equals(page.CustomStopCombo.SelectedItem, 100),
                "Custom charge readback was overwritten");
            Check(ThresholdBounds(page.CustomStartCombo).Bottom <= ThresholdBounds(page.CustomStopCombo).Top,
                "Narrow thresholds must stack inside Custom");
            page.CustomStartCombo.SelectedItem = 60;
            page.CustomStopCombo.SelectedItem = 90;
            page.RbMaximum.IsChecked = true;
            Layout(page, 480);
            Check(Shown(page.CustomPanel) && !page.CustomPanel.IsHitTestVisible && !page.CustomStartCombo.IsEnabled &&
                !page.CustomStopCombo.IsEnabled && page.RbCustom.IsEnabled, "Inactive thresholds must leave the Custom button selectable");
            page.RbRecommended.IsChecked = true;
            page.RbCustom.IsChecked = true;
            Layout(page, 992);
            Check(ThresholdBounds(page.CustomStartCombo).Right <= ThresholdBounds(page.CustomStopCombo).Left &&
                Equals(page.CustomStartCombo.SelectedItem, 60) && Equals(page.CustomStopCombo.SelectedItem, 90),
                "Charge draft did not survive mode changes and wide layout");
            page.RenderChargeInfo(new() { AllowedStarts = [55] });
            Check(!page.RbCustom.IsEnabled && !page.RbRecommended.IsEnabled && !page.CustomStartCombo.IsEnabled,
                "Missing stop thresholds left charge editors enabled");
            page.RenderChargeInfo(null);
            Layout(page, 480);
            Check(!Shown(page.ChargeApplyButton) && !Shown(page.ChargeOptionsPanel), "Failed charge read retained editable options");
            caps.HasBattery = false;
            page.RenderChargeInfo(null);
            Check(!Shown(page.ChargeCard), "Battery-less profile retained a charge card");
        }
        finally { (caps.HasBattery, caps.HasBatteryChargeMode, caps.HasReadOnlyChargeThresholds) = previous; }
    }

    private static void Cooling(HardwareCapabilities caps)
    {
        caps.HasFanControl = true;
        var page = new CoolingPage();
        page.ApplyLanguage();
        const PowerMode power = PowerMode.Performance;
        var layout = new FanLayout(new() { HasFanControl = true, FanChannelMask = 3, FanCurveChannelMask = 3, FanCurvePointCount = 10 });
        var curves = new AppSettings().SnapshotFanCurves(power, layout);
        var snapshot = new CoolingPage.CoolingSnapshot(power, FanMode.Custom, layout, curves, null, null, null, true);
        bool enabled = AppServices.Settings.Current.ActiveFanControl;
        try
        {
            AppServices.Settings.Current.ActiveFanControl = true;
            page.ShowCooling(snapshot);
            Layout(page, 480);
            Check(page.ActiveFanToggle.IsChecked == false && page.ActiveFanHeader.Notice == AppServices.Loc["Fan.Mode.Inactive"],
                "An enabled preference implied that unconfirmed Custom was running");
            AppServices.Settings.Current.ActiveFanControl = false;
            page.ShowCooling(snapshot);
            Check(page.ActiveFanToggle.IsChecked == false && page.ActiveFanToggle.IsEnabled && page.FanModeCombo.IsEnabled &&
                string.IsNullOrEmpty(page.ActiveFanHeader.Notice),
                "An intentionally disabled controller retained a warning");
        }
        finally { AppServices.Settings.Current.ActiveFanControl = enabled; }
        page.ShowCooling(snapshot);
        Layout(page, 480);
        Check(page.FanModeCombo.SelectedItem is null && Shown(page.FanModePlaceholder) && Shown(page.FanCurveHint) && page.FanPointsItems.IsEnabled &&
            Equals(page.FanApplyButton.Content, AppServices.Loc["Fan.Curve.SaveSoftware"]) && !Shown(page.FanOffsetLegend),
            "Cached Custom must expose local edits and a retry, never a firmware write");
        Check(Grid.GetRow(page.FanPointsPanel) == 1, "Narrow chart covered the point editor");
        Check(page.FanSelectorCombo is { ActualWidth: 128, ActualHeight: 32 } &&
            AutomationProperties.GetName(page.FanSelectorCombo) == AppServices.Loc["Controls.Fan.Fan"] &&
            page.FanSelectorCombo.SelectedValue is 0, "Fan selector lost its label, size or physical slot");
        var selector = page.FanSelectorCombo;
        for (int slot = 1; slot <= 4; ++slot)
        {
            var label = new TextBlock
            {
                FontFamily = selector.FontFamily,
                FontSize = selector.FontSize,
                Text = AppServices.Loc[$"Controls.Fan.Fan{slot}"]
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(label.DesiredSize.Width + selector.Padding.Left + selector.Padding.Right <= selector.ActualWidth,
                $"The selector clips {label.Text}");
        }
        var ticks = page.FanCurveCanvas.Children.OfType<TextBlock>().Where(t => t.Text.EndsWith("°C")).OrderBy(Canvas.GetLeft).ToList();
        Check(ticks.Count >= 2 && ticks.Zip(ticks.Skip(1)).All(pair =>
            Canvas.GetLeft(pair.First) + pair.First.DesiredSize.Width < Canvas.GetLeft(pair.Second)), "Narrow chart labels overlapped");
        page.ShowCooling(snapshot with { SavedOnly = false });
        Layout(page, 992);
        Check(page.FanModeCombo.SelectedItem is FanOption { Mode: FanMode.Custom } && Grid.GetRow(page.FanPointsPanel) == 0 &&
            Equals(page.FanApplyButton.Content, AppServices.Loc["Controls.Fan.Apply"]), "Confirmed table editor did not recover");
        try
        {
            AppServices.MarkCustomPending(power);
            page.ShowCooling(snapshot with { SavedOnly = false });
            Layout(page, 932);
            Check(page.FanModeCombo.SelectedItem is null && page.FanModeHeader.Notice == AppServices.Loc["Fan.Mode.CurvePending"] &&
                AppServices.FanSelectionNotice(power, FanMode.Custom, true, false) == AppServices.Loc["Fan.Mode.SavedOnly"] &&
                AppServices.FanSelectionNotice(PowerMode.Quiet, FanMode.Custom, false, false) is null,
                "A late Custom readback masked an unapplied profile or leaked to another power mode");
            Check(AppServices.TrySyncFanController(FanMode.Auto) && AppServices.PendingCustomMode is null,
                "An automatic fan selection kept a stale retry");
            page.ShowCooling(snapshot with { Fan = null, SavedOnly = false });
            Check(!page.ActiveFanToggle.IsEnabled && !page.FanModeCombo.IsEnabled && page.FanModeHeader.Notice == AppServices.Loc["Common.Unknown"],
                "An unknown fan mode enabled a retry or an unsafe selection");
        }
        finally { AppServices.ClearPendingCustom(); }
        var fan1 = new CoolingPage.FanReading(AppServices.Loc["Controls.Fan.Fan1"], "3322 RPM", "54%");
        var fan2 = new CoolingPage.FanReading(AppServices.Loc["Controls.Fan.Fan2"], "1849 RPM", "29%");
        var fan3 = new CoolingPage.FanReading(AppServices.Loc["Controls.Fan.Fan3"], "0 RPM", "0%");
        var fan4 = new CoolingPage.FanReading(AppServices.Loc["Controls.Fan.Fan4"], "5100 RPM", "100%");
        FanStatus Sample(int mask, bool rpm = true) => new()
        {
            Generation = AppServices.Hardware.FanControlGeneration,
            ReportedMask = mask,
            HasRpm = rpm,
            Fan1Rpm = 3322,
            Fan1Duty = 54,
            Fan2Rpm = 1849,
            Fan2Duty = 29,
            Fan3Rpm = 0,
            Fan3Duty = 0,
            Fan4Rpm = 5100,
            Fan4Duty = 100
        };
        double Top(FrameworkElement item) => item.TranslatePoint(new Point(), page.CoolingPanel).Y;
        double gap = (double)page.FindResource("CardSpacing");
        void Readings(int width, int columns, params CoolingPage.FanReading[] expected)
        {
            Layout(page, width);
            var list = page.FanReadings;
            Check(Shown(page.FanCard) && Shown(page.FanReadingsCard) && Math.Abs(Top(page.FanCard)) <= 1 &&
                Math.Abs(Top(page.FanReadingsCard) - page.FanCard.ActualHeight - gap) <= 1 &&
                Math.Abs(Top(page.FanGroups) - Top(page.FanReadingsCard) - page.FanReadingsCard.ActualHeight - gap) <= 1,
                "Expected the curve, live fans and switches in order with one gap each");
            Check(list.Items.Cast<CoolingPage.FanReading>().SequenceEqual(expected), "Fan slots, RPM or duties do not match the sample");
            var cells = new Rect[expected.Length];
            for (int i = 0; i < expected.Length; ++i)
            {
                var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(i);
                var value = expected[i];
                Check(System.Windows.Media.VisualTreeHelper.GetChild(item, 0) is Grid row &&
                    row.Children.OfType<TextBlock>().Select(t => t.Text).SequenceEqual([value.Name, value.Rpm ?? "", value.Duty]),
                    $"The rendered fan values do not match {value.Name}");
                var cell = cells[i] = new Rect(item.TranslatePoint(new Point(), list), item.RenderSize);
                int col = i % columns;
                Check(cell.Width > 0 && cell.Height > 0 && Math.Abs(cell.Width - cells[0].Width) <= 1 &&
                    Math.Abs(cell.Top - cells[i - col].Top) <= 1 && Math.Abs(cell.Left - cells[col].Left) <= 1 &&
                    (col == 0 ? Math.Abs(cell.Left) <= 1 : cell.Left > cells[i - 1].Right) &&
                    (col != columns - 1 || Math.Abs(cell.Right - list.ActualWidth) <= 1) &&
                    (i < columns || cell.Top > cells[i - columns].Bottom),
                    $"Expected {columns} equal fan columns at width {width}, item {i}");
            }
        }
        var flags = (caps.HasFanOffsetControl, caps.HasNoiselessMode, caps.HasTurboFanSwitch);
        try
        {
            caps.HasFanOffsetControl = caps.HasNoiselessMode = caps.HasTurboFanSwitch = true;
            page.ShowCooling(snapshot);
            Layout(page, 992);
            Check(Shown(page.FanOffsetCard) && page.FanOffsetCard.Parent == page.FanModeCard.Parent &&
                page.TurboFanCard.Parent == page.NoiselessCard.Parent && page.TurboFanCard.Parent != page.FanOffsetCard.Parent,
                "Moving hints must not reorder offset and Turbo");
            void ShowSlots(int mask)
            {
                var slots = new FanLayout(new()
                {
                    HasFanControl = true,
                    FanChannelMask = mask,
                    FanCurveChannelMask = mask,
                    FanCurvePointCount = FanCurve.PointCount
                });
                page.ShowCooling(snapshot with { Layout = slots, Curves = new AppSettings().SnapshotFanCurves(power, slots) });
            }
            ShowSlots(0b1110);
            page.ShowFanReadings(Sample(0b1111));
            Readings(932, 3, fan2, fan3, fan4);
            Check(page.FanSelectorCombo.SelectedValue is 1 && page.FanSelectorCombo.Items.Cast<KeyValuePair<int, string>>()
                .Select(pair => pair.Key).SequenceEqual([1, 2, 3]), "A missing CPU fan renumbered the curve selector");
            ShowSlots(0b1111);
            page.ShowFanReadings(Sample(0b1000, rpm: false));
            Readings(992, 1, fan4 with { Rpm = null });
            page.ShowFanReadings(Sample(0b1010));
            Readings(480, 1, fan2, fan4);
            Readings(932, 2, fan2, fan4);
            page.ShowFanReadings(Sample(0b1101));
            Readings(932, 3, fan1, fan3, fan4);
            var full = Sample(0b1111);
            page.ShowFanReadings(full);
            Readings(932, 2, fan1, fan2, fan3, fan4);
            Readings(480, 1, fan1, fan2, fan3, fan4);
            Readings(1380, 4, fan1, fan2, fan3, fan4);
            Readings(992, 2, fan1, fan2, fan3, fan4);
            full.Fan2Duty = 101;
            page.ShowFanReadings(full);
            Readings(992, 3, fan1, fan3, fan4);
            page.ShowFanReadings(null);
            Layout(page, 992);
            Check(!Shown(page.FanReadingsCard) && page.FanReadings.Items.Count == 0 &&
                Math.Abs(Top(page.FanGroups) - page.FanCard.ActualHeight - gap) <= 1, "An empty fan readout left a gap");
            page.ShowCooling(snapshot with { SavedOnly = false, SoftwareRunning = true });
            Check(page.ActiveFanToggle.IsChecked == true && !Shown(page.FanCurveHint) && string.IsNullOrEmpty(page.FanModeHeader.Notice) &&
                page.FanModeHeader.Subtitle == AppServices.Loc["Fan.Mode.SoftwareRunning"] &&
                Equals(page.FanApplyButton.Content, AppServices.Loc["Common.Apply"]), "Running software curve was mistaken for an EC table");
            page.ShowCooling(snapshot with { Fan = FanMode.Max });
            Check(page.FanModeCombo.SelectedItem is null && Shown(page.FanOffsetCard) && page.ActiveFanToggle.IsChecked == false &&
                page.FanModeHeader.Subtitle == AppServices.Loc["Fan.Mode.Desc"], "Saved Max inherited the previous running state");
            page.ShowCooling(snapshot with { Fan = FanMode.Auto, HandedBack = true });
            Check(page.FanModeCombo.SelectedItem is FanOption { Mode: FanMode.Auto } && !Shown(page.FanModePlaceholder) &&
                string.IsNullOrEmpty(page.FanModeHeader.Notice) && page.FanModeHeader.Subtitle == AppServices.Loc["Fan.Mode.HandedBack"] &&
                Shown(page.ActiveFanCard) && Shown(page.FanOffsetCard) && page.ActiveFanToggle.IsEnabled && page.FanOffsetToggle.IsEnabled &&
                page.FanOffsetToggle.IsChecked == false && !page.FanOffsetEditor.IsEnabled, "Auto handback or stable Custom switches lost");
            page.ShowCooling(snapshot with { Fan = FanMode.Auto });
            Check(page.FanModeCombo.SelectedItem is null && Shown(page.FanModePlaceholder) &&
                page.FanModeHeader.Notice == AppServices.Loc["Fan.Mode.SavedOnly"], "Passive Auto cache became a real release");
        }
        finally { (caps.HasFanOffsetControl, caps.HasNoiselessMode, caps.HasTurboFanSwitch) = flags; }
        var classic = new FanLayout(new()
        {
            HasFanControl = true,
            FanChannelMask = 9,
            HasLegacyFanTable = true,
            FanCurveChannelMask = 1,
            FanCurvePointCount = FanCurve.LegacyPointCount
        });
        var live = new Dictionary<int, FanCurve> { [0] = new(FanCurve.CreateLegacyDefaultPoints()) };
        page.ShowCooling(snapshot with { Layout = classic, Curves = live, SavedOnly = false });
        // SYS can report live speed even when the classic curve table covers only CPU.
        page.ShowFanReadings(Sample(0b1111));
        Readings(992, 2, fan1, fan4);
        Check(page.FanPointsItems.Items.Count == 4 && !Shown(page.FanSmoothButton) && !Shown(page.ActiveFanCard) &&
            page.FanCurveCanvas.Height < 300, "Classic layout exposed unsupported controls or a ten-point blank area");
        var extra = new Dictionary<int, FanCurve>(live) { [3] = new() };
        Check(FanSchedulerRules.Create(classic, extra, live) is null, "An unrelated SYS draft bypassed a partial classic layout");
        var incomplete = new FanLayout(new() { HasFanControl = true, FanChannelMask = 8, FanTableReadIncomplete = true });
        page.ShowCooling(snapshot with { Layout = incomplete, Curves = [] });
        page.ShowFanReadings(Sample(0b1111));
        Layout(page, 480);
        Check(!Shown(page.FanCard) && !Shown(page.ActiveFanCard) && !Shown(page.FanOffsetCard) &&
            Shown(page.FanReadingsCard) && Math.Abs(Top(page.FanReadingsCard)) <= 1 &&
            page.FanReadings.Items.Cast<CoolingPage.FanReading>().Single() == fan4,
            "Missing curve support must not hide or renumber a confirmed SYS reading");
        page.ShowFanReadings(new() { Generation = ~AppServices.Hardware.FanControlGeneration, ReportedMask = 8, Fan4Duty = 42 });
        Check(!Shown(page.FanReadingsCard), "An obsolete generation supplied a fan reading");
    }

    private static void Display(HardwareCapabilities caps)
    {
        caps.HasDchu = caps.HasPowerModes = caps.PowerModesKnown = true;
        caps.PowerModeMask = 0;
        caps.HasBattery = caps.HasDiscreteGpu = caps.HasIntegratedGpu = caps.HasNvidiaGpu = caps.HasFanControl = false;
        caps.AcpiDevices = [];
        var dashboard = new DashboardPage();
        dashboard.ApplyLanguage();
        dashboard.OnNavigatedTo();
        foreach (int width in new[] { 480, 738, 739, 819, 820, 903, 904, 975, 976, 1219, 1220, 1580 }) Layout(dashboard, width);
        Check(!Shown(dashboard.PowerModeCard) && !Shown(dashboard.FanRuleCard) && !Shown(dashboard.WinPowerDcCombo) &&
            !Shown(dashboard.MainboardCard) && !Shown(dashboard.GpuCard), "A missing capability left visible controls");
        caps.HasFanControl = caps.HasBattery = true;
        caps.PowerModeMask = 5;
        dashboard.OnNavigatedTo();
        dashboard.UpdateTelemetry(new() { BatteryPercent = 80 });
        Layout(dashboard, 992);
        Check(Shown(dashboard.PowerModeCard) && dashboard.PowerModeCombo.Items.Count == 2 &&
            dashboard.PowerModeCombo.SelectedItem is null && Shown(dashboard.FanRuleCard) &&
            Shown(dashboard.MainboardCard) && !Shown(dashboard.BatteryDivider), "Unlisted mode or extra battery divider");
        caps.PowerModeMask = 12;
        dashboard.OnNavigatedTo();
        Check(dashboard.PowerModeCombo.Items.Cast<PowerModeOption>().Select(x => x.Mode)
            .SequenceEqual([PowerMode.Quiet, PowerMode.Entertainment, PowerMode.Performance]), "Dashboard mode order");
        var settings = new SettingsPage();
        caps.AcpiQueryFailed = true;
        settings.ApplyLanguage();
        Check(!Shown(settings.VramClockRow) && !Shown(settings.GpuSensorEnhancementRow) && !Shown(settings.AcpiSection),
            "Absent graphics or unknown ACPI devices left settings rows");
        caps.AcpiQueryFailed = false;
        caps.HasIntegratedGpu = true;
        caps.AcpiDevices = [new() { DeviceId = @"ACPI\CLV0001", Status = "OK", DriverVersion = "1.0.0.9" }];
        settings.ApplyLanguage();
        Layout(settings, 932);
        Check(!Shown(settings.VramClockRow) && Shown(settings.GpuSensorEnhancementRow) && Shown(settings.AcpiSection) &&
            settings.AcpiDevicePanel.Children.Count == 1, "Single bridge or integrated-only layout was not compact");
    }

    private static bool Shown(UIElement element) => element.Visibility == Visibility.Visible;

    private static void Layout(UserControl page, int width)
    {
        var size = new Size(width, 800);
        page.Measure(size);
        page.Arrange(new Rect(size));
        page.UpdateLayout();
        page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        page.UpdateLayout();
        Check(!page.IsLoaded && PresentationSource.FromVisual(page) is null, "Page attached to desktop");
    }

    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }
}
