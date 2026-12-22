// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ClevoOpenControl.Services;
using ClevoOpenControl.Views;

namespace ClevoOpenControl.Tests;

internal static class ComboBoxLayoutTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "ComboBox layout checks require the safe-mode STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        ScrollToLastItem();
        DisplayModeFields();
        Check(app.Windows.Count == 0, "Layout checks must not create a window");
    }

    private static void ScrollToLastItem()
    {
        // The viewport deliberately holds a non-integral number of rows. Lay out the closed
        // popup's child directly so that the real item containers and scrollbar participate.
        var combo = new ComboBox
        {
            Style = (Style)Application.Current.FindResource(typeof(ComboBox)),
            Width = 144,
            MaxDropDownHeight = 369,
            ItemsSource = Enumerable.Range(0, 30).Reverse().Select(i => $"{640 + 64 * i} × {480 + 48 * i}").ToArray(),
            SelectedIndex = 0
        };
        Layout(combo);
        if (combo.Template.FindName("PART_Popup", combo) is not Popup { IsOpen: false, Child: Border { Child: ScrollViewer viewer } content } popup)
            throw new InvalidOperationException("Expected the closed ComboBox popup and its scroll viewer");
        Layout(content);
        viewer.ScrollToBottom();
        content.UpdateLayout();
        Check(!popup.IsOpen && PresentationSource.FromVisual(content) is null && combo.SelectedIndex == 0,
            "Measuring the popup must not open it or change the selection");
        Check(viewer.ScrollableHeight > 0 && Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) <= 0.01,
            "The long list did not reach its last scroll position");
        var last = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(combo.Items.Count - 1);
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var bounds = Bounds(last, viewer);
        Check(Equals(last.Content, "640 × 480") && bounds.Height > 0 && bounds.Top >= 0 && Math.Abs(viewer.ActualHeight - bounds.Bottom) <= 1,
            "The last resolution was clipped or left a partial row of empty space");
        Check(bar.Visibility == Visibility.Visible && bar.ActualWidth > 0 && bounds.Width > 0 && bounds.Right <= Bounds(bar, viewer).Left + 0.01,
            "The scrollbar overlaps the last ComboBox item");
        combo.ItemsSource = new[] { "60 Hz", "200 Hz" };
        Layout(content);
        var shortItem = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);
        Check(bar.Visibility != Visibility.Visible && Math.Abs(Bounds(shortItem, viewer).Right - viewer.ActualWidth) <= 1,
            "A short list retained the vertical scrollbar gutter");
    }

    private static void DisplayModeFields()
    {
        var page = new DashboardPage();
        page.ApplyLanguage();
        var grid = page.DisplayModeGrid;
        var available = new DisplayModeSnapshot
        {
            Available = true,
            DisplayName = "Example panel",
            Width = 3840,
            Height = 2400,
            RefreshRate = 200,
            Modes = [new(3840, 2400, 200), new(3840, 2400, 60), new(1920, 1200, 60)],
        };
        void Disabled()
        {
            Check(grid.Visibility == Visibility.Visible && !grid.IsEnabled && !page.DisplayResolutionCombo.IsEnabled &&
                !page.DisplayRefreshCombo.IsEnabled && !page.DisplayModeApplyButton.IsEnabled &&
                page.DisplayResolutionCombo.Items.Count == 0 && page.DisplayRefreshCombo.Items.Count == 0 &&
                page.DisplayModelPill.Visibility == Visibility.Collapsed && page.DisplayModelText.ToolTip is null &&
                page.DisplayModeDesc.Text == AppServices.Loc["Controls.DisplayMode.Unavailable"],
                "An unavailable internal display must leave disabled controls, not stale modes or a missing row");
        }
        Disabled();
        page.ShowDisplayModes(available);
        page.DisplayRefreshCombo.SelectedIndex = 1;
        Check(page.DisplayModeApplyButton.IsEnabled, "A valid pending refresh rate could not be applied");
        page.ShowDisplayModes(new());
        Disabled();
        page.ShowDisplayModes(new() { Available = true });
        Disabled();
        page.ShowDisplayModes(available);
        Check(grid.IsEnabled && page.DisplayRefreshCombo.IsEnabled && page.DisplayResolutionCombo.IsEnabled &&
            page.DisplayRefreshCombo.SelectedItem is DisplayRefreshOption { RefreshRate: 200 } &&
            !page.DisplayModeApplyButton.IsEnabled && page.DisplayModelText.Text == available.DisplayName,
            "The returning panel retained a draft or failed to re-enable the mode selectors");
        foreach (int width in new[] { 360, 280 })
        {
            grid.Width = width;
            Layout(grid);
            var resolution = Bounds(page.DisplayResolutionCombo, grid);
            var refresh = Bounds(page.DisplayRefreshCombo, grid);
            var apply = Bounds(page.DisplayModeApplyButton, grid);
            Check(resolution.Width > 0 && Math.Abs(resolution.Width - refresh.Width) <= 1,
                "Display mode fields must share the available width equally");
            Check(width == 360
                ? Math.Abs(refresh.Left - resolution.Right - 8) <= 1 && Math.Abs(resolution.Bottom - refresh.Bottom) <= 1
                : refresh.Top >= resolution.Bottom + 7 && Math.Abs(resolution.Left - refresh.Left) <= 1,
                "Display mode fields need a gap and must stack when space is tight");
            Check(apply.Width > 0 && Math.Abs(apply.Left - refresh.Right - 8) <= 1 && Math.Abs(apply.Right - width) <= 1 &&
                Math.Abs(apply.Bottom - refresh.Bottom) <= 1, "Apply must stay on the right without overlapping the selectors");
        }
        Check(AutomationProperties.GetLabeledBy(page.DisplayResolutionCombo) == page.DisplayResolutionLabel &&
            AutomationProperties.GetLabeledBy(page.DisplayRefreshCombo) == page.DisplayRefreshLabel,
            "Display selectors lost their accessible labels");
    }

    private static Rect Bounds(FrameworkElement element, UIElement parent) =>
        new(element.TranslatePoint(new Point(), parent), element.RenderSize);

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
