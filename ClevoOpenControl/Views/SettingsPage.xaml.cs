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

public partial class SettingsPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private readonly List<LangOption> _languages = [];
    private readonly List<ThemeOption> _themes = [];
    private readonly List<StartupOption> _startupOptions = [];

    public SettingsPage()
    {
        InitializeComponent();
        _languages.AddRange(new[]
        {
            new LangOption { Code = "auto" }, new LangOption { Code = "en" },
            new LangOption { Code = "zh-CN" }, new LangOption { Code = "zh-TW" },
        });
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
        LanguageCombo.ItemsSource = _languages;
        ThemeCombo.ItemsSource = _themes;
        StartupBehaviorCombo.ItemsSource = _startupOptions;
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
            LanguageCombo.SelectedItem = _languages.FirstOrDefault(l => l.Code == s.Language) ?? _languages[0];
            ThemeCombo.SelectedItem = _themes.FirstOrDefault(t => t.Theme == s.Theme) ?? _themes[0];
            StartupBehaviorCombo.SelectedItem = _startupOptions.FirstOrDefault(o => o.MinimizeToTray == s.StartMinimized) ?? _startupOptions[0];
            OsdToggle.IsChecked = s.OsdEnabled;
            OsdOpacitySlider.Value = Math.Clamp(s.OsdOpacity, 20, 100);
            OsdOpacityValue.Text = $"{OsdOpacitySlider.Value:0}%";
            OsdDurationSlider.Value = Math.Clamp(Math.Round(s.OsdDurationMs / 1000.0), 1, 5);
            OsdDurationValue.Text = string.Format(AppServices.Loc["Osd.DurationValue"], OsdDurationSlider.Value);
            AutoStartToggle.IsChecked = s.AutoStart;
            CcShieldToggle.IsChecked = s.CcShieldEnabled;
            RefreshAcpiStatus();
            BuildComponentLinks();
        }
        finally { _loading = false; }
    }

    private void RefreshAcpiStatus()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        var devices = caps.AcpiDevices;
        ComponentsStatusLabel.Text = loc["Settings.ComponentsStatus"];
        var missing = ComponentHealth.GetMissing(caps);
        ComponentsStatusText.Text = missing.Count == 0
            ? loc["Components.StatusOk"]
            : string.Format(loc["Components.StatusMissing"], ComponentHealth.FormatMissing(missing, loc));
        AcpiStatusLabel.Text = loc["Settings.AcpiStatus"];
        if (devices.Count == 0)
        {
            AcpiStatusText.Text = loc["Settings.AcpiNone"];
            return;
        }
        AcpiStatusText.Text = string.Join(Environment.NewLine, devices.Select(d =>
            $"{d.DeviceId}  |  {d.Name}  |  v{d.DriverVersion}  |  {d.Status}"));
    }

    private void BuildComponentLinks()
    {
        ComponentLinksPanel.Children.Clear();
        var loc = AppServices.Loc;
        var linkBrush = (Brush)FindResource("AccentTextFillColorPrimaryBrush");
        foreach (var (labelKey, url) in new[]
                 {
                     ("Links.PawnIo", "https://github.com/namazso/PawnIO"),
                     ("Links.PawnIoModules", "https://github.com/namazso/PawnIO.Modules"),
                     ("Links.Drivers", $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/tree/main/drivers"),
                     ("Links.Llt", "https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit"),
                     ("Links.CppKeyboardColour", "https://github.com/DeviceIoControl/CppKeyboardColour"),
                 })
        {
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(loc[labelKey]))
            {
                Foreground = linkBrush,
                TextDecorations = null,
            };
            link.Click += (_, _) => AppEnvironment.OpenUrl(url);
            link.ToolTip = url;
            var block = new TextBlock { Margin = new Thickness(0, 0, 14, 4), FontSize = 12 };
            block.Inlines.Add(link);
            ComponentLinksPanel.Children.Add(block);
        }
    }

    private void BuildOptionDisplays()
    {
        var loc = AppServices.Loc;
        _languages[0].Display = loc["Settings.Language.Auto"];
        _languages[1].Display = "English";
        _languages[2].Display = "简体中文";
        _languages[3].Display = "繁體中文";
        _themes[0].Display = loc["Settings.Theme.System"];
        _themes[1].Display = loc["Settings.Theme.Dark"];
        _themes[2].Display = loc["Settings.Theme.Light"];
        _startupOptions[0].Display = loc["Settings.Startup.Minimized"];
        _startupOptions[1].Display = loc["Settings.Startup.ShowWindow"];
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
        AppServices.Osd.Show(loc["Osd.Volume"], "65%", "\uE767");
    }

    private void StartupBehaviorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || StartupBehaviorCombo.SelectedItem is not StartupOption option) return;
        AppServices.Settings.Current.StartMinimized = option.MinimizeToTray;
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
        OsdLabel.Text = loc["Settings.Osd"];
        OsdOpacityLabel.Text = loc["Settings.Osd.Opacity"];
        OsdDurationLabel.Text = loc["Settings.Osd.Duration"];
        OsdDurationValue.Text = string.Format(loc["Osd.DurationValue"], OsdDurationSlider.Value);
        OsdPreviewButton.Content = loc["Settings.Osd.Preview"];
        WindowTitle.Text = loc["Settings.Window"];
        StartupBehaviorLabel.Text = loc["Settings.Startup"];
        AutoStartLabel.Text = loc["Settings.AutoStart"];
        CcTitle.Text = loc["Settings.CcSection"];
        CcShieldLabel.Text = loc["Settings.CcShield"];
        CcShieldDesc.Text = loc["Settings.CcShield.Desc"];
        ImportCleanDesc.Text = loc["Settings.ImportClean.Desc"];
        ImportCleanButton.Content = loc["Settings.ImportClean"];
        DriversTitle.Text = loc["Settings.Drivers"];
        RefreshAcpiStatus();
        BuildComponentLinks();
        SetupHelperButton.Content = loc["Settings.RunSetupHelper"];
        OpenInstallButton.Content = loc["Settings.OpenInstallFolder"];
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
            LanguageCombo.ItemsSource = null; LanguageCombo.ItemsSource = _languages; LanguageCombo.SelectedIndex = langIndex;
            ThemeCombo.ItemsSource = null; ThemeCombo.ItemsSource = _themes; ThemeCombo.SelectedIndex = themeIndex;
            StartupBehaviorCombo.ItemsSource = null; StartupBehaviorCombo.ItemsSource = _startupOptions; StartupBehaviorCombo.SelectedIndex = startupIndex;
        }
        finally { _loading = previous; }
    }
}
