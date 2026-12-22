// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Views;

namespace ClevoOpenControl.Tests;

// Detached roots only: no navigation, Loaded, polling, button clicks, timers or device writes.
internal static class UiLightingTemperatureTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Detached layouts require the safe-mode STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = AppServices.Loc;
        string language = loc.CurrentLanguage;
        var caps = AppServices.Hardware.Capabilities;
        var lights = (caps.HasKeyboardLed, caps.KeyboardBackend, caps.HasPerKeyCustomColors, caps.HasKeyboardSleepTimer,
            caps.HasLightBar, caps.HasLegacyRgbEffects, caps.KeyboardBrightnessMax, caps.MultiZoneCount);
        var sensors = (caps.HasCpuTemperature, caps.HasPchTemperature, caps.HasMemoryTemperature, caps.HasDiskTemperature,
            caps.HasIntegratedGpu, caps.HasDiscreteGpu, caps.HasGpuTemperature, caps.HasFanControl, caps.HasCpuFan, caps.HasGpuFan,
            caps.BoardName, caps.BoardVendor, caps.Model);
        try
        {
            foreach (string code in new[] { "zh-CN", "zh-TW", "en" })
            {
                loc.ApplyPreference(code);
                Lighting(caps);
                Temperatures(caps);
            }
        }
        finally
        {
            (caps.HasKeyboardLed, caps.KeyboardBackend, caps.HasPerKeyCustomColors, caps.HasKeyboardSleepTimer,
                caps.HasLightBar, caps.HasLegacyRgbEffects, caps.KeyboardBrightnessMax, caps.MultiZoneCount) = lights;
            (caps.HasCpuTemperature, caps.HasPchTemperature, caps.HasMemoryTemperature, caps.HasDiskTemperature,
                caps.HasIntegratedGpu, caps.HasDiscreteGpu, caps.HasGpuTemperature, caps.HasFanControl, caps.HasCpuFan, caps.HasGpuFan,
                caps.BoardName, caps.BoardVendor, caps.Model) = sensors;
            loc.ApplyPreference(language);
        }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "A detached preview opened a window or DCHU");
    }

    private static void Lighting(HardwareCapabilities caps)
    {
        caps.HasKeyboardLed = caps.HasPerKeyCustomColors = caps.HasKeyboardSleepTimer = caps.HasLightBar = true;
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        caps.KeyboardBrightnessMax = 4;
        var page = new LightingPage();
        page.ApplyLanguage();
        var settings = new AppSettings();
        var state = settings.Keyboard;
        state.Effect = KeyboardEffect.Breathe;
        state.Brightness = 3;
        state.LightBarEffect = LightBarEffect.Random;
        state.LightBarBrightness = 0;
        void Bind() => page.ShowSnapshot(new LightingHardwareSnapshot(settings));
        void CheckSections(int width)
        {
            Layout(page, width);
            // Only count card-level dividers; the keyboard picker owns its own internal divider.
            var style = (Style)page.FindResource("SectionDividerStyle");
            void CheckCard(Border card, TextBlock summary, FrameworkElement firstControl, int expected)
            {
                if (!Shown(card)) return;
                var lines = ((Panel)card.Child).Children.OfType<Border>().Where(b => Shown(b) && b.Style == style).ToArray();
                double Top(FrameworkElement item) => item.TranslatePoint(new Point(), card).Y;
                Check(lines.Length == expected && lines[0].ActualWidth > 0 && lines[0].ActualHeight > 0 &&
                    Top(summary) + summary.ActualHeight <= Top(lines[0]) && Top(lines[0]) + lines[0].ActualHeight <= Top(firstControl),
                    $"{card.Name}: missing summary divider or orphaned section divider");
            }
            CheckCard(page.KeyboardCard, page.KeyboardSummary, page.BrightnessPanel, Shown(page.EffectPanel) ? 3 : 2);
            CheckCard(page.LightBarCard, page.LightBarSummary, page.LightBarPresetTitle, Shown(page.LightBarPalettePanel) ? 4 : 3);
        }
        void Levels(int keyboard, int bar)
        {
            Check(page.KeyboardOffButton.IsEnabled == (keyboard > 0) && page.LightBarOffButton.IsEnabled == (bar > 0) &&
                page.BrightnessValue.Text == keyboard.ToString() && page.LightBarBrightnessValue.Text == bar.ToString() &&
                page.KeyboardPreview.Brightness == keyboard && page.LightBarPreviewControl.Brightness == bar,
                $"Stale draft, preview or off command at {keyboard}/{bar}");
        }
        Bind();
        Levels(3, 0);
        // No layout/dispatcher turn between changes: the buttons must follow the drafts synchronously.
        foreach (int value in new[] { 0, 4, 0, 2, 0 })
        {
            page.BrightnessSlider.Value = value;
            page.LightBarBrightnessSlider.Value = 4 - value;
            Levels(value, 4 - value);
        }
        Check(!page.KeyboardRestoreButton.IsEnabled && !page.LightBarRestoreButton.IsEnabled,
            "Passing through zero must not manufacture a restore slot");
        page.ShowAppliedKeyboard();
        Levels(3, 4);
        page.ShowAppliedBar();
        Levels(3, 0);
        CheckSections(992);
        Check(Shown(page.VariantPanel) && !Shown(page.ColorEditorPanel) && !Shown(page.LightBarColorHeader) &&
            !Shown(page.LightBarPalettePanel), "Rebinding a random variant exposed a palette");
        state.BreatheCustom = true;
        Bind();
        CheckSections(480);
        Check(Shown(page.VariantPanel) && Shown(page.ColorEditorPanel) && !Shown(page.PerKeyPanel), "Custom breathe editor");

        settings.LastLitKeyboard = state.Clone();
        settings.LastLitLightBar = new LightBarSnapshot { Brightness = 2 };
        state.Enabled = false; // Nonzero stored level is not a lit keyboard.
        state.Effect = KeyboardEffect.Custom;
        state.LightBarEffect = LightBarEffect.Scan;
        Bind();
        Levels(0, 0);
        Check(page.KeyboardRestoreButton.IsEnabled && page.LightBarRestoreButton.IsEnabled && Shown(page.PerKeyPanel) &&
            Shown(page.ColorEditorPanel) && Shown(page.LightBarPalettePanel), "Off must retain restore slots and custom editors");
        page.BrightnessSlider.Value = 2;
        page.ShowAppliedKeyboard();
        Levels(0, 0);
        state.Enabled = true;
        state.LightBarBrightness = 2;
        Bind();
        Levels(3, 2);
        Check(page.KeyboardSummary.Text.Split(AppServices.Loc["Lighting.Effect.PerKey"]).Length == 2,
            "The per-key effect name must appear only once in the summary");
        CheckSections(480);

        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        foreach (int maximum in new[] { 2, 5 })
        {
            caps.KeyboardBrightnessMax = state.Brightness = maximum;
            Bind();
            Levels(maximum, 2);
            page.BrightnessSlider.Value = 0;
            Levels(0, 2);
            CheckSections(992);
            Check(!Shown(page.SpeedPanel) && !Shown(page.EffectPanel) && !Shown(page.PerKeyPanel) && !Shown(page.ColorEditorPanel) &&
                !Shown(page.SleepTimerCard) && Grid.GetColumnSpan(page.BrightnessPanel) == 3, "White keyboard has RGB controls");
        }
        caps.KeyboardBrightnessMax = state.Brightness = 4;
        caps.HasLegacyRgbEffects = false;
        caps.KeyboardBackend = KeyboardBackend.LegacySingleZone;
        Bind();
        CheckSections(480);
        Check(Shown(page.ColorEditorPanel) && !Shown(page.ZoneEditPanel) && !Shown(page.SpeedPanel), "Single-zone editor");
        caps.HasLightBar = false;
        caps.KeyboardBackend = KeyboardBackend.MultiZone;
        caps.MultiZoneCount = 6;
        Bind();
        CheckSections(992);
        Check(Shown(page.ZoneEditPanel) && page.ZoneSwatchesPanel.Children.Count == 6 && Shown(page.ZoneFillAllButton) &&
            !Shown(page.LightBarCard) && !page.LightBarOffButton.IsEnabled, "Six-zone keyboard without a bar");
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        caps.HasPerKeyCustomColors = false;
        caps.HasLightBar = true;
        state.LightBarEffect = LightBarEffect.Random;
        Bind();
        CheckSections(480);
        Check(!Shown(page.KeyboardCard) && !Shown(page.SleepTimerCard) && !page.KeyboardOffButton.IsEnabled &&
            page.LightBarOffButton.IsEnabled, "Unconfirmed per-key hardware must not hide the bar");
        caps.HasLightBar = false;
        Bind();
        Layout(page, 480);
        Check(page.LightingPanel.DesiredSize.Height == 0, "Inactive lighting sections must not reserve space");
    }

    private static void Temperatures(HardwareCapabilities caps)
    {
        caps.HasCpuTemperature = caps.HasMemoryTemperature = caps.HasDiskTemperature = true;
        caps.HasIntegratedGpu = caps.HasDiscreteGpu = caps.HasPchTemperature = false;
        caps.HasGpuTemperature = caps.HasFanControl = caps.HasCpuFan = caps.HasGpuFan = true;
        caps.BoardName = "PRIVATE-BOARD";
        caps.BoardVendor = "PRIVATE-VENDOR";
        caps.Model = "PRIVATE-NOTEBOOK";
        var page = new TemperaturePage();
        page.ApplyLanguage();
        var s = new TelemetrySnapshot
        {
            CpuName = "PRIVATE-CPU",
            GpuName = "PRIVATE-GPU",
            CpuTemperatureC = 52,
            GpuMemoryTemperatureC = 63,
            MemoryTemperatureC = 43,
            DiskTemperatureC = 37,
        };
        page.UpdateTelemetry(s);
        Check(!Shown(page.BoardCard) && !Shown(page.CpuCoreDivider) && !Shown(page.GpuCard) &&
            !Shown(page.TrendGpuTempItem) && !Shown(page.TrendGpuFanItem), "Absent GPU or PCH sensor took space");
        static TextBlock Cell(Panel panel, int index) => (TextBlock)((Grid)panel.Children[0]).Children[index];
        Check(Cell(page.MemoryRowsPanel, 1).Text == "43 °C" && Cell(page.DiskRowsPanel, 1).Text == "37 °C", "Aggregate readings lost");

        caps.HasPchTemperature = caps.HasDiscreteGpu = true;
        s.CpuCoreTemperaturesC = [51, null, 52, 100.5, 53];
        s.MemoryModules = [new()];
        s.Disks = [new()];
        page.UpdateTelemetry(s);
        Check(Shown(page.BoardCard) && page.BoardNameText.Text == SafeModeData.BoardName &&
            page.CpuNameText.Text == SafeModeData.CpuName && page.GpuNameText.Text == SafeModeData.GpuName &&
            page.BoardTempValue.Text == AppServices.Loc["Common.NotAvailable"], "Unsafe model or invented PCH reading");
        foreach (var caption in new[] { page.CpuNameText, page.GpuNameText, page.BoardNameText })
            Check(Shown(caption) && caption.TextWrapping == TextWrapping.Wrap && caption.ToolTip is null,
                $"{caption.Name} should show the full model without a duplicate tooltip");
        Check(Shown(page.GpuMemoryTempRow) && Shown(page.CpuCoreDivider) && Shown(page.TrendGpuFanItem) &&
            Cell(page.MemoryRowsPanel, 0).Text == AppServices.Loc.Format("Temperature.MemoryModule", 1) &&
            Cell(page.DiskRowsPanel, 1).Text == AppServices.Loc["Common.NotAvailable"], "Device rows must not borrow aggregate values");
        foreach (string product in new[] { "X123-AB", "Default String", "To Be Filled By O.E.M.", "Unknown", "—" })
        {
            caps.BoardName = $"  {product}  ";
            Check(TemperaturePage.BoardCaption(caps.BoardName, safeMode: false) == product, "Firmware product was replaced or hidden");
            page.UpdateTelemetry(s);
            Check(Shown(page.BoardNameText) && page.BoardNameText.Text == SafeModeData.BoardName && page.BoardNameText.ToolTip is null,
                "Reported board product was not masked");
        }
        foreach (string missing in new[] { "", "  " })
        {
            caps.BoardName = missing;
            page.UpdateTelemetry(s);
            Check(!Shown(page.BoardNameText) && page.BoardNameText.Text.Length == 0 && Shown(page.BoardCard),
                "Missing board product must not use the vendor or notebook model, or hide the PCH sensor");
        }
        s.GpuPowerState = GpuPowerState.D3Sleep;
        s.Disks[0].Model = new string('W', 140);
        page.UpdateTelemetry(s);
        Check(!Shown(page.GpuMemoryTempRow) && page.GpuNameText.Text.Contains(AppServices.Loc["Gpu.State.D3"]) &&
            Equals(page.GpuNameText.ToolTip, AppServices.Loc["Gpu.State.PollingPausedTip"]) &&
            Equals(Cell(page.DiskRowsPanel, 0).ToolTip, s.Disks[0].Model), "Sleep state or long drive label lost");
        s.GpuPowerState = GpuPowerState.Disabled;
        page.UpdateTelemetry(s);
        Check(page.GpuNameText.Text.Contains(AppServices.Loc["Gpu.State.Disabled"]) && page.GpuNameText.ToolTip is null,
            "Disabled GPU retained a sleep tooltip");
        foreach (int width in new[] { 480, 932, 1580 })
        {
            Layout(page, width);
            double Right(FrameworkElement el) => el.TranslatePoint(new Point(el.ActualWidth, 0), page).X;
            Check(page.CpuPackageValue.ActualWidth > 0 && Math.Abs(Right(page.CpuPackageValue) - Right((TextBlock)page.CpuCorePanel.Children[1])) <= 1,
                "Package and core values drifted apart");
        }
        caps.HasDiscreteGpu = caps.HasGpuTemperature = false;
        caps.HasIntegratedGpu = true;
        s.GpuPowerState = GpuPowerState.Active;
        s.GpuTemperatureC = 48;
        page.UpdateTelemetry(s);
        Check(Shown(page.GpuCard) && Shown(page.GpuCoreTempRow) && !Shown(page.GpuMemoryTempRow) &&
            Shown(page.TrendGpuTempItem), "A live integrated GPU reading must not expose dedicated VRAM");
        caps.HasCpuTemperature = caps.HasMemoryTemperature = caps.HasDiskTemperature = false;
        caps.HasIntegratedGpu = false;
        page.UpdateTelemetry(new());
        Check(!Shown(page.CpuCard) && !Shown(page.MemoryCard) && !Shown(page.StorageCard) && Shown(page.TrendCpuFanItem) &&
            page.TemperatureTrendChart.LeftUnit == " RPM", "Fan-only chart must not claim temperature readings");
        caps.HasFanControl = false;
        page.UpdateTelemetry(new());
        Check(!Shown(page.TemperatureTrendCard) && Shown(page.BoardCard), "PCH-only page must not display an empty trend");
    }

    private static bool Shown(UIElement element) => element.Visibility == Visibility.Visible;

    private static void Layout(UserControl page, int width)
    {
        var size = new Size(width, 800);
        page.Measure(size);
        page.Arrange(new Rect(size));
        page.UpdateLayout();
        page.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        page.UpdateLayout();
        Check(!page.IsLoaded && PresentationSource.FromVisual(page) is null, "Page unexpectedly attached");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
