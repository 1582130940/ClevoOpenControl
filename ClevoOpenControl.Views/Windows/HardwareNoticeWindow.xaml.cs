// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

/// <summary>
/// Startup hardware notice shown when the Clevo Insyde ACPI bridge is missing, the detected
/// model/board/capabilities differ from the previous run, or saved settings were migrated for
/// the current hardware. Dismissing it keeps the app in capability-gated mode.
/// </summary>
public partial class HardwareNoticeWindow : Window, IDialogResult
{
    public bool? DialogResult { get; set; }

    public HardwareNoticeWindow(string title, string heading, string subtitle, string body, string detail)
    {
        InitializeComponent();
        WindowHelper.Configure(this, 603, 520, 0, 0,
            resizable: false, showInTaskbar: false, showMinimize: false, center: true, backdrop: true, border: true);
        Title = DialogTitleBar.Title = title;
        HeadingText.Text = heading;
        SubtitleText.Text = subtitle;
        BodyText.Text = body;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        OkButton.Content = AppServices.Loc["Common.OK"];
        RootGrid.Loaded += (_, _) => OkButton.Focus(FocusState.Programmatic);
    }

    public async Task<bool?> ShowDialogAsync(Window? owner = null) => await WindowHelper.ShowDialogAsync(this, owner);

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
