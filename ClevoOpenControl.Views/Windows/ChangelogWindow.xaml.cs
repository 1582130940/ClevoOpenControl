// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;
using Windows.System;

namespace ClevoOpenControl.Views;

public partial class ChangelogWindow : Window
{
    private const double LineStep = 40;
    private readonly string _markdown;
    private bool _rendered;
    private bool _renderedDark;

    public ChangelogWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, 624, 541,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true, titleBar: DialogTitleBar);
        Title = DialogTitleBar.Title = AppServices.Loc["Changelog.Title"];
        CloseButton.Content = AppServices.Loc["Common.OK"];
        _markdown = ChangelogService.LoadCurrentRelease();
        RenderDocument();
        WindowHelper.FitHeightToContent(this, RootGrid, maxHeight: 541, minHeight: 240, fitScroll: ChangelogViewer);
        RootGrid.Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            RootGrid.ActualThemeChanged -= OnActualThemeChanged;
            RootGrid.ActualThemeChanged += OnActualThemeChanged;
            RenderDocumentIfThemeChanged();
            CloseButton.Focus(FocusState.Programmatic);
        };
        Closed += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            RootGrid.ActualThemeChanged -= OnActualThemeChanged;
        };
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(RenderDocumentIfThemeChanged); return; }
        RenderDocumentIfThemeChanged();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => RenderDocumentIfThemeChanged();

    /// <summary>
    /// Rebuilds the RichTextBlock only when the effective theme actually changes. The
    /// initial Loaded/ActualThemeChanged sequence must not clear and re-layout the whole
    /// changelog after the window is already on screen.
    /// </summary>
    private void RenderDocumentIfThemeChanged()
    {
        bool dark = ThemeResources.IsDark(RootGrid);
        if (_rendered && _renderedDark == dark) return;
        RenderDocument();
    }

    private void RenderDocument()
    {
        _renderedDark = ThemeResources.IsDark(RootGrid);
        MarkdownRenderer.RenderInto(ChangelogText, _markdown);
        _rendered = true;
    }

    public void ShowForOwner(Window? owner)
    {
        DialogPlacement.Show(this, owner);
        CloseButton.Focus(FocusState.Programmatic);
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        double viewport = Math.Max(1, ChangelogViewer.ViewportHeight);
        double page = Math.Max(LineStep, viewport - 24);
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                Close();
                break;
            case VirtualKey.PageDown: ScrollTo(ChangelogViewer.VerticalOffset + page); e.Handled = true; break;
            case VirtualKey.PageUp: ScrollTo(ChangelogViewer.VerticalOffset - page); e.Handled = true; break;
            case VirtualKey.Home: ScrollTo(0); e.Handled = true; break;
            case VirtualKey.End: ScrollTo(ChangelogViewer.ScrollableHeight); e.Handled = true; break;
            case VirtualKey.Down: ScrollVertical(LineStep); e.Handled = true; break;
            case VirtualKey.Up: ScrollVertical(-LineStep); e.Handled = true; break;
            case VirtualKey.Right:
                ChangelogViewer.ChangeView(ChangelogViewer.HorizontalOffset + LineStep, null, null, true);
                e.Handled = true;
                break;
            case VirtualKey.Left:
                ChangelogViewer.ChangeView(ChangelogViewer.HorizontalOffset - LineStep, null, null, true);
                e.Handled = true;
                break;
        }
    }

    private void ScrollTo(double offset) =>
        ChangelogViewer.ChangeView(null, Math.Clamp(offset, 0, ChangelogViewer.ScrollableHeight), null, true);

    private void ScrollVertical(double delta) => ScrollTo(ChangelogViewer.VerticalOffset + delta);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
