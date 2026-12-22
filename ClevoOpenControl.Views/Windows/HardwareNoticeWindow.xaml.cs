// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

/// <summary>
/// Startup hardware notice shown when the Clevo Insyde ACPI bridge is missing, the detected
/// model/board/capabilities differ from the previous run, or saved settings were migrated for
/// the current hardware. Dismissing it keeps the app in capability-gated mode.
/// </summary>
public partial class HardwareNoticeWindow : FluentWindow
{
    public HardwareNoticeWindow(string title, string heading, string subtitle, string body, string detail)
    {
        InitializeComponent();
        DialogPlacement.Prepare(this);
        Title = DialogTitleBar.Title = title;
        HeadingText.Text = heading;
        SubtitleText.Text = subtitle;
        BodyText.Text = body;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        OkButton.Content = AppServices.Loc["Common.OK"];
        Loaded += (_, _) => OkButton.Focus();
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
