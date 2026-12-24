// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;
using Windows.System;
using Windows.UI;

namespace ClevoOpenControl.Views;

public partial class ColorPickerWindow : Window, IDialogResult
{
    private static readonly int[] Presets =
    [
        0xFF0000, 0xFF7F00, 0xFFD400, 0x00FF00, 0x00FFC8, 0x00BFFF, 0x0040FF,
        0x7F00FF, 0xFF00FF, 0xFF4F9A, 0xFFFFFF, 0xFFE0B0, 0x8A2BE2, 0x39FF14, 0x00E5FF, 0xFF4500,
    ];

    private bool _updating;
    private bool _hexBoxInvalid;

    public int SelectedRgb { get; private set; }

    public bool? DialogResult { get; set; }

    public ColorPickerWindow(int initialRgb)
    {
        InitializeComponent();
        WindowHelper.Configure(this, 520, 460, 0, 0,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true, titleBar: DialogTitleBar);
        SelectedRgb = initialRgb & 0xFFFFFF;
        ApplyTexts();
        BuildPresets();
        LoadColor(SelectedRgb);
        Spectrum.ColorChanged += (_, _) => SyncFromSpectrum();
        HueBar.ValueChanged += (_, _) => SyncFromHue();
        WindowHelper.FitHeightToContent(this, RootGrid, minHeight: 320);
        RootGrid.Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            RefreshHexValidationBrush();
        };
        RootGrid.Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
        Closed += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(RefreshHexValidationBrush);

    private void RefreshHexValidationBrush()
    {
        if (_hexBoxInvalid)
            HexBox.BorderBrush = HexErrorBrush();
        else
            HexBox.ClearValue(Control.BorderBrushProperty);
    }

    private Brush HexErrorBrush() =>
        ThemeResources.Brush(HexBox, "SystemFillColorCriticalBrush", Color.FromArgb(255, 0xC4, 0x2B, 0x1C));

    public async Task<bool?> ShowDialogAsync(Window? owner = null) => await WindowHelper.ShowDialogAsync(this, owner);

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
            var style = ThemeResources.Style("SwatchButtonStyle");
            var button = new Button
            {
                Style = style,
                Background = new SolidColorBrush(RgbColor(color)),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (style is null)
            {
                button.Width = 24;
                button.Height = 24;
                button.MinWidth = 0;
                button.MinHeight = 0;
                button.Padding = new Thickness(0);
                button.CornerRadius = new CornerRadius(4);
                button.BorderThickness = new Thickness(1);
                button.BorderBrush = ThemeResources.Brush(button, "ControlStrokeColorDefaultBrush", Color.FromArgb(255, 0xD5, 0xD5, 0xD5));
            }
            ToolTipService.SetToolTip(button, hex);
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
        string text = HexBox.Text ?? string.Empty;
        string upper = text.ToUpperInvariant();
        if (!string.Equals(text, upper, StringComparison.Ordinal))
        {
            int caret = HexBox.SelectionStart;
            _updating = true;
            try
            {
                HexBox.Text = upper;
                HexBox.SelectionStart = Math.Min(caret, upper.Length);
            }
            finally { _updating = false; }
            text = upper;
        }
        if (!AppEnvironment.TryParseHexColor(text, out var rgb))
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
        _hexBoxInvalid = !valid;
        OkButton.IsEnabled = valid;
        if (valid)
        {
            HexError.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(HexBox, string.Empty);
            ToolTipService.SetToolTip(HexBox, null);
            HexBox.ClearValue(Control.BorderBrushProperty);
            return;
        }
        string message = AppServices.Loc["ColorPicker.InvalidHex"];
        HexError.Text = message;
        HexError.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(HexBox, message);
        ToolTipService.SetToolTip(HexBox, message);
        HexBox.BorderBrush = HexErrorBrush();
    }

    private void UpdateVisuals()
    {
        PreviewSwatch.Background = new SolidColorBrush(RgbColor(SelectedRgb));
        RgbText.Text = $"R {ColorUtils.R(SelectedRgb)}   G {ColorUtils.G(SelectedRgb)}   B {ColorUtils.B(SelectedRgb)}";
        SetHexValidity(true);
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelButton_Click(sender, new RoutedEventArgs());
        }
        else if (e.Key == VirtualKey.Enter && OkButton.IsEnabled)
        {
            e.Handled = true;
            OkButton_Click(sender, new RoutedEventArgs());
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static (double H, double S, double V) Hsv(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        return (h, s, v);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromArgb(255, ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
