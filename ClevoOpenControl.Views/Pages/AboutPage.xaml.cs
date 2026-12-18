// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class AboutPage : UserControl
{
    private bool _initialized;
    private string? _latestReleaseUrl;
    private bool _releaseLoading;

    public AboutPage()
    {
        InitializeComponent();
        AppServices.UpdateScheduler.Checked += OnUpdateCheckCompleted;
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
        VersionValue.Text = AppEnvironment.VersionDisplay;
        RefreshUpdateStatus();
    }

    private void OnUpdateCheckCompleted(object? sender, UpdateCheckResult result)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshUpdateStatus));
            return;
        }
        RefreshUpdateStatus();
    }

    private void RefreshUpdateStatus()
    {
        if (UpdateStatusText is null) return;
        var loc = AppServices.Loc;
        var settings = AppServices.Settings.Current;
        string knownVersion = settings.LastKnownUpdateVersion;
        if (string.IsNullOrWhiteSpace(knownVersion) &&
            AppServices.Updates.Cached is { Success: true, UpdateAvailable: true } cached &&
            !string.IsNullOrWhiteSpace(cached.LatestVersion))
            knownVersion = cached.LatestVersion!;
        bool hasUpdate = !string.IsNullOrWhiteSpace(knownVersion) &&
                         UpdateService.CompareVersions(knownVersion, AppEnvironment.VersionOnly) > 0;
        if (hasUpdate)
        {
            UpdateStatusText.Text = string.Format(loc["Settings.UpdateStatusAvailable"], knownVersion);
            UpdateStatusText.ToolTip = string.IsNullOrWhiteSpace(settings.LastKnownUpdateTitle) ? null : settings.LastKnownUpdateTitle;
        }
        else if (settings.LastUpdateCheckUtc != default)
        {
            UpdateStatusText.Text = string.Format(loc["Settings.UpdateStatusChecked"],
                settings.LastUpdateCheckUtc.ToLocalTime().ToString("g"), AppEnvironment.VersionOnly);
            UpdateStatusText.ToolTip = null;
        }
        else
        {
            UpdateStatusText.Text = loc["Settings.UpdateNeverChecked"];
            UpdateStatusText.ToolTip = null;
        }
    }

    private void ShowResult(bool success, string title, string message)
    {
        ResultBar.Severity = success ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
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
            var result = await AppServices.UpdateScheduler.CheckAsync(manual: true);
            _latestReleaseUrl = result.ReleaseUrl ?? AppEnvironment.ReleaseUrl;
            RefreshUpdateStatus();
            if (!result.Success)
                ShowResult(false, loc["Settings.UpdateFailed"], result.Error ?? loc["Common.Failed"]);
            else if (!result.HasRelease)
                ShowResult(true, loc["Settings.NoReleaseYet"], loc["Settings.NoReleaseHint"]);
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

    private void DonationButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new DonationWindow();
            dialog.ShowForOwner(Window.GetWindow(this));
        }
        catch (Exception ex) { AppEnvironment.Log("Donation window failed", ex); }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        AboutTitle.Text = loc["App.Name"];
        AboutSubtitle.Text = loc["About.Tagline"];
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButton.Content = loc["Settings.GitHub"];
        DonationButton.Content = loc["About.DonationButton"];
        UpdatesTitle.Text = loc["Settings.Updates"];
        CheckUpdateButton.Content = loc["Settings.CheckUpdate"];
        OpenReleaseButton.Content = loc["Settings.OpenRelease"];
        ChangelogButton.Content = loc["Settings.ViewChangelog"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
        RefreshUpdateStatus();
    }
}
