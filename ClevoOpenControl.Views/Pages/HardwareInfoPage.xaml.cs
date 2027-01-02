// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public partial class HardwareInfoPage : UserControl
{
    private HardwareInventorySnapshot? _snapshot;
    private bool _loading;
    private int _refreshRequest;
    private readonly HashSet<string> _expandedSections = new(StringComparer.Ordinal);
    private string? _appliedLanguage;

    public HardwareInfoPage()
    {
        InitializeComponent();
        ApplyLanguage();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            SyncToolbarState();
            if (_snapshot is not null && TableRowsPanel.Children.Count == 0)
                RenderSnapshot(_snapshot);
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => OnThemeApplied(sender, e)); return; }
        if (IsLoaded && _snapshot is not null) RenderSnapshot(_snapshot);
    }

    public void OnNavigatedTo()
    {
        if (!string.Equals(_appliedLanguage, AppServices.Loc.CurrentLanguage, StringComparison.Ordinal))
            ApplyLanguage();
        PageScroll.ChangeView(null, 0, null, true);
        SyncToolbarState();
        if (_snapshot is null && !_loading)
            _ = RefreshAsync();
        else if (_snapshot is not null && TableRowsPanel.Children.Count == 0)
            RenderSnapshot(_snapshot);
    }

    private void SyncToolbarState()
    {
        RefreshButton.IsEnabled = !_loading;
        CopyDropDownButton.IsEnabled = !_loading && _snapshot is not null;
        ToggleDetailsButton.IsEnabled = !_loading && _snapshot is not null;
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        _appliedLanguage = loc.CurrentLanguage;
        PageTitle.Text = loc["HwInfo.Title"];
        HeroModelLabel.Text = loc["HwInfo.HeroModel"];
        HeroOsLabel.Text = loc["HwInfo.HeroOs"];
        HeroUptimeLabel.Text = loc["HwInfo.HeroUptime"];
        UpdateExpandAllLabel();
        RefreshButton.Content = loc["Common.Refresh"];
        CopyDropDownButton.Content = loc["HwInfo.Copy"];
        CopyTextMenuItem.Text = loc["HwInfo.CopyText"];
        CopyMarkdownMenuItem.Text = loc["HwInfo.CopyMarkdown"];
        if (_snapshot is not null) RenderSnapshot(_snapshot);
        else PageSubtitle.Text = loc["HwInfo.Subtitle"];
    }

    private void UpdateExpandAllLabel()
    {
        bool allExpanded = _snapshot is not null && _snapshot.Sections.Count > 0 &&
            _snapshot.Sections.All(s => _expandedSections.Contains(s.TitleKey));
        ToggleDetailsButton.Content = AppServices.Loc[allExpanded ? "HwInfo.CompactView" : "HwInfo.DetailedView"];
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_loading) _ = RefreshAsync();
    }

    private void ToggleDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        bool allExpanded = _snapshot.Sections.All(s => _expandedSections.Contains(s.TitleKey));
        _expandedSections.Clear();
        if (!allExpanded)
        {
            foreach (var sec in _snapshot.Sections) _expandedSections.Add(sec.TitleKey);
        }
        UpdateExpandAllLabel();
        RenderSnapshot(_snapshot);
    }

    private void CopyTextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        CopyToClipboard(HardwareInventoryService.FormatPlainText(_snapshot, AppServices.Loc));
    }

    private void CopyMarkdownButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        CopyToClipboard(HardwareInventoryService.FormatMarkdown(_snapshot, AppServices.Loc));
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);
            Clipboard.Flush();
            ResultBar.Severity = InfoBarSeverity.Success;
            ResultBar.Title = AppServices.Loc["HwInfo.Copied"];
            ResultBar.Message = string.Empty;
            ResultBar.IsOpen = true;
        }
        catch
        {
            ResultBar.Severity = InfoBarSeverity.Warning;
            ResultBar.Title = AppServices.Loc["Common.Failed"];
            ResultBar.Message = string.Empty;
            ResultBar.IsOpen = true;
        }
    }

    private async Task RefreshAsync()
    {
        int request = ++_refreshRequest;
        _loading = true;
        SyncToolbarState();
        PageSubtitle.Text = $"{AppServices.Loc["HwInfo.Subtitle"]} · ...";
        try
        {
            var loc = AppServices.Loc;
            var snapshot = await Task.Run(() => AppServices.Hardware.CaptureInventory(loc));
            if (request != _refreshRequest) return;
            _snapshot = snapshot;
            if (IsLoaded) RenderSnapshot(snapshot);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Hardware inventory capture failed", ex);
        }
        finally
        {
            if (request == _refreshRequest)
            {
                _loading = false;
                SyncToolbarState();
            }
        }
    }

    private static string FormatUptime(TimeSpan t, LocalizationService loc)
    {
        if (t.Days > 0) return string.Format(loc["HwInfo.UptimeDays"], t.Days, t.Hours, t.Minutes);
        if (t.Hours > 0) return string.Format(loc["HwInfo.UptimeHours"], t.Hours, t.Minutes);
        return string.Format(loc["HwInfo.UptimeMinutes"], Math.Max(1, t.Minutes));
    }

    private void RenderSnapshot(HardwareInventorySnapshot snapshot)
    {
        var loc = AppServices.Loc;
        PageSubtitle.Text = loc["HwInfo.Subtitle"];
        HeroModelValue.Text = snapshot.SystemModel;
        string[] osLines = snapshot.OsSummary.Split('\n', 2, StringSplitOptions.TrimEntries);
        HeroOsValue.Text = osLines.Length > 0 ? osLines[0] : snapshot.OsSummary;
        if (osLines.Length > 1 && !string.IsNullOrWhiteSpace(osLines[1]))
        {
            HeroOsSubValue.Text = osLines[1];
            HeroOsSubValue.Visibility = Visibility.Visible;
        }
        else
        {
            HeroOsSubValue.Text = string.Empty;
            HeroOsSubValue.Visibility = Visibility.Collapsed;
        }
        HeroUptimeValue.Text = FormatUptime(snapshot.Uptime, loc);

        TableRowsPanel.Children.Clear();
        Style? labelStyle = Application.Current.Resources.TryGetValue("MetricLabelStyle", out var ls) ? ls as Style : null;
        Style? valueStyle = Application.Current.Resources.TryGetValue("MetricValueStyle", out var vs) ? vs as Style : null;
        Style? captionStyle = Application.Current.Resources.TryGetValue("CaptionTextStyle", out var cap) ? cap as Style : null;
        Brush dividerBrush = ThemeResources.Brush(this, "CardStrokeColorDefaultBrush", Color.FromArgb(24, 128, 128, 128));
        Brush transparentBg = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        double catColWidth = ThemeResources.MeasureMaxTextWidth(snapshot.Sections.Select(s => loc[s.TitleKey]), labelStyle, minWidth: 72, padding: 8);

        for (int idx = 0; idx < snapshot.Sections.Count; idx++)
        {
            var section = snapshot.Sections[idx];
            bool expanded = _expandedSections.Contains(section.TitleKey);
            bool hasDetails = section.Details.Count > 0;

            var outer = new StackPanel();
            var mainRow = new Grid { ColumnSpacing = 12 };
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(catColWidth) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconKind = Enum.TryParse<VectorIconKind>(section.IconKind, out var parsed) ? parsed : VectorIconKind.Info;
            var icon = new VectorIcon
            {
                Kind = iconKind,
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = ThemeResources.Brush(this, "TextFillColorSecondaryBrush", Color.FromArgb(200, 160, 160, 160)),
            };
            var iconHost = new Grid { Height = 20, VerticalAlignment = VerticalAlignment.Top };
            iconHost.Children.Add(icon);

            var catLabel = new TextBlock
            {
                Text = loc[section.TitleKey],
                Style = labelStyle,
                LineHeight = 20,
                VerticalAlignment = VerticalAlignment.Top,
            };
            OpticalText.SetCenter(catLabel, true);
            Grid.SetColumn(catLabel, 1);

            var summaryText = new TextBlock
            {
                Text = section.Summary,
                Style = valueStyle,
                LineHeight = 20,
                Margin = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                TextAlignment = TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
            };
            OpticalText.SetCenter(summaryText, true);
            Grid.SetColumn(summaryText, 2);

            mainRow.Children.Add(iconHost);
            mainRow.Children.Add(catLabel);
            mainRow.Children.Add(summaryText);

            if (hasDetails)
            {
                var chevron = new TextBlock
                {
                    Text = expanded ? "▴" : "▾",
                    FontSize = 12,
                    Foreground = ThemeResources.Brush(this, "TextFillColorSecondaryBrush", Color.FromArgb(180, 160, 160, 160)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 2, 0),
                };
                Grid.SetColumn(chevron, 3);
                mainRow.Children.Add(chevron);

                string key = section.TitleKey;
                var headerBtn = new Button
                {
                    Content = mainRow,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(12, 10, 12, 10),
                    Background = transparentBg,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerBtn, loc[section.TitleKey]);
                headerBtn.Click += (_, _) =>
                {
                    if (!_expandedSections.Remove(key)) _expandedSections.Add(key);
                    UpdateExpandAllLabel();
                    RenderSnapshot(snapshot);
                };
                outer.Children.Add(headerBtn);
            }
            else
            {
                mainRow.Margin = new Thickness(12, 10, 12, 10);
                outer.Children.Add(mainRow);
            }

            if (expanded && hasDetails)
            {
                // Single shared Grid: Col 0 is a 23px branch gutter (connects vertical bar to
                // group headers), Col 1 auto-sizes to the widest label, Col 2 holds values.
                var groupPrefixes = new HashSet<string>(
                    section.Details.Where(f => !string.IsNullOrWhiteSpace(f.GroupPrefix)).Select(f => f.GroupPrefix!),
                    StringComparer.Ordinal);
                var detailGrid = new Grid { RowSpacing = 5 };
                detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
                detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int r = 0; r < section.Details.Count; r++)
                {
                    detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var field = section.Details[r];
                    bool isGroupHeader = string.IsNullOrWhiteSpace(field.GroupPrefix) && groupPrefixes.Contains(field.LabelKey);
                    double topPad = isGroupHeader && r > 0 ? 6 : 0;

                    if (isGroupHeader)
                    {
                        var branch = new Border
                        {
                            Height = 1.5,
                            Width = 15,
                            Background = dividerBrush,
                            HorizontalAlignment = HorizontalAlignment.Left,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, topPad, 0, 0),
                        };
                        Grid.SetRow(branch, r);
                        Grid.SetColumn(branch, 0);
                        detailGrid.Children.Add(branch);
                    }

                    string label = HardwareInventoryService.FormatFieldLabel(field, loc);
                    var subLbl = new TextBlock
                    {
                        Text = label,
                        Style = captionStyle,
                        TextWrapping = TextWrapping.NoWrap,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, topPad, 16, 0),
                    };
                    var subVal = new TextBlock
                    {
                        Text = field.Value,
                        Style = captionStyle,
                        Foreground = ThemeResources.Brush(this, "TextFillColorPrimaryBrush", Color.FromArgb(255, 255, 255, 255)),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, topPad, 0, 0),
                    };
                    Grid.SetRow(subLbl, r);
                    Grid.SetColumn(subLbl, 1);
                    Grid.SetRow(subVal, r);
                    Grid.SetColumn(subVal, 2);
                    detailGrid.Children.Add(subLbl);
                    detailGrid.Children.Add(subVal);
                }
                outer.Children.Add(new Border
                {
                    BorderBrush = dividerBrush,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(0, 2, 0, 2),
                    Margin = new Thickness(23, 0, 12, 12),
                    Child = detailGrid,
                });
            }

            if (idx > 0)
            {
                TableRowsPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = dividerBrush,
                    Margin = new Thickness(12, 0, 12, 0),
                });
            }

            TableRowsPanel.Children.Add(outer);
        }
    }
}
