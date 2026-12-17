// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public sealed class ChannelOption
{
    public UpdateChannel Channel { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class AboutPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private string? _latestReleaseUrl;
    private bool _releaseLoading;
    private readonly List<ChannelOption> _channels = [];

    public AboutPage()
    {
        InitializeComponent();
        _channels.Add(new ChannelOption { Channel = UpdateChannel.GitHubRelease });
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
            BuildOptionDisplays();
            UpdateChannelCombo.SelectedItem = _channels.FirstOrDefault(c => c.Channel == AppServices.Settings.Current.UpdateChannel) ?? _channels[0];
            VersionValue.Text = AppEnvironment.VersionDisplay;
        }
        finally { _loading = false; }
    }

    private void BuildOptionDisplays()
    {
        _channels[0].Display = AppServices.Loc["Settings.UpdateChannel.GitHub"];
    }

    private void ShowResult(bool success, string title, string message)
    {
        ResultBar.Severity = success ? Wpf.Ui.Controls.InfoBarSeverity.Success : Wpf.Ui.Controls.InfoBarSeverity.Warning;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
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
        UpdatesTitle.Text = loc["Settings.Updates"];
        UpdateChannelLabel.Text = loc["Settings.UpdateChannel"];
        CheckUpdateButton.Content = loc["Settings.CheckUpdate"];
        OpenReleaseButton.Content = loc["Settings.OpenRelease"];
        ChangelogButton.Content = loc["Settings.ViewChangelog"];
        AboutTitle.Text = loc["App.Name"];
        AboutSubtitle.Text = loc["Title.AltName"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButton.Content = loc["Settings.GitHub"];
        DonationTitle.Text = loc["About.DonationTitle"];
        DonationText.Text = loc["About.DonationShort"];
        DonationButton.Content = loc["About.DonationButton"];

        bool previous = _loading;
        _loading = true;
        try
        {
            BuildOptionDisplays();
            var index = UpdateChannelCombo.SelectedIndex;
            UpdateChannelCombo.ItemsSource = null;
            UpdateChannelCombo.ItemsSource = _channels;
            UpdateChannelCombo.SelectedIndex = index < 0 ? 0 : index;
        }
        finally { _loading = previous; }
    }
}
