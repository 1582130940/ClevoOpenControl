// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class ChangelogWindow : FluentWindow
{
    public ChangelogWindow()
    {
        InitializeComponent();
        Title = DialogTitleBar.Title = AppServices.Loc["Changelog.Title"];
        CloseButton.Content = AppServices.Loc["Common.OK"];
        RenderDocument();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
        };
        Closed += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RenderDocument); return; }
        RenderDocument();
    }

    private void RenderDocument() => ChangelogViewer.Document = MarkdownRenderer.Render(ChangelogService.LoadBuiltIn());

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
