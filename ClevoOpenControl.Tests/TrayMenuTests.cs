// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using Wpf.Ui.Appearance;

namespace ClevoOpenControl.Tests;

internal static class TrayMenuTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "Tray previews require the offline STA runner");
        var caps = new HardwareCapabilities { HasPowerModes = true };
        Check(!caps.CanSwitchPowerMode, "A mask alone cannot enable a missing transport");
        caps.HasDchu = true;
        caps.PowerModeMask = 0;
        Check(caps.CanSwitchPowerMode, "Missing packet must preserve the compatibility list");
        caps.PowerModesKnown = true;
        Check(!caps.CanSwitchPowerMode, "A confirmed empty mask must not expose all modes");
        caps.PowerModeMask = 12;
        Check(caps.CanSwitchPowerMode, "Known modes must remain selectable");
        caps.HasPowerModes = false;
        Check(!caps.CanSwitchPowerMode, "Unavailable modes must stay hidden");

        // Load resources only, without an application entry point, a tray host or a Window.
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ApplicationResourceLoader.EnsureLoaded();
        var loc = LocalizationService.Instance;
        string previous = loc.CurrentLanguage;
        try
        {
            foreach (string language in new[] { "en", "zh-CN", "zh-TW" })
            {
                loc.ApplyPreference(language);
                CheckTooltip(loc);
                foreach (var theme in new[] { ApplicationTheme.Dark, ApplicationTheme.Light })
                    CheckMenu(loc, theme);
            }
        }
        finally { loc.ApplyPreference(previous); }
        Check(app.Windows.Count == 0 && DchuProtocol.LoadedPath is null, "Tray previews must stay detached");
    }

    private static void CheckTooltip(ILocalizationService loc)
    {
        string Status(PowerMode? power, FanMode? fan) => TrayStatusService.BuildStatus(power, fan, new TelemetrySnapshot()).Split('\n')[0];
        Check(Status(null, FanMode.Auto) == loc.Format("Tray.Status.State", loc["Common.Unknown"], loc["FanMode.Auto"]) &&
            Status(PowerMode.Quiet, null) == loc.Format("Tray.Status.State", loc["Mode.Quiet"], loc["Common.Unknown"]),
            "Unknown power and fan readings must not hide one another or become defaults");
    }

    private static void CheckMenu(ILocalizationService loc, ApplicationTheme theme)
    {
        var menu = new TrayMenuContent();
        menu.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = theme });
        var requests = new List<PowerMode>();
        int show = 0, exit = 0;
        menu.PowerModeRequested += (_, mode) => requests.Add(mode);
        menu.ShowRequested += (_, _) => show++;
        menu.ExitRequested += (_, _) => exit++;
        var modes = PowerRulesNative.AvailablePowerModes(12).Select(value => (PowerMode)value);
        menu.Populate(loc, SafeModeData.Model, AppEnvironment.VersionOnly, modes);
        void Layout()
        {
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            menu.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            menu.UpdateLayout();
        }
        Layout();
        var rows = menu.ModePanel.Children.Cast<Button>().ToArray();
        var names = new[] { loc["Mode.Quiet"], loc["Mode.Performance"], loc["Mode.Entertainment"] };
        Check(menu.ModeGroup.Visibility == Visibility.Visible && rows.Select(AutomationProperties.GetName).SequenceEqual(names),
            "Tray must retain the firmware order without adding a fallback row");
        Check(AutomationProperties.GetName(menu.ShowRow) == loc["Tray.Show"] && AutomationProperties.GetName(menu.ExitRow) == loc["Tray.Exit"],
            "Window commands need localized accessible names");
        Check(menu.HeaderTitle.Text == loc["App.Name"] && menu.HeaderTitle.ActualWidth > menu.HeaderModel.ActualWidth &&
            menu.HeaderVersion.Text == AppEnvironment.VersionOnly, "The version must not compete with the title for space");
        double height = menu.ActualHeight;
        menu.SetCurrentMode(PowerMode.Performance, loc);
        Layout();
        Check(AutomationProperties.GetItemStatus(rows[1]) == loc["Tray.CurrentMode"] && menu.ActualHeight == height,
            "Readback must mark the correct row without shifting the menu");
        foreach (var unknown in new PowerMode?[] { null, PowerMode.PowerSaving })
        {
            menu.SetCurrentMode(PowerMode.Quiet, loc);
            menu.SetCurrentMode(unknown, loc);
            Check(rows.All(b => string.IsNullOrEmpty(AutomationProperties.GetItemStatus(b))) && menu.ModePanel.Children.Count == 3,
                "Unknown or out-of-mask state must not create a selection");
        }
        Check(menu.NavigationTarget(Key.Down, null) == rows[0] && menu.NavigationTarget(Key.Up, rows[0]) == menu.ExitRow &&
            menu.NavigationTarget(Key.Down, rows[^1]) == menu.ShowRow && menu.NavigationTarget(Key.Up, menu.ShowRow) == rows[^1] &&
            menu.NavigationTarget(Key.End, rows[0]) == menu.ExitRow && menu.NavigationTarget(Key.Home, menu.ExitRow) == rows[0] &&
            menu.NavigationTarget(Key.Down, menu.ExitRow) == rows[0] && menu.NavigationTarget(Key.Enter, rows[0]) is null,
            "Navigation must skip dividers and leave activation to the button");
        Check(requests.Count == 0 && show == 0 && exit == 0, "Reading and navigation must never execute a command");
        rows[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        menu.Populate(loc, string.Empty, AppEnvironment.VersionOnly, []);
        Layout();
        Check(menu.ModeGroup.Visibility == Visibility.Collapsed && menu.ActualHeight < height &&
            menu.NavigationTarget(Key.Down, null) == menu.ShowRow && menu.NavigationTarget(Key.Up, menu.ShowRow) == menu.ExitRow,
            "An empty group must leave just the two window commands");
        menu.ShowRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        menu.ExitRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(requests.SequenceEqual([PowerMode.Performance]) && show == 1 && exit == 1, "Dispatch each request exactly once");
        Check(!menu.IsLoaded && PresentationSource.FromVisual(menu) is null, "The menu must not create a window");
    }
}
