// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly DispatcherTimer _keyboardApplyTimer;
    private readonly DispatcherTimer _lightBarApplyTimer;

    public LightingPage()
    {
        InitializeComponent();
        _keyboardApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _keyboardApplyTimer.Tick += (_, _) =>
        {
            _keyboardApplyTimer.Stop();
            ApplyKeyboardSelection(showOsd: false);
        };
        _lightBarApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _lightBarApplyTimer.Tick += (_, _) =>
        {
            _lightBarApplyTimer.Stop();
            ApplyLightBarSelection(showOsd: false);
        };
        BuildPalette(PalettePanel, color =>
        {
            _selectedColor = color;
            SetHex(ColorHexBox, ColorPreview, color);
            UpdateKeyboardPreview();
            if (!IsPerKeyCustomEditing && !IsPerKeyBlinkEditing) ScheduleKeyboardApply();
        });
        BuildPalette(LightBarPalettePanel, color =>
        {
            _selectedLightBarColor = color;
            SetColorPreview(LightBarColorPreview, color);
            UpdateLightBarPreview();
            ApplyLightBarSelection(showOsd: false);
        }, LightBarPalette);
        KeyboardPreview.PerKeyChanged += (_, _) => ScheduleKeyboardApply();
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadFromHardware(); }
        };
        Unloaded += (_, _) => { _keyboardApplyTimer.Stop(); _lightBarApplyTimer.Stop(); };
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
        _keyboardApplyTimer.Stop();
        _lightBarApplyTimer.Stop();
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
            // Mirror the live keyboard sleep timer into settings for preview animation pause.
            saved.SleepTimerEnabled = _state.SleepTimerEnabled;
            saved.SleepTimerSeconds = _state.SleepTimerSeconds;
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

            BackendText.Text = caps.KeyboardBackend switch
            {
                KeyboardBackend.PerKey => AppServices.Loc["Lighting.Backend.PerKey"],
                KeyboardBackend.MultiZone => AppServices.Loc["Lighting.Backend.MultiZone"],
                KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone => string.Format(AppServices.Loc["Lighting.Backend.Legacy"], ZoneCount),
                _ => AppServices.Loc["Common.Unsupported"],
            };
            bool legacy = IsLegacyBackend;
            bool legacyEffects = legacy && caps.HasLegacyRgbEffects;
            EffectTitle.Visibility = legacy && !legacyEffects ? Visibility.Collapsed : Visibility.Visible;
            EffectPanel.Visibility = legacy && !legacyEffects ? Visibility.Collapsed : Visibility.Visible;
            VariantPanel.Visibility = legacy ? Visibility.Collapsed : Visibility.Visible;
            ColorPanel.Visibility = legacy ? Visibility.Collapsed : Visibility.Visible;
            PaletteLabel.Visibility = legacy ? Visibility.Collapsed : Visibility.Visible;
            PalettePanel.Visibility = legacy ? Visibility.Collapsed : Visibility.Visible;
            SpeedPanel.Visibility = legacy && !legacyEffects ? Visibility.Collapsed : Visibility.Visible;
            BrightnessSlider.Value = Math.Clamp(_state.Brightness, 0, 4);
            BrightnessValue.Text = BrightnessSlider.Value.ToString("0");
            SpeedSlider.Value = Math.Clamp(_state.Speed, 1, 3);
            SpeedValue.Text = SpeedSlider.Value.ToString("0");

            if (legacy)
            {
                _selectedEffect = legacyEffects && Enum.IsDefined(typeof(KeyboardEffect), _state.Effect)
                    ? _state.Effect
                    : KeyboardEffect.Custom;
                _selectedColor = _state.ZoneColors.ElementAtOrDefault(0) & 0xFFFFFF;
            }
            else
            {
                _selectedEffect = Enum.IsDefined(typeof(KeyboardEffect), _state.Effect) ? _state.Effect : KeyboardEffect.Wave;
            }
            if (EffectPanel.Children.Count == 0) BuildEffectRadios();
            SelectEffectRadio(_selectedEffect);
            LoadEffectSpecificUi(_selectedEffect);
            if (legacy) VariantPanel.Visibility = Visibility.Collapsed;
            BuildZoneEditors();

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

    private bool IsPerKeyBlinkEditing =>
        _selectedEffect == KeyboardEffect.Blink &&
        RbVariantCustom.IsChecked == true &&
        AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
        AppServices.Hardware.Capabilities.HasPerKeyCustomColors;

    private bool IsLegacyBackend => AppServices.Hardware.Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;

    private int ZoneCount => AppServices.Hardware.Capabilities.KeyboardBackend switch
    {
        KeyboardBackend.LegacySingleZone => 1,
        KeyboardBackend.LegacyMultiZone => 3,
        KeyboardBackend.MultiZone => Math.Clamp(AppServices.Hardware.Capabilities.MultiZoneCount, 3, 6),
        _ => 0,
    };

    private void UpdateKeyboardPreview()
    {
        if (KeyboardPreview is null) return;
        var caps = AppServices.Hardware.Capabilities;
        bool randomVariant = EffectHasVariant(_selectedEffect) && RbVariantRandom.IsChecked == true;
        bool perKey = caps.KeyboardBackend == KeyboardBackend.PerKey;
        KeyboardPreview.UpdatePreview(
            _selectedEffect,
            _selectedColor,
            (int)Math.Round(BrightnessSlider.Value),
            (int)Math.Round(SpeedSlider.Value),
            perKey,
            randomVariant);
        KeyboardPreview.ZoneCount = perKey ? 4 : Math.Max(1, ZoneCount);
        KeyboardPreview.ZoneColors = !perKey && ZoneCount > 0 ? _state.ZoneColors.ToArray() : null;
        bool perKeyEditing = IsPerKeyCustomEditing || IsPerKeyBlinkEditing;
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
        if (EffectPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.Tag is KeyboardEffect e && e == effect) is not { } rb) return;
        if (rb.IsChecked == true) return;
        bool previous = _loading;
        _loading = true;
        try { rb.IsChecked = true; }
        finally { _loading = previous; }
    }

    private void SelectLightBarRadio(LightBarEffect effect)
    {
        if (LightBarEffectPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.Tag is LightBarEffect e && e == effect) is not { } rb) return;
        if (rb.IsChecked == true) return;
        bool previous = _loading;
        _loading = true;
        try { rb.IsChecked = true; }
        finally { _loading = previous; }
    }

    private void BuildEffectRadios()
    {
        if (EffectPanel.Children.Count == 0)
        {
            var loc = AppServices.Loc;
            bool legacy = IsLegacyBackend;
            KeyboardEffect[] effects;
            if (legacy)
            {
                effects = AppServices.Hardware.Capabilities.HasLegacyRgbEffects
                    ? [KeyboardEffect.Custom, KeyboardEffect.Breathe, KeyboardEffect.Wave, KeyboardEffect.Random,
                       KeyboardEffect.FadeInOut, KeyboardEffect.Scan, KeyboardEffect.Blink]
                    : [KeyboardEffect.Custom];
            }
            else
            {
                effects =
                [
                    KeyboardEffect.Wave, KeyboardEffect.Breathe, KeyboardEffect.Scan, KeyboardEffect.Blink,
                    KeyboardEffect.Random, KeyboardEffect.Ripple, KeyboardEffect.Snake, KeyboardEffect.Fn,
                    KeyboardEffect.FadeInOut, KeyboardEffect.Custom,
                ];
            }
            foreach (var effect in effects)
            {
                string label;
                if (legacy)
                {
                    label = effect == KeyboardEffect.Custom ? loc["Lighting.LegacyEffect.Static"] : loc[$"Lighting.LegacyEffect.{effect}"];
                }
                else
                {
                    label = effect == KeyboardEffect.Custom && AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey
                        ? loc["Lighting.Effect.PerKey"]
                        : loc[$"Lighting.Effect.{effect}"];
                }
                var rb = new RadioButton
                {
                    Content = BuildEffectContent(EffectGlyph(effect), label),
                    Tag = effect,
                    GroupName = "KeyboardEffect",
                    Style = (Style)FindResource("ModeButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                rb.Checked += (s, _) =>
                {
                    if (_loading) return;
                    _selectedEffect = (KeyboardEffect)((RadioButton)s).Tag;
                    LoadEffectSpecificUi(_selectedEffect);
                    UpdateKeyboardPreview();
                    ApplyKeyboardSelection(showOsd: true);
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
                    Content = BuildEffectContent(LightBarGlyph(effect), loc[$"Lighting.LightBarEffect.{effect}"]),
                    Tag = effect,
                    GroupName = "LightBarEffect",
                    Style = (Style)FindResource("ModeButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                rb.Checked += (s, _) =>
                {
                    if (_loading) return;
                    _selectedLightBarEffect = (LightBarEffect)((RadioButton)s).Tag;
                    UpdateLightBarPreview();
                    ApplyLightBarSelection(showOsd: true);
                };
                LightBarEffectPanel.Children.Add(rb);
            }
        }
    }

    private static string EffectGlyph(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Wave => "\uE9D9",
        KeyboardEffect.Breathe => "\uE74F",
        KeyboardEffect.Blink => "\uE706",
        KeyboardEffect.Random => "\uE945",
        KeyboardEffect.Scan => "\uE721",
        KeyboardEffect.Ripple => "\uE767",
        KeyboardEffect.Snake => "\uE7C9",
        KeyboardEffect.Fn => "\uE765",
        KeyboardEffect.FadeInOut => "\uE709",
        _ => "\uE790",
    };

    private static string LightBarGlyph(LightBarEffect effect) => effect switch
    {
        LightBarEffect.Static => "\uE706",
        LightBarEffect.Breathe => "\uE74F",
        LightBarEffect.Wave => "\uE9D9",
        LightBarEffect.Random => "\uE945",
        LightBarEffect.Scan => "\uE721",
        _ => "\uE790",
    };

    private static StackPanel BuildEffectContent(string glyph, string label)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 110,
        });
        return panel;
    }

    /// <summary>Builds color swatches for 3-zone / multi-zone or legacy single-zone keyboards.</summary>
    private void BuildZoneEditors()
    {
        ZoneSwatchesPanel.Children.Clear();
        int zones = ZoneCount;
        ZoneEditPanel.Visibility = zones > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (zones <= 0) return;
        ZoneEditTitle.Text = string.Format(AppServices.Loc["Lighting.Zones"], zones);
        var borderBrush = TryFindResource("ControlStrokeColorDefaultBrush") as Brush ?? Brushes.Gray;
        var textBrush = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;
        var radius = TryFindResource("ControlCornerRadius") is CornerRadius r ? r : new CornerRadius(4);
        for (int i = 0; i < zones; i++)
        {
            int captured = i;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 6), VerticalAlignment = VerticalAlignment.Center };
            var swatch = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = radius,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = AppServices.Loc["Lighting.Color.Pick"],
            };
            SetColorPreview(swatch, _state.ZoneColors.ElementAtOrDefault(captured));
            swatch.MouseLeftButtonDown += (_, e) => { PickZoneColor(captured); e.Handled = true; };
            panel.Children.Add(swatch);
            panel.Children.Add(new TextBlock
            {
                Text = $"{AppServices.Loc["Lighting.Zone"]} {captured + 1}",
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                Foreground = textBrush,
            });
            ZoneSwatchesPanel.Children.Add(panel);
        }
    }

    private void PickZoneColor(int zone)
    {
        if (zone < 0 || zone >= _state.ZoneColors.Count) return;
        var picker = new ColorPickerWindow(_state.ZoneColors[zone]);
        if (Window.GetWindow(this) is { IsVisible: true } owner)
        {
            picker.Owner = owner;
            picker.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        if (picker.ShowDialog() == true)
        {
            _state.ZoneColors[zone] = picker.SelectedRgb & 0xFFFFFF;
            BuildZoneEditors();
            UpdateKeyboardPreview();
            ScheduleKeyboardApply();
        }
    }

    private bool EffectHasVariant(KeyboardEffect effect) =>
        effect is KeyboardEffect.Breathe or KeyboardEffect.Blink or KeyboardEffect.Ripple or KeyboardEffect.FadeInOut;

    private void LoadEffectSpecificUi(KeyboardEffect effect)
    {
        bool previous = _loading;
        _loading = true;
        try { LoadEffectSpecificUiCore(effect); }
        finally { _loading = previous; }
    }

    private void LoadEffectSpecificUiCore(KeyboardEffect effect)
    {
        if (IsLegacyBackend)
        {
            // Legacy 15-color keyboards use zone colors plus EC effect packets; no variant/color panel.
            VariantPanel.Visibility = Visibility.Collapsed;
            PerKeyPanel.Visibility = Visibility.Collapsed;
            ColorPanel.Visibility = Visibility.Collapsed;
            UpdateKeyboardPreview();
            return;
        }
        int paintColor = _selectedColor;
        VariantPanel.Visibility = EffectHasVariant(effect) ? Visibility.Visible : Visibility.Collapsed;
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
        bool perKeyBackend = AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
                             AppServices.Hardware.Capabilities.HasPerKeyCustomColors;
        bool blinkMatrixEditing = effect == KeyboardEffect.Blink && perKeyBackend && RbVariantCustom.IsChecked == true;
        PerKeyPanel.Visibility = (effect == KeyboardEffect.Custom && perKeyBackend) || blinkMatrixEditing
            ? Visibility.Visible : Visibility.Collapsed;
        if (blinkMatrixEditing) _selectedColor = paintColor;
        ColorLabel.Text = effect switch
        {
            KeyboardEffect.Fn => AppServices.Loc["Lighting.Color"],
            KeyboardEffect.Custom when perKeyBackend => AppServices.Loc["Lighting.PaintColor"],
            KeyboardEffect.Blink when blinkMatrixEditing => AppServices.Loc["Lighting.PaintColor"],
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
        LoadEffectSpecificUi(_selectedEffect);
        ScheduleKeyboardApply();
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
        var picker = new ColorPickerWindow(_selectedColor);
        if (Window.GetWindow(this) is { IsVisible: true } owner)
        {
            picker.Owner = owner;
            picker.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        if (picker.ShowDialog() == true)
        {
            _selectedColor = picker.SelectedRgb;
            SetHex(ColorHexBox, ColorPreview, _selectedColor);
            UpdateKeyboardPreview();
            if (!IsPerKeyCustomEditing && !IsPerKeyBlinkEditing) ScheduleKeyboardApply();
        }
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
            if (!IsPerKeyCustomEditing && !IsPerKeyBlinkEditing) ScheduleKeyboardApply();
        }
    }

    private void PerKeyFillButton_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < _perKeyColors.Length; i++) _perKeyColors[i] = _selectedColor & 0xFFFFFF;
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
        ScheduleKeyboardApply();
    }

    private void PerKeyClearButton_Click(object sender, RoutedEventArgs e)
    {
        Array.Clear(_perKeyColors);
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
        ScheduleKeyboardApply();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessValue is null) return;
        BrightnessValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        int b = (int)Math.Round(e.NewValue);
        bool ok = AppServices.Hardware.SetKeyboardBrightness(b);
        _state.Brightness = b;
        _state.Enabled = b > 0;
        AppServices.Settings.Current.Keyboard.Brightness = b;
        AppServices.Settings.Save();
        UpdateKeyboardPreview();
        if (IsLegacyBackend || AppServices.Hardware.Capabilities.KeyboardBackend is KeyboardBackend.MultiZone or KeyboardBackend.PerKey)
            ScheduleKeyboardApply();
        if (!ok) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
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
        if (IsLegacyBackend || AppServices.Hardware.Capabilities.KeyboardBackend is KeyboardBackend.MultiZone or KeyboardBackend.PerKey)
            ScheduleKeyboardApply();
        if (!ok) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    }

    private void ScheduleKeyboardApply()
    {
        if (_loading) return;
        _keyboardApplyTimer.Stop();
        _keyboardApplyTimer.Start();
    }

    private void ApplyKeyboardSelection(bool showOsd)
    {
        if (_loading) return;
        int brightness = (int)Math.Round(BrightnessSlider.Value);
        int speed = (int)Math.Round(SpeedSlider.Value);

        if (IsLegacyBackend)
        {
            int[] colors = ZoneCount == 1
                ? [_state.ZoneColors.ElementAtOrDefault(0)]
                : [_state.ZoneColors.ElementAtOrDefault(0), _state.ZoneColors.ElementAtOrDefault(1), _state.ZoneColors.ElementAtOrDefault(2)];
            var effect = AppServices.Hardware.Capabilities.HasLegacyRgbEffects ? _selectedEffect : KeyboardEffect.Custom;
            bool legacyOk = AppServices.Hardware.ApplyLegacyRgb(colors, brightness, brightness > 0, effect, speed);
            _state.Effect = effect;
            _state.Brightness = brightness;
            _state.Speed = speed;
            _state.Enabled = brightness > 0;
            SaveKeyboardState();
            if (legacyOk) { if (showOsd) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc["Lighting.Legacy.Applied"], OsdGlyphs.Lighting); }
            else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return;
        }

        if (IsPerKeyCustomEditing)
        {
            bool perKeyOk = AppServices.Hardware.ApplyPerKeyCustom(_perKeyColors, brightness, speed, brightness > 0);
            _state.Effect = KeyboardEffect.Custom;
            _state.Brightness = brightness;
            _state.Speed = speed;
            _state.Enabled = brightness > 0;
            _state.PerKeyColors = _perKeyColors.ToArray();
            SaveKeyboardState();
            if (perKeyOk) { if (showOsd) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc["Lighting.Effect.PerKey"], OsdGlyphs.Lighting); }
            else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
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
        _state.Enabled = brightness > 0;
        _state.PerKeyColors = _perKeyColors.ToArray();

        bool ok = AppServices.Hardware.ApplyKeyboardState(_state);
        SaveKeyboardState();
        if (ok) { if (showOsd) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc[$"Lighting.Effect.{_selectedEffect}"], OsdGlyphs.Lighting); }
        else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    }

    private void KeyboardResetButton_Click(object sender, RoutedEventArgs e)
    {
        KeyboardResetButton.IsEnabled = false;
        try
        {
            var defaults = AppServices.Hardware.ResetKeyboardDefaults();
            _perKeyColors = defaults.PerKeyColors.ToArray();
            ReloadFromHardware();
            AppServices.Osd.Show(AppServices.Loc["Lighting.Title"], AppServices.Loc["Lighting.Reset"], OsdGlyphs.Lighting);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Keyboard reset failed", ex);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        finally
        {
            KeyboardResetButton.IsEnabled = true;
        }
    }

    private void LightBarResetButton_Click(object sender, RoutedEventArgs e)
    {
        LightBarResetButton.IsEnabled = false;
        try
        {
            AppServices.Hardware.ResetLightBarDefaults();
            ReloadFromHardware();
            AppServices.Osd.Show(AppServices.Loc["Lighting.LightBar"], AppServices.Loc["Lighting.Reset"], OsdGlyphs.Lighting);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Light bar reset failed", ex);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        finally
        {
            LightBarResetButton.IsEnabled = true;
        }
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
            FluentDialog.Warn(AppServices.Loc["Lighting.SleepTimer.Invalid"]);
            return;
        }
        bool enabled = SleepToggle.IsChecked == true;
        bool ok = AppServices.Hardware.SetKeyboardSleepTimer(enabled, total);
        _state.SleepTimerEnabled = enabled;
        _state.SleepTimerSeconds = total;
        AppServices.Settings.Current.Keyboard.SleepTimerEnabled = enabled;
        AppServices.Settings.Current.Keyboard.SleepTimerSeconds = total;
        AppServices.Settings.Save();
        if (!ok) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    }

    private void LightBarBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LightBarBrightnessValue is null) return;
        LightBarBrightnessValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        UpdateLightBarPreview();
        ScheduleLightBarApply();
    }

    private void LightBarSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LightBarSpeedValue is null) return;
        LightBarSpeedValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        UpdateLightBarPreview();
        ScheduleLightBarApply();
    }

    private void ScheduleLightBarApply()
    {
        if (_loading) return;
        _lightBarApplyTimer.Stop();
        _lightBarApplyTimer.Start();
    }

    private void ApplyLightBarSelection(bool showOsd)
    {
        if (_loading) return;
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
        if (ok)
        {
            if (showOsd) AppServices.Osd.Show(AppServices.Loc["Lighting.LightBar"], AppServices.Loc[$"Lighting.LightBarEffect.{_selectedLightBarEffect}"], OsdGlyphs.Lighting);
        }
        else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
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
        s.ZoneColors = [.. _state.ZoneColors];
        s.LightBarEffect = _state.LightBarEffect;
        s.LightBarBrightness = _state.LightBarBrightness;
        s.LightBarSpeed = _state.LightBarSpeed;
        s.LightBarColor = _state.LightBarColor;
        AppServices.Settings.Save();
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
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
        KeyboardResetButton.Content = loc["Lighting.Reset"];
        KeyboardResetButton.ToolTip = loc["Lighting.ResetTip"];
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
        LightBarResetButton.Content = loc["Lighting.Reset"];
        LightBarResetButton.ToolTip = loc["Lighting.ResetTip"];
        EffectPanel.Children.Clear();
        LightBarEffectPanel.Children.Clear();
        BuildEffectRadios();
        if (!_loading)
        {
            SelectEffectRadio(_selectedEffect);
            SelectLightBarRadio(_selectedLightBarEffect);
            BuildZoneEditors();
            UpdateKeyboardPreview();
            UpdateLightBarPreview();
        }
    }
}
