// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Text;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class MiscPage : UserControl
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
    private bool _firmwareLoading;
    private int _firmwareReadVersion;
    private string? _appliedLanguage;

    public MiscPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!string.Equals(_appliedLanguage, AppServices.Loc.CurrentLanguage, StringComparison.Ordinal))
                ApplyLanguage();
            _ = ReadFirmwareAsync();
        };
    }

    public void OnNavigatedTo()
    {
        if (!string.Equals(_appliedLanguage, AppServices.Loc.CurrentLanguage, StringComparison.Ordinal))
            ApplyLanguage();
        PageScroll.ChangeView(null, 0, null, true);
        _ = ReadFirmwareAsync();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = ReadFirmwareAsync();

    /// <summary>Reads the EC version and Fn-lock state through read-only DCHU package calls off the UI thread.</summary>
    private async Task ReadFirmwareAsync()
    {
        if (_firmwareLoading) return;
        _firmwareLoading = true;
        int version = ++_firmwareReadVersion;
        var hardware = AppServices.Hardware;
        try
        {
            var result = await Task.Run(() =>
            {
                string? ec = hardware.TryReadEcVersion(out var ecVersion) ? ecVersion : null;
                bool supported = hardware.TryReadFnLock(out _, out var locked);
                return (Ec: ec, Supported: supported, Locked: supported && locked);
            });
            if (version != _firmwareReadVersion || !IsLoaded) return;
            _ecVersion = result.Ec;
            _fnLockSupported = result.Supported;
            _fnLocked = result.Locked;
            UpdateReadResult();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Firmware read failed", ex);
        }
        finally
        {
            if (version == _firmwareReadVersion) _firmwareLoading = false;
        }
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
        foreach (var (key, locKey) in Mapping)
        {
            var row = new Grid
            {
                Margin = new Thickness(0, 2, 0, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var keyText = new TextBlock
            {
                Text = key,
                Style = ThemeResources.Style("MetricValueStyle"),
                FontWeight = FontWeights.Normal,
                Margin = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var pill = new Border
            {
                Style = ThemeResources.Style("PillStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 44,
                Padding = new Thickness(0, 3, 0, 3),
                Child = keyText,
            };
            var text = new TextBlock
            {
                Text = loc[locKey],
                Style = ThemeResources.Style("MetricLabelStyle"),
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
        _appliedLanguage = loc.CurrentLanguage;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        FirmwareTitle.Text = loc["Fn.Firmware"];
        RefreshButton.Content = loc["Common.Refresh"];
        EcVersionLabel.Text = loc["Fn.EcVersionLabel"];
        FnLockLabel.Text = loc["Fn.FnLockLabel"];
        MappingTitle.Text = loc["Fn.Mapping"];
        RemapNote.Text = loc["Fn.RemapNote"];
        UpdateReadResult();
        BuildMappings();
    }
}
