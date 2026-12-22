// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Services;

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

    public event EventHandler? ColorChanged;

    public int SelectedRgb { get; private set; } = 0x0000FF;

    public InlineColorPicker()
    {
        InitializeComponent();
        BuildPresets();
        Spectrum.ColorChanged += (_, _) => SyncFromSpectrum();
        HueBar.ValueChanged += (_, _) => SyncFromHue();
        ApplyColor(SelectedRgb, raiseEvent: false);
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
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
            };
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
            RBox.Text = ColorUtils.R(rgb).ToString();
            GBox.Text = ColorUtils.G(rgb).ToString();
            BBox.Text = ColorUtils.B(rgb).ToString();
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
        if (!AppEnvironment.TryParseHexColor(HexBox.Text, out var rgb))
        {
            string message = LocalizationService.Instance.TryGet("ColorPicker.InvalidHex", out var text)
                ? text : "Enter a valid #RRGGBB color.";
            SetError(HexBox, message);
            return;
        }
        ClearError(HexBox);
        ApplyColor(rgb, raiseEvent: true);
    }

    private void ChannelBox_LostFocus(object sender, RoutedEventArgs e) => NormalizeText();
    private void HexBox_LostFocus(object sender, RoutedEventArgs e) => NormalizeText();

    private void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        NormalizeText();
        e.Handled = true;
    }

    private void NormalizeText()
    {
        _updating = true;
        try
        {
            RBox.Text = ColorUtils.R(SelectedRgb).ToString();
            GBox.Text = ColorUtils.G(SelectedRgb).ToString();
            BBox.Text = ColorUtils.B(SelectedRgb).ToString();
            HexBox.Text = AppEnvironment.HexColor(SelectedRgb);
            ClearValidation();
        }
        finally { _updating = false; }
    }

    private static void SetValidation(TextBox box, bool valid)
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

    private static void SetError(TextBox box, string message)
    {
        box.ToolTip = message;
        AutomationProperties.SetHelpText(box, message);
        if (box.TryFindResource("SystemFillColorCriticalBrush") is Brush brush) box.BorderBrush = brush;
    }

    private static void ClearError(TextBox box)
    {
        box.ToolTip = null;
        box.ClearValue(AutomationProperties.HelpTextProperty);
        box.ClearValue(Control.BorderBrushProperty);
    }

    private static (double H, double S, double V) Hsv(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        return (h, s, v);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
