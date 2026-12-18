// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class AboutPage : UserControl
{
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
        ChangelogButton.Content = loc["Settings.ViewChangelog"];
        DonationButton.Content = loc["About.DonationButton"];
        DisclaimerText.Text = loc["Settings.Disclaimer"];
    }
}
