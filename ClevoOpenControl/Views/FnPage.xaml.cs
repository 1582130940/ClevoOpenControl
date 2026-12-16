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
            string line = $"{DateTime.Now:HH:mm:ss}  Arg001^{e.Raw}  code={e.Code}  data={e.Data}";
            if (_events.Length > 4000) _events.Clear();
            _events.AppendLine(line);
            EventLogText.Text = _events.ToString();
            if (EventLogText.Parent is ScrollViewer sv) sv.ScrollToEnd();
        });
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
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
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
