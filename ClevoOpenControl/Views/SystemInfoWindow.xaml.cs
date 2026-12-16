// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class SystemInfoWindow : FluentWindow
{
    private readonly List<(string Label, string Value)> _entries = [];
    private string _formattedText = string.Empty;

    public SystemInfoWindow()
    {
        InitializeComponent();
        var loc = AppServices.Loc;
        DialogTitleBar.Title = loc["SysInfo.Title"];
        CopyButton.Content = loc["SysInfo.Copy"];
        CloseButton.Content = loc["Common.OK"];
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        SystemInfoSnapshot info;
        try
        {
            info = await Task.Run(() => AppServices.Hardware.Os.GetSystemInfo());
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("System info read failed", ex);
            info = new SystemInfoSnapshot { Model = AppServices.Hardware.Capabilities.Model };
        }
        if (AppEnvironment.IsSafeMode && string.IsNullOrWhiteSpace(info.ProductName))
        {
            info.Manufacturer = "Notebook";
            info.ProductName = AppServices.Hardware.Capabilities.Model;
            info.BiosVendor = "INSYDE Corp.";
            info.BiosVersion = "SAFE-MODE-SIM";
            info.EcFirmware = "1.00.00";
        }
        var loc = AppServices.Loc;
        _entries.Clear();
        void Add(string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            _entries.Add((loc[key], value!.Trim()));
        }
        Add("SysInfo.Model", info.Model);
        Add("SysInfo.Manufacturer", info.Manufacturer);
        Add("SysInfo.Product", info.ProductName);
        Add("SysInfo.Family", info.Family);
        Add("SysInfo.Sku", info.Sku);
        Add("SysInfo.BiosVendor", info.BiosVendor);
        Add("SysInfo.BiosVersion", info.BiosVersion);
        Add("SysInfo.BiosDate", info.BiosDate);
        Add("SysInfo.EcFirmware", info.EcFirmware);
        Add("SysInfo.Serial", info.SerialNumber);
        Add("SysInfo.Uuid", info.Uuid);
        Add("SysInfo.Board", string.Join(" / ", new[] { info.BoardManufacturer, info.BoardProduct, info.BoardVersion }.Where(s => !string.IsNullOrWhiteSpace(s) && s != "Not Applicable")));
        Add("SysInfo.BoardSerial", info.BoardSerial);
        Add("SysInfo.Cpu", info.CpuName);
        Add("SysInfo.Gpu", info.GpuNames);
        Add("SysInfo.Memory", info.MemoryTotal);
        Add("SysInfo.Os", info.OsVersion);
        Add("SysInfo.Acpi", info.AcpiBridges);
        Add("SysInfo.Dchu", info.DchuDll);

        RowsPanel.Children.Clear();
        var primary = (Brush)FindResource("TextFillColorPrimaryBrush");
        var secondary = (Brush)FindResource("TextFillColorSecondaryBrush");
        var sb = new StringBuilder();
        foreach (var (label, value) in _entries)
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var v = new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(v, 1);
            row.Children.Add(l);
            row.Children.Add(v);
            RowsPanel.Children.Add(row);
            sb.AppendLine($"{label}: {value}");
        }
        _formattedText = sb.ToString();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(_formattedText)) Clipboard.SetText(_formattedText);
            CopyButton.Content = AppServices.Loc["SysInfo.Copied"];
        }
        catch { }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    public void ShowForOwner(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        Show();
        Activate();
    }
}
