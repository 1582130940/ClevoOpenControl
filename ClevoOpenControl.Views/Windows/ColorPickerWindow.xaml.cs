// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class ColorPickerWindow : FluentWindow
{
    private static readonly int[] Presets =
    [
        0xFF0000, 0xFF7F00, 0xFFD400, 0x00FF00, 0x00FFC8, 0x00BFFF, 0x0040FF,
        0x7F00FF, 0xFF00FF, 0xFF4F9A, 0xFFFFFF, 0xFFE0B0, 0x8A2BE2, 0x39FF14, 0x00E5FF, 0xFF4500,
    ];

    private bool _updating;

    public int SelectedRgb { get; private set; }

    public ColorPickerWindow(int initialRgb)
    {
        InitializeComponent();
        DialogPlacement.Prepare(this);
        SelectedRgb = initialRgb & 0xFFFFFF;
        ApplyTexts();
        BuildPresets();
        LoadColor(SelectedRgb);
        Spectrum.ColorChanged += (_, _) => SyncFromSpectrum();
        HueBar.ValueChanged += (_, _) => SyncFromHue();
    }

    private void ApplyTexts()
    {
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["ColorPicker.Title"];
        HueLabel.Text = loc["ColorPicker.Hue"];
        PreviewLabel.Text = loc["ColorPicker.Preview"];
        HexLabel.Text = loc["ColorPicker.Hex"];
        HexError.Text = loc["ColorPicker.InvalidHex"];
        PresetsLabel.Text = loc["ColorPicker.Presets"];
        OkButton.Content = loc["Common.OK"];
        CancelButton.Content = loc["Common.Cancel"];
    }

    private void BuildPresets()
    {
        PresetPanel.Children.Clear();
        foreach (int color in Presets)
        {
            string hex = AppEnvironment.HexColor(color);
            var button = new Button
            {
                Style = (Style)FindResource("SwatchButtonStyle"),
                Background = new SolidColorBrush(RgbColor(color)),
                ToolTip = hex,
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(button, hex);
            button.Click += (_, _) => LoadColor(color);
            PresetPanel.Children.Add(button);
        }
    }

    private void LoadColor(int rgb)
    {
        _updating = true;
        try
        {
            SelectedRgb = rgb & 0xFFFFFF;
            var (h, s, v) = Hsv(SelectedRgb);
            Spectrum.Hue = h;
            Spectrum.Saturation = s;
            Spectrum.Value = v;
            HueBar.Value = h;
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            UpdateVisuals();
        }
        finally { _updating = false; }
    }

    private void SyncFromSpectrum()
    {
        if (_updating) return;
        _updating = true;
        try
        {
            SelectedRgb = Spectrum.CurrentRgb;
            HueBar.Value = Spectrum.Hue;
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            UpdateVisuals();
        }
        finally { _updating = false; }
    }

    private void SyncFromHue()
    {
        if (_updating) return;
        _updating = true;
        try
        {
            Spectrum.Hue = HueBar.Value;
            SelectedRgb = Spectrum.CurrentRgb;
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            UpdateVisuals();
        }
        finally { _updating = false; }
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (!AppEnvironment.TryParseHexColor(HexBox.Text, out var rgb))
        {
            SetHexValidity(false);
            return;
        }
        _updating = true;
        try
        {
            SelectedRgb = rgb;
            var (h, s, v) = Hsv(rgb);
            Spectrum.Hue = h;
            Spectrum.Saturation = s;
            Spectrum.Value = v;
            HueBar.Value = h;
            UpdateVisuals();
        }
        finally { _updating = false; }
    }

    private void HexBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_updating || AppEnvironment.TryParseHexColor(HexBox.Text, out _)) return;
        _updating = true;
        try
        {
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            UpdateVisuals();
        }
        finally { _updating = false; }
    }

    private void SetHexValidity(bool valid)
    {
        OkButton.IsEnabled = valid;
        if (valid)
        {
            HexError.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(HexBox, string.Empty);
            HexBox.ToolTip = null;
            HexBox.ClearValue(Control.BorderBrushProperty);
            return;
        }
        string message = AppServices.Loc["ColorPicker.InvalidHex"];
        HexError.Text = message;
        HexError.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(HexBox, message);
        HexBox.ToolTip = message;
        if (HexBox.TryFindResource("SystemFillColorCriticalBrush") is Brush brush) HexBox.BorderBrush = brush;
    }

    private void UpdateVisuals()
    {
        PreviewSwatch.Background = new SolidColorBrush(RgbColor(SelectedRgb));
        RgbText.Text = $"R {ColorUtils.R(SelectedRgb)}   G {ColorUtils.G(SelectedRgb)}   B {ColorUtils.B(SelectedRgb)}";
        SetHexValidity(true);
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static (double H, double S, double V) Hsv(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        return (h, s, v);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
