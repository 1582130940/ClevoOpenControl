// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class AboutPage : UserControl
{
    private static string RepoUrl => $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}";

    public AboutPage()
    {
        InitializeComponent();
        Loaded += (_, _) => VersionValue.Text = AppEnvironment.VersionDisplay;
    }

    public void OnNavigatedTo() => VersionValue.Text = AppEnvironment.VersionDisplay;

    private void ChangelogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new ChangelogWindow();
            dialog.ShowForOwner(Window.GetWindow(this));
        }
        catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
    }

    private void GitHubButton_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl(RepoUrl);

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
        VersionLabel.Text = loc["Settings.Version"];
        GitHubButton.Content = loc["Settings.GitHub"];
        ChangelogButton.Content = loc["Settings.ViewChangelog"];
        DonationTitle.Text = loc["About.DonationTitle"];
        DonationText.Text = loc["About.DonationText"];
        DonationNote.Text = loc["About.DonationNote"];
        ProjectTitle.Text = loc["About.ProjectTitle"];
        ProjectDesc.Text = loc["About.ProjectDesc"];
        CreditsTitle.Text = loc["About.CreditsTitle"];
        CreditsText.Text = loc["About.CreditsText"];
        ThirdPartyButton.Content = loc["About.ThirdPartyButton"];
        UpstreamButton.Content = loc["About.UpstreamButton"];
        CcReferenceButton.Content = loc["About.CcReferenceButton"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
    }
}
