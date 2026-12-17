// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Inline HSV colour picker: spectrum, hue strip, quick presets and editable R/G/B/HEX fields.
/// Used directly inside pages so colour selection does not require a modal dialog.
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
            var button = new Button
            {
                Style = (Style)FindResource("SwatchButtonStyle"),
                Background = new SolidColorBrush(RgbColor(color)),
                ToolTip = AppEnvironment.HexColor(color),
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
            };
            button.Click += (_, _) => ApplyColor(color, raiseEvent: true);
            PresetPanel.Children.Add(button);
        }
    }

    /// <summary>Sets the displayed/selected colour without raising <see cref="ColorChanged"/>.</summary>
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
        if (!int.TryParse(RBox.Text, out int r) || !int.TryParse(GBox.Text, out int g) || !int.TryParse(BBox.Text, out int b))
            return;
        if (r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255) return;
        ApplyColor((r << 16) | (g << 8) | b, raiseEvent: true);
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (!AppEnvironment.TryParseHexColor(HexBox.Text, out var rgb)) return;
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
        }
        finally { _updating = false; }
    }

    private static (double H, double S, double V) Hsv(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        return (h, s, v);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
