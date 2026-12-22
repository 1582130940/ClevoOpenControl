// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
            ChangelogViewer.Focus();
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
        DialogPlacement.Prepare(this, owner);
        Show();
        Activate();
        ChangelogViewer.Focus();
    }

    private void ChangelogViewer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ChangelogViewer.ApplyTemplate();
        var viewer = FindScrollViewer(ChangelogViewer);
        if (viewer is null) return;
        switch (e.Key)
        {
            case Key.PageDown: viewer.PageDown(); e.Handled = true; break;
            case Key.PageUp: viewer.PageUp(); e.Handled = true; break;
            case Key.Home: viewer.ScrollToTop(); e.Handled = true; break;
            case Key.End: viewer.ScrollToBottom(); e.Handled = true; break;
            case Key.Down: viewer.LineDown(); e.Handled = true; break;
            case Key.Up: viewer.LineUp(); e.Handled = true; break;
            case Key.Right: viewer.LineRight(); e.Handled = true; break;
            case Key.Left: viewer.LineLeft(); e.Handled = true; break;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
