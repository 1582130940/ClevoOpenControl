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
        PowerAndFanAlignment();
        GpuActivityDivider();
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
            DeviceName = "FAKE",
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
        page.ShowDisplayModes(new() { DisplayName = "  Panel  ", Modes = available.Modes });
        Check(!grid.IsEnabled && page.DisplayModelPill.Visibility == Visibility.Visible &&
            Equals(page.DisplayModelText.ToolTip, "Panel") && page.DisplayResolutionCombo.Items.Count == 0 &&
            page.DisplayRefreshCombo.Items.Count == 0 && page.DisplayModeDesc.Text == AppServices.Loc["Controls.DisplayMode.Unavailable"],
            "A verified name must survive missing mode information without choosing the first mode");
        var preferred = new DisplayModeOption(2560, 1600, 165);
        page.ShowDisplayModes(new() { DisplayName = "Panel", PreferredMode = preferred });
        Check(!grid.IsEnabled && !page.DisplayModeApplyButton.IsEnabled && page.DisplayResolutionCombo.Items.Count == 1 &&
            page.DisplayResolutionCombo.SelectedItem is DisplayResolutionOption { Width: 2560, Height: 1600 } &&
            page.DisplayRefreshCombo.SelectedItem is DisplayRefreshOption { RefreshRate: 165 } &&
            page.DisplayModeDesc.Text == AppServices.Loc["Controls.DisplayMode.Preferred"],
            "The inactive panel should label its preferred mode and keep both fields disabled");
        page.ShowDisplayModes(new() { Width = 1920, Height = 1200, PreferredMode = preferred });
        Check(!grid.IsEnabled && page.DisplayResolutionCombo.SelectedItem is DisplayResolutionOption { Width: 1920 } &&
            page.DisplayRefreshCombo.Items.Count == 0 && page.DisplayModelPill.Visibility == Visibility.Collapsed &&
            page.DisplayModeDesc.Text == AppServices.Loc["Controls.DisplayMode.ReadOnly"],
            "A partial current resolution was combined with a preferred rate or stale identity");
        page.ShowDisplayModes(new() { RefreshRate = 60 });
        Check(!grid.IsEnabled && page.DisplayResolutionCombo.Items.Count == 0 &&
            page.DisplayRefreshCombo.SelectedItem is DisplayRefreshOption { RefreshRate: 60 },
            "A refresh-only reading inherited a stale resolution");
        page.ShowDisplayModes(new()
        {
            Available = true,
            DeviceName = "FAKE",
            DisplayName = "Panel",
            Width = 1920,
            Height = 1200,
            RefreshRate = 90,
            Modes = available.Modes
        });
        Check(!grid.IsEnabled && !page.DisplayModeApplyButton.IsEnabled &&
            page.DisplayRefreshCombo.SelectedItem is DisplayRefreshOption { RefreshRate: 90 } &&
            page.DisplayModeDesc.Text == AppServices.Loc["Controls.DisplayMode.ReadOnly"],
            "An unlisted current mode must be visible but never editable");
        page.ShowDisplayModes(new());
        Disabled();
        page.ShowDisplayModes(available);
        page.DisplayResolutionCombo.SelectedIndex = 1;
        Check(page.DisplayRefreshCombo.SelectedItem is DisplayRefreshOption { RefreshRate: 60 } &&
            page.DisplayModeApplyButton.IsEnabled,
            "An explicit resolution change should offer a supported draft rate when the current rate does not fit");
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

    private static void PowerAndFanAlignment()
    {
        var page = new DashboardPage();
        var row = page.PowerRow;
        row.Visibility = page.PowerModeCard.Visibility = page.FanRuleCard.Visibility = Visibility.Visible;
        page.PowerModeTitle.Text = "Power mode";
        page.FanRuleTitle.Text = "Default fan rule";
        page.PowerModeDesc.Text = "Short caption";
        page.FanRuleDesc.Text = string.Join(" ", Enumerable.Repeat("A longer caption that must wrap", 4));
        void Reflow(double width)
        {
            row.Width = width;
            // SizeChanged updates the scope; shared rows then settle on the next measure.
            for (int pass = 0; pass < 3; pass++) Layout(row);
        }
        void Aligned(FrameworkElement first, FrameworkElement second)
        {
            var a = Bounds(first, row);
            var b = Bounds(second, row);
            Check(a.Height > 0 && Math.Abs(a.Top - b.Top) < 0.01 && Math.Abs(a.Bottom - b.Bottom) < 0.01,
                $"{first.Name} and {second.Name} have different vertical bounds");
        }
        Reflow(680);
        Aligned(page.PowerModeCard, page.FanRuleCard);
        Aligned(page.PowerModeTitle, page.FanRuleTitle);
        Aligned(page.PowerModeDesc, page.FanRuleDesc);
        Aligned(page.PowerModeCombo, page.FanModeCombo);
        double wrapped = page.PowerModeDesc.ActualHeight;
        double ordinaryTop = Bounds(page.PowerModeCombo, row).Top;
        page.FanRuleNotice.Text = "A separate notice";
        page.FanRuleNotice.Visibility = Visibility.Visible;
        Reflow(680);
        Aligned(page.PowerModeCombo, page.FanModeCombo);
        Check(Bounds(page.PowerModeCombo, row).Top > ordinaryTop, "The notice overlaps the selectors");
        Reflow(460);
        Check(!Grid.GetIsSharedSizeScope(row) && page.PowerModeDesc.ActualHeight < wrapped &&
            Bounds(page.FanRuleCard, row).Top >= Bounds(page.PowerModeCard, row).Bottom + row.Spacing,
            "Stacked cards retained the other card's caption or notice height");
        Reflow(680);
        Aligned(page.PowerModeCombo, page.FanModeCombo);
        page.FanRuleCard.Visibility = Visibility.Collapsed;
        Reflow(700);
        Check(!Grid.GetIsSharedSizeScope(row) && page.PowerModeDesc.ActualHeight < wrapped &&
            Bounds(page.PowerModeCombo, row).Top < ordinaryTop,
            "A collapsed fan card still reserves space on the power card");
    }

    private static void GpuActivityDivider()
    {
        var page = new DashboardPage();
        var card = page.GpuSwitchCard;
        var divider = page.GpuActivityDivider;
        card.Width = 430;
        card.Visibility = Visibility.Visible;
        page.GpuDiscreteValue.Text = "Example GPU";
        page.GpuActivityTitle.Text = "GPU activity";
        var children = ((Panel)card.Child).Children;
        Check(divider.Style.BasedOn == page.FindResource("SectionDividerStyle") &&
            children.IndexOf(divider) == children.IndexOf(page.GpuStatusGrid) + 1 &&
            children.IndexOf(page.GpuActivityPanel) == children.IndexOf(divider) + 1,
            "The shared separator must be between the device status and activity blocks");
        foreach (bool status in new[] { true, false })
            foreach (bool activity in new[] { true, false })
            {
                page.GpuStatusGrid.Visibility = status ? Visibility.Visible : Visibility.Collapsed;
                page.GpuActivityPanel.Visibility = activity ? Visibility.Visible : Visibility.Collapsed;
                Layout(card);
                Check(divider.Visibility == (status && activity ? Visibility.Visible : Visibility.Collapsed),
                    "The GPU separator needs both sections");
                if (!status || !activity) continue;
                var line = Bounds(divider, card);
                double above = line.Top - Bounds(page.GpuStatusGrid, card).Bottom;
                double below = Bounds(page.GpuActivityPanel, card).Top - line.Bottom;
                Check(line.Height > 0 && above > 0 && Math.Abs(above - below) < 0.01,
                    "GPU separator spacing is asymmetric");
            }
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
