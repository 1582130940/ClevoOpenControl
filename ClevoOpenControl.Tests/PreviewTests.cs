// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Xml.Linq;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class PreviewTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Offline previews require the safe-mode STA test runner");
        UnsupportedControlsStartHidden();
        PowerPolicyControls();
        MissingDevicesTakeNoSpace();
        WhiteLevels(2, 0);
        WhiteLevels(5, 0x4000);
        foreach (int zones in new[] { 1, 3, 4, 5, 6 }) ZoneColors(zones);
        PerKeyColors();
        Check(DchuProtocol.LoadedPath is null, "A preview must not load the DCHU transport");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    // Inspect real markup without loading BAML, constructing pages or dispatching Loaded.
    private static XDocument Markup(string page)
    {
        using var stream = typeof(PreviewTests).Assembly.GetManifestResourceStream($"Preview.{page}.xaml")
            ?? throw new InvalidOperationException($"Missing {page} preview markup");
        return XDocument.Load(stream);
    }

    private static XElement Named(XContainer root, string id) =>
        root.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == id);

    private static void UnsupportedControlsStartHidden()
    {
        CheckCards("Lighting", "KeyboardCard", "LightBarCard", "SleepTimerCard", "ZoneEditPanel", "PerKeyPanel", "VariantPanel");
        CheckCards("Dashboard", "GpuSwitchCard", "GpuActivityPanel");
        CheckCards("Cooling", "NoiselessCard", "FanOffsetCard", "TurboFanCard");
        CheckCards("Power", "PlCard", "GpuLimitCard", "CpuFeatureCard", "WindowsFeaturesCard", "MaxFreqSection",
            "PStateRow", "EppRow", "CoreUnparkRow", "PowerGroup", "PowerStatusCard", "LivePowerCard");

        static void CheckCards(string page, params string[] names)
        {
            var markup = Markup(page);
            foreach (string id in names)
                Check((string?)Named(markup, id).Attribute("Visibility") == "Collapsed",
                    $"{page}.{id} exposed without capability confirmation");
        }
    }

    private static void PowerPolicyControls()
    {
        var page = Markup("Power");
        var template = page.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == "PolicyRowTemplate");
        foreach (string id in new[] { "EppRows", "MaxFreqRows" })
            Check((string?)Named(page, id).Attribute("ItemTemplate") == "{StaticResource PolicyRowTemplate}",
                $"{id} must use the per-class editor");

        var sliders = template.Descendants().Where(e => e.Name.LocalName == "Slider").ToArray();
        Check(sliders.Length == 2, "Each processor class needs separate AC and DC sliders");
        foreach (string source in new[] { "Ac", "Dc" })
        {
            Check(template.Descendants().Any(e => e.Name.LocalName == "TextBlock" &&
                (string?)e.Attribute("Text") == $"{{Binding {source}Label}}"), $"Missing visible {source} power-source label");
            var slider = sliders.Single(s => (string?)s.Attribute("Value") ==
                $"{{Binding {source}Position, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}}");
            var box = template.Descendants().Single(e => e.Name.LocalName == "TextBox" &&
                (string?)e.Attribute("Text") == $"{{Binding {source}, UpdateSourceTrigger=PropertyChanged}}");
            Check((string?)slider.Attribute("Minimum") == "0" && (string?)slider.Attribute("Maximum") == "{Binding LastPosition}" &&
                  (string?)slider.Attribute("TickFrequency") == "1" && (string?)slider.Attribute("IsSnapToTickEnabled") == "True" &&
                  (string?)slider.Attribute("AutomationProperties.Name") == $"{{Binding {source}Label}}" &&
                  (string?)slider.Attribute("Grid.Row") == (string?)box.Attribute("Grid.Row") && slider.Parent == box.Parent &&
                  (string?)slider.Parent?.Attribute("IsEnabled") == "{Binding Reading.Editable}",
                $"{source} slider and text must share an editable row on the legal position grid");
        }
        foreach (string id in new[] { "PState", "CoreUnpark" })
        {
            var toggle = Named(page, id + "Toggle");
            Check(toggle.Name.LocalName == "ToggleSwitch" && (string?)toggle.Attribute("Click") == id + "Toggle_Click" &&
                (string?)toggle.Attribute("IsEnabled") == (id == "PState" ? "False" : "{Binding Reading.Editable, FallbackValue=False}") && (string?)toggle.Attribute("Grid.Column") == "1" &&
                toggle.Attribute("Checked") is null && toggle.Attribute("Unchecked") is null &&
                (string?)Named(page, id + "Status").Attribute("TextWrapping") == "Wrap",
                $"{id} must show the actual status and commit only on an explicit click");
        }

        Check(!template.Descendants().Any(e => e.Name.LocalName == "Button") &&
            new[] { "EppApplyButton", "MaxFreqApplyButton" }.All(name => (string?)Named(page, name).Attribute("Click") == "PolicyApply_Click"),
            "Use one Apply action per policy, not a per-class copy command");
        var hint = page.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == "LimitHint");
        Check(hint.Descendants().Any(e => (string?)e.Attribute("Binding") == "{Binding IsKeyboardFocusWithin}" &&
            (string?)e.Attribute("Value") == "False"), "Do not paint a gray value over the caret in an empty editor");
        var table = Named(page, "LimitTable");
        var inputs = Named(page, "LimitActions");
        Check(!table.Descendants().Any(e => e.Name.LocalName is "TextBox" or "Button"), "Readings must not contain PL edits");
        foreach (string name in new[] { "Pl1", "Pl2", "Pl1Time" })
        {
            var header = Named(table, name + "Label");
            var editor = Named(inputs, name + "Box");
            var label = Named(inputs, name + "InputLabel");
            var cell = editor.Parent!;
            var column = (string?)header.Attribute("Grid.Column");
            Check(column is not null && (string?)cell.Attribute("Grid.Column") == (string?)label.Attribute("Grid.Column") &&
                new[] { "Dchu", "FwReported", "Live" }.All(prefix =>
                    (string?)Named(table, prefix + name + "Value").Attribute("Grid.Column") == column),
                $"{name} needs aligned readings and its own labelled editor");
            Check(editor.Name.LocalName == "TextBox" && Named(cell, name + "Hint").Name.LocalName == "TextBlock" &&
                editor.Attribute("Text") is null, $"{name} placeholder cannot be an input value");
        }

        // Use the safe plan and class ceilings, not a Windows policy query or a page handler.
        using var hardware = new HardwareService(new SettingsService());
        var caps = hardware.Capabilities;
        caps.IsSafeMode = caps.HasEppControl = caps.HasMaxFrequencyControl = true;
        caps.ProcessorClasses = ProcessorFrequencyService.SafeModeClasses();
        var rows = hardware.ReadProcessorPolicies();
        Check(rows.Count == 4 && rows.All(r => r.Editable), "Expected EPP and frequency for both CPU classes");
        foreach (var row in rows)
        {
            var range = row.Range!.Value;
            int maximum = row.Kind == ProcessorPolicyKind.Epp ? 100 :
                caps.ProcessorClasses.Single(c => c.EfficiencyClass == row.EfficiencyClass).MaxMhz;
            var slider = new Slider();
            slider.SetBinding(Slider.MaximumProperty, new Binding(nameof(range.LastPosition)) { Source = range });
            slider.Value = slider.Maximum;
            Check(!slider.IsLoaded && range.ValueAt((int)slider.Value) == maximum &&
                  (row.Kind == ProcessorPolicyKind.Epp ? row.Ac != row.Dc : range.ValueAt(0) == 0 && range.ValueAt(1) == range.Min),
                $"Wrong preview grid for {row.Kind} class {row.EfficiencyClass}");
        }

        // Even if both plans are dynamic and both allow parking, their numeric values differ.
        var mixed = new ProcessorSwitchReading(rows[0].Scheme, 5, 10, 100, 80, [new(0, 4, 30)]);
        Check(mixed is { DynamicMixed: true, Dynamic: null, Parking: [{ Mixed: true, Preset: null }] },
            "Mixed readings cannot select either preset");
        CheckMixed($"{mixed.MinAc}–{mixed.MaxAc}%", $"{mixed.MinDc}–{mixed.MaxDc}%");
        CheckMixed($"{mixed.Parking[0].Ac}%", $"{mixed.Parking[0].Dc}%");

        static void CheckMixed(string ac, string dc)
        {
            string status = LocalizationService.Instance.Format("Power.Policy.Mixed", ac, dc);
            Check(status.Contains(ac) && status.Contains(dc), "Mixed status omitted the AC or DC value");
        }
    }

    private static void MissingDevicesTakeNoSpace()
    {
        // Exercise the UI converter and layout in isolation, not the dashboard's system polling.
        var caps = new HardwareCapabilities
        {
            IsSafeMode = true,
            HasIntegratedGpu = true,
            HasDiscreteGpu = false,
            HasKeyboardLed = false,
            KeyboardBackend = KeyboardBackend.None,
            DiscreteGpuName = "STALE-GPU",
            Model = "PRIVATE-MODEL",
        };
        var panel = new AdaptiveCardPanel();
        var keyboard = new KeyboardLightingPreview();
        var bar = new Border { Height = 40 };
        var fan = new Border { Height = 40 };
        var discrete = new Border { Height = 40 };
        var integrated = new Border { Height = 40 };
        Add(keyboard, nameof(caps.HasKeyboardLed));
        Add(bar, nameof(caps.HasLightBar));
        Add(fan, nameof(caps.HasFanControl));
        Add(discrete, nameof(caps.HasDiscreteGpu));
        Add(integrated, nameof(caps.HasIntegratedGpu));
        var size = new Size(1200, 200);
        panel.Measure(size);
        panel.Arrange(new Rect(size));
        Check(new FrameworkElement[] { keyboard, bar, fan, discrete }.All(c =>
                c.Visibility == Visibility.Collapsed && c.ActualWidth == 0) && integrated.ActualWidth == size.Width,
            "Missing lighting, fans and dGPU must leave no empty columns beside the integrated GPU");

        void Add(FrameworkElement card, string capability)
        {
            card.SetBinding(UIElement.VisibilityProperty, new Binding(capability)
            {
                Source = caps,
                Converter = new ClevoOpenControl.Themes.BoolToVisibilityConverter(),
            });
            panel.Children.Add(card);
        }
    }

    private static HardwareService PreviewKeyboard(int type, int zones = 0, uint flags = 0)
    {
        var hardware = new HardwareService(new SettingsService());
        var caps = hardware.Capabilities;
        caps.IsSafeMode = caps.IsClevoPlatform = caps.HasDchu = true;
        caps.HasPackageChannel = type is 7 or 3;
        caps.HasPerKeyCustomColors = type == 3;
        caps.KeyboardBackend = CapabilityRules.Keyboard(type, caps.HasDchu, caps.HasPackageChannel, caps.HasPerKeyCustomColors);
        caps.HasKeyboardLed = caps.KeyboardBackend != KeyboardBackend.None;
        caps.KeyboardBrightnessMax = CapabilityRules.BrightnessSteps(caps.KeyboardBackend, flags);
        caps.HasKeyboardSleepTimer = CapabilityRules.HasTimer(caps.KeyboardBackend, [1, 0, 0, 30]);
        caps.LegacyRgbKeyboard = caps.HasLegacyRgbEffects = caps.KeyboardBackend is
            KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;
        caps.LegacyRgbZoneCount = caps.LegacyRgbKeyboard ? zones : 0;
        caps.MultiZoneCount = caps.KeyboardBackend == KeyboardBackend.MultiZone ? zones : 0;
        return hardware;
    }

    private static void WhiteLevels(int maximum, uint flags)
    {
        using var hardware = PreviewKeyboard(1, flags: flags);
        int steps = hardware.Capabilities.KeyboardBrightnessMax;
        Check(steps == maximum && !hardware.ApplyKeyboardSpeedAndSave(2) &&
              !hardware.ApplyKeyboardSleepTimerAndSave(true, 30), "White keyboards only support brightness");
        var preview = new KeyboardLightingPreview
        {
            ZoneColors = [0xFF0000, 0x00FF00],
            EditingPerKey = true,
            PerKeyColors = new int[120],
            RandomVariant = true,
            PreviewEffect = KeyboardEffect.Wave,
        };
        preview.UpdateWhitePreview(maximum + 1, steps);
        Check(preview.Brightness == maximum && preview is
        {
            ColorRgb: 0xFFFFFF, Speed: 1, PreviewEffect: KeyboardEffect.Custom, ZoneCount: 1, ZoneColors: null,
            IsPerKey: false, RandomVariant: false, EditingPerKey: false, PerKeyColors: null
        },
            $"White {maximum}-step preview retained RGB controls or clipped brightness");
        preview.UpdateWhitePreview(-1, steps);
        Check(preview.Brightness == 0 && Borders(preview).All(c => c != Colors.White && c.A == 255),
            "Off must have only unlit borders");
        int previous = 0;
        for (int level = 1; level <= maximum; level++)
        {
            Check(hardware.ApplyKeyboardAndSave(new KeyboardState { Brightness = level }), "White preview edit failed");
            var state = hardware.ReadLightingSnapshot().Keyboard;
            Check(state.Enabled && state.Brightness == level, $"White mock lost level {level}/{maximum}");
            preview.UpdateWhitePreview(state.Brightness, steps);
            var color = Borders(preview).Distinct().Single();
            Check(color is { R: 255, G: 255, B: 255 } && color.A > previous,
                $"Expected a distinct, brighter white at {level}/{maximum}");
            previous = color.A;
        }
    }

    // Keep RGB previews static: UpdatePreview/SetPerKeyEditing consult system animation
    // preferences, and the animated Blink path can request a live hardware frame.
    private static void ZoneColors(int zones)
    {
        // CC3 single/three-zone controllers have no package channel; modern boards use 4–6 zones.
        using var hardware = PreviewKeyboard(zones switch { 1 => 6, 3 => 2, _ => 7 }, zones);
        var caps = hardware.Capabilities;
        int[] palette = [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF];
        var original = hardware.ReadKeyboardState();
        Check(hardware.ApplyKeyboardAndSave(new KeyboardState
        {
            Effect = KeyboardEffect.Custom,
            Brightness = 4,
            ZoneColors = [.. palette],
        }), $"Failed to edit {zones} simulated zones");
        var state = hardware.ReadLightingSnapshot().Keyboard;
        Check(state.Effect == KeyboardEffect.Custom && state.ZoneColors.Take(zones).SequenceEqual(palette.Take(zones)) &&
              state.ZoneColors.Skip(zones).SequenceEqual(original.ZoneColors.Skip(zones)),
            "A zone edit must only change colors on the simulated keyboard");
        var preview = new KeyboardLightingPreview
        {
            PreviewEffect = state.Effect,
            Brightness = state.Brightness,
            IsPerKey = caps.HasPerKeyCustomColors,
            ZoneCount = caps.LegacyRgbKeyboard ? caps.LegacyRgbZoneCount : caps.MultiZoneCount,
            ZoneColors = [.. state.ZoneColors],
            ColorRgb = 0xFFFFFF,
        };
        var colors = Borders(preview).Select(Rgb).ToHashSet();
        Check(colors.SetEquals(palette.Take(zones)), $"Expected only the first {zones} zone colors");
    }

    private static void PerKeyColors()
    {
        using var hardware = PreviewKeyboard(3);
        int[] matrix = Enumerable.Repeat(0x0000FF, 120).ToArray();
        matrix[0] = 0xFF0000;
        matrix[1] = 0x00FF00;
        Check(hardware.ApplyKeyboardAndSave(new KeyboardState
        {
            Effect = KeyboardEffect.Custom,
            Brightness = 4,
            PerKeyColors = matrix,
        }), "Failed to edit the simulated per-key keyboard");
        var state = hardware.ReadLightingSnapshot().Keyboard;
        Check(state.Effect == KeyboardEffect.Custom && state.PerKeyColors.SequenceEqual(matrix),
            "The simulated 120-LED matrix did not round-trip");
        var preview = new KeyboardLightingPreview
        {
            PreviewEffect = state.Effect,
            Brightness = state.Brightness,
            IsPerKey = hardware.Capabilities.HasPerKeyCustomColors,
            EditingPerKey = true,
            PerKeyColors = state.PerKeyColors,
            ColorRgb = 0xFFFFFF,
        };
        var colors = Borders(preview).Select(Rgb).ToArray();
        Check(colors.Count(c => c == 0xFF0000) == 1 && colors.Count(c => c == 0x00FF00) == 1 &&
              colors.Count(c => c == 0x0000FF) == colors.Length - 2, "Per-key edits must affect individual keys only");
    }

    private static int Rgb(Color color) => (color.R << 16) | (color.G << 8) | color.B;

    private static Color[] Borders(KeyboardLightingPreview preview)
    {
        // Measure and arrange only a detached visual. Inspect its vector drawing, not screen pixels.
        preview.DataContext = new HardwareCapabilities { IsSafeMode = true, Model = "PRIVATE-MODEL", BoardName = "PRIVATE-BOARD" };
        var size = new Size(800, 260);
        preview.Measure(size);
        preview.Arrange(new Rect(size));
        var drawing = VisualTreeHelper.GetDrawing(preview) ?? throw new InvalidOperationException("Missing keyboard drawing");
        Check(!preview.IsLoaded && VisualTreeHelper.GetChildrenCount(preview) == 0 && preview.ToolTip is null &&
              string.IsNullOrEmpty(AutomationProperties.GetName(preview)) && string.IsNullOrEmpty(AutomationProperties.GetHelpText(preview)),
            "Keyboard preview must not expose model labels or other text");
        var colors = Shapes(drawing).Select(d => d.Pen?.Brush)
            .OfType<SolidColorBrush>().Select(b => b.Color).ToArray();
        Check(colors.Length > 2, "Missing keyboard key outlines");
        return colors;

        static IEnumerable<GeometryDrawing> Shapes(Drawing drawing) => drawing switch
        {
            DrawingGroup group => group.Children.SelectMany(Shapes),
            GeometryDrawing shape => [shape],
            _ => throw new InvalidOperationException("Expected only blank key shapes, not text or images"),
        };
    }
}
