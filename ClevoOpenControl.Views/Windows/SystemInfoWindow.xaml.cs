// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.ApplicationModel.DataTransfer;

namespace ClevoOpenControl.Views;

public partial class SystemInfoWindow : Window
{
    private const double WindowWidth = 499;
    private readonly DispatcherTimer _copyResetTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private string _formattedText = string.Empty;
    private bool _loaded;
    private Task? _loadTask;
    public bool IsClosed { get; private set; }

    public SystemInfoWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, WindowWidth, 360, 0, 0,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true, titleBar: DialogTitleBar);
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["SysInfo.Title"];
        CopyButton.Content = loc["SysInfo.Copy"];
        CloseButton.Content = loc["Common.OK"];
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyButton.Content = AppServices.Loc["SysInfo.Copy"];
        };
        Closed += (_, _) => { IsClosed = true; _copyResetTimer.Stop(); };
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
        Add("SysInfo.MeFirmware", info.MeFirmware);

        string serial = Clean(info.SerialNumber);
        string boardSerial = Clean(info.BoardSerial);
        Add("SysInfo.Serial", serial);
        if (boardSerial.Length > 0 && !boardSerial.Equals(serial, StringComparison.OrdinalIgnoreCase))
            Add("SysInfo.BoardSerial", boardSerial);
        Add("SysInfo.Uuid", info.Uuid);

        // A generic BIOS may deliberately expose an OEM placeholder. Preserve its actual product string.
        string boardProduct = info.BoardProduct?.Trim() ?? string.Empty;
        string boardManufacturer = Clean(info.BoardManufacturer);
        bool boardProductDiffers = boardProduct.Length > 0 && !boardProduct.Equals(model, StringComparison.OrdinalIgnoreCase);
        bool boardVendorDiffers = boardManufacturer.Length > 0 && !boardManufacturer.Equals(manufacturer, StringComparison.OrdinalIgnoreCase);
        if (boardProductDiffers || boardVendorDiffers)
        {
            var parts = new List<string>();
            if (boardVendorDiffers) parts.Add(boardManufacturer);
            if (boardProductDiffers) parts.Add(boardProduct);
            entries.Add((loc["SysInfo.Board"], string.Join(" / ", parts)));
        }

        Add("SysInfo.Os", FormatOsVersion(info, loc));
        Add("SysInfo.Acpi", info.AcpiBridges);
        RenderEntries(entries);
    }

    /// <summary>Loads pre-built localized rows (used by the display information dialog).</summary>
    public void LoadDetails(string title, IReadOnlyList<(string Label, string Value)> entries)
    {
        Title = DialogTitleBar.Title = title;
        RenderEntries(entries);
    }

    private void RenderEntries(IReadOnlyList<(string Label, string Value)> entries)
    {
        // WinUI has no SharedSizeGroup, so measure the widest label first and use one fixed
        // label column for every row. Otherwise each value starts at a different x position.
        double labelWidth = Math.Ceiling(MeasureLabelWidth(entries));
        RowsPanel.Children.Clear();
        var sb = new StringBuilder();
        foreach (var (label, value) in entries)
        {
            RowsPanel.Children.Add(CreateRow(label, value, labelWidth));
            sb.AppendLine($"{label}: {value}");
        }
        _formattedText = sb.ToString();
        CopyButton.IsEnabled = _formattedText.Length > 0;
        _loaded = true;
        FitToContent();
    }

    /// <summary>Fits the hidden window to the measured rows before the first frame is shown.</summary>
    private void FitToContent()
    {
        // Measure the actual wrapped rows instead of assuming one line per row: long BIOS
        // and motherboard strings wrap and would otherwise push the last row below the window.
        WindowHelper.FitHeightToContent(this, RootGrid, maxHeight: 764, minHeight: 240);
    }

    private static double MeasureLabelWidth(IReadOnlyList<(string Label, string Value)> entries)
    {
        double max = 0;
        foreach (var (label, _) in entries)
        {
            var probe = new TextBlock
            {
                Text = label,
                Style = ThemeResources.Style("MetricLabelStyle"),
                FontSize = 13,
                MaxWidth = 140,
                TextWrapping = TextWrapping.Wrap,
            };
            probe.Measure(new Windows.Foundation.Size(140, double.PositiveInfinity));
            max = Math.Max(max, probe.DesiredSize.Width);
        }
        return max;
    }

    internal static Grid CreateRow(string label, string value, double labelWidth = 0)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = labelWidth > 0 ? new GridLength(labelWidth + 12) : GridLength.Auto,
        });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock
        {
            Text = label,
            Style = ThemeResources.Style("MetricLabelStyle"),
            FontSize = 13,
            MaxWidth = labelWidth > 0 ? labelWidth : 140,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, labelWidth > 0 ? 0 : 12, 0),
        };
        var v = new TextBlock
        {
            Text = value,
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(v, 1);
        row.Children.Add(l);
        row.Children.Add(v);
        return row;
    }

    internal static string FormatOsVersion(SystemInfoSnapshot info, LocalizationService loc)
    {
        if (string.IsNullOrWhiteSpace(info.OsProduct))
            return info.OsVersion;
        string product = LocalizeWindowsProduct(info.OsProduct.Trim(), loc);
        string display = info.OsDisplayVersion?.Trim() ?? string.Empty;
        string build = info.OsBuild?.Trim() ?? string.Empty;
        string suffix = string.IsNullOrWhiteSpace(build) ? string.Empty : $" ({build})";
        return $"{product} {display}{suffix}".Replace("  ", " ").Trim();
    }

    private static string LocalizeWindowsProduct(string product, LocalizationService loc)
    {
        if (!product.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)) return product;
        int editionStart = product.IndexOf("Windows 11", StringComparison.OrdinalIgnoreCase);
        int prefixLength = editionStart >= 0 ? "Windows 11".Length
            : product.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0 ? "Windows 10".Length
            : product.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) + "Windows".Length;
        string prefix = product[..prefixLength].Trim();
        string edition = product[prefixLength..].Trim();
        if (edition.Length == 0) return product;
        (string Term, string Key)[] replacements =
        [
            ("Pro for Workstations", "Os.Edition.ProWorkstations"),
            ("IoT Enterprise", "Os.Edition.IoTEnterprise"),
            ("Pro Education", "Os.Edition.ProEducation"),
            ("Single Language", "Os.Edition.SingleLanguage"),
            ("Enterprise", "Os.Edition.Enterprise"),
            ("Education", "Os.Edition.Education"),
            ("Professional", "Os.Edition.Pro"),
            ("Pro", "Os.Edition.Pro"),
            ("Home", "Os.Edition.Home"),
        ];
        foreach (var (term, key) in replacements)
        {
            if (!edition.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            string localized = loc.Get(key);
            if (string.Equals(localized, key, StringComparison.Ordinal)) continue;
            edition = edition.Replace(term, localized, StringComparison.OrdinalIgnoreCase);
        }
        return $"{prefix} {edition}".Trim();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_formattedText)) return;
        try
        {
            var package = new DataPackage();
            package.SetText(_formattedText);
            Clipboard.SetContent(package);
            Clipboard.Flush();
        }
        catch
        {
            _copyResetTimer.Stop();
            CopyButton.Content = AppServices.Loc["SysInfo.Copy"];
            ToolTipService.SetToolTip(CopyButton, AppServices.Loc["Common.Failed"]);
            return;
        }
        ToolTipService.SetToolTip(CopyButton, null);
        CopyButton.Content = AppServices.Loc["SysInfo.Copied"];
        _copyResetTimer.Stop();
        _copyResetTimer.Start();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    public async Task ShowForOwnerAsync(Window? owner)
    {
        if (!_loaded)
        {
            _loadTask ??= LoadAsync();
            try { await _loadTask; }
            catch (Exception ex) { AppEnvironment.Log("System info load failed", ex); }
        }
        DialogPlacement.Show(this, owner);
    }
}
