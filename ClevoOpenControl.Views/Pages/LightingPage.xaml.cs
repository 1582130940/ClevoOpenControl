// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using Windows.UI;

namespace ClevoOpenControl.Views;

public partial class LightingPage : UserControl
{
    private static readonly (string Key, LightBarEffect Effect, int Brightness, int Speed, int Color)[] LightBarPresets =
    [
        ("Night", LightBarEffect.Static, 1, 2, 0x0000FF),
        ("Aurora", LightBarEffect.Wave, 2, 2, 0x00FFFF),
        ("Pulse", LightBarEffect.Breathe, 3, 2, 0x00FF00),
        ("Alert", LightBarEffect.Scan, 4, 3, 0xFF0000),
    ];

    // Higher values retain the more specific data when slider and color edits coalesce.
    private enum KeyboardEdit { Speed, General, EffectColor, Matrix }

    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly UiDebounce _keyboardApplyTimer;
    private readonly UiDebounce _lightBarApplyTimer;
    private KeyboardEdit _pendingEdit;
    private bool _reading, _ready, _binding;
    private int _visit, _keyboardRevision, _barRevision;
    private int? _keyboardOffRevision, _barOffRevision;
    // Tracks in-flight keyboard reset so queued boot-light/sleep-timer completions cannot
    // re-enable controls while reset has disabled those cards.
    private bool _bootLightBinding, _resettingKeyboard;

    // Editable UI drafts never alias settings or a request already on the worker thread.
    private KeyboardState _keyboard = new();
    private KeyboardState _appliedKeyboard = new();
    private KeyboardState? _lastLitKeyboard;
    private LightBarSnapshot _bar = new();
    private LightBarSnapshot _appliedBar = new();
    private LightBarSnapshot? _lastLitBar;
    private Dictionary<LightBarEffect, int> _barColors = [];
    private readonly Dictionary<LightBarEffect, (int Revision, int Color)> _pendingBarColors = [];
    private int _paintColor = 0x0000FF;
    private int _selectedZone;
    private readonly List<Button> _zoneSwatches = [];
    private InlineColorPicker? _picker;
    private RadioButton? _randomVariant, _customVariant;
    private int _shownBarPreviewColor = -1;

    private static HardwareCapabilities Caps => AppServices.Hardware.Capabilities;
    private static bool HasKeyboard => Caps.HasKeyboardLed && Caps.KeyboardBackend != KeyboardBackend.None &&
        (Caps.KeyboardBackend != KeyboardBackend.PerKey || Caps.HasPerKeyCustomColors);
    private static bool WhiteOnly => Caps.KeyboardBackend == KeyboardBackend.WhiteOnly;
    private static bool Legacy => Caps.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;
    private static bool PerKey => Caps.KeyboardBackend == KeyboardBackend.PerKey && Caps.HasPerKeyCustomColors;
    private static bool HasEffects => HasKeyboard && !WhiteOnly && (!Legacy || Caps.HasLegacyRgbEffects);
    private static bool HasTimer => HasKeyboard && !WhiteOnly && Caps.HasKeyboardSleepTimer;
    private static bool HasBootLight => HasKeyboard && Caps.HasKeyboardBootLight;
    private static int ZoneCount => Caps.KeyboardBackend switch
    {
        KeyboardBackend.LegacySingleZone => 1,
        KeyboardBackend.LegacyMultiZone => 3,
        KeyboardBackend.MultiZone => Math.Clamp(Caps.MultiZoneCount, 3, 6),
        _ => 0,
    };
    private bool CanEdit => _ready && !_binding;
    private LightingColorState ColorState => _ready ? new(Caps, _keyboard, _bar.Effect) : default;

    public LightingPage()
    {
        InitializeComponent();
        _keyboardApplyTimer = new UiDebounce(TimeSpan.FromMilliseconds(TelemetryCadence.KeyboardApplyDebounceMs),
            () => { _ = ApplyKeyboardAsync(speedOnly: _pendingEdit == KeyboardEdit.Speed); });
        _lightBarApplyTimer = new UiDebounce(TimeSpan.FromMilliseconds(TelemetryCadence.LightBarApplyDebounceMs),
            () => { _ = ApplyBarAsync(); });
        KeyboardPreview.PerKeyChanged += (_, _) => ScheduleKeyboardApply(KeyboardEdit.Matrix);
        LightingPanel.SizeChanged += (_, _) => SyncPreviewHeights();
        KeyboardCard.SizeChanged += (_, _) => SyncPreviewHeights();
        LightBarCard.SizeChanged += (_, _) => SyncPreviewHeights();
        Loaded += (_, _) =>
        {
            AppServices.Hardware.CapabilitiesChanged -= OnCapabilitiesChanged;
            AppServices.Hardware.CapabilitiesChanged += OnCapabilitiesChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            OnNavigatedTo();
        };
        Unloaded += (_, _) =>
        {
            AppServices.Hardware.CapabilitiesChanged -= OnCapabilitiesChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
            // Only a real, still-debounced user edit needs flushing. A visit itself never saves.
            FlushKeyboardEdit();
            FlushBarEdit();
            ++_visit;
            _reading = _resettingKeyboard = false;
        };
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!IsLoaded || !_ready) return;
        BuildEditors();
        UpdateZoneSwatches();
    }

    private void SyncPreviewHeights()
    {
        // The light bar is a thin strip: let it size naturally instead of inheriting the
        // keyboard preview's taller aspect ratio (which left large empty gaps above/below).
        SetPreviewHeight(LightBarPreviewHost, double.NaN);
        bool keyboardVisible = KeyboardCard.Visibility == Visibility.Visible && KeyboardCard.ActualWidth > 1;
        if (!keyboardVisible)
        {
            SetPreviewHeight(KeyboardPreviewHost, double.NaN);
            return;
        }
        SetPreviewHeight(KeyboardPreviewHost,
            KeyboardLightingPreview.NaturalHeight(Math.Max(120, KeyboardCard.ActualWidth - 30)));
    }

    private static void SetPreviewHeight(FrameworkElement host, double height)
    {
        if (!double.IsNaN(height) && Math.Abs(host.Height - height) <= 0.5) return;
        if (double.IsNaN(height) && double.IsNaN(host.Height)) return;
        host.Height = height;
    }

    private void OnCapabilitiesChanged(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => OnCapabilitiesChanged(sender, e)); return; }
        _ready = false;
        UpdateEditorVisibility();
        if (!IsLoaded || _reading) return;
        OnNavigatedTo();
    }

    // Enter the queue on the dispatcher in user-action order. Neither waiting for an earlier
    // edit nor taking hardware/settings locks, doing HID I/O or saving JSON blocks the UI.
    private async Task<T> RunAsync<T>(Func<T> operation)
    {
        await _operations.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                try { return operation(); }
                catch (Exception ex)
                {
                    AppEnvironment.Log("Lighting operation failed", ex);
                    return default!;
                }
            });
        }
        finally { _operations.Release(); }
    }

    public async void OnNavigatedTo()
    {
        // The host can call this before WinUI raises Loaded. Do not queue two initial reads.
        if (!IsLoaded || _reading) return;
        FlushKeyboardEdit();
        FlushBarEdit();
        int visit = ++_visit;
        _reading = true;
        try
        {
            if (!_ready) UpdateEditorVisibility();
            bool unsupported = !HasKeyboard && !Caps.HasLightBar;
            UnsupportedCard.Visibility = VisibleIf(unsupported);
            if (unsupported)
            {
                _ready = false;
                UpdateEditorVisibility();
                return;
            }

            var snapshot = await RunAsync(AppServices.Hardware.ReadLightingSnapshot);
            if (visit != _visit) return;
            _reading = false;
            if (!IsLoaded) return;
            if (snapshot is null) { ShowFailure(); return; }
            ShowSnapshot(snapshot);
        }
        finally
        {
            if (visit == _visit) _reading = false;
        }
    }

    internal void ShowSnapshot(LightingHardwareSnapshot snapshot)
    {
        _keyboardOffRevision = _barOffRevision = null;
        _lastLitKeyboard = snapshot.LastLitKeyboard is { Enabled: true, Brightness: > 0 } ? snapshot.LastLitKeyboard : null;
        _lastLitBar = snapshot.LastLitLightBar is { Brightness: > 0 } ? snapshot.LastLitLightBar : null;
        SetSectionEnabled(KeyboardCard, true);
        SetSectionEnabled(LightBarCard, true);
        SetSectionEnabled(SleepTimerCard, true);
        SetSectionEnabled(BootLightCard, true);
        SleepApplyButton.IsEnabled = true;
        var state = snapshot.Keyboard;
        if (HasKeyboard)
        {
            _keyboard = NormalizeKeyboard(state);
            _appliedKeyboard = _keyboard.Clone();
            if (HasTimer) ShowTimer(state.SleepTimerEnabled, state.SleepTimerSeconds);
            if (HasBootLight) ShowBootLight(state.BootLightEnabled);
        }
        if (Caps.HasLightBar)
        {
            _barColors = state.LightBarColorsByEffect;
            _bar = new LightBarSnapshot
            {
                Effect = Caps.HasDchuLightBar ? LightBarEffect.Static
                    : Enum.IsDefined(state.LightBarEffect) ? state.LightBarEffect : LightBarEffect.Static,
                Brightness = SettingRanges.LightBarBrightness.Clamp(state.LightBarBrightness),
                Speed = SettingRanges.LightBarSpeed.Clamp(state.LightBarSpeed),
                Color = state.LightBarColor & 0xFFFFFF,
            };
            _appliedBar = CloneBar(_bar);
            _barColors[_bar.Effect] = _bar.Color;
        }
        _ready = true;
        UpdateEditorVisibility();
        BuildEditors();
    }

    private void UpdateEditorVisibility()
    {
        KeyboardCard.Visibility = VisibleIf(_ready && HasKeyboard);
        LightBarCard.Visibility = VisibleIf(_ready && Caps.HasLightBar);
        SleepTimerCard.Visibility = VisibleIf(_ready && HasTimer);
        BootLightCard.Visibility = VisibleIf(_ready && HasBootLight);
        UpdateColorVisibility(ColorState);
        UpdateOffButtons();
        UpdateMemoryButtons();
        LightingPanel.InvalidateMeasure();
    }

    // Use the live drafts, not the last successful write. Dragging to zero is not a
    // Turn off command and must never replace either restore slot.
    private void UpdateOffButtons()
    {
        KeyboardOffButton.IsEnabled = _ready && HasKeyboard && _keyboard is { Enabled: true, Brightness: > 0 };
        LightBarOffButton.IsEnabled = _ready && Caps.HasLightBar && _bar.Brightness > 0;
    }

    internal void UpdateColorVisibility(LightingColorState colors)
    {
        VariantPanel.Visibility = VisibleIf(colors.CustomVariant.HasValue);
        PerKeyPanel.Visibility = VisibleIf(colors.Painting);
        ZoneEditPanel.Visibility = ZoneFillAllButton.Visibility = VisibleIf(colors.ZoneSelector);
        // Hardware determines whether the palette takes space; the effect only gates editing.
        ColorEditorPanel.Visibility = VisibleIf(_ready && HasKeyboard && (PerKey || ZoneCount > 0));
        SetPaletteEnabled(ColorEditorPanel, colors.KeyboardColor, dim: false);
        LightBarColorHeader.Visibility = LightBarPalettePanel.Visibility = VisibleIf(_ready && Caps.HasLightBar);
        SetPaletteEnabled(LightBarColorHeader, colors.BarColor, dim: false);
        SetPaletteEnabled(LightBarPalettePanel, colors.BarColor, dim: false);
        LightBarColorPreview.Opacity = colors.BarColor ? 1 : 0.4;
    }

    private static void SetSectionEnabled(Border card, bool enabled)
    {
        card.IsHitTestVisible = enabled;
        SetDescendantsEnabled(card, enabled);
    }

    private static void SetPaletteEnabled(Panel panel, bool enabled, bool dim = true)
    {
        // Keep headings and hints fully readable; controls dim through their disabled templates and brushes.
        double opacity = dim && !enabled ? 0.4 : 1;
        if (panel.Opacity != opacity) panel.Opacity = opacity;
        if (panel.IsHitTestVisible != enabled) panel.IsHitTestVisible = enabled;
        SetDescendantsEnabled(panel, enabled);
    }

    private static void SetDescendantsEnabled(DependencyObject root, bool enabled)
    {
        foreach (var child in ChildElements(root))
        {
            if (child is UIElement element) element.IsHitTestVisible = enabled;
            if (child is Control control) control.IsEnabled = enabled;
            if (child is InlineColorPicker picker) picker.SetEnabledVisual(enabled);
            SetDescendantsEnabled(child, enabled);
        }
    }

    private static IEnumerable<DependencyObject> ChildElements(DependencyObject root)
    {
        if (root is Panel panel)
        {
            foreach (UIElement child in panel.Children) yield return child;
        }
        else if (root is Border border)
        {
            if (border.Child is not null) yield return border.Child;
        }
        else if (root is UserControl user)
        {
            if (user.Content is DependencyObject content) yield return content;
        }
        else if (root is ContentControl contentControl)
        {
            if (contentControl.Content is DependencyObject content) yield return content;
        }
    }

    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static void ShowFailure() => FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    private static void Notify(string title, string text) =>
        AppServices.Osd.Show(AppServices.Loc[title], AppServices.Loc[text], OsdGlyphs.Lighting);

    private void Bind(Action bind)
    {
        bool previous = _binding;
        _binding = true;
        try { bind(); }
        finally { _binding = previous; }
    }

    private static KeyboardEffect[] KeyboardEffects() => !HasEffects ? [] : Caps.KeyboardBackend switch
    {
        KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone =>
            [KeyboardEffect.Custom, KeyboardEffect.Breathe, KeyboardEffect.Wave, KeyboardEffect.Random,
             KeyboardEffect.FadeInOut, KeyboardEffect.Scan, KeyboardEffect.Blink],
        KeyboardBackend.MultiZone =>
            [KeyboardEffect.Wave, KeyboardEffect.Breathe, KeyboardEffect.Scan, KeyboardEffect.Random,
             KeyboardEffect.Ripple, KeyboardEffect.Snake, KeyboardEffect.Custom],
        _ => [KeyboardEffect.Wave, KeyboardEffect.Breathe, KeyboardEffect.Scan, KeyboardEffect.Blink,
              KeyboardEffect.Random, KeyboardEffect.Ripple, KeyboardEffect.Snake, KeyboardEffect.Fn,
              KeyboardEffect.FadeInOut, KeyboardEffect.Custom],
    };

    private static KeyboardState NormalizeKeyboard(KeyboardState state)
    {
        if (!HasEffects || !KeyboardEffects().Contains(state.Effect)) state.Effect = KeyboardEffect.Custom;
        state.Brightness = state.Enabled
            ? Math.Clamp(state.Brightness, SettingRanges.KeyboardBrightness.Min,
                SettingRanges.KeyboardBrightnessMax.Clamp(Caps.KeyboardBrightnessMax))
            : SettingRanges.KeyboardBrightness.Min;
        state.Enabled = state.Brightness > 0;
        state.Speed = WhiteOnly ? 1 : SettingRanges.KeyboardSpeed.Clamp(state.Speed);
        if (WhiteOnly) state.DefaultColor = 0xFFFFFF;
        if (state.PerKeyColors.Length != 120) state.PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray();
        while (state.ZoneColors.Count < 6) state.ZoneColors.Add(0);
        return state;
    }

    private static string EffectLabel(KeyboardEffect effect)
    {
        var loc = AppServices.Loc;
        if (Legacy) return effect == KeyboardEffect.Custom ? loc["Lighting.LegacyEffect.Static"] : loc[$"Lighting.LegacyEffect.{effect}"];
        return PerKey && effect == KeyboardEffect.Custom ? loc["Lighting.Effect.PerKey"] : loc[$"Lighting.Effect.{effect}"];
    }

    private void BuildEditors()
    {
        var loc = AppServices.Loc;
        EffectPanel.Children.Clear();
        LightBarEffectPanel.Children.Clear();
        if (HasKeyboard)
        {
            BackendText.Text = Caps.KeyboardBackend switch
            {
                KeyboardBackend.PerKey => loc["Lighting.Backend.PerKey"],
                KeyboardBackend.MultiZone => loc["Lighting.Backend.MultiZone"],
                KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone => string.Format(loc["Lighting.Backend.Legacy"], ZoneCount),
                KeyboardBackend.WhiteOnly => loc["Lighting.Backend.WhiteOnly"],
                _ => loc["Common.Unsupported"],
            };
            SpeedPanel.Visibility = EffectTitleHeader.Visibility = EffectPanel.Visibility = VisibleIf(HasEffects);
            Grid.SetColumnSpan(BrightnessPanel, HasEffects ? 1 : 3);
            if (HasEffects)
            {
                foreach (var effect in KeyboardEffects())
                {
                    var radio = EffectButton("KeyboardEffect", effect, EffectIcon(effect), EffectLabel(effect));
                    radio.Checked += (_, _) =>
                    {
                        if (!CanEdit || _keyboard.Effect == effect) return;
                        // Saving a different per-key effect would skip the current color or matrix.
                        if (_pendingEdit is KeyboardEdit.EffectColor or KeyboardEdit.Matrix) FlushKeyboardEdit();
                        _keyboard.Effect = effect;
                        Bind(ShowEffect);
                        _ = ApplyKeyboardAsync(showOsd: true);
                    };
                    EffectPanel.Children.Add(radio);
                }
            }
            if (PerKey)
            {
                int row = PerKeyRowCombo.SelectedIndex;
                PerKeyRowCombo.ItemsSource = Enumerable.Range(1, 6).Select(i => string.Format(loc["Lighting.RowFormat"], i)).ToList();
                PerKeyRowCombo.SelectedIndex = Math.Clamp(row, 0, 5);
            }
            BuildZoneEditors();
            Bind(ShowKeyboard);
        }
        if (Caps.HasLightBar)
        {
            bool hidBar = !Caps.HasDchuLightBar;
            LightBarPresetRow.Visibility = VisibleIf(hidBar);
            LightBarSpeedPanel.Visibility = VisibleIf(hidBar);
            LightBarEffectHeader.Visibility = VisibleIf(hidBar);
            LightBarEffectPanel.Visibility = VisibleIf(hidBar);
            Grid.SetColumnSpan(LightBarBrightnessPanel, hidBar ? 1 : 3);
            if (hidBar)
            {
                foreach (var effect in Enum.GetValues<LightBarEffect>())
                {
                    var radio = EffectButton("LightBarEffect", effect, LightBarIcon(effect), loc[$"Lighting.LightBarEffect.{effect}"]);
                    radio.Checked += (_, _) =>
                    {
                        if (!CanEdit || _bar.Effect == effect) return;
                        _bar.Effect = effect;
                        _bar.Color = RememberedBarColor(effect);
                        UpdateBarPreview();
                        if (IsLoaded) _ = ApplyBarAsync(showOsd: true);
                    };
                    LightBarEffectPanel.Children.Add(radio);
                }
                int preset = LightBarPresetCombo.SelectedIndex;
                LightBarPresetCombo.ItemsSource = LightBarPresets.Select(s => loc[$"Lighting.LightBarPreset.{s.Key}"]).ToList();
                LightBarPresetCombo.SelectedIndex = Math.Clamp(preset, 0, LightBarPresets.Length - 1);
            }
            if (LightBarPalettePanel.Children.Count == 0) BuildBarPalette();
            Bind(ShowBar);
        }
        UpdateEditorVisibility();
    }

    private RadioButton EffectButton(string group, object effect, VectorIconKind kind, string label)
    {
        var panel = new Grid { VerticalAlignment = VerticalAlignment.Center };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new VectorIcon
        {
            Kind = kind,
            Width = 15,
            Height = 15,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = IconLayout.InlineIconMargin(),
        };
        icon.Foreground = ThemeResources.PrimaryText(this);
        panel.Children.Add(icon);
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        Grid.SetColumn(text, 1);
        panel.Children.Add(text);
        return new RadioButton
        {
            Content = panel,
            Tag = effect,
            GroupName = group,
            Style = ThemeResources.Style("ModeButtonStyle"),
            Margin = new Thickness(3, 0, 3, 6),
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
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

    internal void ShowAppliedKeyboard()
    {
        _keyboard = _appliedKeyboard.Clone();
        Bind(ShowKeyboard);
    }

    private void ShowKeyboard()
    {
        BrightnessSlider.Maximum = SettingRanges.KeyboardBrightnessMax.Clamp(Caps.KeyboardBrightnessMax);
        BrightnessSlider.Value = _keyboard.Brightness;
        BrightnessValue.Text = _keyboard.Brightness.ToString();
        SpeedSlider.Value = _keyboard.Speed;
        SpeedValue.Text = _keyboard.Speed.ToString();
        foreach (UIElement child in EffectPanel.Children)
            if (child is RadioButton radio) radio.IsChecked = Equals(radio.Tag, _keyboard.Effect);
        UpdateZoneSwatches();
        ShowEffect();
    }

    private void ShowEffect()
    {
        if (ColorState.CustomVariant is bool custom)
        {
            if (_randomVariant is null || _customVariant is null)
            {
                _randomVariant = new RadioButton { GroupName = "EffectVariant", Margin = new Thickness(0, 0, 10, 0) };
                _customVariant = new RadioButton { GroupName = "EffectVariant" };
                _randomVariant.Checked += Variant_Changed;
                _customVariant.Checked += Variant_Changed;
                VariantPanel.Children.Add(_randomVariant);
                VariantPanel.Children.Add(_customVariant);
            }
            _randomVariant.Content = AppServices.Loc["Lighting.Variant.Random"];
            _customVariant.Content = AppServices.Loc["Lighting.Variant.Custom"];
            _randomVariant.IsChecked = !custom;
            _customVariant.IsChecked = custom;
        }
        UpdateColorEditor();
        UpdateKeyboardPreview();
    }

    private void Variant_Changed(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || ColorState.CustomVariant is null) return;
        bool custom = ReferenceEquals(sender, _customVariant);
        switch (_keyboard.Effect)
        {
            case KeyboardEffect.Breathe: _keyboard.BreatheCustom = custom; break;
            case KeyboardEffect.Blink:
                // Random blink does not save the painted matrix.
                if (!custom && _pendingEdit == KeyboardEdit.Matrix) FlushKeyboardEdit();
                _keyboard.BlinkCustom = custom;
                break;
            case KeyboardEffect.Ripple: _keyboard.RippleCustom = custom; break;
            case KeyboardEffect.FadeInOut: _keyboard.FadeCustom = custom; break;
        }
        Bind(ShowEffect);
        ScheduleKeyboardApply(KeyboardEdit.EffectColor);
    }

    private int SelectedColor => ZoneCount > 0 ? _keyboard.ZoneColors[_selectedZone] : ColorState.Painting ? _paintColor : _keyboard.Effect switch
    {
        KeyboardEffect.Breathe => _keyboard.BreatheColor,
        KeyboardEffect.Blink => _keyboard.BlinkColor,
        KeyboardEffect.Ripple => _keyboard.RippleColor,
        KeyboardEffect.FadeInOut => _keyboard.FadeColor,
        KeyboardEffect.Fn => _keyboard.FnColor,
        _ => _keyboard.DefaultColor,
    };

    private void UpdateColorEditor()
    {
        var colors = ColorState;
        UpdateColorVisibility(colors);
        if (ColorEditorPanel.Visibility != Visibility.Visible) return;
        var loc = AppServices.Loc;
        ColorLabel.Text = colors.ZoneSelector ? string.Format(loc["Lighting.ZoneColorOf"], _selectedZone + 1) :
            loc[colors.Painting ? "Lighting.PaintColor" : "Lighting.Color"];
        if (_picker is null)
        {
            _picker = new InlineColorPicker();
            _picker.ColorChanged += KeyboardColorPicker_ColorChanged;
            KeyboardColorPickerHost.Content = _picker;
        }
        // Always reload the current draft, even when disabled. SetColor does not raise ColorChanged.
        _picker.SetColor(SelectedColor);
        SetPaletteEnabled(ColorEditorPanel, colors.KeyboardColor, dim: false);
    }

    private void KeyboardColorPicker_ColorChanged(object? sender, EventArgs e)
    {
        var colors = ColorState;
        if (!CanEdit || !colors.KeyboardColor || _picker is not { IsEnabled: true } || !ReferenceEquals(sender, _picker)) return;
        int rgb = _picker.SelectedRgb & 0xFFFFFF;
        if (colors.Zones)
        {
            _keyboard.ZoneColors[_selectedZone] = rgb;
            UpdateZoneSwatches();
        }
        else if (colors.Painting) _paintColor = rgb;
        else switch (_keyboard.Effect)
            {
                case KeyboardEffect.Breathe: _keyboard.BreatheColor = rgb; break;
                case KeyboardEffect.Ripple: _keyboard.RippleColor = rgb; break;
                case KeyboardEffect.FadeInOut: _keyboard.FadeColor = rgb; break;
                case KeyboardEffect.Fn: _keyboard.FnColor = rgb; break;
            }
        UpdateKeyboardPreview();
        if (!colors.Painting) ScheduleKeyboardApply(colors.Zones ? KeyboardEdit.General : KeyboardEdit.EffectColor);
    }

    private void UpdateKeyboardPreview()
    {
        UpdateOffButtons();
        var loc = AppServices.Loc;
        if (WhiteOnly)
        {
            KeyboardPreview.UpdateWhitePreview(_keyboard.Brightness, Caps.KeyboardBrightnessMax);
            KeyboardSummary.Text = string.Format(loc["Lighting.WhiteOnlySummary"], _keyboard.Brightness);
            return;
        }
        var colors = ColorState;
        int color = SelectedColor;
        KeyboardPreview.ZoneCount = PerKey ? 4 : Math.Max(1, ZoneCount);
        KeyboardPreview.ZoneColors = ZoneCount > 0 ? _keyboard.ZoneColors.ToArray() : null;
        KeyboardPreview.SetPerKeyEditing(PerKey ? _keyboard.PerKeyColors : null, color, colors.Painting);
        KeyboardPreview.UpdatePreview(_keyboard.Effect, color, _keyboard.Brightness, _keyboard.Speed, PerKey, colors.CustomVariant == false);
        string colorPart = colors.Zones && ZoneCount > 1 ? string.Format(loc["Lighting.SummaryZones"], ZoneCount) :
            colors.Painting ? (_keyboard.Effect == KeyboardEffect.Blink ? loc["Lighting.Variant.Custom"] : string.Empty) :
            colors.CustomVariant == false ? loc["Lighting.Variant.Random"] :
            colors.KeyboardColor ? AppEnvironment.HexColor(color) : string.Empty;
        if (!HasEffects)
        {
            KeyboardSummary.Text = $"{loc["Lighting.Brightness"]} {_keyboard.Brightness} · {colorPart}";
            return;
        }
        string format = loc[string.IsNullOrEmpty(colorPart) ? "Lighting.ConfigSummaryNoColor" : "Lighting.ConfigSummary"];
        KeyboardSummary.Text = string.Format(format, EffectLabel(_keyboard.Effect), _keyboard.Brightness, _keyboard.Speed, colorPart);
    }

    private void BuildZoneEditors()
    {
        ZoneSwatchesPanel.Children.Clear();
        _zoneSwatches.Clear();
        int zones = ZoneCount;
        if (zones == 0) return;
        _selectedZone = Math.Clamp(_selectedZone, 0, zones - 1);
        if (zones == 1) return; // The color picker already edits the only zone.
        ZoneEditTitle.Text = string.Format(AppServices.Loc["Lighting.Zones"], zones);
        for (int i = 0; i < zones; i++)
        {
            int zone = i;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 8), VerticalAlignment = VerticalAlignment.Center };
            string zoneText = $"{AppServices.Loc["Lighting.Zone"]} {zone + 1}";
            var swatch = new Button
            {
                Style = ThemeResources.Style("SwatchButtonStyle"),
                Width = 28,
                Height = 28,
                Margin = new Thickness(0),
            };
            ToolTipService.SetToolTip(swatch, AppServices.Loc["Lighting.Color.Pick"]);
            AutomationProperties.SetName(swatch, zoneText);
            AutomationProperties.SetHelpText(swatch, AppServices.Loc["Lighting.Color.Pick"]);
            swatch.Click += (_, _) =>
            {
                if (!CanEdit || !ColorState.Zones) return;
                _selectedZone = zone;
                UpdateZoneSwatches();
                UpdateColorEditor();
            };
            panel.Children.Add(swatch);
            var label = new TextBlock
            {
                Text = zoneText,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
            };
            label.Foreground = ThemeResources.SecondaryText(this);
            panel.Children.Add(label);
            ZoneSwatchesPanel.Children.Add(panel);
            _zoneSwatches.Add(swatch);
        }
    }

    private static SolidColorBrush ColorBrush(int color) =>
        new(Color.FromArgb(255, (byte)(color >> 16), (byte)(color >> 8), (byte)color));

    private void UpdateZoneSwatches()
    {
        for (int i = 0; i < _zoneSwatches.Count; i++)
        {
            var swatch = _zoneSwatches[i];
            bool selected = i == _selectedZone;
            swatch.Background = ColorBrush(_keyboard.ZoneColors[i]);
            swatch.BorderThickness = new Thickness(selected ? 2 : 1);
            swatch.BorderBrush = selected
                ? ThemeResources.Brush(this, "AccentFillColorDefaultBrush", ThemeResources.AccentColor(this))
                : ThemeResources.Brush(this, "ControlStrokeColorDefaultBrush",
                    ThemeResources.IsDark(this) ? Color.FromArgb(255, 0x45, 0x45, 0x45) : Color.FromArgb(255, 0xEA, 0xEA, 0xEA));
        }
    }

    private void ZoneFillAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !ColorState.Zones || ZoneCount <= 1) return;
        int color = SelectedColor;
        for (int i = 0; i < ZoneCount; i++) _keyboard.ZoneColors[i] = color;
        UpdateZoneSwatches();
        UpdateKeyboardPreview();
        ScheduleKeyboardApply();
    }

    private void FillKeys(int color, bool rowOnly)
    {
        if (!CanEdit || !ColorState.Painting) return;
        int start = rowOnly ? Math.Clamp(PerKeyRowCombo.SelectedIndex, 0, 5) * 20 : 0;
        Array.Fill(_keyboard.PerKeyColors, color, start, rowOnly ? 20 : 120);
        KeyboardPreview.SetPerKeyEditing(_keyboard.PerKeyColors, _paintColor, true);
        ScheduleKeyboardApply(KeyboardEdit.Matrix);
    }

    private void PerKeyFillButton_Click(object sender, RoutedEventArgs e) => FillKeys(_paintColor, false);
    private void PerKeyClearButton_Click(object sender, RoutedEventArgs e) => FillKeys(0, false);
    private void PerKeyRowFillButton_Click(object sender, RoutedEventArgs e) => FillKeys(_paintColor, true);
    private void PerKeyRowClearButton_Click(object sender, RoutedEventArgs e) => FillKeys(0, true);

    private void BrightnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!CanEdit) return;
        _keyboard.Brightness = (int)Math.Round(e.NewValue);
        _keyboard.Enabled = _keyboard.Brightness > 0;
        BrightnessValue.Text = _keyboard.Brightness.ToString();
        UpdateKeyboardPreview();
        ScheduleKeyboardApply();
    }

    private void SpeedSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!CanEdit || !HasEffects) return;
        _keyboard.Speed = (int)Math.Round(e.NewValue);
        SpeedValue.Text = _keyboard.Speed.ToString();
        UpdateKeyboardPreview();
        ScheduleKeyboardApply(KeyboardEdit.Speed);
    }

    private void ScheduleKeyboardApply(KeyboardEdit edit = KeyboardEdit.General)
    {
        if (!CanEdit || !IsLoaded) return;
        ++_keyboardRevision;
        if (!_keyboardApplyTimer.IsPending || edit > _pendingEdit) _pendingEdit = edit;
        _keyboardApplyTimer.Trigger();
    }

    private void FlushKeyboardEdit()
    {
        if (!_keyboardApplyTimer.IsPending) return;
        _keyboardApplyTimer.Cancel();
        _ = ApplyKeyboardAsync(speedOnly: _pendingEdit == KeyboardEdit.Speed);
    }

    private async Task ApplyKeyboardAsync(bool showOsd = false, bool speedOnly = false, KeyboardState? lastLit = null)
    {
        _keyboardApplyTimer.Cancel();
        int visit = _visit, revision = ++_keyboardRevision;
        var request = _keyboard.Clone();
        var hardware = AppServices.Hardware;
        if (lastLit is not null)
        {
            _keyboardOffRevision = revision;
            UpdateMemoryButtons();
        }
        bool ok = await RunAsync(() => speedOnly
            ? hardware.ApplyKeyboardSpeedAndSave(request.Speed)
            : hardware.ApplyKeyboardAndSave(request, lastLit));
        if (visit != _visit) return;
        if (ok)
        {
            if (speedOnly) _appliedKeyboard.Speed = request.Speed;
            else _appliedKeyboard = request;
            if (lastLit is not null) _lastLitKeyboard = lastLit;
        }
        if (_keyboardOffRevision == revision)
        {
            _keyboardOffRevision = null;
            UpdateMemoryButtons();
        }
        // A newer draft may already be waiting for its debounce. Do not repaint it with
        // an older failure, confirmation or restore, or display its predecessor's OSD.
        if (revision != _keyboardRevision) return;
        if (!ok) ShowAppliedKeyboard();
        if (!ok) ShowFailure();
        else if (showOsd) Notify("Lighting.Title", Legacy ? "Lighting.Legacy.Applied" :
            PerKey && request.Effect == KeyboardEffect.Custom ? "Lighting.Effect.PerKey" : $"Lighting.Effect.{request.Effect}");
    }

    private void KeyboardOffButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !KeyboardOffButton.IsEnabled || !_keyboard.Enabled || _keyboard.Brightness <= 0) return;
        var lastLit = _keyboard.Clone();
        _keyboard.Enabled = false;
        _keyboard.Brightness = 0;
        Bind(ShowKeyboard);
        _ = ApplyKeyboardAsync(lastLit: lastLit);
    }

    private void KeyboardRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !KeyboardRestoreButton.IsEnabled || _lastLitKeyboard is null) return;
        _keyboard = NormalizeKeyboard(_lastLitKeyboard.Clone());
        Bind(ShowKeyboard);
        _ = ApplyKeyboardAsync();
    }

    private async void KeyboardResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit) return;
        _keyboardApplyTimer.Cancel();
        int visit = _visit;
        ++_keyboardRevision;
        _resettingKeyboard = true;
        SetSectionEnabled(KeyboardCard, false);
        SetSectionEnabled(SleepTimerCard, false);
        SetSectionEnabled(BootLightCard, false);
        KeyboardState? defaults;
        try
        {
            defaults = await RunAsync(AppServices.Hardware.ResetKeyboardDefaults);
        }
        finally
        {
            if (visit == _visit) _resettingKeyboard = false;
        }
        if (visit != _visit) return;
        SetSectionEnabled(KeyboardCard, true);
        SetSectionEnabled(SleepTimerCard, true);
        SetSectionEnabled(BootLightCard, true);
        if (defaults is not null)
        {
            bool bootLight = _appliedKeyboard.BootLightEnabled;
            _appliedKeyboard = NormalizeKeyboard(defaults);
            _appliedKeyboard.BootLightEnabled = bootLight;
            _lastLitKeyboard = null;
            _paintColor = 0x0000FF;
            if (HasTimer) ShowTimer(defaults.SleepTimerEnabled, defaults.SleepTimerSeconds);
            if (HasBootLight) ShowBootLight(bootLight);
        }
        UpdateMemoryButtons();
        UpdateOffButtons();
        ShowAppliedKeyboard();
        if (defaults is null) ShowFailure();
        else Notify("Lighting.Title", "Lighting.Reset");
    }

    private void ShowTimer(bool enabled, int seconds)
    {
        seconds = SettingRanges.KeyboardSleepSeconds.Clamp(seconds);
        SleepToggle.IsOn = enabled;
        SleepHoursBox.Text = (seconds / 3600).ToString();
        SleepMinutesBox.Text = (seconds / 60 % 60).ToString();
        SleepSecondsBox.Text = (seconds % 60).ToString();
    }

    private async void SleepApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !HasTimer) return;
        if (!int.TryParse(SleepHoursBox.Text, out int hours) || hours is < 0 or > 12 ||
            !int.TryParse(SleepMinutesBox.Text, out int minutes) || minutes is < 0 or > 59 ||
            !int.TryParse(SleepSecondsBox.Text, out int seconds) || seconds is < 0 or > 59 ||
            !SettingRanges.KeyboardSleepSeconds.Contains(hours * 3600 + minutes * 60 + seconds))
        {
            FluentDialog.Warn(AppServices.Loc["Lighting.SleepTimer.Invalid"]);
            return;
        }
        int visit = _visit;
        bool enabled = SleepToggle.IsOn;
        int total = hours * 3600 + minutes * 60 + seconds;
        SleepApplyButton.IsEnabled = false;
        bool ok = await RunAsync(() => AppServices.Hardware.ApplyKeyboardSleepTimerAndSave(enabled, total));
        if (visit != _visit) return;
        if (!_resettingKeyboard) SleepApplyButton.IsEnabled = true;
        if (!ok) ShowFailure();
    }

    private void ShowBootLight(bool enabled)
    {
        _bootLightBinding = true;
        try { BootLightToggle.IsOn = enabled; }
        finally { _bootLightBinding = false; }
    }

    private async void BootLightToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || _bootLightBinding || !HasBootLight) return;
        bool enabled = BootLightToggle.IsOn;
        int visit = _visit;
        BootLightToggle.IsEnabled = false;
        bool ok = await RunAsync(() => AppServices.Hardware.ApplyKeyboardBootLightAndSave(enabled));
        if (visit != _visit) return;
        if (!_resettingKeyboard) BootLightToggle.IsEnabled = true;
        if (!ok)
        {
            ShowBootLight(!enabled);
            ShowFailure();
        }
        else
        {
            _keyboard.BootLightEnabled = enabled;
            _appliedKeyboard.BootLightEnabled = enabled;
        }
    }

    private int RememberedBarColor(LightBarEffect effect) =>
        _pendingBarColors.TryGetValue(effect, out var pending) ? pending.Color :
        _barColors.TryGetValue(effect, out int color) && color != 0 ? color & 0xFFFFFF : 0x0000FF;

    private void BuildBarPalette()
    {
        foreach (int color in LightBarPalette.Colors)
        {
            string hex = AppEnvironment.HexColor(color);
            var button = new Button
            {
                Style = ThemeResources.Style("SwatchButtonStyle"),
                Background = ColorBrush(color),
                Margin = new Thickness(0, 0, 8, 8),
            };
            ToolTipService.SetToolTip(button, hex);
            AutomationProperties.SetName(button, hex);
            button.Click += (_, _) =>
            {
                if (!CanEdit || !ColorState.BarColor || !button.IsEnabled || _bar.Color == color) return;
                _bar.Color = color;
                UpdateBarPreview();
                _ = ApplyBarAsync();
            };
            LightBarPalettePanel.Children.Add(button);
        }
    }

    private static LightBarSnapshot CloneBar(LightBarSnapshot bar) => new()
    {
        Effect = Enum.IsDefined(bar.Effect) ? bar.Effect : LightBarEffect.Static,
        Brightness = SettingRanges.LightBarBrightness.Clamp(bar.Brightness),
        Speed = SettingRanges.LightBarSpeed.Clamp(bar.Speed),
        Color = bar.Color & 0xFFFFFF,
    };

    internal void ShowAppliedBar()
    {
        _bar = CloneBar(_appliedBar);
        Bind(ShowBar);
    }

    private void ShowBar()
    {
        foreach (UIElement child in LightBarEffectPanel.Children)
            if (child is RadioButton radio) radio.IsChecked = Equals(radio.Tag, _bar.Effect);
        LightBarBrightnessSlider.Value = _bar.Brightness;
        LightBarBrightnessValue.Text = _bar.Brightness.ToString();
        LightBarSpeedSlider.Value = _bar.Speed;
        LightBarSpeedValue.Text = _bar.Speed.ToString();
        UpdateBarPreview();
    }

    private void UpdateBarPreview(bool updateCapabilities = true)
    {
        UpdateOffButtons();
        var colors = ColorState;
        if (updateCapabilities) UpdateColorVisibility(colors);
        var loc = AppServices.Loc;
        // Disabled swatches show the retained Static selection, not an animation's app-only RGB.
        int previewColor = colors.BarColor ? _bar.Color : RememberedBarColor(LightBarEffect.Static);
        if (_shownBarPreviewColor != previewColor)
        {
            _shownBarPreviewColor = previewColor;
            LightBarColorPreview.Background = ColorBrush(previewColor);
        }
        LightBarPreviewControl.UpdatePreview(_bar.Effect, _bar.Color, _bar.Brightness, _bar.Speed);
        string format = loc[colors.BarColor ? "Lighting.ConfigSummary" : "Lighting.ConfigSummaryNoColor"];
        LightBarSummary.Text = string.Format(format, loc[$"Lighting.LightBarEffect.{_bar.Effect}"],
            _bar.Brightness, _bar.Speed, AppEnvironment.HexColor(_bar.Color));
    }

    private void LightBarPresetApplyButton_Click(object sender, RoutedEventArgs e)
    {
        int index = LightBarPresetCombo.SelectedIndex;
        if (!CanEdit || index < 0 || index >= LightBarPresets.Length) return;
        var preset = LightBarPresets[index];
        _bar = new LightBarSnapshot { Effect = preset.Effect, Brightness = preset.Brightness, Speed = preset.Speed, Color = preset.Color };
        Bind(ShowBar);
        _ = ApplyBarAsync();
    }

    private void LightBarBrightnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!CanEdit) return;
        _bar.Brightness = (int)Math.Round(e.NewValue);
        LightBarBrightnessValue.Text = _bar.Brightness.ToString();
        ScheduleBarApply();
    }

    private void LightBarSpeedSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!CanEdit) return;
        _bar.Speed = (int)Math.Round(e.NewValue);
        LightBarSpeedValue.Text = _bar.Speed.ToString();
        ScheduleBarApply();
    }

    private void ScheduleBarApply()
    {
        UpdateBarPreview(updateCapabilities: false);
        if (!IsLoaded) return;
        ++_barRevision;
        _lightBarApplyTimer.Trigger();
    }

    private void FlushBarEdit()
    {
        if (!_lightBarApplyTimer.IsPending) return;
        _lightBarApplyTimer.Cancel();
        _ = ApplyBarAsync();
    }

    private async Task ApplyBarAsync(bool showOsd = false, LightBarSnapshot? lastLit = null)
    {
        _lightBarApplyTimer.Cancel();
        int visit = _visit, revision = ++_barRevision;
        var request = CloneBar(_bar);
        // A quick round trip must pick up the latest draft, not a previous successful write.
        _pendingBarColors[request.Effect] = (revision, request.Color);
        if (lastLit is not null)
        {
            _barOffRevision = revision;
            UpdateMemoryButtons();
        }
        bool ok = await RunAsync(() => AppServices.Hardware.ApplyLightBarAndSave(request, lastLit));
        if (_pendingBarColors.TryGetValue(request.Effect, out var pending) && pending.Revision == revision)
            _pendingBarColors.Remove(request.Effect);
        if (visit != _visit) return;
        if (ok)
        {
            _appliedBar = request;
            _barColors[request.Effect] = request.Color;
            if (lastLit is not null) _lastLitBar = lastLit;
        }
        if (_barOffRevision == revision)
        {
            _barOffRevision = null;
            UpdateMemoryButtons();
        }
        if (revision != _barRevision) return;
        if (!ok)
        {
            ShowAppliedBar();
            ShowFailure();
        }
        else if (showOsd) Notify("Lighting.LightBar", $"Lighting.LightBarEffect.{request.Effect}");
    }

    private void LightBarOffButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !LightBarOffButton.IsEnabled || _bar.Brightness <= 0) return;
        var lastLit = CloneBar(_bar);
        _bar.Brightness = 0;
        Bind(ShowBar);
        _ = ApplyBarAsync(lastLit: lastLit);
    }

    private void LightBarRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || !LightBarRestoreButton.IsEnabled || _lastLitBar is null) return;
        _bar = CloneBar(_lastLitBar);
        Bind(ShowBar);
        _ = ApplyBarAsync();
    }

    private async void LightBarResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit) return;
        _lightBarApplyTimer.Cancel();
        int visit = _visit;
        ++_barRevision;
        SetSectionEnabled(LightBarCard, false);
        bool ok = await RunAsync(AppServices.Hardware.ResetLightBarDefaults);
        if (visit != _visit) return;
        SetSectionEnabled(LightBarCard, true);
        if (ok)
        {
            var defaults = HardwareService.CreateCcDefaultState();
            _appliedBar = new LightBarSnapshot
            {
                Effect = defaults.LightBarEffect,
                Brightness = defaults.LightBarBrightness,
                Speed = defaults.LightBarSpeed,
                Color = defaults.LightBarColor,
            };
            _barColors[_appliedBar.Effect] = _appliedBar.Color;
            _lastLitBar = null;
        }
        UpdateMemoryButtons();
        UpdateOffButtons();
        ShowAppliedBar();
        if (!ok) ShowFailure();
        else Notify("Lighting.LightBar", "Lighting.Reset");
    }

    private void UpdateMemoryButtons()
    {
        var loc = AppServices.Loc;
        // Completing one channel (or an older off command) must not unlock a pending restore on the other.
        KeyboardRestoreButton.IsEnabled = _ready && HasKeyboard && _keyboardOffRevision is null && _lastLitKeyboard is not null;
        ToolTipService.SetToolTip(KeyboardRestoreButton, loc[_lastLitKeyboard is null ? "Lighting.NoLastState" : "Lighting.RestoreLastTip"]);
        LightBarRestoreButton.IsEnabled = _ready && Caps.HasLightBar && _barOffRevision is null && _lastLitBar is not null;
        ToolTipService.SetToolTip(LightBarRestoreButton, loc[_lastLitBar is null ? "Lighting.NoLastState" : "Lighting.RestoreLastTip"]);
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
        PerKeyHint.Text = loc["Lighting.PerKey.Hint"];
        PerKeyFillButton.Content = loc["Lighting.PerKey.Fill"];
        PerKeyClearButton.Content = loc["Lighting.PerKey.Clear"];
        PerKeyRowFillButton.Content = loc["Lighting.PerKey.FillRow"];
        PerKeyRowClearButton.Content = loc["Lighting.PerKey.ClearRow"];
        AutomationProperties.SetName(PerKeyRowCombo, loc["Lighting.Row"]);
        ZoneFillAllButton.Content = loc["Lighting.Zone.FillAll"];
        KeyboardOffButton.Content = loc["Lighting.TurnOff"];
        KeyboardRestoreButton.Content = loc["Lighting.RestoreLast"];
        KeyboardResetButton.Content = loc["Lighting.Reset"];
        ToolTipService.SetToolTip(KeyboardResetButton, loc["Lighting.ResetTip"]);
        SleepTitle.Text = loc["Lighting.SleepTimer"];
        SleepNote.Text = loc["Lighting.SleepTimer.Note"];
        SleepHoursLabel.Text = loc["Lighting.SleepTimer.Hours"];
        SleepMinutesLabel.Text = loc["Lighting.SleepTimer.Minutes"];
        SleepSecondsLabel.Text = loc["Lighting.SleepTimer.Seconds"];
        SleepApplyButton.Content = loc["Common.Apply"];
        BootLightTitle.Text = loc["Lighting.BootLight"];
        BootLightNote.Text = loc["Lighting.BootLight.Note"];
        LightBarTitle.Text = loc["Lighting.LightBar"];
        LightBarEffectTitle.Text = loc["Lighting.Effect"];
        LightBarBrightnessLabel.Text = loc["Lighting.Brightness"];
        LightBarSpeedLabel.Text = loc["Lighting.Speed"];
        LightBarColorLabel.Text = loc["Lighting.Color"];
        LightBarColorHint.Text = loc["Lighting.LightBar.PaletteNote"];
        LightBarPresetTitle.Text = loc["Lighting.LightBar.Preset"];
        LightBarPresetApplyButton.Content = loc["Common.Apply"];
        LightBarOffButton.Content = loc["Lighting.TurnOff"];
        LightBarRestoreButton.Content = loc["Lighting.RestoreLast"];
        LightBarResetButton.Content = loc["Lighting.Reset"];
        ToolTipService.SetToolTip(LightBarResetButton, loc["Lighting.ResetTip"]);
        if (_ready) BuildEditors();
    }
}
