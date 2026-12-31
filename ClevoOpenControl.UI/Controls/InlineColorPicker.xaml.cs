// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Services;
using Windows.System;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Inline HSV color picker: spectrum, hue strip, quick presets and editable R/G/B/HEX fields.
/// Used directly inside pages so color selection does not require a modal dialog.
/// </summary>
public partial class InlineColorPicker : UserControl
{
    private static readonly int[] Presets =
    [
        0xFF0000, 0xFF7F00, 0xFFD400, 0x00FF00,
        0x00FFC8, 0x00BFFF, 0x0040FF, 0x7F00FF,
        0xFF00FF, 0xFF4F9A, 0xFFFFFF, 0xFFE0B0,
        0x8A2BE2, 0x39FF14, 0x00E5FF, 0xFF4500,
    ];

    private bool _updating;
    private bool _visualEnabled = true;
    private readonly HashSet<TextBox> _invalidFields = new();

    public event EventHandler? ColorChanged;

    public int SelectedRgb { get; private set; } = 0x0000FF;

    public InlineColorPicker()
    {
        InitializeComponent();
        BuildPresets();
        Spectrum.ColorChanged += (_, _) => SyncFromSpectrum();
        HueBar.ValueChanged += (_, _) => SyncFromHue();
        ApplyColor(SelectedRgb, raiseEvent: false);
        IsEnabledChanged += (_, _) => UpdateDisabledVisual();
        UpdateDisabledVisual();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Explicitly applies the interactive state from the owner panel. Relying on IsEnabledChanged
    /// alone can miss inherited changes when the picker is built inside a disabled panel.
    /// </summary>
    public void SetEnabledVisual(bool enabled)
    {
        _visualEnabled = enabled;
        UpdateDisabledVisual();
    }

    private void UpdateDisabledVisual()
    {
        bool enabled = IsEnabled && _visualEnabled;
        double opacity = enabled ? 1 : 0.4;
        Spectrum.Opacity = opacity;
        HueBar.Opacity = opacity;
        PreviewSwatch.Opacity = opacity;
        RLabel.Opacity = GLabel.Opacity = BLabel.Opacity = HexLabel.Opacity = opacity;
        Spectrum.IsHitTestVisible = enabled;
        HueBar.IsHitTestVisible = enabled;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ThemeApplied -= OnThemeApplied;
        ThemeService.ThemeApplied += OnThemeApplied;
        UpdateDisabledVisual();
        RefreshValidationBrushes();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ThemeService.ThemeApplied -= OnThemeApplied;

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(RefreshValidationBrushes);

    private void RefreshValidationBrushes()
    {
        foreach (var box in _invalidFields)
            box.BorderBrush = ErrorBrush(box);
    }

    private void BuildPresets()
    {
        PresetPanel.Children.Clear();
        foreach (int color in Presets)
        {
            string hex = AppEnvironment.HexColor(color);
            var button = new Button
            {
                Style = ThemeResources.Style("SwatchButtonStyle"),
                Background = new SolidColorBrush(RgbColor(color)),
                Width = 24,
                Height = 24,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 8),
            };
            ToolTipService.SetToolTip(button, hex);
            AutomationProperties.SetName(button, hex);
            button.Click += (_, _) => ApplyColor(color, raiseEvent: true);
            PresetPanel.Children.Add(button);
        }
    }

    /// <summary>Sets the displayed/selected color without raising <see cref="ColorChanged"/>.</summary>
    public void SetColor(int rgb) => ApplyColor(rgb & 0xFFFFFF, raiseEvent: false);

    private void ApplyColor(int rgb, bool raiseEvent)
    {
        rgb &= 0xFFFFFF;
        bool changed = rgb != SelectedRgb;
        _updating = true;
        try
        {
            SelectedRgb = rgb;
            var (h, s, v) = Hsv(rgb);
            Spectrum.Hue = h;
            Spectrum.Saturation = s;
            Spectrum.Value = v;
            HueBar.Value = h;
            RBox.Text = ColorUtils.R(rgb).ToString(CultureInfo.InvariantCulture);
            GBox.Text = ColorUtils.G(rgb).ToString(CultureInfo.InvariantCulture);
            BBox.Text = ColorUtils.B(rgb).ToString(CultureInfo.InvariantCulture);
            HexBox.Text = AppEnvironment.HexColor(rgb);
            PreviewSwatch.Background = new SolidColorBrush(RgbColor(rgb));
            ClearValidation();
        }
        finally { _updating = false; }
        if (raiseEvent && changed) ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncFromSpectrum()
    {
        if (_updating) return;
        ApplyColor(Spectrum.CurrentRgb, raiseEvent: true);
    }

    private void SyncFromHue()
    {
        if (_updating) return;
        Spectrum.Hue = HueBar.Value;
        ApplyColor(Spectrum.CurrentRgb, raiseEvent: true);
    }

    private void ChannelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        bool rOk = int.TryParse(RBox.Text, out int r) && r is >= 0 and <= 255;
        bool gOk = int.TryParse(GBox.Text, out int g) && g is >= 0 and <= 255;
        bool bOk = int.TryParse(BBox.Text, out int b) && b is >= 0 and <= 255;
        SetValidation(RBox, rOk);
        SetValidation(GBox, gOk);
        SetValidation(BBox, bOk);
        if (!rOk || !gOk || !bOk) return;
        ClearValidation();
        ApplyColor((r << 16) | (g << 8) | b, raiseEvent: true);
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
            string message = LocalizationService.Instance.TryGet("ColorPicker.InvalidHex", out var textValue)
                ? textValue : "Enter a valid #RRGGBB color.";
            SetError(HexBox, message);
            return;
        }
        ClearError(HexBox);
        ApplyColor(rgb, raiseEvent: true);
    }

    private void ChannelBox_LostFocus(object sender, RoutedEventArgs e) => NormalizeText();
    private void HexBox_LostFocus(object sender, RoutedEventArgs e) => NormalizeText();

    private void Box_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        NormalizeText();
        e.Handled = true;
    }

    private void NormalizeText()
    {
        _updating = true;
        try
        {
            RBox.Text = ColorUtils.R(SelectedRgb).ToString(CultureInfo.InvariantCulture);
            GBox.Text = ColorUtils.G(SelectedRgb).ToString(CultureInfo.InvariantCulture);
            BBox.Text = ColorUtils.B(SelectedRgb).ToString(CultureInfo.InvariantCulture);
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            ClearValidation();
        }
        finally { _updating = false; }
    }

    private void SetValidation(TextBox box, bool valid)
    {
        if (valid) ClearError(box);
        else SetError(box, "0–255");
    }

    private void ClearValidation()
    {
        ClearError(RBox);
        ClearError(GBox);
        ClearError(BBox);
        ClearError(HexBox);
    }

    private void SetError(TextBox box, string message)
    {
        ToolTipService.SetToolTip(box, message);
        AutomationProperties.SetHelpText(box, message);
        _invalidFields.Add(box);
        box.BorderBrush = ErrorBrush(box);
    }

    private void ClearError(TextBox box)
    {
        ToolTipService.SetToolTip(box, null);
        box.ClearValue(AutomationProperties.HelpTextProperty);
        box.ClearValue(Control.BorderBrushProperty);
        _invalidFields.Remove(box);
    }

    private static Brush ErrorBrush(TextBox box) =>
        ThemeResources.Brush(box, "SystemFillColorCriticalBrush", Color.FromArgb(255, 0xC4, 0x2B, 0x1C));

    private static (double H, double S, double V) Hsv(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        return (h, s, v);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromArgb(255, ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
