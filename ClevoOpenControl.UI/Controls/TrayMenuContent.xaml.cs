// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Symbol = Wpf.Ui.Controls.SymbolRegular;

namespace ClevoOpenControl.Controls;

/// <summary>Presentation only. A mode read must never look like a user request.</summary>
public partial class TrayMenuContent : UserControl
{
    private sealed record Row(string Text, Symbol Icon, PowerMode? Mode = null, bool Selected = false);

    public event EventHandler<PowerMode>? PowerModeRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    public TrayMenuContent() => InitializeComponent();

    public void Populate(ILocalizationService loc, string model, string version, IEnumerable<PowerMode> modes)
    {
        HeaderTitle.Text = loc["App.Name"];
        HeaderVersion.Text = version;
        HeaderModel.Text = string.IsNullOrWhiteSpace(model) ? loc["Common.Dash"] : model;
        HeaderModel.ToolTip = HeaderModel.Text;
        ShowRow.Content = new Row(loc["Tray.Show"], Symbol.Window20);
        ExitRow.Content = new Row(loc["Tray.Exit"], Symbol.ArrowExit20);

        AutomationProperties.SetName(ModePanel, loc["Tray.SwitchMode"]);
        ModePanel.Children.Clear();
        foreach (var mode in modes.Distinct())
        {
            Symbol? icon = mode switch
            {
                PowerMode.Quiet => Symbol.WeatherMoon20,
                PowerMode.Performance => Symbol.Gauge20,
                PowerMode.Entertainment => Symbol.Games20,
                PowerMode.PowerSaving => Symbol.LeafOne20,
                _ => null,
            };
            if (icon is null) continue;
            var button = new Button
            {
                Style = (Style)FindResource("TrayAction"),
                Content = new Row(loc[$"Mode.{mode}"], icon.Value, mode),
            };
            button.Click += Mode_Click;
            ModePanel.Children.Add(button);
        }
        ModeGroup.Visibility = ModePanel.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetCurrentMode(PowerMode? current, ILocalizationService loc)
    {
        foreach (Button button in ModePanel.Children)
        {
            var row = (Row)button.Content;
            bool selected = row.Mode == current;
            if (row.Selected == selected) continue;
            button.Content = row with { Selected = selected };
            AutomationProperties.SetItemStatus(button, selected ? loc["Tray.CurrentMode"] : string.Empty);
        }
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: Row { Mode: PowerMode mode } })
            PowerModeRequested?.Invoke(this, mode);
    }

    private void ShowRow_Click(object sender, RoutedEventArgs e) => ShowRequested?.Invoke(this, EventArgs.Empty);
    private void ExitRow_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);

    public Button? NavigationTarget(Key key, IInputElement? focused)
    {
        if (key is not (Key.Up or Key.Down or Key.Home or Key.End)) return null;
        var actions = ModePanel.Children.Cast<Button>().Append(ShowRow).Append(ExitRow).ToList();
        int index = focused is Button button ? actions.IndexOf(button) : -1;
        return key switch
        {
            Key.Home => actions[0],
            Key.End => actions[^1],
            Key.Up => index <= 0 ? actions[^1] : actions[index - 1],
            _ => actions[(index + 1) % actions.Count],
        };
    }
}
