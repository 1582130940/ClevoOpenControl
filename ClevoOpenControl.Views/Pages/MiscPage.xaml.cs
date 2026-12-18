// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    private bool _firmwareRead;

    public MiscPage()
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
        foreach (var (key, locKey) in Mapping)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 2, 0, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var keyText = new TextBlock
            {
                Text = key,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            keyText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var pill = new Border
            {
                Style = (Style)FindResource("PillStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 44,
                Padding = new Thickness(0, 3, 0, 3),
                Child = keyText,
            };
            var text = new TextBlock
            {
                Text = loc[locKey],
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 0, 0),
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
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
