// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public sealed class GpuAdapterOption
{
    public GpuAdapterActivity Activity { get; init; } = new();
    public override string ToString() => Activity.Name;
}

/// <summary>
/// GPU activity and management dialog: shows every present display adapter's power state,
/// display attachment and user apps; closes apps on the selected GPU and restarts the discrete
/// PnP device when it is safe to power it down.
/// </summary>
public partial class DiscreteGpuWindow : FluentWindow
{
    private GpuAdapterOption? _selected;
    private DiscreteGpuBlockReason _blockReason = DiscreteGpuBlockReason.None;
    private bool _busy;
    private bool _closing;
    private bool _updatingSelection;
    private string _selectedDeviceId = string.Empty;

    public DiscreteGpuWindow()
    {
        InitializeComponent();
        ApplyLanguage();
        Loaded += async (_, _) => await RefreshInternalAsync();
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["Gpu.Manage.Title"];
        HeadingText.Text = loc["Gpu.Manage.Title"];
        SubtitleText.Text = loc["Gpu.Manage.Subtitle"];
        AdapterLabel.Text = loc["Gpu.Manage.Adapter"];
        StatusTitle.Text = loc["Gpu.Manage.StatusTitle"];
        ProcessTitle.Text = loc["Gpu.Manage.ProcessTitle"];
        RefreshButton.Content = loc["Gpu.Manage.Refresh"];
        CloseAppsButton.Content = loc["Gpu.Manage.CloseApps"];
        RestartGpuButton.Content = loc["Gpu.Manage.RestartGpu"];
        CloseButton.Content = loc["Common.OK"];
        RestartHintText.Text = loc["Gpu.Manage.RestartHint"];
        NoProcessesText.Text = loc["Gpu.Manage.NoProcesses"];
    }

    public void ShowDialogForOwner(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        ShowDialog();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            return;
        }
        _closing = true;
        base.OnClosing(e);
    }

    private async Task RefreshInternalAsync()
    {
        if (_busy || _closing) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var service = AppServices.Hardware.DiscreteGpu;
            var activities = await service.GetAdapterActivitiesAsync();
            if (_closing) return;
            string priorId = _selected?.Activity.DeviceInstanceId ?? _selectedDeviceId;
            var options = activities
                .Select(a => new GpuAdapterOption { Activity = a })
                .ToList();
            _updatingSelection = true;
            try
            {
                AdapterCombo.ItemsSource = options;
                var selected = options.FirstOrDefault(o =>
                                   string.Equals(o.Activity.DeviceInstanceId, priorId, StringComparison.OrdinalIgnoreCase))
                               ?? options.FirstOrDefault();
                AdapterCombo.SelectedItem = selected;
                _selected = selected;
                _selectedDeviceId = selected?.Activity.DeviceInstanceId ?? string.Empty;
                AdapterRow.Visibility = options.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _updatingSelection = false;
            }
            RenderSelected(service);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU activity refresh failed", ex);
            ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning, AppServices.Loc["Common.Failed"], ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }
    }

    private void AdapterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection || AdapterCombo.SelectedItem is not GpuAdapterOption option) return;
        _selected = option;
        _selectedDeviceId = option.Activity.DeviceInstanceId;
        ResultBar.IsOpen = false;
        RenderSelected(AppServices.Hardware.DiscreteGpu);
        UpdateButtons();
    }

    private void RenderSelected(DiscreteGpuService service)
    {
        var activity = _selected?.Activity ?? new GpuAdapterActivity();
        _blockReason = service.GetRestartBlockReason(activity);
        Render(activity, _blockReason);
    }

    private void Render(GpuAdapterActivity activity, DiscreteGpuBlockReason reason)
    {
        var loc = AppServices.Loc;
        AdapterNameText.Text = activity.Name;
        AdapterNameText.ToolTip = string.IsNullOrWhiteSpace(activity.Name) ? null : activity.Name;
        bool showAdapterName = AdapterRow.Visibility != Visibility.Visible && !string.IsNullOrWhiteSpace(activity.Name);
        AdapterNameText.Visibility = showAdapterName ? Visibility.Visible : Visibility.Collapsed;

        (string state, string dotBrush) = activity.PowerState switch
        {
            GpuPowerState.D3Sleep => (loc["Gpu.Activity.PoweredOff"], "SystemFillColorSuccessBrush"),
            GpuPowerState.Disabled => (loc["Gpu.Activity.Disabled"], "SystemFillColorSuccessBrush"),
            GpuPowerState.Unknown => (loc["Gpu.Activity.Unknown"], "TextFillColorTertiaryBrush"),
            _ when activity.DisplayConnected => (loc["Gpu.Activity.DisplayAttached"], "SystemFillColorCautionBrush"),
            _ when activity.Processes.Count > 0 => (loc["Gpu.Activity.Active"], "SystemFillColorCautionBrush"),
            _ => (loc["Gpu.Activity.Idle"], "AccentFillColorDefaultBrush"),
        };
        StateText.Text = activity.PowerState == GpuPowerState.Active && activity.Processes.Count > 0
            ? $"{state} · {string.Format(loc["Gpu.Activity.Apps"], activity.Processes.Count)}"
            : state;
        StateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotBrush);

        bool active = activity.PowerState == GpuPowerState.Active;
        DisplayText.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        DisplayText.Text = !activity.DisplayStateKnown
            ? loc["Gpu.Manage.DisplayUnknown"]
            : activity.DisplayConnected
                ? loc["Gpu.Manage.DisplayConnected"]
                : loc["Gpu.Manage.DisplayDisconnected"];

        bool showBlock = active && reason != DiscreteGpuBlockReason.None;
        BlockReasonText.Visibility = showBlock ? Visibility.Visible : Visibility.Collapsed;
        BlockReasonText.Text = showBlock
            ? string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(reason))
            : string.Empty;
        RestartHintText.Visibility = activity.IsDiscrete ? Visibility.Visible : Visibility.Collapsed;

        ProcessTitle.Text = activity.Processes.Count > 0
            ? $"{loc["Gpu.Manage.ProcessTitle"]} ({activity.Processes.Count})"
            : loc["Gpu.Manage.ProcessTitle"];
        ProcessPanel.Children.Clear();
        foreach (var process in activity.Processes)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textPanel = new StackPanel();
            var name = new TextBlock
            {
                Text = process.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var path = new TextBlock
            {
                Text = process.Path,
                Style = (Style)FindResource("CaptionTextStyle"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
                ToolTip = process.Path,
            };
            textPanel.Children.Add(name);
            textPanel.Children.Add(path);
            row.Children.Add(textPanel);

            var pid = new TextBlock
            {
                Text = string.Format(loc["Gpu.Manage.Pid"], process.Pid),
                Style = (Style)FindResource("MetricLabelStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            Grid.SetColumn(pid, 1);
            row.Children.Add(pid);
            ProcessPanel.Children.Add(row);
        }
        bool hasProcesses = activity.Processes.Count > 0;
        NoProcessesText.Visibility = hasProcesses ? Visibility.Collapsed : Visibility.Visible;
        ProcessScroll.Visibility = hasProcesses ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtons()
    {
        var loc = AppServices.Loc;
        var activity = _selected?.Activity;
        bool hasProcesses = activity is { Processes.Count: > 0 } && !activity.IsPoweredOff;
        CloseAppsButton.IsEnabled = !_busy && hasProcesses;
        RestartGpuButton.IsEnabled = !_busy && activity is not null && _blockReason == DiscreteGpuBlockReason.None;
        RefreshButton.IsEnabled = !_busy;
        CloseButton.IsEnabled = !_busy;
        CloseAppsButton.ToolTip = hasProcesses ? null : loc["Gpu.Manage.NoProcesses"];
        RestartGpuButton.ToolTip = _blockReason == DiscreteGpuBlockReason.None
            ? null
            : string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(_blockReason));
    }

    private static string BlockReasonTextValue(DiscreteGpuBlockReason reason)
    {
        var loc = AppServices.Loc;
        return reason switch
        {
            DiscreteGpuBlockReason.Unsupported => loc["Gpu.Block.Unsupported"],
            DiscreteGpuBlockReason.IntegratedGpu => loc["Gpu.Block.IntegratedGpu"],
            DiscreteGpuBlockReason.OsNotSupported => loc["Gpu.Block.OsNotSupported"],
            DiscreteGpuBlockReason.NoIntegratedGpu => loc["Gpu.Block.NoIntegratedGpu"],
            DiscreteGpuBlockReason.ModeNotHybrid => loc["Gpu.Block.ModeNotHybrid"],
            DiscreteGpuBlockReason.DisplayConnected => loc["Gpu.Block.DisplayConnected"],
            DiscreteGpuBlockReason.DisplayUnknown => loc["Gpu.Block.DisplayUnknown"],
            DiscreteGpuBlockReason.PoweredOff => loc["Gpu.Block.PoweredOff"],
            DiscreteGpuBlockReason.Cooldown => loc["Gpu.Block.Cooldown"],
            DiscreteGpuBlockReason.NotAdministrator => loc["Gpu.Block.NotAdministrator"],
            DiscreteGpuBlockReason.DeviceUnavailable => loc["Gpu.Block.DeviceUnavailable"],
            _ => string.Empty,
        };
    }

    private void ShowResult(Wpf.Ui.Controls.InfoBarSeverity severity, string title, string message)
    {
        ResultBar.Severity = severity;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = false;
        await RefreshInternalAsync();
    }

    private async void CloseAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is not { Processes.Count: > 0 } activity || activity.IsPoweredOff) return;
        var loc = AppServices.Loc;
        var processes = activity.Processes;
        int count = processes.Count;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmClose.Title"],
                string.Format(loc["Gpu.ConfirmClose.Message"], count)))
            return;

        _busy = true;
        UpdateButtons();
        ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Informational, loc["Gpu.Manage.Closing"], string.Empty);
        try
        {
            var result = await AppServices.Hardware.DiscreteGpu.CloseProcessesAsync(processes);
            string title = result.Success
                ? loc["Gpu.Result.Closed"]
                : loc["Gpu.Result.ClosePartial"];
            ShowResult(result.Success
                    ? Wpf.Ui.Controls.InfoBarSeverity.Success
                    : Wpf.Ui.Controls.InfoBarSeverity.Warning,
                string.Format(title, result.ClosedCount, result.RequestedCount),
                string.Empty);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Close GPU apps failed", ex);
            ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning, loc["Common.Failed"], ex.Message);
        }
        finally
        {
            _busy = false;
            await RefreshInternalAsync();
        }
    }

    private async void RestartGpuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is null || _blockReason != DiscreteGpuBlockReason.None) return;
        var loc = AppServices.Loc;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmRestart.Title"], loc["Gpu.ConfirmRestart.Message"]))
            return;

        _busy = true;
        UpdateButtons();
        ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Informational, loc["Gpu.Manage.Restarting"], string.Empty);
        try
        {
            var result = await AppServices.Hardware.DiscreteGpu.RestartDeviceAsync();
            if (result.Success)
            {
                ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Success, loc["Gpu.Result.Restarted"], string.Empty);
            }
            else if (result.BlockReason != DiscreteGpuBlockReason.None)
            {
                ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning,
                    string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(result.BlockReason)), string.Empty);
            }
            else
            {
                ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning, loc["Gpu.Result.RestartFailed"], string.Empty);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Discrete GPU restart UI failed", ex);
            ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning, loc["Gpu.Result.RestartFailed"], ex.Message);
        }
        finally
        {
            _busy = false;
            await RefreshInternalAsync();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
