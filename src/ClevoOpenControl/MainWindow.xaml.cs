// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Views;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl;

public partial class MainWindow : FluentWindow
{
    private readonly OverviewPage _overviewPage = new();
    private readonly ControlsPage _controlsPage = new();
    private readonly LightingPage _lightingPage = new();
    private readonly BatteryPage _batteryPage = new();
    private readonly SettingsPage _settingsPage = new();
    private string _currentTag = "overview";
    private bool _initialized;
    private bool _reallyClose;

    public MainWindow()
    {
        InitializeComponent();
        LocalizationService.Instance.LanguageChanged += (_, _) => ApplyLanguage();
        StateChanged += (_, _) => { };
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        ApplyCapabilities();
        ApplyLanguage();
        AppTitleBar.Title = $"{AppEnvironment.AppName} {AppEnvironment.VersionDisplay}";
        SidebarVersion.Text = $"{AppEnvironment.VersionOnly} {AppEnvironment.CommitShort}";
        SidebarDevice.Text = AppServices.Hardware.Capabilities.Model;
        ThemeService.Apply(AppServices.Settings.Current.Theme, this);
        AppServices.Telemetry.Updated += OnTelemetryUpdated;
        _overviewPage.BindTelemetry(AppServices.Telemetry.Current);
        Navigate("overview");
    }

    private void ApplyCapabilities()
    {
        var caps = AppServices.Hardware.Capabilities;
        ModelText.Text = string.IsNullOrWhiteSpace(caps.Model) ? "Unknown" : caps.Model;
        NavLighting.Visibility = (caps.HasKeyboardLed || caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;
        NavBattery.Visibility = caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (AppEnvironment.IsSafeMode) StatusText.Text = AppServices.Loc["Common.SafeMode"];
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        NavOverviewText.Text = loc["Nav.Overview"];
        NavControlsText.Text = loc["Nav.Controls"];
        NavLightingText.Text = loc["Nav.Lighting"];
        NavBatteryText.Text = loc["Nav.Battery"];
        NavSettingsText.Text = loc["Nav.Settings"];
        if (AppEnvironment.IsSafeMode) StatusText.Text = loc["Common.SafeMode"];
        _overviewPage.ApplyLanguage();
        _controlsPage.ApplyLanguage();
        _lightingPage.ApplyLanguage();
        _batteryPage.ApplyLanguage();
        _settingsPage.ApplyLanguage();
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is ListBoxItem { Tag: string tag }) Navigate(tag);
    }

    private void Navigate(string tag)
    {
        _currentTag = tag;
        UserControl page = tag switch
        {
            "controls" => _controlsPage,
            "lighting" => _lightingPage,
            "battery" => _batteryPage,
            "settings" => _settingsPage,
            _ => _overviewPage,
        };
        PageHost.Content = page;
        switch (page)
        {
            case ControlsPage p: p.OnNavigatedTo(); break;
            case LightingPage p: p.OnNavigatedTo(); break;
            case BatteryPage p: p.OnNavigatedTo(); break;
            case SettingsPage p: p.OnNavigatedTo(); break;
            case OverviewPage p: p.OnNavigatedTo(); break;
        }
        // Keep sidebar selection in sync when navigating programmatically.
        var item = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag);
        if (item is not null && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _overviewPage.UpdateTelemetry(snapshot);
            _controlsPage.UpdateLiveState(snapshot);
        });
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void OnPowerModeChangedExternally(PowerMode mode)
    {
        Dispatcher.BeginInvoke(() => _controlsPage.RefreshPowerModeFromHardware(mode));
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyClose)
        {
            e.Cancel = true;
            Hide();
            AppServices.Tray?.ShowBalloon(AppEnvironment.AppName, AppServices.Loc["Tray.Show"]);
            return;
        }
        base.OnClosing(e);
    }

    public void CloseForExit()
    {
        _reallyClose = true;
        Close();
    }

    public void PrepareExit() => _reallyClose = true;
}
