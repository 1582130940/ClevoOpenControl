// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class DonationWindow : Window, IDialogResult
{
    public bool? DialogResult { get; set; }

    public DonationWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, 437, 520, 0, 0,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true);
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["About.DonationTitle"];
        DonationText.Text = loc["About.DonationText"];
        DonationNote.Text = loc["About.DonationNote"];
        CloseButton.Content = loc["Common.OK"];
    }

    public void ShowForOwner(Window? owner)
    {
        DialogPlacement.Prepare(this, owner);
        WindowHelper.Show(this);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
