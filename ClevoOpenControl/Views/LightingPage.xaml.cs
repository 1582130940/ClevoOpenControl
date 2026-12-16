// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class LightingPage : UserControl
{
    private static readonly int[] PaletteColors =
    [
        0xFF0000, 0xFF7F00, 0xFFD400, 0x00FF00, 0x00FFC8, 0x00BFFF, 0x0040FF,
        0x7F00FF, 0xFF00FF, 0xFF4F9A, 0xFFFFFF, 0xFFE0B0, 0x8A2BE2, 0x39FF14, 0x00E5FF, 0xFF4500,
    ];

    private static readonly int[] LightBarPalette = [0xFF0000, 0xFFFF00, 0x80FF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0x8000FF];

    private bool _loading = true;
    private bool _initialized;
    private KeyboardState _state = new();
    private KeyboardEffect _selectedEffect = KeyboardEffect.Wave;
    private LightBarEffect _selectedLightBarEffect = LightBarEffect.Static;
    private int _selectedColor = 0x0000FF;
    private int _selectedLightBarColor = 0x0000FF;
    private int[] _perKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray();

    public LightingPage()
    {
        InitializeComponent();
        BuildPalette(PalettePanel, color => { _selectedColor = color; SetHex(ColorHexBox, ColorPreview, color); UpdateKeyboardPreview(); });
        BuildPalette(LightBarPalettePanel, color => { _selectedLightBarColor = color; SetColorPreview(LightBarColorPreview, color); UpdateLightBarPreview(); }, LightBarPalette);
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadFromHardware(); }
        };
    }

    private void BuildPalette(WrapPanel panel, Action<int> onPick, int[]? colors = null)
    {
        panel.Children.Clear();
        foreach (var color in colors ?? PaletteColors)
        {
            var button = new Button
            {
                Style = (Style)FindResource("SwatchButtonStyle"),
                Background = new SolidColorBrush(Color.FromRgb((byte)((color >> 16) & 0xFF), (byte)((color >> 8) & 0xFF), (byte)(color & 0xFF))),
                ToolTip = AppEnvironment.HexColor(color),
            };
            button.Click += (_, _) => onPick(color);
            panel.Children.Add(button);
        }
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        ReloadFromHardware();
    }

    private void ReloadFromHardware()
    {
        var caps = AppServices.Hardware.Capabilities;
        KeyboardCard.Visibility = caps.HasKeyboardLed ? Visibility.Visible : Visibility.Collapsed;
        LightBarCard.Visibility = caps.HasLightBar ? Visibility.Visible : Visibility.Collapsed;
        UnsupportedCard.Visibility = (!caps.HasKeyboardLed && !caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;

        _loading = true;
        try
        {
            _state = AppServices.Hardware.ReadKeyboardState();
            // Settings retain keyboard colors and light bar preferences as fallback when firmware reads return zero.
            var saved = AppServices.Settings.Current.Keyboard;
            if (_state.BreatheColor == 0) _state.BreatheColor = saved.BreatheColor;
            if (_state.BlinkColor == 0) _state.BlinkColor = saved.BlinkColor;
            if (_state.RippleColor == 0) _state.RippleColor = saved.RippleColor;
            if (_state.FadeColor == 0) _state.FadeColor = saved.FadeColor;
            if (_state.FnColor == 0) _state.FnColor = saved.FnColor;
            if (_state.DefaultColor == 0) _state.DefaultColor = saved.DefaultColor;
            if (_state.SleepTimerSeconds < 5) _state.SleepTimerSeconds = saved.SleepTimerSeconds >= 5 ? saved.SleepTimerSeconds : 30;
            bool persistedLightBar = caps.HasLightBar && AppServices.Hardware.LightBar.TryReadPersistedState(out _);
            if (!persistedLightBar)
            {
                _state.LightBarEffect = saved.LightBarEffect;
                _state.LightBarBrightness = saved.LightBarBrightness;
                _state.LightBarSpeed = saved.LightBarSpeed;
                _state.LightBarColor = saved.LightBarColor;
            }

            // Per-key static matrix: prefer a non-empty hardware matrix, otherwise keep the saved colors.
            if (saved.PerKeyColors is { Length: 120 }) _perKeyColors = saved.PerKeyColors.ToArray();
            if (caps.HasPerKeyCustomColors && AppServices.Hardware.TryReadPerKeyColors(out var hwColors) &&
                hwColors.Any(c => (c & 0xFFFFFF) != 0))
            {
                _perKeyColors = hwColors;
            }
            _state.PerKeyColors = _perKeyColors.ToArray();

            BackendText.Text = caps.KeyboardBackend == KeyboardBackend.PerKey ? AppServices.Loc["Lighting.Backend.PerKey"] : AppServices.Loc["Lighting.Backend.MultiZone"];
            BrightnessSlider.Value = Math.Clamp(_state.Brightness, 0, 4);
            BrightnessValue.Text = BrightnessSlider.Value.ToString("0");
            SpeedSlider.Value = Math.Clamp(_state.Speed, 1, 3);
            SpeedValue.Text = SpeedSlider.Value.ToString("0");

            _selectedEffect = Enum.IsDefined(typeof(KeyboardEffect), _state.Effect) ? _state.Effect : KeyboardEffect.Wave;
            SelectEffectRadio(_selectedEffect);
            LoadEffectSpecificUi(_selectedEffect);

            SleepToggle.IsChecked = _state.SleepTimerEnabled;
            int sec = Math.Clamp(_state.SleepTimerSeconds, 5, 43200);
            SleepHoursBox.Text = (sec / 3600).ToString();
            SleepMinutesBox.Text = ((sec / 60) % 60).ToString();
            SleepSecondsBox.Text = (sec % 60).ToString();

            _selectedLightBarEffect = _state.LightBarEffect;
            SelectLightBarRadio(_selectedLightBarEffect);
            LightBarBrightnessSlider.Value = Math.Clamp(_state.LightBarBrightness, 0, 4);
            LightBarBrightnessValue.Text = LightBarBrightnessSlider.Value.ToString("0");
            LightBarSpeedSlider.Value = Math.Clamp(_state.LightBarSpeed, 1, 3);
            LightBarSpeedValue.Text = LightBarSpeedSlider.Value.ToString("0");
            _selectedLightBarColor = _state.LightBarColor;
            SetColorPreview(LightBarColorPreview, _selectedLightBarColor);
        }
        finally
        {
            _loading = false;
            UpdateKeyboardPreview();
            UpdateLightBarPreview();
        }
    }

    private bool IsPerKeyCustomEditing =>
        _selectedEffect == KeyboardEffect.Custom &&
        AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
        AppServices.Hardware.Capabilities.HasPerKeyCustomColors;

    private void UpdateKeyboardPreview()
    {
        if (KeyboardPreview is null) return;
        var caps = AppServices.Hardware.Capabilities;
        bool randomVariant = EffectHasVariant(_selectedEffect) && RbVariantRandom.IsChecked == true;
        KeyboardPreview.UpdatePreview(
            _selectedEffect,
            _selectedColor,
            (int)Math.Round(BrightnessSlider.Value),
            (int)Math.Round(SpeedSlider.Value),
            caps.KeyboardBackend == KeyboardBackend.PerKey,
            randomVariant);
        bool perKeyEditing = IsPerKeyCustomEditing;
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, perKeyEditing);
    }

    private void UpdateLightBarPreview()
    {
        if (LightBarPreviewControl is null) return;
        LightBarPreviewControl.UpdatePreview(
            _selectedLightBarEffect,
            _selectedLightBarColor,
            (int)Math.Round(LightBarBrightnessSlider.Value),
            (int)Math.Round(LightBarSpeedSlider.Value));
    }

    private void SelectEffectRadio(KeyboardEffect effect)
    {
        if (EffectPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.Tag is KeyboardEffect e && e == effect) is { } rb)
            rb.IsChecked = true;
    }

    private void SelectLightBarRadio(LightBarEffect effect)
    {
        if (LightBarEffectPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.Tag is LightBarEffect e && e == effect) is { } rb)
            rb.IsChecked = true;
    }

    private void BuildEffectRadios()
    {
        if (EffectPanel.Children.Count == 0)
        {
            var loc = AppServices.Loc;
            foreach (var effect in new[]
                     {
                         KeyboardEffect.Wave, KeyboardEffect.Breathe, KeyboardEffect.Scan, KeyboardEffect.Blink,
                         KeyboardEffect.Random, KeyboardEffect.Ripple, KeyboardEffect.Snake, KeyboardEffect.Fn,
                         KeyboardEffect.FadeInOut, KeyboardEffect.Custom,
                     })
            {
                string label = effect == KeyboardEffect.Custom && AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey
                    ? loc["Lighting.Effect.PerKey"]
                    : loc[$"Lighting.Effect.{effect}"];
                var rb = new RadioButton
                {
                    Content = label,
                    Tag = effect,
                    GroupName = "KeyboardEffect",
                    Style = (Style)FindResource("ModeButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                };
                rb.Checked += (s, _) =>
                {
                    if (_loading) return;
                    _selectedEffect = (KeyboardEffect)((RadioButton)s).Tag;
                    LoadEffectSpecificUi(_selectedEffect);
                    UpdateKeyboardPreview();
                };
                EffectPanel.Children.Add(rb);
            }
        }
        if (LightBarEffectPanel.Children.Count == 0)
        {
            var loc = AppServices.Loc;
            foreach (var effect in new[]
                     {
                         LightBarEffect.Static, LightBarEffect.Breathe, LightBarEffect.Wave,
                         LightBarEffect.Random, LightBarEffect.Scan, LightBarEffect.Color,
                     })
            {
                var rb = new RadioButton
                {
                    Content = loc[$"Lighting.LightBarEffect.{effect}"],
                    Tag = effect,
                    GroupName = "LightBarEffect",
                    Style = (Style)FindResource("ModeButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                };
                rb.Checked += (s, _) =>
                {
                    if (_loading) return;
                    _selectedLightBarEffect = (LightBarEffect)((RadioButton)s).Tag;
                    UpdateLightBarPreview();
                };
                LightBarEffectPanel.Children.Add(rb);
            }
        }
    }

    private bool EffectHasVariant(KeyboardEffect effect) =>
        effect is KeyboardEffect.Breathe or KeyboardEffect.Blink or KeyboardEffect.Ripple or KeyboardEffect.FadeInOut;

    private void LoadEffectSpecificUi(KeyboardEffect effect)
    {
        VariantPanel.Visibility = EffectHasVariant(effect) ? Visibility.Visible : Visibility.Collapsed;
        PerKeyPanel.Visibility = effect == KeyboardEffect.Custom &&
                                 AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
                                 AppServices.Hardware.Capabilities.HasPerKeyCustomColors
            ? Visibility.Visible : Visibility.Collapsed;
        if (EffectHasVariant(effect))
        {
            bool custom = effect switch
            {
                KeyboardEffect.Breathe => _state.BreatheCustom,
                KeyboardEffect.Blink => _state.BlinkCustom,
                KeyboardEffect.Ripple => _state.RippleCustom,
                _ => _state.FadeCustom,
            };
            RbVariantRandom.IsChecked = !custom;
            RbVariantCustom.IsChecked = custom;
            _selectedColor = effect switch
            {
                KeyboardEffect.Breathe => _state.BreatheColor,
                KeyboardEffect.Blink => _state.BlinkColor,
                KeyboardEffect.Ripple => _state.RippleColor,
                _ => _state.FadeColor,
            };
        }
        else if (effect == KeyboardEffect.Fn)
        {
            _selectedColor = _state.FnColor;
        }
        else if (effect == KeyboardEffect.Custom && AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            // Keep the current paint color while editing per-key colors.
        }
        else
        {
            _selectedColor = _state.DefaultColor;
        }
        ColorLabel.Text = effect switch
        {
            KeyboardEffect.Fn => AppServices.Loc["Lighting.Color"],
            KeyboardEffect.Custom when AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey => AppServices.Loc["Lighting.PaintColor"],
            KeyboardEffect.Custom => AppServices.Loc["Lighting.DefaultColor"],
            _ => AppServices.Loc["Lighting.Color"],
        };
        SetHex(ColorHexBox, ColorPreview, _selectedColor);
        UpdateKeyboardPreview();
    }

    private void Variant_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool custom = RbVariantCustom.IsChecked == true;
        switch (_selectedEffect)
        {
            case KeyboardEffect.Breathe: _state.BreatheCustom = custom; break;
            case KeyboardEffect.Blink: _state.BlinkCustom = custom; break;
            case KeyboardEffect.Ripple: _state.RippleCustom = custom; break;
            case KeyboardEffect.FadeInOut: _state.FadeCustom = custom; break;
        }
        UpdateKeyboardPreview();
    }

    private void SetHex(TextBox box, Border preview, int color)
    {
        box.Text = AppEnvironment.HexColor(color);
        SetColorPreview(preview, color);
    }

    private static void SetColorPreview(Border preview, int color)
    {
        preview.Background = new SolidColorBrush(Color.FromRgb((byte)((color >> 16) & 0xFF), (byte)((color >> 8) & 0xFF), (byte)(color & 0xFF)));
    }

    private void ColorPreview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb((_selectedColor >> 16) & 0xFF, (_selectedColor >> 8) & 0xFF, _selectedColor & 0xFF),
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _selectedColor = (dialog.Color.R << 16) | (dialog.Color.G << 8) | dialog.Color.B;
        SetHex(ColorHexBox, ColorPreview, _selectedColor);
        UpdateKeyboardPreview();
        e.Handled = true;
    }

    private void ColorHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        if (AppEnvironment.TryParseHexColor(ColorHexBox.Text, out var rgb))
        {
            _selectedColor = rgb;
            SetColorPreview(ColorPreview, rgb);
            UpdateKeyboardPreview();
        }
    }

    private void PerKeyFillButton_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < _perKeyColors.Length; i++) _perKeyColors[i] = _selectedColor & 0xFFFFFF;
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
    }

    private void PerKeyClearButton_Click(object sender, RoutedEventArgs e)
    {
        Array.Clear(_perKeyColors);
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessValue is null) return;
        BrightnessValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        int b = (int)Math.Round(e.NewValue);
        bool ok = AppServices.Hardware.SetKeyboardBrightness(b);
        _state.Brightness = b;
        AppServices.Settings.Current.Keyboard.Brightness = b;
        AppServices.Settings.Save();
        UpdateKeyboardPreview();
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedValue is null) return;
        SpeedValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        int s = (int)Math.Round(e.NewValue);
        bool ok = AppServices.Hardware.SetKeyboardSpeed(s);
        _state.Speed = s;
        AppServices.Settings.Current.Keyboard.Speed = s;
        AppServices.Settings.Save();
        UpdateKeyboardPreview();
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ApplyEffectButton_Click(object sender, RoutedEventArgs e)
    {
        int brightness = (int)Math.Round(BrightnessSlider.Value);
        int speed = (int)Math.Round(SpeedSlider.Value);

        if (IsPerKeyCustomEditing)
        {
            bool perKeyOk = AppServices.Hardware.ApplyPerKeyCustom(_perKeyColors, brightness, speed, brightness > 0);
            _state.Effect = KeyboardEffect.Custom;
            _state.Brightness = brightness;
            _state.Speed = speed;
            _state.Enabled = brightness > 0;
            _state.PerKeyColors = _perKeyColors.ToArray();
            SaveKeyboardState();
            if (perKeyOk) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc["Lighting.Effect.PerKey"]);
            else MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _state.Effect = _selectedEffect;
        if (EffectHasVariant(_selectedEffect))
        {
            bool custom = RbVariantCustom.IsChecked == true;
            switch (_selectedEffect)
            {
                case KeyboardEffect.Breathe: _state.BreatheCustom = custom; _state.BreatheColor = _selectedColor; break;
                case KeyboardEffect.Blink: _state.BlinkCustom = custom; _state.BlinkColor = _selectedColor; break;
                case KeyboardEffect.Ripple: _state.RippleCustom = custom; _state.RippleColor = _selectedColor; break;
                case KeyboardEffect.FadeInOut: _state.FadeCustom = custom; _state.FadeColor = _selectedColor; break;
            }
        }
        else if (_selectedEffect == KeyboardEffect.Fn) _state.FnColor = _selectedColor;
        else _state.DefaultColor = _selectedColor;
        _state.Brightness = brightness;
        _state.Speed = speed;

        bool ok = AppServices.Hardware.ApplyKeyboardState(_state);
        SaveKeyboardState();
        if (ok) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc[$"Lighting.Effect.{_selectedEffect}"]);
        else MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SleepApplyButton_Click(object sender, RoutedEventArgs e)
    {
        int hours = 0, minutes = 0, seconds = 0;
        bool valid =
            int.TryParse(SleepHoursBox.Text, out hours) &&
            int.TryParse(SleepMinutesBox.Text, out minutes) &&
            int.TryParse(SleepSecondsBox.Text, out seconds) &&
            hours >= 0 && hours <= 12 && minutes is >= 0 and <= 59 && seconds is >= 0 and <= 59;
        int total = valid ? (hours * 60 + minutes) * 60 + seconds : 0;
        if (!valid || total < 5)
        {
            MessageBox.Show(AppServices.Loc["Lighting.SleepTimer.Invalid"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        bool enabled = SleepToggle.IsChecked == true;
        bool ok = AppServices.Hardware.SetKeyboardSleepTimer(enabled, total);
        _state.SleepTimerEnabled = enabled;
        _state.SleepTimerSeconds = total;
        AppServices.Settings.Current.Keyboard.SleepTimerEnabled = enabled;
        AppServices.Settings.Current.Keyboard.SleepTimerSeconds = total;
        AppServices.Settings.Save();
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void LightBarBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LightBarBrightnessValue is null) return;
        LightBarBrightnessValue.Text = e.NewValue.ToString("0");
        if (!_loading) UpdateLightBarPreview();
    }

    private void LightBarSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LightBarSpeedValue is null) return;
        LightBarSpeedValue.Text = e.NewValue.ToString("0");
        if (!_loading) UpdateLightBarPreview();
    }

    private void LightBarApplyButton_Click(object sender, RoutedEventArgs e)
    {
        int brightness = (int)Math.Round(LightBarBrightnessSlider.Value);
        int speed = (int)Math.Round(LightBarSpeedSlider.Value);
        bool ok = AppServices.Hardware.ApplyLightBar(_selectedLightBarEffect, brightness, speed, _selectedLightBarColor);
        var saved = AppServices.Settings.Current.Keyboard;
        saved.LightBarEffect = _selectedLightBarEffect;
        saved.LightBarBrightness = brightness;
        saved.LightBarSpeed = speed;
        saved.LightBarColor = _selectedLightBarColor;
        _state.LightBarEffect = _selectedLightBarEffect;
        _state.LightBarBrightness = brightness;
        _state.LightBarSpeed = speed;
        _state.LightBarColor = _selectedLightBarColor;
        AppServices.Settings.Save();
        UpdateKeyboardPreview();
        UpdateLightBarPreview();
        if (ok) AppServices.Osd.Show(AppServices.Loc["Lighting.LightBar"], AppServices.Loc[$"Lighting.LightBarEffect.{_selectedLightBarEffect}"]);
        else MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SaveKeyboardState()
    {
        var s = AppServices.Settings.Current.Keyboard;
        s.Effect = _state.Effect;
        s.Speed = _state.Speed;
        s.Brightness = _state.Brightness;
        s.Enabled = _state.Enabled;
        s.SleepTimerEnabled = _state.SleepTimerEnabled;
        s.SleepTimerSeconds = _state.SleepTimerSeconds;
        s.PerKeyColors = _perKeyColors.ToArray();
        s.BreatheCustom = _state.BreatheCustom; s.BreatheColor = _state.BreatheColor;
        s.BlinkCustom = _state.BlinkCustom; s.BlinkColor = _state.BlinkColor;
        s.RippleCustom = _state.RippleCustom; s.RippleColor = _state.RippleColor;
        s.FadeCustom = _state.FadeCustom; s.FadeColor = _state.FadeColor;
        s.FnColor = _state.FnColor;
        s.DefaultColor = _state.DefaultColor;
        s.LightBarEffect = _state.LightBarEffect;
        s.LightBarBrightness = _state.LightBarBrightness;
        s.LightBarSpeed = _state.LightBarSpeed;
        s.LightBarColor = _state.LightBarColor;
        AppServices.Settings.Save();
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Lighting.Title"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Lighting.Unsupported"];
        KeyboardTitle.Text = loc["Lighting.Keyboard"];
        BrightnessLabel.Text = loc["Lighting.Brightness"];
        SpeedLabel.Text = loc["Lighting.Speed"];
        EffectTitle.Text = loc["Lighting.Effect"];
        RbVariantRandom.Content = loc["Lighting.Variant.Random"];
        RbVariantCustom.Content = loc["Lighting.Variant.Custom"];
        PerKeyHint.Text = loc["Lighting.PerKey.Hint"];
        PerKeyFillButton.Content = loc["Lighting.PerKey.Fill"];
        PerKeyClearButton.Content = loc["Lighting.PerKey.Clear"];
        ColorLabel.Text = loc["Lighting.Color"];
        ColorPreview.ToolTip = loc["Lighting.Color.Pick"];
        PaletteLabel.Text = loc["Lighting.Palette"];
        ApplyEffectButton.Content = loc["Lighting.Apply"];
        SleepTitle.Text = loc["Lighting.SleepTimer"];
        SleepHoursLabel.Text = loc["Lighting.SleepTimer.Hours"];
        SleepMinutesLabel.Text = loc["Lighting.SleepTimer.Minutes"];
        SleepSecondsLabel.Text = loc["Lighting.SleepTimer.Seconds"];
        SleepApplyButton.Content = loc["Lighting.SleepTimer.Apply"];
        LightBarTitle.Text = loc["Lighting.LightBar"];
        LightBarEffectTitle.Text = loc["Lighting.Effect"];
        LightBarBrightnessLabel.Text = loc["Lighting.Brightness"];
        LightBarSpeedLabel.Text = loc["Lighting.Speed"];
        LightBarColorLabel.Text = loc["Lighting.Color"];
        LightBarColorHint.Text = loc["Lighting.LightBar.PaletteNote"];
        LightBarApplyButton.Content = loc["Lighting.Apply"];
        EffectPanel.Children.Clear();
        LightBarEffectPanel.Children.Clear();
        BuildEffectRadios();
        if (!_loading)
        {
            SelectEffectRadio(_selectedEffect);
            SelectLightBarRadio(_selectedLightBarEffect);
            UpdateKeyboardPreview();
            UpdateLightBarPreview();
        }
    }
}
