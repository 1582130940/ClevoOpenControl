// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

/// <summary>
/// First-run safety notice shown once after installation. It explains the risks of direct
/// firmware/EC control and offers a way to support the author; declining exits the application.
/// </summary>
public partial class FirstRunNoticeWindow : Window, IDialogResult
{
    public bool? DialogResult { get; set; }

    public FirstRunNoticeWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, 645, 560, 0, 0,
            resizable: false, showInTaskbar: false, showMinimize: false, center: true, backdrop: true, border: true);
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["FirstRun.Title"];
        HeadingText.Text = loc["FirstRun.Heading"];
        SubtitleText.Text = loc["FirstRun.Subtitle"];
        RiskTitleText.Text = loc["FirstRun.RiskTitle"];
        RiskText1.Text = loc["FirstRun.Risk1"];
        RiskText2.Text = loc["FirstRun.Risk2"];
        RiskText3.Text = loc["FirstRun.Risk3"];
        RiskText4.Text = loc["FirstRun.Risk4"];
        SupportTitleText.Text = loc["FirstRun.SupportTitle"];
        SupportText.Text = loc["FirstRun.SupportText"];
        DonateButton.Content = loc["FirstRun.DonateButton"];
        AgreeText.Text = loc["FirstRun.AgreeCheck"];
        DeclineButton.Content = loc["FirstRun.DeclineButton"];
        AgreeButton.Content = loc["FirstRun.AgreeButton"];
        RootGrid.Loaded += (_, _) => AgreeCheck.Focus(FocusState.Programmatic);
    }

    public async Task<bool?> ShowDialogAsync(Window? owner = null) => await WindowHelper.ShowDialogAsync(this, owner);

    private void AgreeCheck_Changed(object sender, RoutedEventArgs e) =>
        AgreeButton.IsEnabled = AgreeCheck.IsChecked == true;

    private void DonateButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new DonationWindow().ShowForOwner(this);
        }
        catch (Exception ex) { AppEnvironment.Log("Donation window failed", ex); }
    }

    private void DeclineButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void AgreeButton_Click(object sender, RoutedEventArgs e)
    {
        if (AgreeCheck.IsChecked != true) return;
        DialogResult = true;
        Close();
    }
}
