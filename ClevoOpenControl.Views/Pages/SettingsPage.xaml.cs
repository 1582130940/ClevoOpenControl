// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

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

public partial class SettingsPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private readonly List<LangOption> _languages = [];
    private readonly List<ThemeOption> _themes = [];
    private readonly List<StartupOption> _startupOptions = [];
    private readonly List<IntervalOption> _intervalOptions = [];
    private readonly List<LogRetentionOption> _logRetentionOptions = [];

    public SettingsPage()
    {
        InitializeComponent();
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
        _intervalOptions.AddRange(new[]
        {
            new IntervalOption { Milliseconds = 1000 },
            new IntervalOption { Milliseconds = 2000 },
            new IntervalOption { Milliseconds = 3000 },
            new IntervalOption { Milliseconds = 5000 },
        });
        _logRetentionOptions.AddRange(new[]
        {
            new LogRetentionOption { Days = 3 },
            new LogRetentionOption { Days = 7 },
            new LogRetentionOption { Days = 15 },
            new LogRetentionOption { Days = 30 },
        });
        LanguageCombo.ItemsSource = _languages;
        ThemeCombo.ItemsSource = _themes;
        StartupBehaviorCombo.ItemsSource = _startupOptions;
        IntervalCombo.ItemsSource = _intervalOptions;
        LogRetentionCombo.ItemsSource = _logRetentionOptions;
        ThemeService.ThemeApplied += (_, _) => SyncThemeSelection();
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; LoadFromSettings(); }
        };
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = AppServices.Settings.Current;
            BuildOptionDisplays();
            var languageOption = _languages.FirstOrDefault(l => l.Code.Equals(s.Language, StringComparison.OrdinalIgnoreCase)) ?? _languages[0];
            if (!languageOption.Code.Equals(s.Language, StringComparison.OrdinalIgnoreCase))
            {
                s.Language = languageOption.Code;
                AppServices.Settings.Save();
            }
            LanguageCombo.SelectedItem = languageOption;
            ThemeCombo.SelectedItem = _themes.FirstOrDefault(t => t.Theme == s.Theme) ?? _themes[0];
            StartupBehaviorCombo.SelectedItem = _startupOptions.FirstOrDefault(o => o.MinimizeToTray == s.StartMinimized) ?? _startupOptions[0];
            int interval = Math.Clamp(s.TelemetryIntervalMs, 1000, 5000);
            var intervalOption = _intervalOptions.FirstOrDefault(o => o.Milliseconds == interval);
            if (intervalOption is null)
            {
                intervalOption = _intervalOptions.OrderBy(o => Math.Abs(o.Milliseconds - interval)).First();
                s.TelemetryIntervalMs = intervalOption.Milliseconds;
                AppServices.Telemetry?.SetInterval(intervalOption.Milliseconds);
                AppServices.Settings.Save();
            }
            IntervalCombo.SelectedItem = intervalOption;
            int retention = s.LogRetentionDays is 3 or 7 or 15 or 30 ? s.LogRetentionDays : 3;
            if (retention != s.LogRetentionDays)
            {
                s.LogRetentionDays = retention;
                AppServices.Settings.Save();
            }
            LogRetentionCombo.SelectedItem = _logRetentionOptions.First(o => o.Days == retention);
            AppEnvironment.LogRetentionDays = retention;
            CloseToTrayToggle.IsChecked = s.CloseToTray;
            OsdToggle.IsChecked = s.OsdEnabled;
            OsdOpacitySlider.Value = Math.Clamp(s.OsdOpacity, 20, 100);
            OsdOpacityValue.Text = $"{OsdOpacitySlider.Value:0}%";
            OsdDurationSlider.Value = Math.Clamp(Math.Round(s.OsdDurationMs / 1000.0), 1, 5);
            OsdDurationValue.Text = string.Format(AppServices.Loc["Osd.DurationValue"], OsdDurationSlider.Value);
            AutoStartToggle.IsChecked = s.AutoStart;
            CcShieldToggle.IsChecked = s.CcShieldEnabled;
            RefreshAcpiStatus();
        }
        finally { _loading = false; }
    }

    private void RefreshAcpiStatus()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        ComponentsStatusLabel.Text = loc["Settings.ComponentsStatus"];
        AcpiStatusLabel.Text = loc["Settings.AcpiStatus"];
        var missing = ComponentHealth.GetMissing(caps);
        bool ready = missing.Count == 0;
        ComponentsStatusGlyph.Text = ready ? "\uE73E" : "\uE7BA";
        ComponentsStatusGlyph.SetResourceReference(TextBlock.ForegroundProperty,
            ready ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
        ComponentsStatusText.Text = ready
            ? loc["Components.StatusOk"]
            : string.Format(loc["Components.StatusMissing"], ComponentHealth.FormatMissing(missing, loc));
        AcpiDevicePanel.Children.Clear();
        foreach (var deviceId in ClevoHardware.CoreAcpiIds)
        {
            var device = caps.AcpiDevices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            AcpiDevicePanel.Children.Add(BuildAcpiDeviceRow(deviceId, device, loc));
        }
    }

    private UIElement BuildAcpiDeviceRow(string deviceId, AcpiBridgeDevice? device, LocalizationService loc)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var idText = new TextBlock { Text = deviceId, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        idText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var nameText = new TextBlock
        {
            Text = device?.Name ?? loc["Settings.AcpiMissing"],
            Style = (Style)FindResource("CaptionTextStyle"),
            Margin = new Thickness(0, 1, 0, 0),
        };
        var namePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        namePanel.Children.Add(idText);
        namePanel.Children.Add(nameText);
        grid.Children.Add(namePanel);

        bool present = device is not null;
        string version = present && !string.IsNullOrWhiteSpace(device!.DriverVersion) &&
                         !device.DriverVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? $"v{device.DriverVersion}"
            : loc["Common.NotAvailable"];
        var versionText = new TextBlock
        {
            Text = version,
            Style = (Style)FindResource("MetricLabelStyle"),
            Margin = new Thickness(12, 0, 0, 0),
        };
        Grid.SetColumn(versionText, 1);
        grid.Children.Add(versionText);

        bool ok = present && device!.Status.Equals("OK", StringComparison.OrdinalIgnoreCase) &&
                  !device.DriverVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase);
        string statusText = ok ? loc["Settings.AcpiReady"]
            : present ? loc["Settings.AcpiUnavailable"]
            : loc["Settings.AcpiMissing"];
        var glyph = new TextBlock
        {
            Text = ok ? "\uE73E" : "\uE7BA",
            FontFamily = (FontFamily)FindResource("IconFontFamily"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0),
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty,
            ok ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
        var status = new TextBlock { Text = statusText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        status.SetResourceReference(TextBlock.ForegroundProperty,
            ok ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush");
        var statusPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        statusPanel.Children.Add(glyph);
        statusPanel.Children.Add(status);
        Grid.SetColumn(statusPanel, 2);
        grid.Children.Add(statusPanel);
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

    private void ShowResult(bool success, string title, string message)
    {
        ResultBar.Severity = success ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedItem is not LangOption option) return;
        AppServices.Settings.Current.Language = option.Code;
        AppServices.Settings.Save();
        AppServices.Loc.ApplyPreference(option.Code);
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedItem is not ThemeOption option) return;
        AppServices.Settings.Current.Theme = option.Theme;
        AppServices.Settings.Save();
        if (Window.GetWindow(this) is { } window) ThemeService.Apply(option.Theme, window);
    }

    private void OsdToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = OsdToggle.IsChecked == true;
        AppServices.Settings.Current.OsdEnabled = value;
        AppServices.Settings.Save();
        AppServices.Osd.Enabled = value;
    }

    private void OsdOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OsdOpacityValue is null) return;
        OsdOpacityValue.Text = $"{e.NewValue:0}%";
        if (_loading) return;
        int value = (int)Math.Round(e.NewValue);
        AppServices.Settings.Current.OsdOpacity = value;
        AppServices.Settings.Save();
        AppServices.Osd.OpacityPercent = value;
    }

    private void OsdDurationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OsdDurationValue is null) return;
        OsdDurationValue.Text = string.Format(AppServices.Loc["Osd.DurationValue"], e.NewValue);
        if (_loading) return;
        int value = (int)Math.Round(e.NewValue) * 1000;
        AppServices.Settings.Current.OsdDurationMs = value;
        AppServices.Settings.Save();
        AppServices.Osd.DurationMs = value;
    }

    private void OsdPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (!AppServices.Settings.Current.OsdEnabled)
        {
            AppServices.Settings.Current.OsdEnabled = true;
            AppServices.Settings.Save();
            AppServices.Osd.Enabled = true;
            _loading = true;
            OsdToggle.IsChecked = true;
            _loading = false;
        }
        AppServices.Osd.Show(loc["Controls.Brightness"], "65%", OsdGlyphs.Brightness);
    }

    private void StartupBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || StartupBehaviorCombo.SelectedItem is not StartupOption option) return;
        AppServices.Settings.Current.StartMinimized = option.MinimizeToTray;
        AppServices.Settings.Save();
    }

    private void IntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntervalCombo.SelectedItem is not IntervalOption option) return;
        AppServices.Settings.Current.TelemetryIntervalMs = option.Milliseconds;
        AppServices.Settings.Save();
        AppServices.Telemetry?.SetInterval(option.Milliseconds);
    }

    private void LogRetentionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LogRetentionCombo.SelectedItem is not LogRetentionOption option) return;
        AppServices.Settings.Current.LogRetentionDays = option.Days;
        AppServices.Settings.Save();
        AppEnvironment.LogRetentionDays = option.Days;
        AppEnvironment.ApplyLogRetention();
    }

    private void CloseToTrayToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppServices.Settings.Current.CloseToTray = CloseToTrayToggle.IsChecked == true;
        AppServices.Settings.Save();
    }

    private void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = AutoStartToggle.IsChecked == true;
        AppServices.Settings.Current.AutoStart = value;
        AppServices.Settings.Save();
        bool ok = AppEnvironment.IsSafeMode || AutoStartService.SetEnabled(value);
        ShowResult(ok, AppServices.Loc["Settings.Saved"], string.Empty);
    }

    private async void CcShieldToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = CcShieldToggle.IsChecked == true;
        AppServices.Settings.Current.CcShieldEnabled = value;
        AppServices.Settings.Save();
        if (value)
        {
            var result = await Task.Run(() => AppServices.CcCleanup.ApplyShield());
            AppServices.CcGuard.Start();
            AppEnvironment.Log("CC shield actions: " + string.Join("; ", result.Actions));
            if (result.Errors.Count > 0) AppEnvironment.Log("CC shield errors: " + string.Join("; ", result.Errors));
            ShowResult(result.Errors.Count == 0, AppServices.Loc["Settings.ApplyShield"],
                result.Errors.Count == 0 ? AppServices.Loc["Settings.Saved"] : AppServices.Loc["Settings.ActionPartial"]);
        }
        else
        {
            AppServices.CcGuard.Stop();
            ShowResult(true, AppServices.Loc["Settings.Saved"], string.Empty);
        }
    }

    private async void ImportCleanButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (!await FluentDialog.ConfirmAsync(loc["Settings.ImportClean.ConfirmTitle"], loc["Settings.ImportClean.Confirm"]))
            return;
        ImportCleanButton.IsEnabled = false;
        try
        {
            // Read existing Control Center settings first, then apply them to our configuration.
            var snapshot = await Task.Run(() => AppServices.CcCompatibility.ReadSnapshot());
            AppServices.CcCompatibility.ImportInto(snapshot, AppServices.Settings.Current);
            AppServices.Settings.Current.CcConfigImported = true;
            AppServices.Settings.Save();

            var result = await Task.Run(() => AppServices.CcCleanup.DeepClean(removeUserConfigs: true));
            AppServices.Settings.Current.UnsupportedConfigsCleaned = true;
            AppServices.Settings.Current.CcConfigImported = true;
            AppServices.Settings.Save();
            AppEnvironment.Log("CC cleanup actions: " + string.Join("; ", result.Actions));
            if (result.Errors.Count > 0) AppEnvironment.Log("CC cleanup errors: " + string.Join("; ", result.Errors));
            bool clean = result.Errors.Count == 0;
            ShowResult(clean, loc["Settings.ImportClean"], clean ? loc["Settings.CleanupDone"] : loc["Settings.CleanupPartial"]);
            ResultBar.ToolTip = AppEnvironment.LogDir;
            if (result.RestartRecommended)
                await AskRestart(clean ? loc["Settings.ImportClean.Done"] : loc["Settings.CleanupPartial"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Import and clean failed", ex);
            ShowResult(false, loc["Settings.ImportClean"], ex.Message);
        }
        finally
        {
            ImportCleanButton.IsEnabled = true;
        }
    }

    private async Task AskRestart(string message)
    {
        var loc = AppServices.Loc;
        if (await FluentDialog.ConfirmAsync(loc["Settings.RestartTitle"], message))
            RequestRestart();
    }

    public static void RequestRestart()
    {
        try { Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { AppEnvironment.Log("Restart request failed", ex); }
    }

    private void SetupHelperButton_Click(object sender, RoutedEventArgs e)
    {
        var helper = Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.SetupHelper.exe");
        if (!File.Exists(helper))
        {
            ShowResult(false, AppServices.Loc["Settings.RunSetupHelper"], AppServices.Loc["Common.Unsupported"]);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(helper, $"--interactive --lang {AppServices.Loc.CurrentLanguage}")
            {
                UseShellExecute = true,
                WorkingDirectory = AppEnvironment.BaseDirectory,
                Verb = "runas",
            });
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Setup helper launch failed", ex);
            ShowResult(false, AppServices.Loc["Settings.RunSetupHelper"], ex.Message);
        }
    }

    private void OpenInstallButton_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", AppEnvironment.BaseDirectory) { UseShellExecute = true }); }
        catch (Exception ex) { AppEnvironment.Log("Open install folder failed", ex); }
    }

    private void OpenLogsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppEnvironment.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppEnvironment.LogDir) { UseShellExecute = true });
        }
        catch (Exception ex) { AppEnvironment.Log("Open log folder failed", ex); }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        GeneralTitle.Text = loc["Settings.General"];
        LanguageLabel.Text = loc["Settings.Language"];
        ThemeLabel.Text = loc["Settings.Theme"];
        IntervalLabel.Text = loc["Settings.Interval"];
        OsdTitle.Text = loc["Settings.Osd"];
        OsdEnableLabel.Text = loc["Settings.Osd.Enable"];
        OsdOpacityLabel.Text = loc["Settings.Osd.Opacity"];
        OsdDurationLabel.Text = loc["Settings.Osd.Duration"];
        OsdDurationValue.Text = string.Format(loc["Osd.DurationValue"], OsdDurationSlider.Value);
        OsdPreviewButton.Content = loc["Settings.Osd.Preview"];
        WindowTitle.Text = loc["Settings.Window"];
        StartupBehaviorLabel.Text = loc["Settings.Startup"];
        CloseToTrayLabel.Text = loc["Settings.CloseToTray"];
        CloseToTrayDesc.Text = loc["Settings.CloseToTray.Desc"];
        AutoStartLabel.Text = loc["Settings.AutoStart"];
        AutoStartDesc.Text = loc["Settings.AutoStart.Desc"];
        CcTitle.Text = loc["Settings.CcSection"];
        CcShieldLabel.Text = loc["Settings.CcShield"];
        CcShieldDesc.Text = loc["Settings.CcShield.Desc"];
        ImportCleanDesc.Text = loc["Settings.ImportClean.Desc"];
        ImportCleanButton.Content = loc["Settings.ImportClean"];
        DriversTitle.Text = loc["Settings.Drivers"];
        DriversDesc.Text = loc["Settings.Drivers.Desc"];
        RefreshAcpiStatus();
        SetupHelperButton.Content = loc["Settings.RunSetupHelper"];
        OpenInstallButton.Content = loc["Settings.OpenInstallFolder"];
        LogsTitle.Text = loc["Settings.Logs"];
        LogRetentionLabel.Text = loc["Settings.LogRetention"];
        OpenLogsButton.Content = loc["Settings.OpenLogsFolder"];
        OpenLogsButton.ToolTip = AppEnvironment.LogDir;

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
            LanguageCombo.ItemsSource = null; LanguageCombo.ItemsSource = _languages; LanguageCombo.SelectedIndex = langIndex;
            ThemeCombo.ItemsSource = null; ThemeCombo.ItemsSource = _themes; ThemeCombo.SelectedIndex = themeIndex;
            StartupBehaviorCombo.ItemsSource = null; StartupBehaviorCombo.ItemsSource = _startupOptions; StartupBehaviorCombo.SelectedIndex = startupIndex;
            IntervalCombo.ItemsSource = null; IntervalCombo.ItemsSource = _intervalOptions; IntervalCombo.SelectedIndex = intervalIndex;
            LogRetentionCombo.ItemsSource = null; LogRetentionCombo.ItemsSource = _logRetentionOptions; LogRetentionCombo.SelectedIndex = logRetentionIndex;
        }
        finally { _loading = previous; }
    }
}
