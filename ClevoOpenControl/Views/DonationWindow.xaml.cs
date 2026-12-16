// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class DonationWindow : FluentWindow
{
    public DonationWindow()
    {
        InitializeComponent();
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["About.DonationTitle"];
        DonationText.Text = loc["About.DonationText"];
        DonationNote.Text = loc["About.DonationNote"];
        CloseButton.Content = loc["Common.OK"];
    }

    public void ShowForOwner(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        Show();
        Activate();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
