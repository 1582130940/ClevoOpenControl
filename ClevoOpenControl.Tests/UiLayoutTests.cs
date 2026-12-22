// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Views;

namespace ClevoOpenControl.Tests;

// Detached pages only. No Loaded events, polling, dialogs or system actions.
internal static class UiLayoutTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Layout checks require the safe-mode STA runner");
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = LocalizationService.Instance;
        var previous = loc.CurrentLanguage;
        bool automatic = AppServices.Settings.Current.AutoUpdateCheck;
        try
        {
            foreach (var language in new[] { "zh-TW", "zh-CN", "en" })
            {
                loc.ApplyPreference(language);
                Limits();
                Settings();
            }
            Palette();
        }
        finally
        {
            AppServices.Settings.Current.AutoUpdateCheck = automatic;
            loc.ApplyPreference(previous);
        }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "A layout test opened a window or DCHU");
    }

    private static void Layout(UserControl page, int width)
    {
        var size = new Size(width, 800);
        page.Measure(size);
        page.Arrange(new Rect(size));
        page.UpdateLayout();
        page.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        page.UpdateLayout();
        Check(!page.IsLoaded && PresentationSource.FromVisual(page) is null, "Page attached to a window");
    }

    private static void Limits()
    {
        var page = new PowerPage();
        page.ApplyLanguage();
        page.PlCard.Visibility = page.LivePowerSection.Visibility = page.GpuLimitCard.Visibility = Visibility.Visible;
        var blank = new DchuPowerProfile(new byte[13], null, null, null);
        page.ShowProfile(blank, (135, 150, 96, true));
        page.PkgPowerValue.Text = "22.64 W";
        page.GpuPowerValue.Text = "22.39 W";
        page.TotalPowerValue.Text = "45.03 W";
        page.GpuRequestedLimitValue.Text = "N/A";
        page.GpuCurrentLimitValue.Text = "175 W";
        page.GpuDefaultLimitValue.Text = "150 W";
        Point Center(FrameworkElement element) => element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), page);
        void Column(FrameworkElement title, params FrameworkElement[] values) =>
            Check(values.All(v => v.ActualWidth > 0 && Math.Abs(Center(title).X - Center(v).X) <= 1), title.Name + " shifted");
        foreach (int width in new[] { 480, 932, 992 })
        {
            Layout(page, width);
            Column(page.Pl1Label, page.DchuPl1Value, page.FwReportedPl1Value, page.LivePl1Value, page.Pl1Box);
            Column(page.Pl2Label, page.DchuPl2Value, page.FwReportedPl2Value, page.LivePl2Value, page.Pl2Box);
            Column(page.Pl1TimeLabel, page.DchuPl1TimeValue, page.FwReportedPl1TimeValue, page.LivePl1TimeValue, page.Pl1TimeBox);
            Column(page.PkgPowerLabel, page.PkgPowerValue);
            Column(page.GpuPowerLabel, page.GpuPowerValue);
            Column(page.TotalPowerLabel, page.TotalPowerValue);
            Column(page.GpuRequestedLimitLabel, page.GpuRequestedLimitValue);
            Column(page.GpuCurrentLimitLabel, page.GpuCurrentLimitValue);
            Column(page.GpuDefaultLimitLabel, page.GpuDefaultLimitValue);
            Check(page.Pl1Box.ActualHeight == page.Pl2Box.ActualHeight && page.Pl1Box.ActualHeight == page.Pl1TimeBox.ActualHeight &&
                Math.Abs(Center(page.Pl1Box).Y - Center(page.Pl1TimeBox).Y) <= 1, "Uneven PL editor row");
        }
        Check(page.Pl1Hint.Text == "135" && page.Pl2Hint.Text == "150" && page.Pl1Hint.Visibility == Visibility.Visible &&
            page.Pl1Box.Text == "" && page.Pl2Box.Text == "" && !page.PlApplyButton.IsEnabled, "Hints must not become drafts");
        page.Pl1Box.Text = "125";
        Layout(page, 932);
        Check(page.Pl1Hint.Visibility == Visibility.Collapsed && !page.PlApplyButton.IsEnabled, "Missing PL2 was filled silently");
        page.Pl2Box.Text = "145";
        Check(page.PlApplyButton.IsEnabled, "Valid manual limits blocked");
        page.Pl1Box.Clear();
        Layout(page, 932);
        Check(!page.PlApplyButton.IsEnabled && page.Pl1Hint.Visibility == Visibility.Visible, "Clearing PL1 lost its hint");
        page.ShowProfile(null, (135, 150, 96, true));
        Check(!page.Pl1Box.IsEnabled && !page.PlApplyButton.IsEnabled, "Report must not replace a missing rollback snapshot");
    }

    private static void Palette()
    {
        var page = new LightingPage();
        var caps = new HardwareCapabilities { HasKeyboardLed = true, KeyboardBackend = KeyboardBackend.PerKey, HasPerKeyCustomColors = true };
        var state = new KeyboardState { Effect = KeyboardEffect.Breathe };
        page.KeyboardCard.Visibility = Visibility.Visible;
        foreach (bool custom in new[] { false, true, false, true })
        {
            state.BreatheCustom = custom;
            page.UpdateColorVisibility(new(caps, state, LightBarEffect.Static));
            Layout(page, 932);
            Check(page.VariantPanel.Visibility == Visibility.Visible && (page.ColorEditorPanel.DesiredSize.Height > 0) == custom &&
                page.ColorEditorPanel.Visibility == (custom ? Visibility.Visible : Visibility.Collapsed),
                "Returning to random must collapse the whole palette, not the variant selector");
        }
    }

    private static void Settings()
    {
        var page = new SettingsPage();
        page.ApplyLanguage();
        foreach (bool automatic in new[] { true, false })
        {
            AppServices.Settings.Current.AutoUpdateCheck = automatic;
            page.OnNavigatedTo();
            Layout(page, 932);
            Check(page.OpenUpdateButton.IsEnabled && page.CheckUpdateButton.IsEnabled && page.UpdateIntervalCombo.IsEnabled == automatic,
                "Update scheduling must not gate manual actions");
            Check(Equals(page.OpenInstallButton.ToolTip, AppEnvironment.InstallDirectory) &&
                Equals(page.OpenUpdateButton.ToolTip, AppEnvironment.ReleaseUrl), "Unexpected installation or release target");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
