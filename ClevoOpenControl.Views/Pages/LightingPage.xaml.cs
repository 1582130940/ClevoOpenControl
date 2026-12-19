// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public sealed class LightBarPresetOption
{
    public string Key { get; init; } = string.Empty;
    public LightBarEffect Effect { get; init; }
    public int Brightness { get; init; }
    public int Speed { get; init; }
    public int Color { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class LightingPage : UserControl
{
    private static readonly int[] PaletteColors =
    [
        0xFF0000, 0xFF7F00, 0xFFD400, 0x00FF00, 0x00FFC8, 0x00BFFF, 0x0040FF,
        0x7F00FF, 0xFF00FF, 0xFF4F9A, 0xFFFFFF, 0xFFE0B0, 0x8A2BE2, 0x39FF14, 0x00E5FF, 0xFF4500,
    ];

    private static readonly int[] LightBarPalette = [0xFF0000, 0xFFFF00, 0x80FF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0x8000FF];

    private static readonly (string Key, LightBarEffect Effect, int Brightness, int Speed, int Color)[] LightBarPresetSpecs =
    [
        ("Night", LightBarEffect.Static, 1, 2, 0x0000FF),
        ("Aurora", LightBarEffect.Wave, 2, 2, 0x00FFFF),
        ("Pulse", LightBarEffect.Breathe, 3, 2, 0x00FF00),
        ("Alert", LightBarEffect.Scan, 4, 3, 0xFF0000),
    ];

    private readonly List<LightBarPresetOption> _lightBarPresets = [];

    private bool _loading = true;
    private bool _initialized;
    private KeyboardState _state = new();
    private KeyboardEffect _selectedEffect = KeyboardEffect.Wave;
    private LightBarEffect _selectedLightBarEffect = LightBarEffect.Static;
    private int _selectedColor = 0x0000FF;
    private int _selectedLightBarColor = 0x0000FF;
    private int _selectedZone;
    private readonly List<Border> _zoneSwatches = [];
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
        BuildPalette(LightBarPalettePanel, color =>
        {
            _selectedLightBarColor = color;
            RememberLightBarColor(color);
            SetColorPreview(LightBarColorPreview, color);
            UpdateLightBarPreview();
            ApplyLightBarSelection(showOsd: false);
        }, LightBarPalette);
        InitializeLightBarPresets();
        PopulatePerKeyRows();
        KeyboardColorPicker.ColorChanged += KeyboardColorPicker_ColorChanged;
        KeyboardPreview.PerKeyChanged += (_, _) => ScheduleKeyboardApply();
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadFromHardware(); }
        };
        Unloaded += (_, _) =>
        {
            // Flush a pending debounced edit instead of dropping it when navigating away.
            if (_keyboardApplyTimer.IsEnabled)
            {
                _keyboardApplyTimer.Stop();
                ApplyKeyboardSelection(showOsd: false);
            }
            else _keyboardApplyTimer.Stop();
            if (_lightBarApplyTimer.IsEnabled)
            {
                _lightBarApplyTimer.Stop();
                ApplyLightBarSelection(showOsd: false);
            }
            else _lightBarApplyTimer.Stop();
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
        _keyboardApplyTimer.Stop();
        _lightBarApplyTimer.Stop();
        var caps = AppServices.Hardware.Capabilities;
        KeyboardCard.Visibility = caps.HasKeyboardLed ? Visibility.Visible : Visibility.Collapsed;
        LightBarCard.Visibility = caps.HasLightBar ? Visibility.Visible : Visibility.Collapsed;
        SleepTimerCard.Visibility = caps.HasKeyboardSleepTimer ? Visibility.Visible : Visibility.Collapsed;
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
            // Mirror the live keyboard sleep timer and light-bar colors into settings under the
            // settings lock so background saves never serialize a half-mutated dictionary.
            AppServices.Settings.Update(s =>
            {
                var kb = s.Keyboard;
                kb.SleepTimerEnabled = _state.SleepTimerEnabled;
                kb.SleepTimerSeconds = _state.SleepTimerSeconds;
                EnsureLightBarColorMemory(kb);
                if (persistedLightBar && _state.LightBarColor != 0 &&
                    _state.LightBarEffect is LightBarEffect.Static or LightBarEffect.Scan)
                {
                    // Only the static and scan slots are actually persisted by the light-bar block;
                    // other effects keep their app-side remembered color.
                    kb.LightBarColorsByEffect[_state.LightBarEffect] = _state.LightBarColor;
                }
            });
            saved = AppServices.Settings.Current.Keyboard;
            _state.LightBarColorsByEffect = new Dictionary<LightBarEffect, int>(saved.LightBarColorsByEffect);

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
                KeyboardBackend.WhiteOnly => AppServices.Loc["Lighting.Backend.WhiteOnly"],
                _ => AppServices.Loc["Common.Unsupported"],
            };
            bool whiteOnly = IsWhiteOnlyBackend;
            bool legacy = IsLegacyBackend;
            bool legacyEffects = legacy && caps.HasLegacyRgbEffects;
            bool showEffects = !whiteOnly && !(legacy && !legacyEffects);
            EffectTitleHeader.Visibility = showEffects ? Visibility.Visible : Visibility.Collapsed;
            EffectPanel.Visibility = showEffects ? Visibility.Visible : Visibility.Collapsed;
            VariantPanel.Visibility = legacy || whiteOnly ? Visibility.Collapsed : Visibility.Visible;
            SpeedPanel.Visibility = showEffects ? Visibility.Visible : Visibility.Collapsed;
            int brightnessMax = Math.Clamp(caps.KeyboardBrightnessMax, 1, 5);
            BrightnessSlider.Maximum = brightnessMax;
            BrightnessSlider.Value = Math.Clamp(_state.Brightness, 0, brightnessMax);
            BrightnessValue.Text = BrightnessSlider.Value.ToString("0");
            SpeedSlider.Value = Math.Clamp(_state.Speed, 1, 3);
            SpeedValue.Text = SpeedSlider.Value.ToString("0");

            if (whiteOnly)
            {
                _selectedEffect = KeyboardEffect.Custom;
                _selectedColor = 0xFFFFFF;
            }
            else if (legacy)
            {
                _selectedEffect = legacyEffects && Enum.IsDefined(typeof(KeyboardEffect), _state.Effect)
                    ? _state.Effect
                    : KeyboardEffect.Custom;
                _selectedColor = _state.ZoneColors.ElementAtOrDefault(0) & 0xFFFFFF;
            }
            else
            {
                _selectedEffect = Enum.IsDefined(typeof(KeyboardEffect), _state.Effect) ? _state.Effect : KeyboardEffect.Wave;
                if (caps.KeyboardBackend == KeyboardBackend.MultiZone &&
                    _selectedEffect is KeyboardEffect.Blink or KeyboardEffect.Fn or KeyboardEffect.FadeInOut)
                    _selectedEffect = KeyboardEffect.Custom;
            }
            if (EffectPanel.Children.Count == 0) BuildEffectRadios();
            SelectEffectRadio(_selectedEffect);
            LoadEffectSpecificUi(_selectedEffect);
            if (legacy || whiteOnly) VariantPanel.Visibility = Visibility.Collapsed;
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
            _selectedLightBarColor = saved.LightBarColorsByEffect.TryGetValue(_selectedLightBarEffect, out var rememberedColor) &&
                                     rememberedColor != 0
                ? rememberedColor & 0xFFFFFF
                : _state.LightBarColor;
            _state.LightBarColor = _selectedLightBarColor;
            SetColorPreview(LightBarColorPreview, _selectedLightBarColor);
        }
        finally
        {
            _loading = false;
            UpdateKeyboardPreview();
            UpdateLightBarPreview();
            UpdateLightingMemoryButtons();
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

    private bool IsWhiteOnlyBackend => AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly;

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
        if (IsWhiteOnlyBackend)
        {
            KeyboardPreview.UpdatePreview(KeyboardEffect.Custom, 0xFFFFFF,
                Math.Min((int)Math.Round(BrightnessSlider.Value), 4), 1, false, false);
            KeyboardPreview.ZoneCount = 1;
            KeyboardPreview.ZoneColors = null;
            KeyboardPreview.SetPerKeyEditing(_perKeyColors, 0xFFFFFF, false);
            UpdateKeyboardSummary();
            return;
        }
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
        UpdateKeyboardSummary();
    }

    private void UpdateLightBarPreview()
    {
        if (LightBarPreviewControl is null) return;
        LightBarPreviewControl.UpdatePreview(
            _selectedLightBarEffect,
            _selectedLightBarColor,
            (int)Math.Round(LightBarBrightnessSlider.Value),
            (int)Math.Round(LightBarSpeedSlider.Value));
        UpdateLightBarSummary();
    }

    private bool IsMultiZoneBackend =>
        AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.MultiZone && ZoneCount > 0;

    private bool IsZoneColorEditing => ZoneCount > 0 && (IsMultiZoneBackend || IsLegacyBackend);

    private void UpdateKeyboardSummary()
    {
        if (KeyboardSummary is null) return;
        var loc = AppServices.Loc;
        int summaryBrightness = (int)Math.Round(BrightnessSlider.Value);
        if (IsWhiteOnlyBackend)
        {
            KeyboardSummary.Text = string.Format(loc["Lighting.WhiteOnlySummary"], summaryBrightness);
            return;
        }
        string effectName;
        if (IsLegacyBackend)
            effectName = _selectedEffect == KeyboardEffect.Custom
                ? loc["Lighting.LegacyEffect.Static"]
                : loc[$"Lighting.LegacyEffect.{_selectedEffect}"];
        else if (_selectedEffect == KeyboardEffect.Custom &&
                 AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
            effectName = loc["Lighting.Effect.PerKey"];
        else
            effectName = loc[$"Lighting.Effect.{_selectedEffect}"];
        int brightness = (int)Math.Round(BrightnessSlider.Value);
        int speed = (int)Math.Round(SpeedSlider.Value);
        string colorPart = BuildKeyboardColorSummary();
        KeyboardSummary.Text = string.IsNullOrEmpty(colorPart)
            ? string.Format(loc["Lighting.ConfigSummaryNoColor"], effectName, brightness, speed)
            : string.Format(loc["Lighting.ConfigSummary"], effectName, brightness, speed, colorPart);
    }

    private string BuildKeyboardColorSummary()
    {
        var loc = AppServices.Loc;
        if (IsLegacyBackend)
            return ZoneCount > 1
                ? string.Format(loc["Lighting.SummaryZones"], ZoneCount)
                : AppEnvironment.HexColor(_state.ZoneColors.ElementAtOrDefault(0));
        if (IsMultiZoneBackend) return string.Format(loc["Lighting.SummaryZones"], ZoneCount);
        if (_selectedEffect == KeyboardEffect.Custom &&
            AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
            return loc["Lighting.Effect.PerKey"];
        if (_selectedEffect == KeyboardEffect.Blink && IsPerKeyBlinkEditing)
            return loc["Lighting.Variant.Custom"];
        if (EffectHasVariant(_selectedEffect) && RbVariantRandom.IsChecked == true)
            return loc["Lighting.Variant.Random"];
        if (_selectedEffect == KeyboardEffect.Fn || _selectedEffect == KeyboardEffect.Custom ||
            (EffectHasVariant(_selectedEffect) && RbVariantCustom.IsChecked == true))
            return AppEnvironment.HexColor(_selectedColor);
        return string.Empty;
    }

    private void UpdateLightBarSummary()
    {
        if (LightBarSummary is null) return;
        var loc = AppServices.Loc;
        string effect = loc[$"Lighting.LightBarEffect.{_selectedLightBarEffect}"];
        int brightness = (int)Math.Round(LightBarBrightnessSlider.Value);
        int speed = (int)Math.Round(LightBarSpeedSlider.Value);
        LightBarSummary.Text = string.Format(loc["Lighting.ConfigSummary"], effect, brightness, speed,
            AppEnvironment.HexColor(_selectedLightBarColor));
    }

    private void KeyboardColorPicker_ColorChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        int rgb = KeyboardColorPicker.SelectedRgb & 0xFFFFFF;
        if (IsZoneColorEditing)
        {
            if (_selectedZone >= 0 && _selectedZone < _state.ZoneColors.Count)
                _state.ZoneColors[_selectedZone] = rgb;
            UpdateZoneSwatchVisuals();
        }
        else
        {
            _selectedColor = rgb;
        }
        UpdateKeyboardPreview();
        if (!IsPerKeyCustomEditing && !IsPerKeyBlinkEditing) ScheduleKeyboardApply();
    }

    private bool EffectSupportsColor(KeyboardEffect effect)
    {
        if (IsLegacyBackend)
            return effect is KeyboardEffect.Custom or KeyboardEffect.Breathe;
        if (AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            if (effect is KeyboardEffect.Wave or KeyboardEffect.Random or KeyboardEffect.Scan or KeyboardEffect.Snake)
                return false;
            if (EffectHasVariant(effect))
                return RbVariantCustom.IsChecked == true;
            return true;
        }
        // Multi-zone packets always carry the per-zone colours; Random ignores them.
        return effect != KeyboardEffect.Random;
    }

    private void UpdateColorEditor()
    {
        if (ColorEditorPanel is null || KeyboardColorPicker is null) return;
        if (IsWhiteOnlyBackend)
        {
            ColorEditorPanel.Visibility = Visibility.Collapsed;
            return;
        }
        bool show = IsZoneColorEditing || !IsLegacyBackend;
        ColorEditorPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var loc = AppServices.Loc;
        bool colorSupported = EffectSupportsColor(_selectedEffect);
        ColorEditorPanel.IsEnabled = colorSupported;
        ColorEditorPanel.Opacity = colorSupported ? 1.0 : 0.45;
        ColorEditorPanel.ToolTip = colorSupported ? null : loc["Lighting.ColorUnsupported"];
        KeyboardColorPicker.IsEnabled = colorSupported;
        if (IsZoneColorEditing)
        {
            if (_selectedZone < 0 || _selectedZone >= ZoneCount) _selectedZone = 0;
            ColorLabel.Text = ZoneCount > 1
                ? string.Format(loc["Lighting.ZoneColorOf"], _selectedZone + 1)
                : loc["Lighting.Color"];
            KeyboardColorPicker.SetColor(_state.ZoneColors.ElementAtOrDefault(_selectedZone));
        }
        else
        {
            ColorLabel.Text = GetKeyboardColorLabel();
            KeyboardColorPicker.SetColor(_selectedColor);
        }
    }

    private string GetKeyboardColorLabel()
    {
        var loc = AppServices.Loc;
        bool perKeyBackend = AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey;
        return _selectedEffect switch
        {
            KeyboardEffect.Fn => loc["Lighting.Color"],
            KeyboardEffect.Custom when perKeyBackend => loc["Lighting.PaintColor"],
            KeyboardEffect.Blink when perKeyBackend && RbVariantCustom.IsChecked == true => loc["Lighting.PaintColor"],
            KeyboardEffect.Custom => loc["Lighting.DefaultColor"],
            _ => loc["Lighting.Color"],
        };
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
            else if (AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
            {
                effects =
                [
                    KeyboardEffect.Wave, KeyboardEffect.Breathe, KeyboardEffect.Scan,
                    KeyboardEffect.Random, KeyboardEffect.Ripple, KeyboardEffect.Snake, KeyboardEffect.Custom,
                ];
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
                    Content = BuildEffectContent(EffectIcon(effect), label),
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
                    Content = BuildEffectContent(LightBarIcon(effect), loc[$"Lighting.LightBarEffect.{effect}"]),
                    Tag = effect,
                    GroupName = "LightBarEffect",
                    Style = (Style)FindResource("ModeButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 6),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                };
                rb.Checked += (s, _) =>
                {
                    if (_loading) return;
                    var newEffect = (LightBarEffect)((RadioButton)s).Tag;
                    if (newEffect == _selectedLightBarEffect) return;
                    RememberLightBarColor(_selectedLightBarColor);
                    _selectedLightBarEffect = newEffect;
                    _selectedLightBarColor = GetRememberedLightBarColor(newEffect);
                    SetColorPreview(LightBarColorPreview, _selectedLightBarColor);
                    UpdateLightBarPreview();
                    ApplyLightBarSelection(showOsd: true);
                };
                LightBarEffectPanel.Children.Add(rb);
            }
        }
    }

    private static VectorIconKind EffectIcon(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Wave => VectorIconKind.Waves,
        KeyboardEffect.Breathe => VectorIconKind.HeartPulse,
        KeyboardEffect.Blink => VectorIconKind.Zap,
        KeyboardEffect.Random => VectorIconKind.Shuffle,
        KeyboardEffect.Scan => VectorIconKind.Scan,
        KeyboardEffect.Ripple => VectorIconKind.Droplet,
        KeyboardEffect.Snake => VectorIconKind.Route,
        KeyboardEffect.Fn => VectorIconKind.Keyboard,
        KeyboardEffect.FadeInOut => VectorIconKind.Blend,
        _ => VectorIconKind.Paintbrush,
    };

    private static VectorIconKind LightBarIcon(LightBarEffect effect) => effect switch
    {
        LightBarEffect.Static => VectorIconKind.Paintbrush,
        LightBarEffect.Breathe => VectorIconKind.HeartPulse,
        LightBarEffect.Wave => VectorIconKind.Waves,
        LightBarEffect.Random => VectorIconKind.Shuffle,
        LightBarEffect.Scan => VectorIconKind.Scan,
        _ => VectorIconKind.Palette,
    };

    private static StackPanel BuildEffectContent(VectorIconKind kind, string label)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = new VectorIcon
        {
            Kind = kind,
            Width = 15,
            Height = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 6, 0),
        };
        icon.SetResourceReference(VectorIcon.ForegroundProperty, "TextFillColorPrimaryBrush");
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 110,
        });
        return panel;
    }

    /// <summary>Builds selectable color swatches for 3-zone / multi-zone or legacy keyboards.</summary>
    private void BuildZoneEditors()
    {
        ZoneSwatchesPanel.Children.Clear();
        _zoneSwatches.Clear();
        int zones = ZoneCount;
        ZoneEditPanel.Visibility = zones > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ZoneFillAllButton is not null)
            ZoneFillAllButton.Visibility = zones > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (zones <= 0) return;
        _selectedZone = Math.Clamp(_selectedZone, 0, zones - 1);
        ZoneEditTitle.Text = string.Format(AppServices.Loc["Lighting.Zones"], zones);
        var radius = TryFindResource("ControlCornerRadius") is CornerRadius r ? r : new CornerRadius(4);
        for (int i = 0; i < zones; i++)
        {
            int captured = i;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 8), VerticalAlignment = VerticalAlignment.Center };
            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = radius,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = AppServices.Loc["Lighting.Color.Pick"],
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            SetColorPreview(swatch, _state.ZoneColors.ElementAtOrDefault(captured));
            swatch.MouseLeftButtonDown += (_, e) => { SelectZone(captured); e.Handled = true; };
            panel.Children.Add(swatch);
            var label = new TextBlock
            {
                Text = $"{AppServices.Loc["Lighting.Zone"]} {captured + 1}",
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            panel.Children.Add(label);
            ZoneSwatchesPanel.Children.Add(panel);
            _zoneSwatches.Add(swatch);
        }
        UpdateZoneSwatchVisuals();
    }

    private void SelectZone(int zone)
    {
        if (zone < 0 || zone >= ZoneCount) return;
        _selectedZone = zone;
        UpdateZoneSwatchVisuals();
        UpdateColorEditor();
    }

    private void UpdateZoneSwatchVisuals()
    {
        for (int i = 0; i < _zoneSwatches.Count; i++)
        {
            var swatch = _zoneSwatches[i];
            bool selected = i == _selectedZone;
            SetColorPreview(swatch, _state.ZoneColors.ElementAtOrDefault(i));
            swatch.BorderThickness = new Thickness(selected ? 2 : 1);
            swatch.SetResourceReference(Border.BorderBrushProperty,
                selected ? "AccentFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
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
        if (IsWhiteOnlyBackend)
        {
            VariantPanel.Visibility = Visibility.Collapsed;
            PerKeyPanel.Visibility = Visibility.Collapsed;
            UpdateColorEditor();
            UpdateKeyboardPreview();
            return;
        }
        if (IsLegacyBackend)
        {
            // Legacy 15-color keyboards use zone colors plus EC effect packets.
            VariantPanel.Visibility = Visibility.Collapsed;
            PerKeyPanel.Visibility = Visibility.Collapsed;
            UpdateColorEditor();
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
        UpdateColorEditor();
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

    private static void SetColorPreview(Border preview, int color)
    {
        preview.Background = new SolidColorBrush(Color.FromRgb((byte)((color >> 16) & 0xFF), (byte)((color >> 8) & 0xFF), (byte)(color & 0xFF)));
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

    private void PerKeyRowFillButton_Click(object sender, RoutedEventArgs e)
    {
        int row = Math.Clamp(PerKeyRowCombo.SelectedIndex, 0, 5);
        int start = row * 20;
        for (int i = start; i < start + 20 && i < _perKeyColors.Length; i++)
            _perKeyColors[i] = _selectedColor & 0xFFFFFF;
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
        ScheduleKeyboardApply();
    }

    private void PerKeyRowClearButton_Click(object sender, RoutedEventArgs e)
    {
        int row = Math.Clamp(PerKeyRowCombo.SelectedIndex, 0, 5);
        int start = row * 20;
        for (int i = start; i < start + 20 && i < _perKeyColors.Length; i++)
            _perKeyColors[i] = 0;
        KeyboardPreview.SetPerKeyEditing(_perKeyColors, _selectedColor, true);
        KeyboardPreview.InvalidateVisual();
        ScheduleKeyboardApply();
    }

    private void ZoneFillAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsZoneColorEditing) return;
        int color = KeyboardColorPicker.SelectedRgb & 0xFFFFFF;
        for (int i = 0; i < ZoneCount && i < _state.ZoneColors.Count; i++)
            _state.ZoneColors[i] = color;
        UpdateZoneSwatchVisuals();
        UpdateKeyboardPreview();
        ScheduleKeyboardApply();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessValue is null) return;
        BrightnessValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        int b = (int)Math.Round(e.NewValue);
        _state.Brightness = b;
        _state.Enabled = b > 0;
        UpdateKeyboardPreview();
        // Coalesce slider drags through the existing 160 ms debounce so a drag does not
        // flood EC/AppSettings/HID with one write per pixel.
        ScheduleKeyboardApply();
    }

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedValue is null) return;
        SpeedValue.Text = e.NewValue.ToString("0");
        if (_loading) return;
        int s = (int)Math.Round(e.NewValue);
        _state.Speed = s;
        UpdateKeyboardPreview();
        ScheduleKeyboardApply();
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

        if (IsWhiteOnlyBackend)
        {
            _state.Effect = KeyboardEffect.Custom;
            _state.Brightness = brightness;
            _state.Speed = 1;
            _state.Enabled = brightness > 0;
            bool whiteOk = AppServices.Hardware.ApplyKeyboardState(_state);
            SaveKeyboardState();
            if (whiteOk)
            {
                if (showOsd) AppServices.Osd.Show(AppServices.Loc["Lighting.Title"],
                    $"{AppServices.Loc["Lighting.Brightness"]} {brightness}", OsdGlyphs.Lighting);
            }
            else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return;
        }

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

    // -----------------------------------------------------------------
    // Light bar presets, color memory, turn off / restore
    // -----------------------------------------------------------------
    private void InitializeLightBarPresets()
    {
        if (_lightBarPresets.Count == 0)
        {
            foreach (var spec in LightBarPresetSpecs)
            {
                _lightBarPresets.Add(new LightBarPresetOption
                {
                    Key = spec.Key,
                    Effect = spec.Effect,
                    Brightness = spec.Brightness,
                    Speed = spec.Speed,
                    Color = spec.Color,
                });
            }
        }
        UpdateLightBarPresetLabels();
        int selected = LightBarPresetCombo.SelectedIndex;
        LightBarPresetCombo.ItemsSource = null;
        LightBarPresetCombo.ItemsSource = _lightBarPresets;
        LightBarPresetCombo.SelectedIndex = selected >= 0 && selected < _lightBarPresets.Count ? selected : 0;
    }

    private void UpdateLightBarPresetLabels()
    {
        foreach (var preset in _lightBarPresets)
            preset.Display = AppServices.Loc[$"Lighting.LightBarPreset.{preset.Key}"];
    }

    private void LightBarPresetApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (LightBarPresetCombo.SelectedItem is not LightBarPresetOption preset) return;
        _lightBarApplyTimer.Stop();
        bool previous = _loading;
        _loading = true;
        try
        {
            _selectedLightBarEffect = preset.Effect;
            SelectLightBarRadio(_selectedLightBarEffect);
            LightBarBrightnessSlider.Value = Math.Clamp(preset.Brightness, 0, 4);
            LightBarBrightnessValue.Text = LightBarBrightnessSlider.Value.ToString("0");
            LightBarSpeedSlider.Value = Math.Clamp(preset.Speed, 1, 3);
            LightBarSpeedValue.Text = LightBarSpeedSlider.Value.ToString("0");
            _selectedLightBarColor = preset.Color & 0xFFFFFF;
            RememberLightBarColor(_selectedLightBarColor);
            SetColorPreview(LightBarColorPreview, _selectedLightBarColor);
        }
        finally { _loading = previous; }
        UpdateLightBarPreview();
        ApplyLightBarSelection(showOsd: false);
    }

    private static void EnsureLightBarColorMemory(KeyboardState saved)
    {
        saved.LightBarColorsByEffect ??= KeyboardState.CreateDefaultLightBarColors();
        foreach (LightBarEffect effect in Enum.GetValues<LightBarEffect>())
            if (!saved.LightBarColorsByEffect.TryGetValue(effect, out int color) || color == 0)
                saved.LightBarColorsByEffect[effect] = 0x0000FF;
    }

    private void RememberLightBarColor(int color)
    {
        color &= 0xFFFFFF;
        var effect = _selectedLightBarEffect;
        AppServices.Settings.Update(s =>
        {
            var saved = s.Keyboard;
            EnsureLightBarColorMemory(saved);
            saved.LightBarColorsByEffect[effect] = color;
        });
        _state.LightBarColorsByEffect ??= KeyboardState.CreateDefaultLightBarColors();
        _state.LightBarColorsByEffect[effect] = color;
    }

    private int GetRememberedLightBarColor(LightBarEffect effect)
    {
        var saved = AppServices.Settings.Current.Keyboard;
        return saved.LightBarColorsByEffect is not null &&
               saved.LightBarColorsByEffect.TryGetValue(effect, out int color) && color != 0
            ? color & 0xFFFFFF
            : _state.LightBarColor & 0xFFFFFF;
    }

    private void UpdateLightingMemoryButtons()
    {
        if (KeyboardRestoreButton is null || LightBarRestoreButton is null) return;
        var loc = AppServices.Loc;
        var settings = AppServices.Settings.Current;
        bool hasKeyboard = settings.LastLitKeyboard is not null;
        KeyboardRestoreButton.IsEnabled = hasKeyboard;
        KeyboardRestoreButton.ToolTip = hasKeyboard ? loc["Lighting.RestoreLastTip"] : loc["Lighting.NoLastState"];
        bool hasLightBar = settings.LastLitLightBar is not null;
        LightBarRestoreButton.IsEnabled = hasLightBar;
        LightBarRestoreButton.ToolTip = hasLightBar ? loc["Lighting.RestoreLastTip"] : loc["Lighting.NoLastState"];
    }

    private KeyboardState CaptureKeyboardStateFromUi()
    {
        var state = _state.Clone();
        state.Effect = IsLegacyBackend
            ? (AppServices.Hardware.Capabilities.HasLegacyRgbEffects ? _selectedEffect : KeyboardEffect.Custom)
            : _selectedEffect;
        state.Brightness = (int)Math.Round(BrightnessSlider.Value);
        state.Speed = (int)Math.Round(SpeedSlider.Value);
        state.Enabled = state.Brightness > 0;
        state.PerKeyColors = _perKeyColors.ToArray();
        if (!IsLegacyBackend && EffectHasVariant(state.Effect))
        {
            bool custom = RbVariantCustom.IsChecked == true;
            switch (state.Effect)
            {
                case KeyboardEffect.Breathe: state.BreatheCustom = custom; state.BreatheColor = _selectedColor; break;
                case KeyboardEffect.Blink: state.BlinkCustom = custom; state.BlinkColor = _selectedColor; break;
                case KeyboardEffect.Ripple: state.RippleCustom = custom; state.RippleColor = _selectedColor; break;
                case KeyboardEffect.FadeInOut: state.FadeCustom = custom; state.FadeColor = _selectedColor; break;
            }
        }
        else if (!IsLegacyBackend && state.Effect == KeyboardEffect.Fn)
        {
            state.FnColor = _selectedColor;
        }
        else if (!IsLegacyBackend)
        {
            state.DefaultColor = _selectedColor;
        }
        return state;
    }

    private void KeyboardOffButton_Click(object sender, RoutedEventArgs e)
    {
        _keyboardApplyTimer.Stop();
        var snapshot = CaptureKeyboardStateFromUi();
        if (snapshot.Brightness > 0)
        {
            var lastLit = snapshot.Clone();
            AppServices.Settings.Update(s => s.LastLitKeyboard = lastLit);
        }
        var off = snapshot.Clone();
        off.Brightness = 0;
        off.Enabled = false;
        bool previous = _loading;
        _loading = true;
        try
        {
            BrightnessSlider.Value = 0;
            BrightnessValue.Text = "0";
        }
        finally { _loading = previous; }
        bool ok = AppServices.Hardware.ApplyKeyboardState(off);
        _state = off;
        UpdateKeyboardPreview();
        SaveKeyboardState();
        UpdateLightingMemoryButtons();
        if (!ok) FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    }

    private void KeyboardRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var saved = AppServices.Settings.Current.LastLitKeyboard;
        if (saved is null) return;
        _keyboardApplyTimer.Stop();
        var restored = saved.Clone();
        var currentLightBarEffect = _state.LightBarEffect;
        var currentLightBarBrightness = _state.LightBarBrightness;
        var currentLightBarSpeed = _state.LightBarSpeed;
        var currentLightBarColor = _state.LightBarColor;
        var currentLightBarMemory = _state.LightBarColorsByEffect is null
            ? KeyboardState.CreateDefaultLightBarColors()
            : new Dictionary<LightBarEffect, int>(_state.LightBarColorsByEffect);

        bool previous = _loading;
        _loading = true;
        try
        {
            _state = restored;
            _state.LightBarEffect = currentLightBarEffect;
            _state.LightBarBrightness = currentLightBarBrightness;
            _state.LightBarSpeed = currentLightBarSpeed;
            _state.LightBarColor = currentLightBarColor;
            _state.LightBarColorsByEffect = currentLightBarMemory;
            _perKeyColors = restored.PerKeyColors.Length >= 120
                ? restored.PerKeyColors[..120]
                : Enumerable.Repeat(0x0000FF, 120).ToArray();
            var caps = AppServices.Hardware.Capabilities;
            int brightnessMax = Math.Clamp(caps.KeyboardBrightnessMax, 1, 5);
            BrightnessSlider.Maximum = brightnessMax;
            BrightnessSlider.Value = Math.Clamp(restored.Brightness, 0, brightnessMax);
            BrightnessValue.Text = BrightnessSlider.Value.ToString("0");
            SpeedSlider.Value = Math.Clamp(restored.Speed, 1, 3);
            SpeedValue.Text = SpeedSlider.Value.ToString("0");
            if (IsWhiteOnlyBackend)
            {
                _selectedEffect = KeyboardEffect.Custom;
            }
            else
            {
                _selectedEffect = caps.HasLegacyRgbEffects || !IsLegacyBackend
                    ? (Enum.IsDefined(typeof(KeyboardEffect), restored.Effect) ? restored.Effect : KeyboardEffect.Custom)
                    : KeyboardEffect.Custom;
            }
            if (!IsLegacyBackend && caps.KeyboardBackend == KeyboardBackend.MultiZone &&
                _selectedEffect is KeyboardEffect.Blink or KeyboardEffect.Fn or KeyboardEffect.FadeInOut)
                _selectedEffect = KeyboardEffect.Custom;
            if (EffectPanel.Children.Count == 0) BuildEffectRadios();
            SelectEffectRadio(_selectedEffect);
            LoadEffectSpecificUi(_selectedEffect);
            if (IsLegacyBackend || IsWhiteOnlyBackend) VariantPanel.Visibility = Visibility.Collapsed;
            BuildZoneEditors();
        }
        finally { _loading = previous; }
        UpdateKeyboardPreview();
        ApplyKeyboardSelection(showOsd: false);
        UpdateLightingMemoryButtons();
    }

    private void LightBarOffButton_Click(object sender, RoutedEventArgs e)
    {
        _lightBarApplyTimer.Stop();
        int brightness = (int)Math.Round(LightBarBrightnessSlider.Value);
        int speed = (int)Math.Round(LightBarSpeedSlider.Value);
        if (brightness > 0)
        {
            var lastLit = new LightBarSnapshot
            {
                Effect = _selectedLightBarEffect,
                Brightness = brightness,
                Speed = speed,
                Color = _selectedLightBarColor & 0xFFFFFF,
            };
            AppServices.Settings.Update(s => s.LastLitLightBar = lastLit);
        }
        bool previous = _loading;
        _loading = true;
        try
        {
            LightBarBrightnessSlider.Value = 0;
            LightBarBrightnessValue.Text = "0";
        }
        finally { _loading = previous; }
        ApplyLightBarSelection(showOsd: false);
        UpdateLightingMemoryButtons();
    }

    private void LightBarRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var saved = AppServices.Settings.Current.LastLitLightBar;
        if (saved is null) return;
        _lightBarApplyTimer.Stop();
        bool previous = _loading;
        _loading = true;
        try
        {
            _selectedLightBarEffect = Enum.IsDefined(typeof(LightBarEffect), saved.Effect)
                ? saved.Effect
                : LightBarEffect.Static;
            SelectLightBarRadio(_selectedLightBarEffect);
            LightBarBrightnessSlider.Value = Math.Clamp(saved.Brightness, 1, 4);
            LightBarBrightnessValue.Text = LightBarBrightnessSlider.Value.ToString("0");
            LightBarSpeedSlider.Value = Math.Clamp(saved.Speed, 1, 3);
            LightBarSpeedValue.Text = LightBarSpeedSlider.Value.ToString("0");
            _selectedLightBarColor = saved.Color & 0xFFFFFF;
            RememberLightBarColor(_selectedLightBarColor);
            SetColorPreview(LightBarColorPreview, _selectedLightBarColor);
        }
        finally { _loading = previous; }
        UpdateLightBarPreview();
        ApplyLightBarSelection(showOsd: false);
        UpdateLightingMemoryButtons();
    }

    private void PopulatePerKeyRows()
    {
        if (PerKeyRowCombo is null) return;
        var loc = AppServices.Loc;
        bool previous = _loading;
        _loading = true;
        try
        {
            int selected = PerKeyRowCombo.SelectedIndex;
            PerKeyRowCombo.ItemsSource = Enumerable.Range(1, 6)
                .Select(i => string.Format(loc["Lighting.RowFormat"], i))
                .ToList();
            PerKeyRowCombo.SelectedIndex = Math.Clamp(selected, 0, 5);
        }
        finally { _loading = previous; }
    }

    private void PerKeyRowCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
    }

    private void KeyboardResetButton_Click(object sender, RoutedEventArgs e)
    {
        KeyboardResetButton.IsEnabled = false;
        try
        {
            AppServices.Settings.Update(s => s.LastLitKeyboard = null);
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
            AppServices.Settings.Update(s => s.LastLitLightBar = null);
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
        AppServices.Settings.Update(s =>
        {
            s.Keyboard.SleepTimerEnabled = enabled;
            s.Keyboard.SleepTimerSeconds = total;
        });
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
        var effect = _selectedLightBarEffect;
        var color = _selectedLightBarColor & 0xFFFFFF;
        AppServices.Settings.Update(s =>
        {
            var saved = s.Keyboard;
            saved.LightBarEffect = effect;
            saved.LightBarBrightness = brightness;
            saved.LightBarSpeed = speed;
            saved.LightBarColor = _selectedLightBarColor;
            EnsureLightBarColorMemory(saved);
            saved.LightBarColorsByEffect[effect] = color;
        });
        _state.LightBarEffect = effect;
        _state.LightBarBrightness = brightness;
        _state.LightBarSpeed = speed;
        _state.LightBarColor = _selectedLightBarColor;
        _state.LightBarColorsByEffect ??= KeyboardState.CreateDefaultLightBarColors();
        _state.LightBarColorsByEffect[effect] = color;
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
        var perKeyColors = _perKeyColors.ToArray();
        AppServices.Settings.Update(s =>
        {
            var target = s.Keyboard;
            target.Effect = _state.Effect;
            target.Speed = _state.Speed;
            target.Brightness = _state.Brightness;
            target.Enabled = _state.Enabled;
            target.SleepTimerEnabled = _state.SleepTimerEnabled;
            target.SleepTimerSeconds = _state.SleepTimerSeconds;
            target.PerKeyColors = perKeyColors;
            target.BreatheCustom = _state.BreatheCustom; target.BreatheColor = _state.BreatheColor;
            target.BlinkCustom = _state.BlinkCustom; target.BlinkColor = _state.BlinkColor;
            target.RippleCustom = _state.RippleCustom; target.RippleColor = _state.RippleColor;
            target.FadeCustom = _state.FadeCustom; target.FadeColor = _state.FadeColor;
            target.FnColor = _state.FnColor;
            target.DefaultColor = _state.DefaultColor;
            target.ZoneColors = [.. _state.ZoneColors];
            target.LightBarEffect = _state.LightBarEffect;
            target.LightBarBrightness = _state.LightBarBrightness;
            target.LightBarSpeed = _state.LightBarSpeed;
            target.LightBarColor = _state.LightBarColor;
            EnsureLightBarColorMemory(target);
            if (_state.LightBarColorsByEffect is not null)
                foreach (var pair in _state.LightBarColorsByEffect)
                    target.LightBarColorsByEffect[pair.Key] = pair.Value;
        });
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
        PerKeyRowFillButton.Content = loc["Lighting.PerKey.FillRow"];
        PerKeyRowClearButton.Content = loc["Lighting.PerKey.ClearRow"];
        ZoneFillAllButton.Content = loc["Lighting.Zone.FillAll"];
        KeyboardOffButton.Content = loc["Lighting.TurnOff"];
        KeyboardRestoreButton.Content = loc["Lighting.RestoreLast"];
        KeyboardResetButton.Content = loc["Lighting.Reset"];
        KeyboardResetButton.ToolTip = loc["Lighting.ResetTip"];
        SleepTitle.Text = loc["Lighting.SleepTimer"];
        SleepNote.Text = loc["Lighting.SleepTimer.Note"];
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
        LightBarPresetTitle.Text = loc["Lighting.LightBar.Preset"];
        LightBarPresetApplyButton.Content = loc["Lighting.LightBar.PresetApply"];
        LightBarOffButton.Content = loc["Lighting.TurnOff"];
        LightBarRestoreButton.Content = loc["Lighting.RestoreLast"];
        LightBarResetButton.Content = loc["Lighting.Reset"];
        LightBarResetButton.ToolTip = loc["Lighting.ResetTip"];
        InitializeLightBarPresets();
        PopulatePerKeyRows();
        UpdateLightingMemoryButtons();
        EffectPanel.Children.Clear();
        LightBarEffectPanel.Children.Clear();
        BuildEffectRadios();
        if (!_loading)
        {
            SelectEffectRadio(_selectedEffect);
            SelectLightBarRadio(_selectedLightBarEffect);
            BuildZoneEditors();
            UpdateColorEditor();
            UpdateKeyboardPreview();
            UpdateLightBarPreview();
        }
    }
}
