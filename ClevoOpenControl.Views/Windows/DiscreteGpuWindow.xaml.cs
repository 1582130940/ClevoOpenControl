// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

public sealed class GpuProcessItem : ObservableObject
{
    private bool _isSelected;
    public DiscreteGpuProcessInfo Process { get; init; } = new();
    public string Name => Process.Name;
    public string Path => Process.Path;
    public string PidText { get; init; } = string.Empty;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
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
    private readonly List<GpuProcessItem> _processItems = new();

    public DiscreteGpuWindow()
    {
        InitializeComponent();
        ApplyLanguage();
        Loaded += async (_, _) =>
        {
            double maxHeight = SystemParameters.WorkArea.Height - 40;
            if (maxHeight > 320) MaxHeight = maxHeight;
            await RefreshInternalAsync();
        };
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["Gpu.Manage.Title"];
        SubtitleText.Text = loc["Gpu.Manage.Subtitle"];
        AdapterLabel.Text = loc["Gpu.Manage.Adapter"];
        StatusTitle.Text = loc["Gpu.Manage.StatusTitle"];
        ProcessTitle.Text = loc["Gpu.Manage.ProcessTitle"];
        RefreshButton.Content = loc["Gpu.Manage.Refresh"];
        CloseSelectedButton.Content = string.Format(loc["Gpu.Manage.CloseSelected"], 0);
        CloseAppsButton.Content = loc["Gpu.Manage.CloseAllApps"];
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
        bool showBlock = active && reason != DiscreteGpuBlockReason.None;
        BlockReasonText.Visibility = showBlock ? Visibility.Visible : Visibility.Collapsed;
        BlockReasonText.Text = showBlock
            ? string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(reason))
            : string.Empty;
        RestartHintText.Visibility = activity.IsDiscrete && !showBlock ? Visibility.Visible : Visibility.Collapsed;

        ProcessTitle.Text = activity.Processes.Count > 0
            ? $"{loc["Gpu.Manage.ProcessTitle"]} ({activity.Processes.Count})"
            : loc["Gpu.Manage.ProcessTitle"];
        _processItems.Clear();
        foreach (var process in activity.Processes)
        {
            var item = new GpuProcessItem
            {
                Process = process,
                PidText = string.Format(loc["Gpu.Manage.Pid"], process.Pid),
            };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(GpuProcessItem.IsSelected)) UpdateButtons();
            };
            _processItems.Add(item);
        }
        ProcessList.ItemsSource = null;
        ProcessList.ItemsSource = _processItems;
        bool hasProcesses = activity.Processes.Count > 0;
        NoProcessesText.Visibility = hasProcesses ? Visibility.Collapsed : Visibility.Visible;
        ProcessScroll.Visibility = hasProcesses ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtons()
    {
        var loc = AppServices.Loc;
        var activity = _selected?.Activity;
        bool hasProcesses = activity is { Processes.Count: > 0 } && !activity.IsPoweredOff;
        int selectedCount = hasProcesses ? _processItems.Count(i => i.IsSelected) : 0;
        CloseSelectedButton.Content = string.Format(loc["Gpu.Manage.CloseSelected"], selectedCount);
        CloseSelectedButton.IsEnabled = !_busy && selectedCount > 0;
        CloseSelectedButton.ToolTip = selectedCount > 0 ? null : loc["Gpu.Manage.CloseSelectedTip"];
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

    private void ProcessRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<CheckBox>(source) is not null) return;
        if (sender is FrameworkElement { DataContext: GpuProcessItem item })
        {
            item.IsSelected = !item.IsSelected;
            e.Handled = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !_busy && _processItems.Count > 0)
        {
            foreach (var item in _processItems) item.IsSelected = true;
            e.Handled = true;
        }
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

    private async void CloseSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is not { Processes.Count: > 0 } activity || activity.IsPoweredOff) return;
        var loc = AppServices.Loc;
        var selected = _processItems.Where(i => i.IsSelected).Select(i => i.Process).ToList();
        if (selected.Count == 0) return;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmCloseSelected.Title"],
                string.Format(loc["Gpu.ConfirmCloseSelected.Message"], selected.Count)))
            return;
        await CloseProcessesCoreAsync(selected);
    }

    private async void CloseAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is not { Processes.Count: > 0 } activity || activity.IsPoweredOff) return;
        var loc = AppServices.Loc;
        var processes = activity.Processes;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmClose.Title"],
                string.Format(loc["Gpu.ConfirmClose.Message"], processes.Count)))
            return;
        await CloseProcessesCoreAsync(processes);
    }

    private async Task CloseProcessesCoreAsync(IReadOnlyList<DiscreteGpuProcessInfo> processes)
    {
        var loc = AppServices.Loc;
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
