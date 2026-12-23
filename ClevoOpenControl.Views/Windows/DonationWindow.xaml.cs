// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ClevoOpenControl.Controls;
using Windows.System;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class DonationWindow : Window, IDialogResult
{
    public bool? DialogResult { get; set; }

    public DonationWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, 437, 520, 0, 0,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true, titleBar: DialogTitleBar);
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["About.DonationTitle"];
        DonationText.Text = loc["About.DonationText"];
        DonationNote.Text = loc["About.DonationNote"];
        CloseButton.Content = loc["Common.OK"];
        WindowHelper.FitHeightToContent(this, RootGrid, minHeight: 320);
    }

    public void ShowForOwner(Window? owner)
    {
        DialogPlacement.Show(this, owner);
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Escape or VirtualKey.Enter)
        {
            e.Handled = true;
            Close();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
