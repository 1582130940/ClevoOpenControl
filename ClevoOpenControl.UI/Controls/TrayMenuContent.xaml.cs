// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.System;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>Presentation only. A mode read must never look like a user request.</summary>
public partial class TrayMenuContent : UserControl
{
    private sealed record Row(string Text, VectorIconKind Icon, PowerMode? Mode = null, bool Selected = false);

    private ILocalizationService? _lastLoc;
    private PowerMode? _lastMode;
    private bool _hasModeState;

    public event EventHandler<PowerMode>? PowerModeRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    public TrayMenuContent()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ThemeApplied -= OnThemeApplied;
        ThemeService.ThemeApplied += OnThemeApplied;
        RefreshThemeColors();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ThemeService.ThemeApplied -= OnThemeApplied;

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(RefreshThemeColors);

    public void Populate(ILocalizationService loc, string model, string version, IEnumerable<PowerMode> modes)
    {
        _lastLoc = loc;
        _lastMode = null;
        _hasModeState = false;
        HeaderTitle.Text = loc["App.Name"];
        HeaderVersion.Text = version;
        HeaderModel.Text = string.IsNullOrWhiteSpace(model) ? loc["Common.Dash"] : model;
        ToolTipService.SetToolTip(HeaderModel, HeaderModel.Text);
        ShowRow.Content = BuildRowContent(new Row(loc["Tray.Show"], VectorIconKind.TrayShow));
        ExitRow.Content = BuildRowContent(new Row(loc["Tray.Exit"], VectorIconKind.TrayExit));
        AutomationProperties.SetName(ShowRow, loc["Tray.Show"]);
        AutomationProperties.SetName(ExitRow, loc["Tray.Exit"]);

        AutomationProperties.SetName(ModePanel, loc["Tray.SwitchMode"]);
        ModePanel.Children.Clear();
        foreach (var mode in modes.Distinct())
        {
            VectorIconKind? icon = mode switch
            {
                PowerMode.Quiet => VectorIconKind.ModeQuiet,
                PowerMode.Performance => VectorIconKind.ModePerformance,
                PowerMode.Entertainment => VectorIconKind.ModeEntertainment,
                PowerMode.PowerSaving => VectorIconKind.ModePowerSaving,
                _ => null,
            };
            if (icon is null) continue;
            var button = new AppButton
            {
                Style = Resources.TryGetValue("TrayAction", out var style) ? style as Style : null,
                Content = BuildRowContent(new Row(loc[$"Mode.{mode}"], icon.Value, mode)),
                Tag = mode,
            };
            ToolTipService.SetToolTip(button, loc[$"Mode.{mode}"]);
            AutomationProperties.SetName(button, loc[$"Mode.{mode}"]);
            button.Click += Mode_Click;
            ModePanel.Children.Add(button);
        }
        ModeGroup.Visibility = ModePanel.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetCurrentMode(PowerMode? current, ILocalizationService loc)
    {
        _lastLoc = loc;
        _lastMode = current;
        _hasModeState = true;
        ApplyCurrentMode(current, loc);
    }

    private void ApplyCurrentMode(PowerMode? current, ILocalizationService loc)
    {
        foreach (var child in ModePanel.Children)
        {
            if (child is not AppButton button || button.Content is not Grid grid) continue;
            PowerMode? mode = button.Tag as PowerMode?;
            bool selected = mode == current;
            ApplyRowColors(grid, selected);
            AutomationProperties.SetItemStatus(button, selected ? loc["Tray.CurrentMode"] : string.Empty);
        }
    }

    private void RefreshThemeColors()
    {
        if (_hasModeState && _lastLoc is not null)
        {
            ApplyCurrentMode(_lastMode, _lastLoc);
        }
        else
        {
            foreach (var child in ModePanel.Children)
            {
                if (child is AppButton button && button.Content is Grid grid)
                    ApplyRowColors(grid, false);
            }
        }
        if (ShowRow.Content is Grid showGrid) ApplyRowColors(showGrid, false);
        if (ExitRow.Content is Grid exitGrid) ApplyRowColors(exitGrid, false);
    }

    private void ApplyRowColors(Grid grid, bool selected)
    {
        var glyph = grid.Children.OfType<VectorIcon>().FirstOrDefault(icon => Grid.GetColumn(icon) == 0);
        var text = grid.Children.OfType<TextBlock>().FirstOrDefault();
        var tick = grid.Children.OfType<VectorIcon>().FirstOrDefault(icon => Grid.GetColumn(icon) == 2);
        var accent = ThemeResources.Brush(this, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 0x60, 0xCD, 0xFF));
        var primary = ThemeResources.PrimaryText(this);
        if (glyph is not null) glyph.Foreground = selected ? accent : primary;
        if (text is not null) text.Foreground = primary;
        if (tick is not null)
        {
            tick.Foreground = accent;
            tick.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private UIElement BuildRowContent(Row row)
    {
        var grid = new Grid { DataContext = row };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18, GridUnitType.Pixel) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18, GridUnitType.Pixel) });

        var glyph = new VectorIcon
        {
            Kind = row.Icon,
            Width = 17,
            Height = 17,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = IconLayout.InlineIconMargin(right: 0),
        };
        var text = new TextBlock
        {
            Text = row.Text,
            Margin = new Thickness(10, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(text, 1);
        var tick = new VectorIcon
        {
            Kind = VectorIconKind.Check,
            Width = 15,
            Height = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = IconLayout.InlineIconMargin(right: 0),
        };
        Grid.SetColumn(tick, 2);
        grid.Children.Add(glyph);
        grid.Children.Add(text);
        grid.Children.Add(tick);
        ApplyRowColors(grid, row.Selected);
        return grid;
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is AppButton button)
        {
            PowerMode? mode = button.Tag as PowerMode?;
            if (mode is null && button.Content is Grid grid && grid.DataContext is Row row) mode = row.Mode;
            if (mode is PowerMode selected) PowerModeRequested?.Invoke(this, selected);
        }
    }

    private void ShowRow_Click(object sender, RoutedEventArgs e) => ShowRequested?.Invoke(this, EventArgs.Empty);
    private void ExitRow_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);

    public AppButton? NavigationTarget(VirtualKey key, object? focused)
    {
        if (key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)) return null;
        var actions = ModePanel.Children.OfType<AppButton>().Append(ShowRow).Append(ExitRow).ToList();
        int index = focused is AppButton button ? actions.IndexOf(button) : -1;
        return key switch
        {
            VirtualKey.Home => actions[0],
            VirtualKey.End => actions[^1],
            VirtualKey.Up => index <= 0 ? actions[^1] : actions[index - 1],
            _ => actions[(index + 1) % actions.Count],
        };
    }
}
