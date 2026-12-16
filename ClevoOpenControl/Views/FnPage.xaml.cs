// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class FnPage : UserControl
{
    private static readonly (string Key, string Action)[] Mapping =
    [
        ("F1", "Fn.F1"),
        ("F2", "Fn.F2"),
        ("F3", "Fn.F3"),
        ("F6", "Fn.F6"),
        ("F7", "Fn.F7"),
        ("F8", "Fn.F8"),
        ("F9", "Fn.F9"),
        ("F10", "Fn.F10"),
        ("F11", "Fn.F11"),
        ("F12", "Fn.F12"),
    ];

    private readonly StringBuilder _events = new();
    private int _eventCount;
    private bool _loading = true;

    public FnPage()
    {
        InitializeComponent();
        AppServices.FnHotkeys.HotkeyReceived += OnHotkey;
        Loaded += (_, _) => { ApplyLanguage(); ReloadState(); };
    }

    private void OnHotkey(object? sender, FnHotkeyEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _eventCount++;
            string line = $"{DateTime.Now:HH:mm:ss}  {Describe(e)}";
            if (_events.Length > 4000) _events.Clear();
            _events.AppendLine(line);
            EventLogText.Text = _events.ToString();
            EventScroll.ScrollToEnd();
        });
    }

    private string Describe(FnHotkeyEventArgs e)
    {
        var loc = AppServices.Loc;
        string key = e.Code switch
        {
            32 or 129 => "Fn.Event.KbdBrightDown",
            33 or 130 => "Fn.Event.KbdBrightUp",
            38 => "Fn.Event.MicMute",
            37 => "Fn.Event.FnLock",
            89 => "Fn.Event.ModeCycle",
            78 => "Fn.Event.BrightDown",
            79 => "Fn.Event.BrightUp",
            48 or 49 or 50 or 51 or 52 or 53 or 54 or 55 or 56 => "Fn.Event.Brightness",
            133 => "Fn.Event.Airplane",
            252 or 253 => "Fn.Event.Touchpad",
            215 => "Fn.Event.DisplayOff",
            246 => "Fn.Event.CameraOff",
            247 => "Fn.Event.CameraOn",
            248 => "Fn.Event.CameraMicOff",
            249 => "Fn.Event.CameraMicOn",
            201 => "Fn.Event.CapsOff",
            202 => "Fn.Event.CapsOn",
            199 => "Fn.Event.NumOff",
            200 => "Fn.Event.NumOn",
            203 => "Fn.Event.ScrollOff",
            204 => "Fn.Event.ScrollOn",
            149 => "Fn.Event.OpenMain",
            84 => "Fn.Event.PanelWake",
            72 => "Fn.Event.Shutdown",
            192 => "Fn.Event.Lid",
            240 => "Fn.Event.ChargerOn",
            241 => "Fn.Event.ChargerOff",
            _ => "Fn.Event.Unknown",
        };
        string text = loc[key];
        return key == "Fn.Event.Unknown" ? string.Format(text, e.Code) : text;
    }

    private void ReloadState()
    {
        _loading = true;
        try
        {
            var caps = AppServices.Hardware.Capabilities;
            var settings = AppServices.Settings.Current;
            bool available = caps.HasFnHotkeys || AppEnvironment.IsSafeMode;
            FnEnableToggle.IsEnabled = !AppEnvironment.IsSafeMode && caps.HasFnHotkeys;
            FnEnableToggle.IsChecked = settings.FnHotkeysEnabled && available;
            if (_eventCount == 0) EventLogText.Text = AppServices.Loc["Fn.NoEvents"];
            UpdateStatus();
        }
        finally { _loading = false; }
    }

    private void UpdateStatus()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        if (AppEnvironment.IsSafeMode) StatusText.Text = loc["Fn.Status.SafeMode"];
        else if (!caps.HasFnHotkeys) StatusText.Text = loc["Fn.Status.Unavailable"];
        else if (!AppServices.Settings.Current.FnHotkeysEnabled) StatusText.Text = loc["Fn.Status.Disabled"];
        else StatusText.Text = AppServices.FnHotkeys.IsRunning ? loc["Fn.Status.Running"] : loc["Fn.Status.Unavailable"];
    }

    private void FnEnableToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || AppEnvironment.IsSafeMode) return;
        bool enabled = FnEnableToggle.IsChecked == true;
        AppServices.Settings.Current.FnHotkeysEnabled = enabled;
        AppServices.Settings.Save();
        if (enabled && AppServices.Hardware.Capabilities.HasFnHotkeys) AppServices.FnHotkeys.Start();
        else AppServices.FnHotkeys.Stop();
        UpdateStatus();
    }

    public void OnNavigatedTo()
    {
        ApplyLanguage();
        ReloadState();
        PageScroll.ScrollToTop();
    }

    private void BuildMappings()
    {
        MappingPanel.Children.Clear();
        var loc = AppServices.Loc;
        var primary = (Brush)FindResource("TextFillColorPrimaryBrush");
        var secondary = (Brush)FindResource("TextFillColorSecondaryBrush");
        foreach (var (key, locKey) in Mapping)
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pill = new Border
            {
                Style = (Style)FindResource("PillStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock
                {
                    Text = key,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                },
            };
            var text = new TextBlock
            {
                Text = loc[locKey],
                FontSize = 12.5,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(pill);
            row.Children.Add(text);
            MappingPanel.Children.Add(row);
        }
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Fn.Title"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        MonitorTitle.Text = loc["Fn.MonitorTitle"];
        MonitorDesc.Text = loc["Fn.MonitorDesc"];
        StatusLabel.Text = loc["Fn.Status"];
        RemapNote.Text = loc["Fn.RemapNote"];
        MappingTitle.Text = loc["Fn.Mapping"];
        EventsTitle.Text = loc["Fn.Events"];
        BuildMappings();
    }
}
