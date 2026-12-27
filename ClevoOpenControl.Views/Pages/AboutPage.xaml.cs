// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;
using Windows.Storage;
using Windows.Storage.Streams;

namespace ClevoOpenControl.Views;

public partial class AboutPage : UserControl
{
    private static string RepoUrl => $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}";
    private static string DeveloperUrl => GitHubProfileService.ProfileUrl;
    private GitHubProfileInfo _profile = GitHubProfileService.GetCached();
    private bool _profileLoading;
    private int _avatarRequest;

    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            VersionValue.Text = AppEnvironment.VersionDisplay;
            ApplyProfile();
            _ = RefreshProfileAsync();
        };
    }

    public void OnNavigatedTo()
    {
        VersionValue.Text = AppEnvironment.VersionDisplay;
        ApplyProfile();
        _ = RefreshProfileAsync();
    }

    private async Task RefreshProfileAsync()
    {
        if (_profileLoading) return;
        _profileLoading = true;
        try
        {
            var profile = await GitHubProfileService.RefreshAsync();
            if (!UiThread.HasAccess)
            {
                var tcs = new TaskCompletionSource();
                bool posted = UiThread.TryPost(() =>
                {
                    try
                    {
                        _profile = profile;
                        ApplyProfile();
                    }
                    finally { tcs.TrySetResult(); }
                });
                if (!posted) tcs.TrySetResult();
                await tcs.Task;
            }
            else
            {
                _profile = profile;
                ApplyProfile();
            }
        }
        catch (Exception ex) { AppEnvironment.Log("GitHub profile refresh failed", ex); }
        finally { _profileLoading = false; }
    }

    private void ApplyProfile()
    {
        if (DeveloperName is null || DeveloperDesc is null || DeveloperButton is null || DeveloperButtonText is null) return;
        var loc = AppServices.Loc;
        string login = string.IsNullOrWhiteSpace(_profile.Login) ? AppEnvironment.GitHubOwner : _profile.Login;
        DeveloperName.Text = login;
        ToolTipService.SetToolTip(DeveloperName, string.IsNullOrWhiteSpace(_profile.Name) ||
                                                 _profile.Name.Equals(login, StringComparison.OrdinalIgnoreCase)
            ? login
            : $"{_profile.Name} (@{login})");
        string desc = loc["About.DeveloperDesc"];
        DeveloperDesc.Text = string.IsNullOrWhiteSpace(_profile.Name) ||
                             _profile.Name.Equals(_profile.Login, StringComparison.OrdinalIgnoreCase)
            ? desc
            : $"{_profile.Name} · {desc}";
        DeveloperButtonText.Text = loc["About.DeveloperButton"];
        if (!string.IsNullOrWhiteSpace(_profile.AvatarPath) && File.Exists(_profile.AvatarPath))
            _ = LoadAvatarAsync(_profile.AvatarPath);
        else
            ShowAvatarFallback();
    }

    private void ShowAvatarFallback()
    {
        _avatarRequest++;
        DeveloperAvatar.Fill = null;
        DeveloperAvatar.Visibility = Visibility.Collapsed;
        DeveloperAvatarFallback.Visibility = Visibility.Visible;
    }

    private async Task LoadAvatarAsync(string path)
    {
        int request = ++_avatarRequest;
        BitmapImage? bitmap = null;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenReadAsync();
            var image = new BitmapImage { DecodePixelWidth = 96 };
            await image.SetSourceAsync(stream);
            bitmap = image;
        }
        catch { }
        UiThread.Post(() =>
        {
            if (request != _avatarRequest) return;
            DeveloperAvatar.Fill = bitmap is null ? null : new ImageBrush
            {
                ImageSource = bitmap,
                Stretch = Stretch.UniformToFill,
            };
            DeveloperAvatar.Visibility = bitmap is null ? Visibility.Collapsed : Visibility.Visible;
            DeveloperAvatarFallback.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private void ChangelogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ChangelogWindow();
            dialog.ShowForOwner(WindowHelper.FindWindow(this));
        }
        catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
    }

    private void SponsorButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new DonationWindow();
            dialog.ShowForOwner(WindowHelper.FindWindow(this));
        }
        catch (Exception ex) { AppEnvironment.Log("Donation window failed", ex); }
    }

    private void GitHubButton_Click(object sender, RoutedEventArgs e) => AppEnvironment.OpenUrl(RepoUrl);

    private void IssuesButton_Click(object sender, RoutedEventArgs e) => AppEnvironment.OpenUrl($"{RepoUrl}/issues");

    private void DeveloperButton_Click(object sender, RoutedEventArgs e) => AppEnvironment.OpenUrl(DeveloperUrl);

    private void LicenseButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl($"{RepoUrl}/blob/main/LICENSE");

    private void ThirdPartyButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl($"{RepoUrl}/blob/main/NOTICE.md");

    private void UpstreamButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl($"{RepoUrl}/blob/main/docs/UPSTREAMS.md");

    private void CcReferenceButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl($"{RepoUrl}/blob/main/docs/CC_REFERENCE.md");

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        AboutTitle.Text = loc["App.Name"];
        AboutSubtitle.Text = loc["About.Tagline"];
        ProjectDescText.Text = loc["About.ProjectDesc"];
        FontNoticeText.Text = loc["About.FontNotice"];
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButtonText.Text = loc["About.RepositoryButton"];
        IssuesButtonText.Text = loc["About.IssuesButton"];
        SponsorButtonText.Text = loc["About.SponsorButton"];
        ChangelogButtonText.Text = loc["About.ChangelogButton"];
        DeveloperTitle.Text = loc["About.DeveloperTitle"];
        OpenSourceTitle.Text = loc["About.OpenSourceTitle"];
        OpenSourceDesc.Text = loc["About.OpenSourceDesc"];
        LicenseButtonText.Text = loc["About.LicenseButton"];
        ThirdPartyButtonText.Text = loc["About.ThirdPartyButton"];
        UpstreamButtonText.Text = loc["About.UpstreamButton"];
        CcReferenceButtonText.Text = loc["About.CcReferenceButton"];
        FaqTitle.Text = loc["About.FaqTitle"];
        Faq1Q.Text = loc["About.Faq1Q"];
        Faq1A.Text = loc["About.Faq1A"];
        Faq2Q.Text = loc["About.Faq2Q"];
        Faq2A.Text = loc["About.Faq2A"];
        Faq3Q.Text = loc["About.Faq3Q"];
        Faq3A.Text = loc["About.Faq3A"];
        Faq4Q.Text = loc["About.Faq4Q"];
        Faq4A.Text = loc["About.Faq4A"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
        AutomationProperties.SetName(GitHubButton, GitHubButtonText.Text);
        AutomationProperties.SetName(IssuesButton, IssuesButtonText.Text);
        AutomationProperties.SetName(SponsorButton, SponsorButtonText.Text);
        AutomationProperties.SetName(ChangelogButton, ChangelogButtonText.Text);
        AutomationProperties.SetName(DeveloperButton, DeveloperButtonText.Text);
        AutomationProperties.SetName(LicenseButton, LicenseButtonText.Text);
        AutomationProperties.SetName(ThirdPartyButton, ThirdPartyButtonText.Text);
        AutomationProperties.SetName(UpstreamButton, UpstreamButtonText.Text);
        AutomationProperties.SetName(CcReferenceButton, CcReferenceButtonText.Text);
        ApplyProfile();
    }
}
