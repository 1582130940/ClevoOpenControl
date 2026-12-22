// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Controls;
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
        state.BreatheColor = 0x123456;
        state.Brightness = 3;
        state.LightBarEffect = LightBarEffect.Random;
        state.LightBarBrightness = 0;
        state.LightBarColorsByEffect[LightBarEffect.Static] = 0xFFFF00;
        state.LightBarColorsByEffect[LightBarEffect.Scan] = 0xFF0000;
        state.LightBarColorsByEffect[LightBarEffect.Breathe] = 0x00FF00;
        Check(!Shown(page.LightBarColorHeader) && !Shown(page.LightBarPalettePanel) && !page.LightBarPalettePanel.IsEnabled,
            "A detected bar must wait for its snapshot before showing the palette");
        void Bind() => page.ShowSnapshot(new LightingHardwareSnapshot(settings));
        void CheckSections(int width)
        {
            Layout(page, width);
            var style = (Style)page.FindResource("SectionDividerStyle");
            double Top(FrameworkElement item) => item.TranslatePoint(new Point(), page.LightingPanel).Y;
            double Bottom(FrameworkElement item) => Top(item) + item.ActualHeight;
            void Gap(FrameworkElement before, FrameworkElement after) =>
                Check(Top(after) - Bottom(before) >= 12, $"{before.Name} and {after.Name} overlap or lack group spacing at {width}");
            IEnumerable<Border> Dividers(DependencyObject root)
            {
                if (root is Border border && border.Style == style) yield return border;
                foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                    foreach (var divider in Dividers(child)) yield return divider;
            }
            void CheckCard(Border card, TextBlock summary, FrameworkElement firstControl)
            {
                var children = ((Panel)summary.Parent).Children;
                var boundary = Dividers(card).SingleOrDefault();
                Check(boundary is not null && Shown(boundary) && boundary.ActualWidth > 0 && boundary.ActualHeight > 0 &&
                    children.IndexOf(boundary) == children.IndexOf(summary) + 1 &&
                    Bottom(summary) <= Top(boundary) && Bottom(boundary) <= Top(firstControl),
                    $"{card.Name}: only the summary and controls should be separated");
            }
            if (Shown(page.KeyboardCard))
            {
                CheckCard(page.KeyboardCard, page.KeyboardSummary, page.BrightnessPanel);
                FrameworkElement previous = page.BrightnessSlider;
                if (Shown(page.EffectPanel))
                {
                    Gap(page.BrightnessSlider, page.EffectTitle);
                    Gap(page.SpeedSlider, page.EffectTitle);
                    previous = Shown(page.VariantPanel) ? page.VariantPanel : page.EffectPanel;
                }
                foreach (var editor in new FrameworkElement[] { page.ZoneEditPanel, page.PerKeyPanel, page.ColorEditorPanel }.Where(Shown))
                {
                    Gap(previous, editor);
                    previous = editor;
                }
                Gap(previous, page.KeyboardOffButton);
            }
            if (!Shown(page.LightBarCard)) return;
            CheckCard(page.LightBarCard, page.LightBarSummary, page.LightBarPresetTitle);
            Check(Equals(page.LightBarPresetApplyButton.Content, AppServices.Loc["Common.Apply"]) &&
                page.LightBarPresetApplyButton.ActualWidth == 72 && page.LightBarPresetCombo.ActualHeight == 32 &&
                Math.Abs(Bottom(page.LightBarPresetCombo) - Bottom(page.LightBarPresetApplyButton)) <= 1,
                "Light bar preset selection and Apply are not aligned");
            if (Shown(page.SleepTimerCard))
                Check(new[] { page.SleepHoursBox, page.SleepMinutesBox, page.SleepSecondsBox }.All(box =>
                    box.ActualWidth == 72 && box.ActualHeight == 32 && Math.Abs(Top(box) - Top(page.SleepApplyButton)) <= 1) &&
                    page.SleepSecondsLabel.TranslatePoint(new Point(page.SleepSecondsLabel.ActualWidth, 0), page.SleepApplyButton).X <= -6,
                    "Sleep inputs overlap Apply or differ in size");
            Check(new[] { page.LightBarOffButton, page.LightBarRestoreButton, page.LightBarResetButton }.All(button =>
                button.ActualHeight == 32 && Math.Abs(button.ActualWidth - page.LightBarOffButton.ActualWidth) <= 1),
                "Light bar actions should use equal sizes even for longer translations");
            Gap(page.LightBarPresetCombo, page.LightBarBrightnessLabel);
            Gap(page.LightBarBrightnessSlider, page.LightBarEffectTitle);
            Gap(page.LightBarSpeedSlider, page.LightBarEffectTitle);
            CheckBarPalette();
            Gap(page.LightBarEffectPanel, page.LightBarColorHeader);
            Gap(page.LightBarPalettePanel, page.LightBarRestoreButton);

            bool adjacent = Shown(page.KeyboardCard) && Math.Abs(Top(page.KeyboardCard) - Top(page.LightBarCard)) <= 1;
            if (width >= 1280 && Shown(page.KeyboardCard)) Check(adjacent, "Wide lighting cards should be side by side");
            if (adjacent)
            {
                Check(Math.Abs(Top(page.BrightnessLabel) - Top(page.LightBarBrightnessLabel)) <= 1 &&
                    (!Shown(page.EffectPanel) || (Math.Abs(Top(page.SpeedLabel) - Top(page.LightBarSpeedLabel)) <= 1 &&
                        Math.Abs(Top(page.EffectTitle) - Top(page.LightBarEffectTitle)) <= 1)),
                    $"Lighting controls do not align across the cards at {width}");
            }
            else
            {
                Check(Math.Abs(page.LightBarPreviewControl.ActualHeight - page.LightBarPreviewControl.MinHeight) <= 1,
                    "A stacked or standalone bar retained keyboard preview space");
            }
        }
        void CheckBarPalette()
        {
            var preview = page.LightBarPreviewControl;
            bool editable = preview.PreviewEffect == LightBarEffect.Static;
            foreach (Panel panel in new Panel[] { page.LightBarColorHeader, page.LightBarPalettePanel })
            {
                Check(Shown(panel) && panel.ActualHeight > 0 && panel.IsEnabled == editable &&
                    panel.IsHitTestVisible == editable && (editable ? panel.Opacity == 1 : panel.Opacity is > 0 and < 1) &&
                    (KeyboardNavigation.GetTabNavigation(panel) != KeyboardNavigationMode.None) == editable,
                    $"Wrong light-bar palette layout or input for {preview.PreviewEffect}");
            }
            Check(page.LightBarPalettePanel.Children.Count == 7 && page.LightBarPalettePanel.Children.Cast<Button>().All(
                button => button.IsEnabled == editable && button.IsHitTestVisible == editable),
                $"Wrong light-bar swatch count or enabled state for {preview.PreviewEffect}");
            Check(page.LightBarSummary.Text.Contains(AppEnvironment.HexColor(preview.ColorRgb)) == editable,
                $"Only Static should advertise a selectable color in the summary: {preview.PreviewEffect}");
        }
        InlineColorPicker CheckPalette(bool editable)
        {
            var panel = page.ColorEditorPanel;
            var picker = page.KeyboardColorPickerHost.Content as InlineColorPicker
                ?? throw new InvalidOperationException("An RGB keyboard must have a picker even on its first random effect");
            Check(Shown(panel) && picker.ActualHeight > 0 && !string.IsNullOrWhiteSpace(page.ColorLabel.Text) &&
                panel.IsEnabled == editable && panel.IsHitTestVisible == editable && picker.HexBox.IsEnabled == editable &&
                picker.Spectrum.IsHitTestVisible == editable && (editable ? panel.Opacity == 1 : panel.Opacity is > 0 and < 1),
                $"Keyboard palette has the wrong layout, input or disabled state for {caps.KeyboardBackend}/{page.KeyboardPreview.PreviewEffect}");
            return picker;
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
        CheckSections(1280);
        CheckSections(800);
        CheckSections(992);
        var picker = CheckPalette(false);
        double paletteHeight = page.ColorEditorPanel.ActualHeight;
        Check(Shown(page.VariantPanel) && picker.SelectedRgb == state.BreatheColor,
            "Random keyboard breathe must retain the inactive keyboard palette");

        // The detached bar changes only its draft. Keep the same space and static selection
        // through every effect, including Scan which has a separate firmware color slot.
        double barPaletteHeight = page.LightBarColorHeader.ActualHeight + page.LightBarPalettePanel.ActualHeight;
        foreach (var effect in Enum.GetValues<LightBarEffect>().Append(LightBarEffect.Static))
        {
            page.LightBarEffectPanel.Children.OfType<RadioButton>().Single(b => Equals(b.Tag, effect)).IsChecked = true;
            Layout(page, 992);
            CheckBarPalette();
            Check(page.LightBarPreviewControl.PreviewEffect == effect &&
                Math.Abs(page.LightBarColorHeader.ActualHeight + page.LightBarPalettePanel.ActualHeight - barPaletteHeight) <= 1 &&
                page.LightBarColorPreview.Background is SolidColorBrush { Color: { R: 255, G: 255, B: 0 } },
                $"Bar effect {effect} resized the palette or lost the static swatch");
            if (effect is LightBarEffect.Static or LightBarEffect.Scan)
                Check(page.LightBarPreviewControl.ColorRgb == state.LightBarColorsByEffect[effect],
                    $"Wrong remembered preview color for {effect}");
        }
        page.ShowAppliedBar();
        CheckBarPalette();
        Check(page.LightBarPreviewControl.PreviewEffect == LightBarEffect.Random, "A bar rollback did not restore the palette state");

        // Detached variant changes update only the draft. Even a synthetic TextChanged while disabled
        // must not replace its color when custom editing resumes.
        var variants = page.VariantPanel.Children.OfType<RadioButton>();
        var random = variants.Single(button => button.IsChecked == true);
        var custom = variants.Single(button => button.IsChecked == false);
        custom.IsChecked = true;
        Layout(page, 992);
        CheckPalette(true);
        Check(Math.Abs(page.ColorEditorPanel.ActualHeight - paletteHeight) <= 1, "Toggling the variant resized the palette");
        picker.HexBox.Text = "#ABCDEF";
        Check(page.KeyboardPreview.ColorRgb == 0xABCDEF, "Custom color did not reach the keyboard draft");
        random.IsChecked = true;
        CheckPalette(false);
        picker.HexBox.Text = "#654321";
        custom.IsChecked = true;
        Check(CheckPalette(true).SelectedRgb == 0xABCDEF && page.KeyboardPreview.ColorRgb == 0xABCDEF,
            "A disabled color event overwrote the custom draft");

        foreach (var effect in new[] { KeyboardEffect.Random, KeyboardEffect.Wave })
        {
            state.Effect = effect;
            Bind();
            Layout(page, 992);
            Check(CheckPalette(false).SelectedRgb == state.DefaultColor && !Shown(page.VariantPanel) &&
                Math.Abs(page.ColorEditorPanel.ActualHeight - paletteHeight) <= 1, $"Stale or missing palette for {effect}");
        }
        state.Effect = KeyboardEffect.Breathe;
        state.BreatheCustom = true;
        Bind();
        CheckSections(480);
        Check(Shown(page.VariantPanel) && CheckPalette(true).SelectedRgb == state.BreatheColor && !Shown(page.PerKeyPanel),
            "Custom breathe must reload its own color from the new snapshot");

        settings.LastLitKeyboard = state.Clone();
        settings.LastLitLightBar = new LightBarSnapshot { Brightness = 2 };
        state.Enabled = false; // Nonzero stored level is not a lit keyboard.
        state.Effect = KeyboardEffect.Custom;
        state.LightBarEffect = LightBarEffect.Scan;
        Bind();
        Levels(0, 0);
        Check(page.KeyboardRestoreButton.IsEnabled && page.LightBarRestoreButton.IsEnabled && Shown(page.PerKeyPanel) &&
            Shown(page.ColorEditorPanel) && Shown(page.LightBarPalettePanel) && !page.LightBarPalettePanel.IsEnabled,
            "Off must retain restore slots and the disabled Scan palette");
        page.BrightnessSlider.Value = 2;
        page.ShowAppliedKeyboard();
        Levels(0, 0);
        state.Enabled = true;
        state.LightBarBrightness = 2;
        Bind();
        Levels(3, 2);
        Check(page.KeyboardSummary.Text.Split(AppServices.Loc["Lighting.Effect.PerKey"]).Length == 2,
            "The per-key effect name must appear only once in the summary");
        CheckSections(1580);
        CheckSections(480);

        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        foreach (int maximum in new[] { 2, 5 })
        {
            caps.KeyboardBrightnessMax = state.Brightness = maximum;
            Bind();
            Levels(maximum, 2);
            page.BrightnessSlider.Value = 0;
            Levels(0, 2);
            CheckSections(1280);
            Check(!Shown(page.SpeedPanel) && !Shown(page.EffectPanel) && !Shown(page.PerKeyPanel) && !Shown(page.ColorEditorPanel) &&
                !Shown(page.SleepTimerCard) && Grid.GetColumnSpan(page.BrightnessPanel) == 3, "White keyboard has RGB controls");
        }
        caps.KeyboardBrightnessMax = state.Brightness = 4;
        caps.HasLegacyRgbEffects = false;
        caps.KeyboardBackend = KeyboardBackend.LegacySingleZone;
        Bind();
        CheckSections(480);
        CheckSections(1280);
        CheckPalette(true);
        Check(!Shown(page.ZoneEditPanel) && !Shown(page.SpeedPanel), "Single-zone editor");
        caps.KeyboardBackend = KeyboardBackend.MultiZone;
        caps.MultiZoneCount = 6;
        state.Effect = KeyboardEffect.Random;
        Bind();
        CheckSections(1280);
        CheckPalette(false);
        Check(!Shown(page.ZoneEditPanel), "Random must disable the palette without exposing zone controls");
        state.Effect = KeyboardEffect.Custom;
        Bind();
        CheckSections(1280);
        CheckPalette(true);
        caps.HasLightBar = false;
        Bind();
        CheckSections(1280);
        Check(Shown(page.ZoneEditPanel) && page.ZoneSwatchesPanel.Children.Count == 6 && Shown(page.ZoneFillAllButton) &&
            !Shown(page.LightBarCard) && !Shown(page.LightBarColorHeader) && !Shown(page.LightBarPalettePanel) &&
            !page.LightBarOffButton.IsEnabled, "Six-zone keyboard without a bar");
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        caps.HasPerKeyCustomColors = false;
        caps.HasLightBar = true;
        state.LightBarEffect = LightBarEffect.Random;
        Bind();
        CheckSections(1280);
        CheckSections(480);
        Check(!Shown(page.KeyboardCard) && !Shown(page.ColorEditorPanel) && !Shown(page.SleepTimerCard) &&
            !page.KeyboardOffButton.IsEnabled && page.LightBarOffButton.IsEnabled, "Unconfirmed per-key hardware must not hide the bar");
        caps.HasKeyboardLed = caps.HasLightBar = false;
        caps.HasPerKeyCustomColors = true; // A stale backend alone must not advertise a palette.
        Bind();
        Layout(page, 480);
        Check(!Shown(page.ColorEditorPanel) && page.LightingPanel.DesiredSize.Height == 0,
            "Inactive lighting sections must not reserve space");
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
        Check(!Shown(page.BoardCard) && page.CpuCorePanel.Children.Count == 0 && !Shown(page.GpuCard) &&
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
        var dividerStyle = (Style)page.FindResource("SectionDividerStyle");
        Check(!((Panel)page.CpuCard.Child).Children.OfType<Border>().Any(b => b.Style == dividerStyle) &&
            !page.TemperatureTrendBody.Children.OfType<Border>().Any(b => b.Style == dividerStyle),
            "The package, core rows and trend legend should use spacing rather than rules");
        Check(Shown(page.GpuMemoryTempRow) && page.CpuCorePanel.Children.Count > 0 && Shown(page.TrendGpuFanItem) &&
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
