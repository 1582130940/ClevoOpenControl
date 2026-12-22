// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

/// <summary>
/// First-run safety notice shown once after installation. It explains the risks of direct
/// firmware/EC control and offers a way to support the author; declining exits the application.
/// </summary>
public partial class FirstRunNoticeWindow : FluentWindow
{
    public FirstRunNoticeWindow()
    {
        InitializeComponent();
        DialogPlacement.Prepare(this);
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
        Loaded += (_, _) => AgreeCheck.Focus();
    }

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
