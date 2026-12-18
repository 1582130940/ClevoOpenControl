// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class SystemInfoWindow : FluentWindow
{
    private string _formattedText = string.Empty;

    public SystemInfoWindow()
    {
        InitializeComponent();
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["SysInfo.Title"];
        CopyButton.Content = loc["SysInfo.Copy"];
        ExportButton.Content = loc["SysInfo.Export"];
        ExportButton.ToolTip = loc["SysInfo.ExportTip"];
        CloseButton.Content = loc["Common.OK"];
        Loaded += async (_, _) => await LoadAsync();
    }

    private static bool Meaningful(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string v = value.Trim();
        return !v.Equals("Not Applicable", StringComparison.OrdinalIgnoreCase) &&
               !v.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) &&
               !v.Equals("None", StringComparison.OrdinalIgnoreCase) &&
               !v.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
               !v.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) &&
               !v.Equals("Default string", StringComparison.OrdinalIgnoreCase);
    }

    private static string Clean(string? value) => Meaningful(value) ? value!.Trim() : string.Empty;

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
            info.BiosDate = string.Empty;
            info.EcFirmware = "1.00.00";
        }
        var loc = AppServices.Loc;
        var entries = new List<(string Label, string Value)>();
        void Add(string key, string? value)
        {
            string clean = Clean(value);
            if (clean.Length > 0) entries.Add((loc[key], clean));
        }

        string model = Clean(info.ProductName);
        if (model.Length == 0) model = Clean(info.Model);
        string manufacturer = Clean(info.Manufacturer);
        Add("SysInfo.Model", model);
        Add("SysInfo.Manufacturer", manufacturer);

        // Combine BIOS vendor/version/date into one row instead of three duplicated labels.
        var biosParts = new List<string>();
        if (Meaningful(info.BiosVendor)) biosParts.Add(info.BiosVendor.Trim());
        if (Meaningful(info.BiosVersion)) biosParts.Add(info.BiosVersion.Trim());
        if (Meaningful(info.BiosDate)) biosParts.Add($"({info.BiosDate.Trim()})");
        Add("SysInfo.Bios", string.Join(" ", biosParts));
        Add("SysInfo.EcFirmware", info.EcFirmware);

        string serial = Clean(info.SerialNumber);
        string boardSerial = Clean(info.BoardSerial);
        Add("SysInfo.Serial", serial);
        if (boardSerial.Length > 0 && !boardSerial.Equals(serial, StringComparison.OrdinalIgnoreCase))
            Add("SysInfo.BoardSerial", boardSerial);
        Add("SysInfo.Uuid", info.Uuid);

        // Only show a board row when it adds information not already covered by model/manufacturer.
        string boardProduct = Clean(info.BoardProduct);
        string boardManufacturer = Clean(info.BoardManufacturer);
        bool boardProductDiffers = boardProduct.Length > 0 && !boardProduct.Equals(model, StringComparison.OrdinalIgnoreCase);
        bool boardVendorDiffers = boardManufacturer.Length > 0 && !boardManufacturer.Equals(manufacturer, StringComparison.OrdinalIgnoreCase);
        if (boardProductDiffers || boardVendorDiffers)
        {
            var parts = new List<string>();
            if (boardVendorDiffers) parts.Add(boardManufacturer);
            if (boardProductDiffers) parts.Add(boardProduct);
            Add("SysInfo.Board", string.Join(" / ", parts));
        }

        Add("SysInfo.Os", info.OsVersion);
        Add("SysInfo.Acpi", info.AcpiBridges);

        RowsPanel.Children.Clear();
        var sb = new StringBuilder();
        foreach (var (label, value) in entries)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Top,
            };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var v = new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
            };
            v.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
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

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        var dialog = new SaveFileDialog
        {
            FileName = $"ClevoOpenControl-system-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            Filter = "Text report (*.txt)|*.txt",
            Title = loc["SysInfo.Export"],
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string report = DiagnosticsService.BuildReport(AppServices.Hardware,
                AppServices.Telemetry?.Current, AppServices.Settings);
            string text = string.IsNullOrEmpty(_formattedText)
                ? report
                : _formattedText + Environment.NewLine + Environment.NewLine + report;
            File.WriteAllText(dialog.FileName, text, new UTF8Encoding(false));
            ExportButton.Content = loc["SysInfo.Exported"];
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("System report export failed", ex);
            FluentDialog.Warn(loc["SysInfo.ExportFailed"]);
        }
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
