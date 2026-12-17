// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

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

    private string? _ecVersion;
    private bool _fnLockSupported;
    private bool _fnLocked;
    private bool _firmwareRead;

    public FnPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_firmwareRead) ReadFirmware();
            ApplyLanguage();
        };
    }

    public void OnNavigatedTo()
    {
        ReadFirmware();
        ApplyLanguage();
        PageScroll.ScrollToTop();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        ReadFirmware();
        UpdateReadResult();
    }

    /// <summary>Reads the EC version and Fn-lock state through read-only DCHU package calls.</summary>
    private void ReadFirmware()
    {
        _firmwareRead = true;
        _ecVersion = AppServices.Hardware.TryReadEcVersion(out var version) ? version : null;
        _fnLockSupported = AppServices.Hardware.TryReadFnLock(out var supported, out var locked);
        _fnLocked = _fnLockSupported && locked;
    }

    private void UpdateReadResult()
    {
        var loc = AppServices.Loc;
        EcVersionValue.Text = string.IsNullOrWhiteSpace(_ecVersion) ? loc["Fn.EcUnknown"] : _ecVersion;
        if (!_fnLockSupported) FnLockValue.Text = loc["Fn.FnLockUnsupported"];
        else FnLockValue.Text = _fnLocked ? loc["Fn.FnLockOn"] : loc["Fn.FnLockOff"];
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
                    FontSize = 12.5,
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
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        ReadResultTitle.Text = loc["Fn.ReadResult"];
        RefreshButton.Content = loc["Common.Refresh"];
        EcVersionLabel.Text = loc["Fn.EcVersionLabel"];
        FnLockLabel.Text = loc["Fn.FnLockLabel"];
        MappingTitle.Text = loc["Fn.Mapping"];
        RemapNote.Text = loc["Fn.RemapNote"];
        UpdateReadResult();
        BuildMappings();
    }
}
