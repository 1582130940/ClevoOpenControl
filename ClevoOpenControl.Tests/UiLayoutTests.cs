// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Views;

namespace ClevoOpenControl.Tests;

// Detached pages only. No Loaded events, polling, dialogs or system actions.
internal static class UiLayoutTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Layout checks require the safe-mode STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = LocalizationService.Instance;
        var previous = loc.CurrentLanguage;
        bool automatic = AppServices.Settings.Current.AutoUpdateCheck;
        try
        {
            foreach (var language in new[] { "zh-TW", "zh-CN", "en" })
            {
                loc.ApplyPreference(language);
                Limits();
                ProcessorSwitches();
                Settings();
                TextWeights();
            }
            Palette();
        }
        finally
        {
            AppServices.Settings.Current.AutoUpdateCheck = automatic;
            loc.ApplyPreference(previous);
        }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "A layout test opened a window or DCHU");
    }

    private static void Layout(UserControl page, int width)
    {
        var size = new Size(width, 800);
        page.Measure(size);
        page.Arrange(new Rect(size));
        page.UpdateLayout();
        page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        page.UpdateLayout();
        Check(!page.IsLoaded && PresentationSource.FromVisual(page) is null, "Page attached to a window");
    }

    private static void Limits()
    {
        var page = new PowerPage();
        page.ApplyLanguage();
        page.ShowPowerChannels(new() { HasPl1Pl2 = true, HasDiscreteGpu = true, HasCpuPower = true, HasGpuPower = true });
        page.GpuLimitCard.Visibility = Visibility.Visible;
        var blank = new DchuPowerProfile(new byte[13], null, null, null);
        page.ShowProfile(blank, (135, 150, 96, true));
        page.ShowRegisterLimits(120, 140, 28, 0.002, 240);
        page.ShowLivePower(new() { CpuPowerW = 22.64, GpuPowerW = 22.39, GpuPowerState = GpuPowerState.Active });
        Check(page.PkgPowerValue.Text == $"{22.64:0.##} W" && page.GpuPowerValue.Text == $"{22.39:0.##} W" &&
            page.TotalPowerValue.Text == $"{45.03:0.##} W", "Live watts lost a reading, sum or unit");
        Check(page.GpuLimitBox.Parent is Grid input && input.ColumnDefinitions.Count == 2 &&
            !input.Children.OfType<TextBlock>().Any(t => t.Text.Trim() == "W"), "The GPU input retained a standalone watt suffix");
        static GpuPowerLimitInfo Gpu(double? request) => new()
        {
            RequestedW = request,
            EnforcedW = 175,
            CurrentW = 175,
            DefaultW = 150,
            MinW = 5,
            MaxW = 175
        };
        Point Center(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), page);
        void Column(FrameworkElement title, params FrameworkElement[] values) =>
            Check(values.All(v => v.ActualWidth > 0 && Math.Abs(Center(title).X - Center(v).X) <= 1), title.Name + " shifted");
        foreach (int width in new[] { 480, 932, 992 })
        {
            page.ApplyGpuLimitInfo(Gpu(null));
            Layout(page, width);
            Column(page.Pl1Label, page.DchuPl1Value, page.FwReportedPl1Value, page.LivePl1Value);
            Column(page.Pl1InputLabel, page.Pl1Box);
            Column(page.Pl2Label, page.DchuPl2Value, page.FwReportedPl2Value, page.LivePl2Value);
            Column(page.Pl2InputLabel, page.Pl2Box);
            Column(page.Pl1TimeLabel, page.DchuPl1TimeValue, page.FwReportedPl1TimeValue, page.LivePl1TimeValue);
            Column(page.Pl1TimeInputLabel, page.Pl1TimeBox);
            Column(page.PkgPowerLabel, page.PkgPowerValue);
            Column(page.GpuPowerLabel, page.GpuPowerValue);
            Column(page.TotalPowerLabel, page.TotalPowerValue);
            Check(new[] { page.Pl1Box, page.Pl2Box, page.Pl1TimeBox, page.GpuLimitBox }.All(box =>
                    box.ActualWidth == 72 && box.ActualHeight == 32 && box.TextAlignment == TextAlignment.Center) &&
                new[] { page.PlRefreshButton, page.PlApplyButton, page.GpuRefreshButton, page.GpuApplyButton }.All(button =>
                    button.ActualWidth is >= 72 and <= 73 && button.ActualHeight == 32) &&
                Math.Abs(Center(page.Pl1Box).Y - Center(page.Pl1TimeBox).Y) <= 1, "Uneven PL editor row");
            Check(page.LivePl2TimeValue.Text == "2 ms" && page.LivePl4Value.Text == "240 W" &&
                Center(page.LivePl4Row).Y - Center(page.LivePl2TimeRow).Y >= page.LivePl2TimeValue.ActualHeight - 1 &&
                Center(page.LivePl2TimeRow).Y > Center(page.LivePl1TimeValue).Y &&
                Center(page.TotalPowerValue).Y < Center(page.PowerStatusTitle).Y && Center(page.LivePl4Row).Y < Center(page.PlTitle).Y &&
                Center(page.PlApplyButton).X > Center(page.Pl1TimeBox).X && Math.Abs(Center(page.PlApplyButton).Y - Center(page.Pl1TimeBox).Y) <= 1,
                "Expected live watts, current limits, then independent PL inputs with Save on the right");
            var divider = page.RegisterOnlyDivider;
            Check(divider.Visibility == Visibility.Visible && Math.Abs(divider.ActualWidth - page.LimitTable.ActualWidth) <= 1 &&
                Math.Abs(Center(divider).Y - Center(page.LivePl1Value).Y - (Center(page.LivePl2TimeValue).Y - Center(divider).Y)) <= 1 &&
                page.LivePl2TimeRow.ActualHeight == page.LivePl4Row.ActualHeight,
                "Register-only values must have a single full-width separator with even spacing");
            Column(page.Pl1Label, page.LivePl4Value);
            Column(page.Pl1Label, page.LivePl2TimeValue);
            Column(page.GpuCurrentLimitLabel, page.GpuCurrentLimitValue);
            Column(page.GpuDefaultLimitLabel, page.GpuDefaultLimitValue);
            Check(page.GpuRequestedLimitRow.Visibility == Visibility.Collapsed &&
                Math.Abs((Center(page.GpuCurrentLimitValue).X + Center(page.GpuDefaultLimitValue).X) / 2 - Center(page.GpuLimitCard).X) <= 1,
                "An absent GPU request left a gap");
            page.ApplyGpuLimitInfo(Gpu(160));
            Layout(page, width);
            Column(page.GpuRequestedLimitLabel, page.GpuRequestedLimitValue);
            Column(page.GpuLimitCard, page.GpuCurrentLimitLabel, page.GpuCurrentLimitValue);
            Check(new[] { page.PkgPowerValue, page.GpuPowerValue, page.TotalPowerValue, page.GpuRequestedLimitValue,
                    page.GpuCurrentLimitValue, page.GpuDefaultLimitValue }.All(value => value.FontSize == page.DchuPl1Value.FontSize),
                "Live and GPU readings must use the ordinary power value size");
            Check(page.GpuRequestedLimitRow.Visibility == Visibility.Visible && page.GpuRequestedLimitValue.Text == "160 W" &&
                page.GpuCurrentLimitValue.Text == "175 W" && page.GpuDefaultLimitValue.Text == "150 W" && page.GpuLimitBox.Text == "160",
                "The driver request, enforced ceiling and default must stay distinct");
        }
        page.ShowRegisterLimits(120, 140, 28, null, 240);
        Layout(page, 992);
        Check(page.RegisterOnlyDivider.Visibility == Visibility.Visible && page.LivePl2TimeRow.Visibility == Visibility.Collapsed &&
            page.LivePl4Row.Visibility == Visibility.Visible, "PL4 alone lost its section boundary");
        page.ShowRegisterLimits(120, 140, 28, null, null);
        Layout(page, 992);
        Check(page.RegisterOnlyDivider.Visibility == Visibility.Collapsed && page.LimitTable.RowDefinitions.Cast<RowDefinition>()
            .Skip(Grid.GetRow(page.RegisterOnlyDivider)).All(row => row.ActualHeight == 0), "Empty MSR details left a divider or gap");
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, 0, 4, 176 })
        {
            page.ApplyGpuLimitInfo(Gpu(invalid));
            Check(page.GpuRequestedLimitRow.Visibility == Visibility.Collapsed && page.GpuRequestedLimitValue.Text == "" &&
                page.GpuLimitBox.Text == "175" && !page.GpuApplyButton.IsEnabled, "Invalid GPU request became a reading or a draft");
        }
        page.GpuLimitBox.Text = "176";
        Check(!page.GpuApplyButton.IsEnabled && Equals(page.GpuLimitBox.ToolTip, "5–175 W"), "Hidden GPU range lost validation or its tip");
        page.GpuLimitBox.Text = "175";
        Check(!page.GpuApplyButton.IsEnabled, "Editing back to the unchanged fallback became a write");
        page.GpuLimitBox.Text = "150";
        Check(page.GpuApplyButton.IsEnabled && page.GpuRequestedLimitRow.Visibility == Visibility.Collapsed,
            "Editing a valid limit should not invent a driver request");
        PlDrafts(page, blank);
    }

    private static void PlDrafts(PowerPage page, DchuPowerProfile blank)
    {
        Check(page.Pl1Hint.Text == "135" && page.Pl2Hint.Text == "150" && page.Pl1TimeHint.Text == "96" &&
            page.Pl1Hint.Visibility == Visibility.Visible && page.Pl1TimeHint.Visibility == Visibility.Visible &&
            page.Pl1Box.Text == "" && page.Pl2Box.Text == "" && page.Pl1TimeBox.Text == "" && !page.PlApplyButton.IsEnabled,
            "Hints must not become drafts");
        page.Pl1Box.Text = "125";
        Layout(page, 932);
        Check(page.Pl1Hint.Visibility == Visibility.Collapsed && !page.PlApplyButton.IsEnabled, "Missing PL2 was filled silently");
        page.Pl2Box.Text = "145";
        Check(page.PlApplyButton.IsEnabled && page.TryPlInput(out _, out _, out var time, out _) && time is null,
            "A watts-only edit must not save a reported time");
        page.Pl1TimeBox.Text = "96";
        page.ShowProfile(blank, (135, 150, 96, true), blank);
        Layout(page, 932);
        Check(page.Pl1TimeHint.Visibility == Visibility.Collapsed && page.TryPlInput(out _, out _, out time, out _) && time == 96,
            "An explicitly typed supported time matching a hint must survive refresh");
        foreach (string invalid in new[] { "0", "9", "97", "129", "96.0", "96 s", "-1" })
        {
            page.Pl1TimeBox.Text = invalid;
            Check(!page.PlApplyButton.IsEnabled && page.PlApplyButton.ToolTip is string tip && tip.Contains("96"),
                "An invalid PL time must block the whole edit and explain the supported values");
        }
        page.Pl1TimeBox.Clear();
        page.Pl1Box.Clear();
        Layout(page, 932);
        Check(!page.PlApplyButton.IsEnabled && page.Pl1Hint.Visibility == Visibility.Visible && page.Pl1TimeHint.Visibility == Visibility.Visible,
            "Clearing a draft lost its hint");
        page.ShowProfile(new(new byte[13], 125, 145, 28), (135, 150, 96, true));
        Check(page.Pl1TimeBox.Text == "28" && !page.PlApplyButton.IsEnabled, "An unchanged saved time became a write");
        page.Pl1TimeBox.Text = "96";
        Check(page.PlApplyButton.IsEnabled && page.TryPlInput(out _, out _, out time, out _) && time == 96,
            "A time-only edit should be possible");
        page.Pl1TimeBox.Clear();
        Check(!page.PlApplyButton.IsEnabled && page.Pl1TimeHint.Text == "28", "Blank time must preserve the saved value");
        page.ShowProfile(new(new byte[13], 125, 145, 37.5f), (0, 0, 0, false));
        Check(page.Pl1TimeBox.Text == "" && page.Pl1TimeHint.Text == "28", "A nonstandard saved time was rounded into a preset");
        page.ShowRegisterLimits(120, 140, 32, 1, null);
        page.Pl2Box.Text = "150";
        Check(page.RegisterOnlyDivider.Visibility == Visibility.Visible && page.LivePl4Row.Visibility == Visibility.Collapsed &&
            page.LivePl2TimeValue.Text == "1 s" && page.Pl1TimeHint.Text == "32" &&
            page.TryPlInput(out _, out _, out time, out _) && time is null, "A register refresh changed a saved time or retained stale PL4");
        page.Pl1Box.Text = "151";
        Check(!page.PlApplyButton.IsEnabled, "PL1 above PL2 must still fail");
        page.Pl2Box.Text = "331";
        Check(!page.PlApplyButton.IsEnabled, "Hiding watt ranges must not remove validation");
        page.ShowProfile(null, (135, 150, 96, true));
        Check(!page.Pl1Box.IsEnabled && !page.Pl1TimeBox.IsEnabled && !page.PlApplyButton.IsEnabled,
            "Report must not replace a missing rollback snapshot");
    }

    private static void ProcessorSwitches()
    {
        var page = new PowerPage();
        var loc = AppServices.Loc;
        int clicks = 0;
        page.PStateToggle.Click += (_, _) => ++clicks;
        page.CoreUnparkRows.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler((_, _) => ++clicks));
        PowerPage.ParkingOption Parking() => (PowerPage.ParkingOption)page.CoreUnparkRows.Items[0];
        page.ApplyLanguage();
        page.CpuFeatureCard.Visibility = page.PStateRow.Visibility = page.WindowsFeaturesCard.Visibility =
            page.CoreUnparkRow.Visibility = Visibility.Visible;
        var state = new ProcessorSwitchReading(Guid.NewGuid(), 5, 5, 100, 100, [new(0, 0, 0)]);
        page.ShowProcessorSwitches(state);
        Check(page.PStateToggle.IsChecked == true && Parking().Reading.Preset == false &&
            !PowerPage.NextProcessorPreset(page.PStateToggle.IsChecked) && PowerPage.NextProcessorPreset(Parking().Reading.Preset),
            "An explicit click must invert an exact preset");
        page.ShowProcessorSwitches(state with { MinAc = 100, MinDc = 100, Parking = [new(0, 100, 100)] });
        Check(page.PStateToggle.IsChecked == false && Parking().Reading.Preset == true, "Opposite presets were not shown");
        page.ShowProcessorSwitches(state with { MinDc = 10, MaxDc = 80, Parking = [new(0, 4, 30)] });
        Layout(page, 480);
        Check(page.PStateToggle is { IsEnabled: true, IsChecked: null } && Parking().Reading is { Editable: true, Preset: null } &&
            page.PStateStatus.Text == loc.Format("Power.Policy.Mixed", "5–100%", "10–80%") &&
            Parking().Status == loc.Format("Power.Policy.Mixed", "4%", "30%"), "Mixed readings lost one power source");
        page.ShowProcessorSwitches(state with { MinAc = 15, MinDc = 15, Parking = [new(0, 30, 30)] });
        Check(page.PStateToggle is { IsEnabled: true, IsChecked: null } && Parking().Reading is { Editable: true, Preset: null } &&
            page.PStateStatus.Text == loc.Format("Power.Policy.Custom", "15–100%") &&
            Parking().Status == loc.Format("Power.Policy.Custom", "30%") && PowerPage.NextProcessorPreset(null),
            "A custom pair is neither preset and only its first click should select On");
        string target = PowerPage.WriteTarget("CPU", $"CPMINCORES1 {state.Scheme} DC");
        Check(target == $"CPU · {loc["PowerModeWindows.Dc"]}", "Raw policy ID leaked into a switch warning");
        page.ShowProcessorSwitches(state with { MinDc = null, Parking = [new(0, null, 30)] });
        Check(!page.PStateToggle.IsEnabled && !Parking().Reading.Editable && clicks == 0,
            "Incomplete readings must disable switches; rendering must never generate a click");
    }

    private static void TextWeights()
    {
        var loc = AppServices.Loc;
        var os = SystemInfoWindow.FormatOsVersion(new SystemInfoSnapshot
        {
            OsProduct = "Windows 11 Enterprise",
            OsDisplayVersion = "26H2",
            OsBuild = "26300.1000",
        }, loc);
        var row = SystemInfoWindow.CreateRow(loc["SysInfo.Os"], os);
        Check(row.Children[1] is TextBlock value && value.FontWeight == FontWeights.Normal &&
            value.Text == $"Windows 11 {loc["Os.Edition.Enterprise"]} 26H2 (26300.1000)",
            "System information changed the product name or emphasized the edition");
        var page = new DashboardPage();
        page.MuteToggle.IsChecked = true;
        page.ApplyLanguage();
        Layout(page, 992);
        Check(page.UseLayoutRounding && TextOptions.GetTextFormattingMode(page) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(page) == TextRenderingMode.ClearType &&
            TextOptions.GetTextFormattingMode(page.VolumeValue) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(page.VolumeValue) == TextRenderingMode.ClearType,
            "Page roots must enable Display/ClearType and layout rounding for their text");
        var captionSample = new TextBlock { Style = (Style)Application.Current.FindResource("CaptionTextStyle") };
        var metricSample = new TextBlock { Style = (Style)Application.Current.FindResource("MetricLabelStyle") };
        var valueSample = new TextBlock { Style = (Style)Application.Current.FindResource("MetricValueStyle") };
        Check(captionSample.FontSize == 12 && metricSample.FontSize == 13 && valueSample.FontSize == 13,
            "Small typography must stay on integer DIP sizes");
        var family = (FontFamily)Application.Current.FindResource("AppFontFamily");
        Check(family.Source.StartsWith("Segoe UI,", StringComparison.Ordinal),
            "The classic Segoe UI stack should lead before the variable fallback");
        var markdown = MarkdownRenderer.Render("## Heading");
        Check(TextOptions.GetTextFormattingMode(markdown) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(markdown) == TextRenderingMode.ClearType,
            "Markdown FlowDocument lost its ClearType settings");
        var header = new CardHeaderControl();
        Check(header.UseLayoutRounding && TextOptions.GetTextFormattingMode(header) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(header) == TextRenderingMode.ClearType,
            "Card header lost its ClearType settings");
        Check(page.VolumeValue.Text == loc["Osd.Muted"] && page.VolumeValue.FontWeight == FontWeights.Normal,
            "The mute label should not be emphasized like a numeric reading");
        page.MuteToggle.IsChecked = false;
        page.VolumeSlider.Value = 42;
        Layout(page, 992);
        Check(page.VolumeValue.Text == "42%" && page.VolumeValue.FontWeight == page.BrightnessValue.FontWeight,
            "The numeric volume did not recover its original weight");
        Check(!loc["Controls.Gpu.Apply"].EndsWith('…') && !loc["Controls.Gpu.Apply"].EndsWith('.'),
            "GPU apply action still includes trailing punctuation");
        Check(!loc["Fan.Curve.Import"].EndsWith('…') && !loc["Fan.Curve.Export"].EndsWith('…') &&
            !loc["Fan.Curve.Import"].EndsWith('.') && !loc["Fan.Curve.Export"].EndsWith('.'),
            "Fan curve actions still include trailing punctuation");
        var numericBox = new TextBox { Style = (Style)Application.Current.FindResource("NumericBoxStyle") };
        Check(numericBox.FontWeight == FontWeights.Normal, "Numeric inputs retained the redundant bold weight");
        Check(TextOptions.GetTextFormattingMode(numericBox) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(numericBox) == TextRenderingMode.ClearType && numericBox.UseLayoutRounding,
            "Numeric inputs lost Display/ClearType");
        var battery = new BatteryPage();
        battery.ApplyLanguage();
        Check(new[] { battery.BatteryManufactureValue, battery.BatteryChemistryValue, battery.BatteryManufacturerValue,
                battery.BatteryDeviceNameValue, battery.BatterySerialValue, battery.BatteryUniqueIdValue }
                .All(value => value.FontWeight == FontWeights.Normal) && battery.BatteryCyclesValue.FontWeight == FontWeights.SemiBold,
            "Battery metadata must be regular while numeric readings stay emphasized");
        var dashboard = new DashboardPage();
        dashboard.ApplyLanguage();
        Check(new[] { dashboard.BatteryStatusValue, dashboard.MemorySpecValue, dashboard.GpuIntegratedValue, dashboard.GpuDiscreteValue }
                .All(value => value.FontWeight == FontWeights.Normal) && dashboard.GpuCurrentModeValue.FontWeight == FontWeights.SemiBold,
            "Dashboard status and adapter descriptions should not match numeric emphasis");
        var about = new AboutPage();
        about.ApplyLanguage();
        Check(about.VersionValue.FontWeight == FontWeights.Normal, "Version metadata should not be bold");
    }

    private static void Palette()
    {
        var caps = AppServices.Hardware.Capabilities;
        var previous = (caps.HasKeyboardLed, caps.KeyboardBackend, caps.HasPerKeyCustomColors);
        try
        {
            caps.HasKeyboardLed = caps.HasPerKeyCustomColors = true;
            caps.KeyboardBackend = KeyboardBackend.PerKey;
            var page = new LightingPage();
            page.ApplyLanguage();
            var settings = new AppSettings();
            settings.Keyboard.Effect = KeyboardEffect.Breathe;
            double? height = null;
            foreach (bool custom in new[] { false, true, false, true })
            {
                settings.Keyboard.BreatheCustom = custom;
                page.ShowSnapshot(new LightingHardwareSnapshot(settings));
                Layout(page, 932);
                height ??= page.KeyboardCard.ActualHeight;
                Check(page.VariantPanel.Visibility == Visibility.Visible && page.ColorEditorPanel.Visibility == Visibility.Visible &&
                    page.ColorEditorPanel.ActualHeight > 0 && Math.Abs(page.KeyboardCard.ActualHeight - height.Value) <= 1 &&
                    page.ColorEditorPanel.IsEnabled == custom && page.ColorEditorPanel.IsHitTestVisible == custom,
                    "Switching between random and custom must only change palette availability");
            }
        }
        finally { (caps.HasKeyboardLed, caps.KeyboardBackend, caps.HasPerKeyCustomColors) = previous; }
    }

    private static void Settings()
    {
        var page = new SettingsPage();
        page.ApplyLanguage();
        foreach (bool automatic in new[] { true, false })
        {
            AppServices.Settings.Current.AutoUpdateCheck = automatic;
            page.OnNavigatedTo();
            Layout(page, 932);
            Check(page.OpenUpdateButton.IsEnabled && page.CheckUpdateButton.IsEnabled && page.UpdateIntervalCombo.IsEnabled == automatic,
                "Update scheduling must not gate manual actions");
            foreach (var (left, right) in new[] { (page.SetupHelperButton, page.OpenDriversButton),
                (page.OpenLogsButton, page.ExportDiagnosticsButton), (page.CheckUpdateButton, page.OpenUpdateButton),
                (page.ImportCcButton, page.CleanCcButton) })
            {
                var gap = right.TranslatePoint(new Point(), left).X - left.ActualWidth;
                Check(left.ActualHeight == 32 && right.ActualHeight == 32 && Math.Abs(left.ActualWidth - right.ActualWidth) <= 1 &&
                    Math.Abs(gap - 8) <= 1, $"Uneven Settings actions: {left.Name} {left.RenderSize}, {right.Name} {right.RenderSize}, gap {gap}");
            }
            Check(!page.ImportCcButton.IsEnabled && !page.CleanCcButton.IsEnabled && !page.CcShieldToggle.IsEnabled &&
                !Equals(page.ImportCcButton.Content, page.CleanCcButton.Content), "Preview exposed CC maintenance");
            Check(Equals(page.OpenDriversButton.ToolTip, System.IO.Path.Combine(AppEnvironment.InstallDirectory, "drivers")) &&
                Equals(page.OpenUpdateButton.ToolTip, AppEnvironment.ReleaseUrl), "Unexpected driver or release target");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
