// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace ClevoOpenControl.Views;

public sealed class LangOption
{
    public string Code { get; init; } = "auto";
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class ThemeOption
{
    public ThemePreference Theme { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class StartupOption
{
    public bool MinimizeToTray { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class IntervalOption
{
    public int Milliseconds { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class LogRetentionOption
{
    public int Days { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class UpdateIntervalOption
{
    public int Hours { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class OsdDurationOption
{
    public int Seconds { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class SettingsPage : UserControl
{
    private static readonly Color SuccessBrushFallback = Color.FromArgb(255, 0x0F, 0x7B, 0x0F);
    private static readonly Color CautionBrushFallback = Color.FromArgb(255, 0xCA, 0x50, 0x10);

    private bool _loading = true;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _initialized;
    private bool _ccBusy;
    private readonly List<LangOption> _languages = [];
    private readonly List<ThemeOption> _themes = [];
    private readonly List<StartupOption> _startupOptions = [];
    private readonly List<IntervalOption> _intervalOptions = [];
    private readonly List<LogRetentionOption> _logRetentionOptions = [];
    private readonly List<UpdateIntervalOption> _updateIntervalOptions = [];
    private readonly List<OsdDurationOption> _osdDurationOptions = [];

    public SettingsPage()
    {
        InitializeComponent();
        ComponentsStatusGlyph.Margin = IconLayout.TopAlignedIconMargin;
        OsdOpacitySlider.LostFocus += (_, _) => CommitOsdOpacity();
        OsdOpacitySlider.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, _) => CommitOsdOpacity()), handledEventsToo: true);
        OsdOpacitySlider.PreviewKeyUp += (_, _) => CommitOsdOpacity();
        _languages.Add(new LangOption { Code = "auto" });
        foreach (var language in AppServices.Loc.AvailableLanguages)
            _languages.Add(new LangOption { Code = language.Code, Display = language.DisplayName });
        _themes.AddRange(new[]
        {
            new ThemeOption { Theme = ThemePreference.System },
            new ThemeOption { Theme = ThemePreference.Dark },
            new ThemeOption { Theme = ThemePreference.Light },
        });
        _startupOptions.AddRange(new[]
        {
            new StartupOption { MinimizeToTray = true },
            new StartupOption { MinimizeToTray = false },
        });
        foreach (int milliseconds in SettingChoices.TelemetryIntervalMs)
            _intervalOptions.Add(new IntervalOption { Milliseconds = milliseconds });
        foreach (int days in SettingChoices.LogRetentionDays)
            _logRetentionOptions.Add(new LogRetentionOption { Days = days });
        foreach (int hours in SettingChoices.UpdateCheckIntervalHours)
            _updateIntervalOptions.Add(new UpdateIntervalOption { Hours = hours });
        foreach (int seconds in SettingChoices.OsdDurationSeconds)
            _osdDurationOptions.Add(new OsdDurationOption { Seconds = seconds });
        LanguageCombo.ItemsSource = _languages;
        ThemeCombo.ItemsSource = _themes;
        StartupBehaviorCombo.ItemsSource = _startupOptions;
        IntervalCombo.ItemsSource = _intervalOptions;
        LogRetentionCombo.ItemsSource = _logRetentionOptions;
        UpdateIntervalCombo.ItemsSource = _updateIntervalOptions;
        OsdDurationCombo.ItemsSource = _osdDurationOptions;
        Loaded += (_, _) =>
        {
            AppServices.UpdateScheduler.Checked -= OnUpdateCheckCompleted;
            AppServices.UpdateScheduler.Checked += OnUpdateCheckCompleted;
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            if (!_initialized) { _initialized = true; LoadFromSettings(); }
        };
        Unloaded += (_, _) =>
        {
            AppServices.UpdateScheduler.Checked -= OnUpdateCheckCompleted;
            ThemeService.ThemeApplied -= OnThemeApplied;
        };
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(ApplyThemeChange); return; }
        ApplyThemeChange();
    }

    private void ApplyThemeChange()
    {
        SyncThemeSelection();
        RefreshAcpiStatus();
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        LoadFromSettings();
    }

    private void SetToggleState(ToggleSwitch toggle, bool value)
    {
        if (toggle.IsOn == value) return;
        bool previous = _loading;
        _loading = true;
        try { toggle.IsOn = value; }
        finally { _loading = previous; }
    }

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = AppServices.Settings.Current;
            BuildOptionDisplays();
            var languageOption = _languages.FirstOrDefault(l => l.Code.Equals(s.Language, StringComparison.OrdinalIgnoreCase)) ?? _languages[0];
            LanguageCombo.SelectedItem = languageOption;
            ThemeCombo.SelectedItem = _themes.FirstOrDefault(t => t.Theme == s.Theme) ?? _themes[0];
            StartupBehaviorCombo.SelectedItem = _startupOptions.FirstOrDefault(o => o.MinimizeToTray == s.StartMinimized) ?? _startupOptions[0];
            int interval = SettingRanges.TelemetryIntervalMs.Clamp(s.TelemetryIntervalMs);
            var intervalOption = _intervalOptions.FirstOrDefault(o => o.Milliseconds == interval);
            intervalOption ??= _intervalOptions.OrderBy(o => Math.Abs(o.Milliseconds - interval)).First();
            IntervalCombo.SelectedItem = intervalOption;
            int retention = SettingChoices.Contains(SettingChoices.LogRetentionDays, s.LogRetentionDays)
                ? s.LogRetentionDays : SettingChoices.LogRetentionDays[0];
            LogRetentionCombo.SelectedItem = _logRetentionOptions.First(o => o.Days == retention);
            AppEnvironment.LogRetentionDays = retention;
            int updateHours = SettingChoices.Contains(SettingChoices.UpdateCheckIntervalHours, s.UpdateCheckIntervalHours)
                ? s.UpdateCheckIntervalHours
                : AppSettings.DefaultUpdateCheckIntervalHours;
            AutoUpdateToggle.IsOn = s.AutoUpdateCheck;
            UpdateIntervalCombo.SelectedItem = _updateIntervalOptions.First(o => o.Hours == updateHours);
            UpdateIntervalCombo.IsEnabled = s.AutoUpdateCheck;
            ToolTipService.SetToolTip(UpdateIntervalCombo,
                s.AutoUpdateCheck ? null : AppServices.Loc["Settings.UpdateIntervalAutoOnly"]);
            RefreshUpdateStatus();
            CloseToTrayToggle.IsOn = s.CloseToTray;
            TrayStatusToggle.IsOn = s.TrayStatusEnabled;
            OsdToggle.IsOn = s.OsdEnabled;
            OsdOpacitySlider.Value = SettingRanges.OsdOpacityPercent.Clamp(s.OsdOpacity);
            OsdOpacityValue.Text = $"{OsdOpacitySlider.Value:0}%";
            int durationSeconds = Math.Clamp((int)Math.Round(s.OsdDurationMs / 1000.0),
                SettingRanges.OsdDurationMs.Min / 1000, SettingRanges.OsdDurationMs.Max / 1000);
            OsdDurationCombo.SelectedItem = _osdDurationOptions.First(o => o.Seconds == durationSeconds);
            AutoStartToggle.IsOn = s.AutoStart;
            CcShieldToggle.IsOn = CanManageCc && s.CcShieldEnabled;
            UpdateCcActions();
            VramClockEffectiveToggle.IsOn = s.VramClockDisplay == VramClockDisplayMode.Effective;
            EfficiencyModeToggle.IsOn = s.EfficiencyMode;
            RefreshAcpiStatus();
            OpenDriversButton.IsEnabled = HasDriverFolder;
        }
        finally { _loading = false; }
    }

    private void RefreshAcpiStatus()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        ComponentsStatusLabel.Text = loc["Settings.ComponentsStatus"];
        AcpiStatusLabel.Text = loc["Settings.AcpiStatus"];
        var missing = ComponentHealth.GetMissing(caps, AppServices.Settings.Current);
        bool ready = !caps.AcpiQueryFailed && missing.Count == 0;
        ComponentsStatusGlyph.Kind = ready ? VectorIconKind.CircleCheck : VectorIconKind.Warning;
        ComponentsStatusGlyph.Foreground = ready
            ? ThemeResources.Brush(this, "SystemFillColorSuccessBrush", SuccessBrushFallback)
            : ThemeResources.Brush(this, "SystemFillColorCautionBrush", CautionBrushFallback);
        ComponentsStatusText.Text = caps.AcpiQueryFailed ? loc["HardwareNotice.Body.QueryFailed"] : ready
            ? loc["Components.StatusOk"]
            : string.Format(loc["Components.StatusMissing"], ComponentHealth.FormatMissing(missing, loc));
        VramClockRow.Visibility = caps.HasDiscreteGpu && caps.HasNvidiaGpu ? Visibility.Visible : Visibility.Collapsed;
        AcpiDevicePanel.Children.Clear();
        AcpiSection.Visibility = Visibility.Collapsed;
        if (caps.AcpiQueryFailed) return;
        var report = CurrentEnvironment(caps);
        foreach (var deviceId in report.CurrentAcpiIds.Concat(report.MissingAcpiIds).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var device = caps.AcpiDevices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            AcpiDevicePanel.Children.Add(BuildAcpiDeviceRow(deviceId, device, loc));
            AcpiSection.Visibility = Visibility.Visible;
        }
    }

    private UIElement BuildAcpiDeviceRow(string deviceId, AcpiBridgeDevice? device, LocalizationService loc)
    {
        var grid = new Grid { Margin = AcpiDevicePanel.Children.Count == 0 ? default : new Thickness(0, 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var idText = new TextBlock { Text = deviceId, FontSize = 13, FontWeight = FontWeights.Normal };
        idText.Foreground = ThemeResources.PrimaryText(this);
        var nameText = new TextBlock
        {
            Text = device?.Name ?? loc["Settings.AcpiMissing"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };
        if (ThemeResources.Style("CaptionTextStyle") is { } captionStyle) nameText.Style = captionStyle;
        var namePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        namePanel.Children.Add(idText);
        namePanel.Children.Add(nameText);
        grid.Children.Add(namePanel);

        bool present = device is not null;
        bool statusOk = present && device!.Status.Equals("OK", StringComparison.OrdinalIgnoreCase);
        bool hasVersion = present && !string.IsNullOrWhiteSpace(device!.DriverVersion) &&
                          !device.DriverVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase);
        bool ok = statusOk && hasVersion;
        string statusText = !present ? loc["Settings.AcpiMissing"]
            : !statusOk ? loc["Settings.AcpiStatusBad"]
            : !hasVersion ? loc["Settings.AcpiVersionUnknown"]
            : loc["Settings.AcpiReady"];
        var glyph = new VectorIcon
        {
            Kind = ok ? VectorIconKind.CircleCheck : VectorIconKind.Warning,
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = IconLayout.InlineIconMargin(),
        };
        glyph.Foreground = ok
            ? ThemeResources.Brush(this, "SystemFillColorSuccessBrush", SuccessBrushFallback)
            : ThemeResources.Brush(this, "SystemFillColorCautionBrush", CautionBrushFallback);
        var status = new TextBlock { Text = statusText, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        status.Foreground = ok
            ? ThemeResources.Brush(this, "SystemFillColorSuccessBrush", SuccessBrushFallback)
            : ThemeResources.SecondaryText(this);
        var statusPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        statusPanel.Children.Add(glyph);
        statusPanel.Children.Add(status);

        string version = hasVersion ? $"v{device!.DriverVersion}" : loc["Common.NotAvailable"];
        var versionText = new TextBlock
        {
            Text = version,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0),
        };
        if (ThemeResources.Style("MetricLabelStyle") is { } metricStyle) versionText.Style = metricStyle;

        var rightPanel = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        rightPanel.Children.Add(statusPanel);
        rightPanel.Children.Add(versionText);
        Grid.SetColumn(rightPanel, 1);
        grid.Children.Add(rightPanel);
        return grid;
    }

    private void BuildOptionDisplays()
    {
        var loc = AppServices.Loc;
        _languages[0].Display = loc["Settings.Language.Auto"];
        var availableLanguages = loc.AvailableLanguages;
        for (int i = 0; i < availableLanguages.Count && i + 1 < _languages.Count; i++)
            _languages[i + 1].Display = availableLanguages[i].DisplayName;
        _themes[0].Display = loc["Settings.Theme.System"];
        _themes[1].Display = loc["Settings.Theme.Dark"];
        _themes[2].Display = loc["Settings.Theme.Light"];
        _startupOptions[0].Display = loc["Settings.Startup.Minimized"];
        _startupOptions[1].Display = loc["Settings.Startup.ShowWindow"];
        string intervalFormat = loc["Settings.Interval.Value"];
        string intervalDefaultFormat = loc["Settings.Interval.ValueDefault"];
        foreach (var option in _intervalOptions)
        {
            string format = option.Milliseconds == AppSettings.DefaultTelemetryIntervalMs ? intervalDefaultFormat : intervalFormat;
            option.Display = string.Format(format, option.Milliseconds / 1000);
        }
        string logFormat = loc["Settings.LogRetention.Value"];
        string logDefaultFormat = loc["Settings.LogRetention.ValueDefault"];
        foreach (var option in _logRetentionOptions)
        {
            string format = option.Days == 3 ? logDefaultFormat : logFormat;
            option.Display = string.Format(format, option.Days);
        }
        string updateFormat = loc["Settings.UpdateInterval.Value"];
        string updateDefaultFormat = loc["Settings.UpdateInterval.ValueDefault"];
        foreach (var option in _updateIntervalOptions)
        {
            string format = option.Hours == AppSettings.DefaultUpdateCheckIntervalHours ? updateDefaultFormat : updateFormat;
            option.Display = string.Format(format, option.Hours);
        }
        string osdDurationFormat = loc["Osd.DurationValue"];
        string osdDurationDefaultFormat = loc["Osd.DurationValueDefault"];
        foreach (var option in _osdDurationOptions)
        {
            string format = option.Seconds == AppSettings.DefaultOsdDurationMs / 1000
                ? osdDurationDefaultFormat
                : osdDurationFormat;
            option.Display = string.Format(format, option.Seconds);
        }
    }

    private void OnUpdateCheckCompleted(object? sender, UpdateCheckResult result)
    {
        if (!UiThread.HasAccess)
        {
            UiThread.Post(RefreshUpdateStatus);
            return;
        }
        RefreshUpdateStatus();
    }

    private void RefreshUpdateStatus()
    {
        if (UpdateStatusText is null) return;
        var loc = AppServices.Loc;
        var s = AppServices.Settings.Current;
        string knownVersion = s.LastKnownUpdateVersion;
        if (string.IsNullOrWhiteSpace(knownVersion) &&
            AppServices.Updates.Cached is { Success: true, UpdateAvailable: true } cached &&
            !string.IsNullOrWhiteSpace(cached.LatestVersion))
            knownVersion = cached.LatestVersion!;
        bool hasUpdate = !string.IsNullOrWhiteSpace(knownVersion) &&
                         UpdateService.CompareVersions(knownVersion, AppEnvironment.VersionOnly) > 0;
        if (hasUpdate)
        {
            UpdateStatusText.Text = string.Format(loc["Settings.UpdateStatusAvailable"], knownVersion);
            ToolTipService.SetToolTip(UpdateStatusText,
                string.IsNullOrWhiteSpace(s.LastKnownUpdateTitle) ? null : s.LastKnownUpdateTitle);
        }
        else if (s.LastUpdateCheckUtc != default)
        {
            UpdateStatusText.Text = string.Format(loc["Settings.UpdateStatusChecked"],
                s.LastUpdateCheckUtc.ToLocalTime().ToString("g"), AppEnvironment.VersionOnly);
            ToolTipService.SetToolTip(UpdateStatusText, null);
        }
        else
        {
            UpdateStatusText.Text = loc["Settings.UpdateNeverChecked"];
            ToolTipService.SetToolTip(UpdateStatusText, null);
        }
        ToolTipService.SetToolTip(OpenUpdateButton, ReleasePageUrl);
    }

    private void SyncThemeSelection()
    {
        if (!_initialized) return;
        bool previous = _loading;
        _loading = true;
        try
        {
            ThemeCombo.SelectedItem = _themes.FirstOrDefault(t => t.Theme == AppServices.Settings.Current.Theme) ?? _themes[0];
        }
        finally { _loading = previous; }
    }

    private void ShowResult(bool success, string title, string message) =>
        ShowResult(success ? InfoBarSeverity.Success : InfoBarSeverity.Warning, title, message);

    private void ShowResult(InfoBarSeverity severity, string title, string message)
    {
        ResultBar.Severity = severity;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ToolTipService.SetToolTip(ResultBar, null);
        ResultBar.IsOpen = true;
    }

    private static string FormatFailureDetails(IReadOnlyList<string> errors)
    {
        var details = errors.Where(e => !string.IsNullOrWhiteSpace(e))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        if (details.Count == 0) return string.Empty;
        string text = string.Join("; ", details);
        if (errors.Count > details.Count) text += " …";
        return text;
    }

    private bool SavePreference(Action<AppSettings> edit)
    {
        if (AppServices.Settings.Update(edit)) return true;
        LoadFromSettings();
        ShowResult(false, AppServices.Loc["Common.Failed"], AppServices.Loc["Settings.SaveFailed"]);
        return false;
    }

    /// <summary>
    /// Persists a dropdown choice on a worker thread so opening/closing the popup never
    /// blocks the UI thread on JSON serialization, disk writes or tray notifications.
    /// </summary>
    private async Task<bool> SavePreferenceAsync(Action<AppSettings> edit)
    {
        await _saveGate.WaitAsync();
        try
        {
            bool saved;
            try { saved = await Task.Run(() => AppServices.Settings.Update(edit)); }
            catch (Exception ex)
            {
                AppEnvironment.Log("Settings save failed", ex);
                saved = false;
            }
            if (saved) return true;
            LoadFromSettings();
            ShowResult(false, AppServices.Loc["Common.Failed"], AppServices.Loc["Settings.SaveFailed"]);
            return false;
        }
        finally { _saveGate.Release(); }
    }

    private async void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedItem is not LangOption option) return;
        if (!await SavePreferenceAsync(s => s.Language = option.Code)) return;
        // Let the popup finish closing before ApplyLanguage rebuilds the option lists.
        if (!DispatcherQueue.TryEnqueue(() => AppServices.Loc.ApplyPreference(option.Code)))
            AppServices.Loc.ApplyPreference(option.Code);
    }

    private async void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedItem is not ThemeOption option) return;
        if (!await SavePreferenceAsync(s => s.Theme = option.Theme)) return;
        if (WindowHelper.FindWindow(this) is { } window) ThemeService.Apply(option.Theme, window);
    }

    private async void OsdToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = OsdToggle.IsOn;
        if (!await SavePreferenceAsync(s => s.OsdEnabled = value)) return;
        AppServices.Osd.Enabled = value;
    }

    private void OsdOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (OsdOpacityValue is null) return;
        OsdOpacityValue.Text = $"{e.NewValue:0}%";
    }

    private async void CommitOsdOpacity()
    {
        if (_loading) return;
        int value = SettingRanges.OsdOpacityPercent.Clamp((int)Math.Round(OsdOpacitySlider.Value));
        if (value == AppServices.Settings.Current.OsdOpacity) return;
        if (!await SavePreferenceAsync(s => s.OsdOpacity = value)) return;
        AppServices.Osd.OpacityPercent = value;
    }

    private async void OsdDurationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || OsdDurationCombo.SelectedItem is not OsdDurationOption option) return;
        int value = option.Seconds * 1000;
        if (!await SavePreferenceAsync(s => s.OsdDurationMs = value)) return;
        AppServices.Osd.DurationMs = value;
    }

    private void OsdPreviewButton_Click(object sender, RoutedEventArgs e) =>
        AppServices.Osd.Preview(AppServices.Loc["Controls.Brightness"], "65%", OsdGlyphs.Brightness);

    private async void StartupBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || StartupBehaviorCombo.SelectedItem is not StartupOption option) return;
        if (!await SavePreferenceAsync(s => s.StartMinimized = option.MinimizeToTray)) return;
    }

    private async void IntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntervalCombo.SelectedItem is not IntervalOption option) return;
        if (!await SavePreferenceAsync(s => s.TelemetryIntervalMs = option.Milliseconds)) return;
        AppServices.Telemetry?.SetInterval(option.Milliseconds);
    }

    private async void LogRetentionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LogRetentionCombo.SelectedItem is not LogRetentionOption option) return;
        if (!await SavePreferenceAsync(s => s.LogRetentionDays = option.Days)) return;
        AppEnvironment.LogRetentionDays = option.Days;
        _ = Task.Run(AppEnvironment.ApplyLogRetention);
    }

    private async void AutoUpdateToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = AutoUpdateToggle.IsOn;
        if (!await SavePreferenceAsync(s => s.AutoUpdateCheck = value)) return;
        UpdateIntervalCombo.IsEnabled = value;
        ToolTipService.SetToolTip(UpdateIntervalCombo,
            value ? null : AppServices.Loc["Settings.UpdateIntervalAutoOnly"]);
        if (value) AppServices.UpdateScheduler.Wake();
    }

    private async void UpdateIntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || UpdateIntervalCombo.SelectedItem is not UpdateIntervalOption option) return;
        if (!await SavePreferenceAsync(s => s.UpdateCheckIntervalHours = option.Hours)) return;
        if (AppServices.Settings.Current.AutoUpdateCheck) AppServices.UpdateScheduler.Wake();
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (AppEnvironment.IsSafeMode)
        {
            ShowResult(false, loc["Common.SafeMode"], loc["Overview.SafeMode"]);
            return;
        }
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = loc["Common.Checking"];
        try
        {
            var result = await AppServices.UpdateScheduler.CheckAsync(manual: true);
            RefreshUpdateStatus();
            if (!result.Success)
                ShowResult(false, loc["Settings.UpdateFailed"], loc["Common.Failed"]);
            else if (!result.HasRelease)
                ShowResult(InfoBarSeverity.Informational, loc["Settings.NoReleaseYet"], loc["Settings.NoReleaseHint"]);
            else if (result.UpdateAvailable)
                ShowResult(InfoBarSeverity.Informational,
                    string.Format(loc["Settings.UpdateAvailable"], result.LatestVersion ?? string.Empty),
                    result.ReleaseTitle ?? string.Empty);
            else
                ShowResult(InfoBarSeverity.Success,
                    string.Format(loc["Settings.UpToDate"], result.CurrentVersion),
                    result.ReleaseTitle ?? string.Empty);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Manual update check failed", ex);
            ShowResult(false, loc["Settings.UpdateFailed"], loc["Common.Failed"]);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = loc["Settings.CheckUpdateNow"];
        }
    }

    private static string ReleasePageUrl => AppEnvironment.ResolveReleaseUrl(
        AppServices.Settings.Current.LastKnownUpdateUrl, AppServices.Updates.Cached?.ReleaseUrl);

    private void OpenUpdateButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl(ReleasePageUrl);

    private async void CloseToTrayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = CloseToTrayToggle.IsOn;
        if (!await SavePreferenceAsync(s => s.CloseToTray = value)) return;
    }

    private async void TrayStatusToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = TrayStatusToggle.IsOn;
        if (!await SavePreferenceAsync(s => s.TrayStatusEnabled = value)) return;
    }

    private async void VramClockEffectiveToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var mode = VramClockEffectiveToggle.IsOn
            ? VramClockDisplayMode.Effective
            : VramClockDisplayMode.Frequency;
        if (!await SavePreferenceAsync(s => s.VramClockDisplay = mode)) return;
    }

    private async void EfficiencyModeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = EfficiencyModeToggle.IsOn;
        await SavePreferenceAsync(s => s.EfficiencyMode = value);
    }

    private void ResetWindowButton_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Shell?.ResetWindowPlacement();
    }

    private async void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = AutoStartToggle.IsOn;
        AutoStartToggle.IsEnabled = false;
        try
        {
            var (ok, actual) = await Task.Run(() =>
            {
                bool saved = AutoStartService.SaveChoice(AppServices.Settings, value);
                return (saved, !saved && AutoStartService.TryReadEnabled(out var enabled)
                    ? enabled : AppServices.Settings.Current.AutoStart);
            });
            SetToggleState(AutoStartToggle, actual);
            ShowResult(ok, AppServices.Loc[ok ? "Settings.Saved" : "Common.Failed"], string.Empty);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Auto start toggle failed", ex);
            SetToggleState(AutoStartToggle, AppServices.Settings.Current.AutoStart);
            ShowResult(false, AppServices.Loc["Settings.AutoStart"], AppServices.Loc["Common.Failed"]);
        }
        finally { AutoStartToggle.IsEnabled = true; }
    }

    private static HardwareEnvironmentReport CurrentEnvironment(HardwareCapabilities caps) =>
        AppServices.Settings.Read(s => HardwareEnvironment.Evaluate(caps,
            s.LastHardwareModel, s.LastHardwareBoard, s.LastHardwareAcpi));

    private static bool CanManageCc => !AppEnvironment.IsSafeMode &&
        AppServices.Hardware.Capabilities is { IsClevoPlatform: true, HasDchu: true } caps &&
        CurrentEnvironment(caps).AcpiComplete;

    private void UpdateCcActions()
    {
        bool enabled = !_ccBusy && CanManageCc;
        CcShieldToggle.IsEnabled = ImportCcButton.IsEnabled = CleanCcButton.IsEnabled = enabled;
        if (!CanManageCc)
        {
            string reason = AppServices.Loc["Settings.CcUnavailable"];
            ToolTipService.SetToolTip(CcShieldToggle, reason);
            ToolTipService.SetToolTip(ImportCcButton, reason);
            ToolTipService.SetToolTip(CleanCcButton, reason);
        }
        else
        {
            ToolTipService.SetToolTip(CcShieldToggle, AppServices.Loc["Settings.CcShield.Desc"]);
            ToolTipService.SetToolTip(ImportCcButton, AppServices.Loc["Settings.ImportCc.Desc"]);
            ToolTipService.SetToolTip(CleanCcButton, AppServices.Loc["Settings.CleanCc.Desc"]);
        }
    }

    private void SetCcBusy(bool busy)
    {
        _ccBusy = busy;
        UpdateCcActions();
    }

    private async void CcShieldToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || _ccBusy) return;
        bool value = CcShieldToggle.IsOn;
        var loc = AppServices.Loc;
        SetCcBusy(true);
        try
        {
            if (!CanManageCc || !AppServices.Settings.TryCommit(s => { s.CcShieldEnabled = value; return true; }))
            {
                SetToggleState(CcShieldToggle, AppServices.Settings.Current.CcShieldEnabled);
                ShowResult(false, loc["Settings.CcShield"], loc["Common.Failed"]);
                return;
            }
            AppServices.CcGuard.Stop();
            var result = await Task.Run(() => value ? AppServices.CcCleanup.ApplyShield()
                : AppServices.CcCleanup.RestoreShieldHooks());
            if (value && AppServices.Settings.Current.CcShieldEnabled) AppServices.CcGuard.Start();
            bool ok = result.Errors.Count == 0;
            if (!ok) AppEnvironment.Log("CC shield errors: " + string.Join("; ", result.Errors));
            ShowResult(ok, loc["Settings.CcShield"], ok ? loc["Settings.Saved"]
                : string.Format(loc["Settings.ActionPartialDetails"], FormatFailureDetails(result.Errors)));
        }
        catch (Exception ex) { AppEnvironment.Log("CC shield failed", ex); ShowResult(false, loc["Settings.CcShield"], loc["Common.Failed"]); }
        finally { SetCcBusy(false); }
    }

    private async void ImportCcButton_Click(object sender, RoutedEventArgs e)
    {
        if (_ccBusy || !IsLoaded || !CanManageCc) return;
        var loc = AppServices.Loc;
        SetCcBusy(true);
        try
        {
            if (!await FluentDialog.ConfirmAsync(loc["Settings.ImportCc"], loc["Settings.ImportCc.Confirm"], loc["Settings.ImportCc.Action"], loc["Common.Cancel"]) ||
                !IsLoaded || !CanManageCc) return;
            var (result, warnings) = await Task.Run(() =>
            {
                var cc = AppServices.CcCompatibility;
                var snapshot = cc.ReadSnapshot();
                return (cc.ImportSettings(snapshot, AppServices.Settings), snapshot.Warnings);
            });
            if (!IsLoaded) return;
            var message = result switch
            {
                CcCompatibilityService.ImportResult.Imported => loc["Settings.ImportCc.Done"],
                CcCompatibilityService.ImportResult.Empty => loc["Settings.ImportCc.Empty"],
                CcCompatibilityService.ImportResult.ReadFailed => loc.Format("Settings.ImportCc.Failed", FormatFailureDetails(warnings)),
                _ => loc["Settings.SaveFailed"],
            };
            ShowResult(result == CcCompatibilityService.ImportResult.Imported, loc["Settings.ImportCc"], message);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("CC import failed", ex);
            if (IsLoaded) ShowResult(false, loc["Settings.ImportCc"], loc["Common.Failed"]);
        }
        finally { SetCcBusy(false); }
    }

    private async void CleanCcButton_Click(object sender, RoutedEventArgs e)
    {
        if (_ccBusy || !IsLoaded || !CanManageCc) return;
        var loc = AppServices.Loc;
        SetCcBusy(true);
        bool resumeGuard = false;
        try
        {
            if (!await FluentDialog.ConfirmAsync(loc["Settings.CleanCc"], loc["Settings.CleanCc.Confirm"], loc["Settings.CleanCc.Action"], loc["Common.Cancel"]) ||
                !IsLoaded || !CanManageCc) return;
            resumeGuard = AppServices.CcGuard.IsRunning;
            AppServices.CcGuard.Stop();
            var result = await Task.Run(() => AppServices.CcCleanup.DeepClean(removeUserConfigs: true));
            if (result.UninstallConfirmed && result.Errors.Count == 0 &&
                !AppServices.Settings.Update(s => s.UnsupportedConfigsCleaned = true))
                result.Errors.Add(loc["Common.PreferenceNotSaved"]);
            if (result.Errors.Count > 0) AppEnvironment.Log("CC cleanup errors: " + string.Join("; ", result.Errors));
            if (!IsLoaded) return;
            bool clean = result.Errors.Count == 0;
            string message = !clean ? loc.Format("Settings.CleanupPartialDetails", FormatFailureDetails(result.Errors))
                : result.UninstallConfirmed ? loc["Settings.CleanupDone"]
                : result.RemovedOrphanLinks > 0 ? loc.Format("Settings.CleanCc.Links", result.RemovedOrphanLinks)
                : loc["Settings.CleanCc.NoMatch"];
            ShowResult(clean && (result.UninstallConfirmed || result.RemovedOrphanLinks > 0), loc["Settings.CleanCc"], message);
            ToolTipService.SetToolTip(ResultBar, AppEnvironment.LogDir);
            if (result.RestartRecommended)
                await AskRestart(message + "\n\n" + loc["Settings.CleanCc.Restart"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("CC cleanup failed", ex);
            if (IsLoaded) ShowResult(false, loc["Settings.CleanCc"], loc["Common.Failed"]);
        }
        finally
        {
            SetCcBusy(false);
            if (resumeGuard && CanManageCc && AppServices.Settings.Current.CcShieldEnabled) AppServices.CcGuard.Start();
        }
    }

    private async Task AskRestart(string message)
    {
        var loc = AppServices.Loc;
        if (await FluentDialog.ConfirmAsync(loc["Settings.RestartTitle"], message, loc["Settings.RestartAction"], loc["Common.Cancel"]))
            RequestRestart();
    }

    public static void RequestRestart() => AppEnvironment.RestartSystem();

    private void SetupHelperButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppEnvironment.IsSafeMode) return;
        var helper = Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.SetupHelper.exe");
        if (!File.Exists(helper))
        {
            ShowResult(false, AppServices.Loc["Settings.RunSetupHelper"], AppServices.Loc["Common.Unsupported"]);
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(helper)
            {
                UseShellExecute = true,
                WorkingDirectory = AppEnvironment.BaseDirectory,
                Verb = "runas",
            };
            psi.ArgumentList.Add("--interactive");
            psi.ArgumentList.Add("--lang");
            psi.ArgumentList.Add(AppServices.Loc.CurrentLanguage);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Setup helper launch failed", ex);
            ShowResult(false, AppServices.Loc["Settings.RunSetupHelper"], AppServices.Loc["Common.Failed"]);
        }
    }

    private static bool HasDriverFolder => Directory.Exists(AppEnvironment.DriverDirectory) &&
        !AppEnvironment.IsReparsePointOrParent(AppEnvironment.DriverDirectory);

    private void OpenDriversButton_Click(object sender, RoutedEventArgs e)
    {
        if (!HasDriverFolder || !AppEnvironment.OpenFolder(AppEnvironment.DriverDirectory))
            ShowResult(false, AppServices.Loc["Common.Failed"], AppEnvironment.DriverDirectory);
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!AppEnvironment.OpenFolder(AppEnvironment.LogDir, createIfMissing: true))
            ShowResult(false, AppServices.Loc["Common.Failed"], AppEnvironment.LogDir);
    }

    private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
    {
        bool ok = AppLog.ClearAll();
        ShowResult(ok, AppServices.Loc[ok ? "Settings.LogsCleared" : "Common.Failed"],
            ok ? AppEnvironment.LogDir : string.Empty);
    }

    private async void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        string target;
        try
        {
            var window = WindowHelper.FindWindow(this) ?? AppServices.Shell?.OwnerWindow;
            if (window is null) return;
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"ClevoOpenControl-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = ".zip",
            };
            picker.FileTypeChoices.Add($"{loc["Common.ZipArchiveFileType"]} (*.zip)", new List<string> { ".zip" });
            InitializeWithWindow.Initialize(picker, WindowHelper.GetHwnd(window));
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            target = file.Path;
            if (string.IsNullOrEmpty(target)) return;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Diagnostic package export failed", ex);
            if (IsLoaded) ShowResult(false, loc["Settings.ExportDiagnosticsFailed"], loc["Common.Failed"]);
            return;
        }
        var hardware = AppServices.Hardware;
        var telemetry = AppServices.Telemetry?.Current;
        var settings = AppServices.Settings;
        ExportDiagnosticsButton.IsEnabled = false;
        try
        {
            await Task.Run(() => DiagnosticsService.ExportDiagnosticPackage(target, hardware, telemetry, settings));
            if (IsLoaded) ShowResult(true, loc["Settings.ExportDiagnosticsDone"], target);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Diagnostic package export failed", ex);
            if (IsLoaded) ShowResult(false, loc["Settings.ExportDiagnosticsFailed"], loc["Common.Failed"]);
        }
        finally { ExportDiagnosticsButton.IsEnabled = true; }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        SetupHelperButton.IsEnabled = !AppEnvironment.IsSafeMode;
        GeneralTitle.Text = loc["Settings.General"];
        LanguageLabel.Text = loc["Settings.Language"];
        ThemeLabel.Text = loc["Settings.Theme"];
        IntervalLabel.Text = loc["Settings.Interval"];
        VramClockLabel.Text = loc["Settings.VramClock"];
        ToolTipService.SetToolTip(VramClockLabel, loc["Settings.VramClock.Desc"]);
        ToolTipService.SetToolTip(VramClockEffectiveToggle, loc["Settings.VramClock.Desc"]);
        EfficiencyModeLabel.Text = loc["Settings.EfficiencyMode"];
        ToolTipService.SetToolTip(EfficiencyModeLabel, loc["Settings.EfficiencyMode.Desc"]);
        ToolTipService.SetToolTip(EfficiencyModeToggle, loc["Settings.EfficiencyMode.Desc"]);
        UpdateTitle.Text = loc["Settings.Updates"];
        ToolTipService.SetToolTip(UpdateTitle, loc["Settings.Updates.Desc"]);
        AutoUpdateLabel.Text = loc["Settings.AutoUpdate"];
        ToolTipService.SetToolTip(AutoUpdateToggle, loc["Settings.AutoUpdate.Desc"]);
        UpdateIntervalLabel.Text = loc["Settings.UpdateInterval"];
        ToolTipService.SetToolTip(UpdateIntervalCombo,
            UpdateIntervalCombo.IsEnabled ? null : loc["Settings.UpdateIntervalAutoOnly"]);
        CheckUpdateButton.Content = loc[CheckUpdateButton.IsEnabled ? "Settings.CheckUpdateNow" : "Common.Checking"];
        OpenUpdateButton.Content = loc["Settings.OpenRelease"];
        RefreshUpdateStatus();
        OsdTitle.Text = loc["Settings.Osd"];
        OsdEnableLabel.Text = loc["Settings.Osd.Enable"];
        OsdOpacityLabel.Text = loc["Settings.Osd.Opacity"];
        OsdDurationLabel.Text = loc["Settings.Osd.Duration"];
        OsdPreviewButton.Content = loc["Settings.Osd.Preview"];
        WindowTitle.Text = loc["Settings.Window"];
        StartupBehaviorLabel.Text = loc["Settings.Startup"];
        CloseToTrayLabel.Text = loc["Settings.CloseToTray"];
        ToolTipService.SetToolTip(CloseToTrayToggle, loc["Settings.CloseToTray.Desc"]);
        TrayStatusLabel.Text = loc["Settings.TrayStatus"];
        ToolTipService.SetToolTip(TrayStatusLabel, loc["Settings.TrayStatus.Desc"]);
        ToolTipService.SetToolTip(TrayStatusToggle, loc["Settings.TrayStatus.Desc"]);
        AutoStartLabel.Text = loc["Settings.AutoStart"];
        ToolTipService.SetToolTip(AutoStartToggle, loc["Settings.AutoStart.Desc"]);
        ResetWindowLabel.Text = loc["Settings.ResetWindow"];
        ResetWindowButton.Content = loc["Settings.ResetWindow.Button"];
        ToolTipService.SetToolTip(ResetWindowLabel, loc["Settings.ResetWindow.Desc"]);
        ToolTipService.SetToolTip(ResetWindowButton, loc["Settings.ResetWindow.Desc"]);
        CcTitle.Text = loc["Settings.CcSection"];
        CcShieldLabel.Text = loc["Settings.CcShield"];
        CcShieldDesc.Text = loc["Settings.CcShield.Desc"];
        ImportCcButton.Content = loc["Settings.ImportCc"];
        ToolTipService.SetToolTip(ImportCcButton, loc["Settings.ImportCc.Desc"]);
        CleanCcButton.Content = loc["Settings.CleanCc"];
        ToolTipService.SetToolTip(CleanCcButton, loc["Settings.CleanCc.Desc"]);
        UpdateCcActions();
        DriversTitle.Text = loc["Settings.Drivers"];
        ToolTipService.SetToolTip(DriversTitle, loc["Settings.Drivers.Desc"]);
        RefreshAcpiStatus();
        SetupHelperButton.Content = loc["Settings.RunSetupHelper"];
        OpenDriversButton.Content = loc["Settings.OpenDriverFolder"];
        ToolTipService.SetToolTip(OpenDriversButton, AppEnvironment.DriverDirectory);
        OpenDriversButton.IsEnabled = HasDriverFolder;
        LogsTitle.Text = loc["Settings.Logs"];
        LogRetentionLabel.Text = loc["Settings.LogRetention"];
        OpenLogsButton.Content = loc["Settings.OpenLogsFolder"];
        ToolTipService.SetToolTip(OpenLogsButton, AppEnvironment.LogDir);
        ClearLogsButton.Content = loc["Settings.ClearLogs"];
        ExportDiagnosticsButton.Content = loc["Settings.ExportDiagnostics"];
        ToolTipService.SetToolTip(ExportDiagnosticsButton, loc["Settings.ExportDiagnosticsTip"]);

        bool previous = _loading;
        _loading = true;
        try
        {
            BuildOptionDisplays();
            var langIndex = LanguageCombo.SelectedIndex;
            var themeIndex = ThemeCombo.SelectedIndex;
            var startupIndex = StartupBehaviorCombo.SelectedIndex;
            var intervalIndex = IntervalCombo.SelectedIndex;
            var logRetentionIndex = LogRetentionCombo.SelectedIndex;
            var updateIntervalIndex = UpdateIntervalCombo.SelectedIndex;
            var osdDurationIndex = OsdDurationCombo.SelectedIndex;
            LanguageCombo.ItemsSource = null; LanguageCombo.ItemsSource = _languages; LanguageCombo.SelectedIndex = langIndex;
            ThemeCombo.ItemsSource = null; ThemeCombo.ItemsSource = _themes; ThemeCombo.SelectedIndex = themeIndex;
            StartupBehaviorCombo.ItemsSource = null; StartupBehaviorCombo.ItemsSource = _startupOptions; StartupBehaviorCombo.SelectedIndex = startupIndex;
            IntervalCombo.ItemsSource = null; IntervalCombo.ItemsSource = _intervalOptions; IntervalCombo.SelectedIndex = intervalIndex;
            LogRetentionCombo.ItemsSource = null; LogRetentionCombo.ItemsSource = _logRetentionOptions; LogRetentionCombo.SelectedIndex = logRetentionIndex;
            UpdateIntervalCombo.ItemsSource = null; UpdateIntervalCombo.ItemsSource = _updateIntervalOptions; UpdateIntervalCombo.SelectedIndex = updateIntervalIndex;
            OsdDurationCombo.ItemsSource = null; OsdDurationCombo.ItemsSource = _osdDurationOptions; OsdDurationCombo.SelectedIndex = osdDurationIndex;
        }
        finally { _loading = previous; }
    }
}
