// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class AboutPage : UserControl
{
    private static string RepoUrl => $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}";
    private static string DeveloperUrl => GitHubProfileService.ProfileUrl;
    private GitHubProfileInfo _profile = GitHubProfileService.GetCached();
    private bool _profileLoading;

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
            if (!Dispatcher.CheckAccess())
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _profile = profile;
                    ApplyProfile();
                });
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
        if (DeveloperName is null || DeveloperDesc is null || DeveloperButton is null) return;
        var loc = AppServices.Loc;
        string login = string.IsNullOrWhiteSpace(_profile.Login) ? AppEnvironment.GitHubOwner : _profile.Login;
        DeveloperName.Text = login;
        DeveloperName.ToolTip = string.IsNullOrWhiteSpace(_profile.Name) ||
                                _profile.Name.Equals(login, StringComparison.OrdinalIgnoreCase)
            ? login
            : $"{_profile.Name} (@{login})";
        string desc = loc["About.DeveloperDesc"];
        DeveloperDesc.Text = string.IsNullOrWhiteSpace(_profile.Name) ||
                             _profile.Name.Equals(_profile.Login, StringComparison.OrdinalIgnoreCase)
            ? desc
            : $"{_profile.Name} · {desc}";
        DeveloperButton.Content = loc["About.DeveloperButton"];
        bool avatarLoaded = false;
        if (!string.IsNullOrWhiteSpace(_profile.AvatarPath) && File.Exists(_profile.AvatarPath))
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 96;
                bitmap.UriSource = new Uri(_profile.AvatarPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                DeveloperAvatar.Source = bitmap;
                DeveloperAvatar.Visibility = Visibility.Visible;
                DeveloperAvatarFallback.Visibility = Visibility.Collapsed;
                avatarLoaded = true;
            }
            catch { }
        }
        if (!avatarLoaded)
        {
            DeveloperAvatar.Source = null;
            DeveloperAvatar.Visibility = Visibility.Collapsed;
            DeveloperAvatarFallback.Visibility = Visibility.Visible;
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

    private void SponsorButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new DonationWindow();
            dialog.ShowForOwner(Window.GetWindow(this));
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
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButton.Content = loc["About.RepositoryButton"];
        IssuesButton.Content = loc["About.IssuesButton"];
        SponsorButton.Content = loc["About.SponsorButton"];
        ChangelogButton.Content = loc["About.ChangelogButton"];
        DeveloperTitle.Text = loc["About.DeveloperTitle"];
        OpenSourceTitle.Text = loc["About.OpenSourceTitle"];
        OpenSourceDesc.Text = loc["About.OpenSourceDesc"];
        LicenseButton.Content = loc["About.LicenseButton"];
        ThirdPartyButton.Content = loc["About.ThirdPartyButton"];
        UpstreamButton.Content = loc["About.UpstreamButton"];
        CcReferenceButton.Content = loc["About.CcReferenceButton"];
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
        ApplyProfile();
    }
}
