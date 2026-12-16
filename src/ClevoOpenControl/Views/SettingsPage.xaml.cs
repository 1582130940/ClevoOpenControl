// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Controls;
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

public sealed class ChannelOption
{
    public UpdateChannel Channel { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class SettingsPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private string? _latestReleaseUrl;
    private bool _releaseLoading;
    private readonly List<LangOption> _languages = [];
    private readonly List<ThemeOption> _themes = [];
    private readonly List<ChannelOption> _channels = [];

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
        _channels.Add(new ChannelOption { Channel = UpdateChannel.GitHubRelease });
        LanguageCombo.ItemsSource = _languages;
        ThemeCombo.ItemsSource = _themes;
        UpdateChannelCombo.ItemsSource = _channels;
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
            UpdateChannelCombo.SelectedItem = _channels[0];
            OsdToggle.IsChecked = s.OsdEnabled;
            StartMinimizedToggle.IsChecked = s.StartMinimized;
            ShowOnStartupToggle.IsChecked = s.ShowMainWindowOnStartup;
            AutoStartToggle.IsChecked = s.AutoStart;
            CcShieldToggle.IsChecked = s.CcShieldEnabled;
            VersionValue.Text = AppEnvironment.VersionDisplay;
            UpdateMetaText.Text = string.Format(AppServices.Loc["Settings.LocalChangelog"], AppEnvironment.VersionOnly);
            RefreshAcpiStatus();
        }
        finally { _loading = false; }
    }

    private void RefreshAcpiStatus()
    {
        var loc = AppServices.Loc;
        var devices = AppServices.Hardware.Capabilities.AcpiDevices;
        AcpiStatusLabel.Text = loc["Settings.AcpiStatus"];
        if (devices.Count == 0)
        {
            AcpiStatusText.Text = loc["Settings.AcpiNone"];
            return;
        }
        AcpiStatusText.Text = string.Join(Environment.NewLine, devices.Select(d =>
            $"{d.DeviceId}  |  {d.Name}  |  v{d.DriverVersion}  |  {d.Status}"));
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
        _channels[0].Display = loc["Settings.UpdateChannel.GitHub"];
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
        AppServices.Osd.Show(loc["Osd.Volume"], "65%", "");
    }

    private void StartMinimizedToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppServices.Settings.Current.StartMinimized = StartMinimizedToggle.IsChecked == true;
        AppServices.Settings.Save();
    }

    private void ShowOnStartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppServices.Settings.Current.ShowMainWindowOnStartup = ShowOnStartupToggle.IsChecked == true;
        AppServices.Settings.Save();
    }

    private void AutoStartToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool value = AutoStartToggle.IsChecked == true;
        AppServices.Settings.Current.AutoStart = value;
        AppServices.Settings.Save();
        bool ok = AutoStartService.SetEnabled(value);
        ShowResult(ok, AppServices.Loc["Settings.Saved"], AppServices.Loc["Settings.AutoStart.Desc"]);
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
            ShowResult(result.Errors.Count == 0, AppServices.Loc["Settings.ApplyShield"], FormatResult(result));
        }
        else
        {
            AppServices.CcGuard.Stop();
            ShowResult(true, AppServices.Loc["Settings.Saved"], AppServices.Loc["Settings.CcShield.Desc"]);
        }
    }

    private async void ShieldButton_Click(object sender, RoutedEventArgs e)
    {
        var result = await Task.Run(() => AppServices.CcCleanup.ApplyShield());
        if (AppServices.Settings.Current.CcShieldEnabled) AppServices.CcGuard.Start();
        ShowResult(result.Errors.Count == 0, AppServices.Loc["Settings.ApplyShield"], FormatResult(result));
    }

    private async void DeepCleanButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        var confirm = MessageBox.Show(loc["Settings.DeepClean.Confirm"], loc["Settings.DeepClean.ConfirmTitle"], MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        var result = await Task.Run(() => AppServices.CcCleanup.DeepClean(removeUserConfigs: true));
        AppServices.Settings.Current.CcConfigImported = false;
        AppServices.Settings.Current.UnsupportedConfigsCleaned = true;
        AppServices.Settings.Save();
        ShowResult(result.Errors.Count == 0, loc["Settings.DeepClean"], FormatResult(result));
        if (result.RestartRecommended) AskRestart(result.Errors.Count == 0 ? loc["Settings.Cleanup.Done"] : loc["Common.Failed"]);
    }

    private async void CleanupUnsupportedButton_Click(object sender, RoutedEventArgs e)
    {
        var result = await Task.Run(() => AppServices.CcCleanup.CleanupUnsupportedConfigs());
        AppServices.Settings.Current.UnsupportedConfigsCleaned = true;
        AppServices.Settings.Save();
        ShowResult(result.Errors.Count == 0, AppServices.Loc["Settings.Cleanup.Done"], FormatResult(result));
    }

    private string FormatResult(CcCleanupService.CleanupResult result)
    {
        if (result.Errors.Count > 0) return string.Join("; ", result.Errors.Take(4));
        return result.Actions.Count > 0 ? string.Join("; ", result.Actions.Take(4)) : AppServices.Loc["Common.Ready"];
    }

    private void AskRestart(string message)
    {
        var loc = AppServices.Loc;
        var answer = MessageBox.Show(loc["Settings.RestartText"], loc["Settings.RestartTitle"], MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) RequestRestart();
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
            Process.Start(new ProcessStartInfo(helper, "--interactive")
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

    private void UpdateChannelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || UpdateChannelCombo.SelectedItem is not ChannelOption option) return;
        AppServices.Settings.Current.UpdateChannel = option.Channel;
        AppServices.Settings.Save();
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (_releaseLoading) return;
        _releaseLoading = true;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = loc["Common.Checking"];
        try
        {
            var result = await AppServices.Updates.CheckAsync(force: true);
            _latestReleaseUrl = result.ReleaseUrl ?? AppEnvironment.ReleaseUrl;
            OpenReleaseButton.IsEnabled = true;
            if (!result.Success)
                ShowResult(false, loc["Settings.UpdateFailed"], result.Error ?? loc["Common.Failed"]);
            else if (result.UpdateAvailable)
                ShowResult(true, string.Format(loc["Settings.UpdateAvailable"], result.LatestVersion ?? string.Empty), result.ReleaseTitle ?? string.Empty);
            else
                ShowResult(true, string.Format(loc["Settings.UpToDate"], result.CurrentVersion), result.ReleaseTitle ?? string.Empty);
        }
        finally
        {
            _releaseLoading = false;
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = loc["Settings.CheckUpdate"];
        }
    }

    private void ChangelogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ChangelogWindow();
            dialog.ShowForOwner(Window.GetWindow(this));
        }
        catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
    }

    private void OpenReleaseButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl(_latestReleaseUrl ?? AppEnvironment.ReleaseUrl);

    private void GitHubButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl($"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}");

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Settings.Title"];
        SubtitleText.Text = loc["Settings.Subtitle"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        GeneralTitle.Text = loc["Settings.General"];
        LanguageLabel.Text = loc["Settings.Language"];
        ThemeLabel.Text = loc["Settings.Theme"];
        OsdLabel.Text = loc["Settings.Osd"];
        OsdDesc.Text = loc["Settings.Osd.Desc"];
        OsdPreviewButton.Content = loc["Settings.Osd.Preview"];
        OsdToggle.OnContent = loc["Controls.On"];
        OsdToggle.OffContent = loc["Controls.Off"];
        WindowTitle.Text = loc["Settings.Window"];
        StartMinimizedLabel.Text = loc["Settings.StartMinimized"];
        ShowOnStartupLabel.Text = loc["Settings.ShowOnStartup"];
        AutoStartLabel.Text = loc["Settings.AutoStart"];
        AutoStartDesc.Text = loc["Settings.AutoStart.Desc"];
        CcTitle.Text = loc["Settings.CcSection"];
        CcShieldLabel.Text = loc["Settings.CcShield"];
        CcShieldDesc.Text = loc["Settings.CcShield.Desc"];
        CleanupUnsupportedLabel.Text = loc["Settings.CleanupUnsupported"];
        CleanupUnsupportedDesc.Text = loc["Settings.CleanupUnsupported.Desc"];
        CleanupUnsupportedButton.Content = loc["Settings.RunCleanup"];
        ShieldButton.Content = loc["Settings.ApplyShield"];
        DeepCleanButton.Content = loc["Settings.DeepClean"];
        DriversTitle.Text = loc["Settings.Drivers"];
        DriversDesc.Text = loc["Settings.Drivers.Desc"];
        RefreshAcpiStatus();
        SetupHelperButton.Content = loc["Settings.RunSetupHelper"];
        OpenInstallButton.Content = loc["Settings.OpenInstallFolder"];
        UpdatesTitle.Text = loc["Settings.Updates"];
        UpdateChannelLabel.Text = loc["Settings.UpdateChannel"];
        CheckUpdateButton.Content = loc["Settings.CheckUpdate"];
        OpenReleaseButton.Content = loc["Settings.OpenRelease"];
        ChangelogButton.Content = loc["Settings.ViewChangelog"];
        UpdateMetaText.Text = string.Format(loc["Settings.LocalChangelog"], AppEnvironment.VersionOnly);
        AboutTitle.Text = loc["Settings.About"];
        AboutDesc.Text = loc["Settings.About.Desc"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButton.Content = loc["Settings.GitHub"];

        bool previous = _loading;
        _loading = true;
        try
        {
            BuildOptionDisplays();
            // Refresh ComboBox displays.
            var langIndex = LanguageCombo.SelectedIndex;
            var themeIndex = ThemeCombo.SelectedIndex;
            LanguageCombo.ItemsSource = null; LanguageCombo.ItemsSource = _languages; LanguageCombo.SelectedIndex = langIndex;
            ThemeCombo.ItemsSource = null; ThemeCombo.ItemsSource = _themes; ThemeCombo.SelectedIndex = themeIndex;
            UpdateChannelCombo.ItemsSource = null; UpdateChannelCombo.ItemsSource = _channels; UpdateChannelCombo.SelectedIndex = 0;
        }
        finally { _loading = previous; }
    }
}
