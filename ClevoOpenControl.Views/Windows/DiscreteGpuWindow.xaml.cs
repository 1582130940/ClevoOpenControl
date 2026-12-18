// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public sealed class GpuAdapterOption
{
    public GpuAdapterActivity Activity { get; set; } = new();
    public override string ToString() => Activity.Name;
}

public sealed class GpuAppGroupItem : ObservableObject
{
    private bool _isSelected;
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string DetailText { get; init; } = string.Empty;
    public string UsageText { get; init; } = string.Empty;
    public string PidText { get; init; } = string.Empty;
    public string PidToolTip { get; init; } = string.Empty;
    public string CloseLabel { get; init; } = string.Empty;
    public string CloseToolTip { get; init; } = string.Empty;
    public double SortUsage { get; init; }
    public IReadOnlyList<DiscreteGpuProcessInfo> Processes { get; init; } = [];
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// GPU activity and management dialog: shows every present display adapter's power state,
/// display attachment and user apps grouped by application, with per-app GPU usage. Closing
/// apps works for any adapter; restarting the discrete PnP device is limited to a discrete GPU
/// in Hybrid or Dynamic mode with no display attached.
/// </summary>
public partial class DiscreteGpuWindow : FluentWindow
{
    private GpuAdapterOption? _selected;
    private DiscreteGpuBlockReason _blockReason = DiscreteGpuBlockReason.None;
    private bool _busy;
    private bool _closing;
    private bool _updatingSelection;
    private bool _reloadSelectedProcessesPending;
    private string _selectedDeviceId = string.Empty;
    private readonly List<GpuAppGroupItem> _groupItems = new();
    private readonly HashSet<string> _selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _autoRefreshTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public DiscreteGpuWindow()
    {
        InitializeComponent();
        ApplyLanguage();
        StateText.Text = AppServices.Loc["Common.Checking"];
        _autoRefreshTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshToggle.IsChecked == true && !_busy && !_closing)
                await RefreshInternalAsync(silent: true);
        };
        Loaded += async (_, _) =>
        {
            double maxHeight = SystemParameters.WorkArea.Height - 40;
            if (maxHeight > 320) MaxHeight = maxHeight;
            _autoRefreshTimer.Start();
            // Render adapter power/display state immediately, then fill in the selected
            // adapter's process list (the slow GPU Engine / nvidia-smi portion) asynchronously.
            await RefreshInternalAsync(includeProcesses: false);
            if (!_closing) await LoadSelectedProcessesAsync();
        };
        Closed += (_, _) => _autoRefreshTimer.Stop();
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
        AutoRefreshLabel.Text = loc["Gpu.Manage.AutoRefresh"];
        AutoRefreshToggle.ToolTip = loc["Gpu.Manage.AutoRefreshTip"];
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
        _autoRefreshTimer.Stop();
        base.OnClosing(e);
    }

    private async Task RefreshInternalAsync(bool silent = false, bool includeProcesses = true)
    {
        if (_busy || _closing) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var service = AppServices.Hardware.DiscreteGpu;
            // Power/display state is cheap; process enumeration is done only for the selected
            // adapter so opening the dialog does not scan every GPU and spawn nvidia-smi twice.
            var activities = await service.GetAdapterActivitiesAsync(includeProcesses: false);
            if (_closing) return;
            string priorId = _selected?.Activity.DeviceInstanceId ?? _selectedDeviceId;
            var options = activities
                .Select(a => new GpuAdapterOption { Activity = a })
                .ToList();
            GpuAdapterOption? selected;
            _updatingSelection = true;
            try
            {
                AdapterCombo.ItemsSource = options;
                selected = options.FirstOrDefault(o =>
                               string.Equals(o.Activity.DeviceInstanceId, priorId, StringComparison.OrdinalIgnoreCase))
                           ?? options.FirstOrDefault();
                AdapterCombo.SelectedItem = selected;
                string newId = selected?.Activity.DeviceInstanceId ?? string.Empty;
                if (!string.Equals(priorId, newId, StringComparison.OrdinalIgnoreCase))
                    _selectedKeys.Clear();
                _selected = selected;
                _selectedDeviceId = newId;
                AdapterRow.Visibility = options.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _updatingSelection = false;
            }
            if (includeProcesses && selected is not null)
            {
                var full = await service.GetAdapterActivityAsync(selected.Activity.DeviceInstanceId, includeProcesses: true);
                if (_closing) return;
                if (full is not null) selected.Activity = full;
            }
            RenderSelected(service);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU activity refresh failed", ex);
            if (!silent)
                ShowResult(Wpf.Ui.Controls.InfoBarSeverity.Warning, AppServices.Loc["Common.Failed"], ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            if (_reloadSelectedProcessesPending && !_closing)
            {
                _reloadSelectedProcessesPending = false;
                _ = LoadSelectedProcessesAsync();
            }
        }
    }

    private async Task LoadSelectedProcessesAsync()
    {
        if (_busy || _closing || _selected is null) return;
        var option = _selected;
        string deviceId = option.Activity.DeviceInstanceId;
        _busy = true;
        UpdateButtons();
        try
        {
            if (option.Activity.PowerState == GpuPowerState.Active)
            {
                ProcessTitle.Text = AppServices.Loc["Common.Checking"];
                NoProcessesText.Visibility = Visibility.Collapsed;
                ProcessScroll.Visibility = Visibility.Collapsed;
            }
            var full = await AppServices.Hardware.DiscreteGpu.GetAdapterActivityAsync(deviceId, includeProcesses: true);
            if (_closing || _selected is null || !ReferenceEquals(_selected, option)) return;
            if (full is not null)
            {
                option.Activity = full;
                RenderSelected(AppServices.Hardware.DiscreteGpu);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU process refresh failed", ex);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            if (_reloadSelectedProcessesPending && !_closing)
            {
                _reloadSelectedProcessesPending = false;
                _ = LoadSelectedProcessesAsync();
            }
        }
    }

    private void AdapterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection || AdapterCombo.SelectedItem is not GpuAdapterOption option) return;
        _selected = option;
        _selectedDeviceId = option.Activity.DeviceInstanceId;
        _selectedKeys.Clear();
        ResultBar.IsOpen = false;
        RenderSelected(AppServices.Hardware.DiscreteGpu);
        UpdateButtons();
        if (_busy) _reloadSelectedProcessesPending = true;
        else _ = LoadSelectedProcessesAsync();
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
            ? $"{state} · {string.Format(loc["Gpu.Activity.Apps"], activity.AppCount)}"
            : state;
        StateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotBrush);

        bool active = activity.PowerState == GpuPowerState.Active;
        bool showBlock = active && reason != DiscreteGpuBlockReason.None;
        BlockReasonText.Visibility = showBlock ? Visibility.Visible : Visibility.Collapsed;
        BlockReasonText.Text = showBlock
            ? string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(reason))
            : string.Empty;
        RestartHintText.Visibility = activity.IsDiscrete && !showBlock ? Visibility.Visible : Visibility.Collapsed;

        _groupItems.Clear();
        var groups = activity.Processes
            .GroupBy(p => string.IsNullOrWhiteSpace(p.Path) ? p.Name : p.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => CreateGroup(g, loc))
            .OrderByDescending(g => g.SortUsage)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var group in groups)
        {
            group.IsSelected = _selectedKeys.Contains(group.Key);
            group.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(GpuAppGroupItem.IsSelected)) return;
                if (group.IsSelected) _selectedKeys.Add(group.Key);
                else _selectedKeys.Remove(group.Key);
                UpdateButtons();
            };
            _groupItems.Add(group);
        }
        ProcessTitle.Text = groups.Count > 0
            ? $"{loc["Gpu.Manage.ProcessTitle"]} ({groups.Count})"
            : loc["Gpu.Manage.ProcessTitle"];
        ProcessList.ItemsSource = null;
        ProcessList.ItemsSource = _groupItems;
        bool hasProcesses = groups.Count > 0;
        NoProcessesText.Visibility = hasProcesses ? Visibility.Collapsed : Visibility.Visible;
        ProcessScroll.Visibility = hasProcesses ? Visibility.Visible : Visibility.Collapsed;
    }

    private static GpuAppGroupItem CreateGroup(IGrouping<string, DiscreteGpuProcessInfo> group, LocalizationService loc)
    {
        var processes = group.ToList();
        var first = processes[0];
        string display = string.IsNullOrWhiteSpace(first.DisplayName) ? first.Name : first.DisplayName;
        string detail = string.Equals(display, first.Name, StringComparison.OrdinalIgnoreCase)
            ? first.Path
            : $"{first.Name} · {first.Path}";
        double? usage = processes.Any(p => p.GpuUsagePercent.HasValue)
            ? processes.Sum(p => p.GpuUsagePercent ?? 0)
            : null;
        string pids = string.Join(", ", processes.Select(p => p.Pid));
        string pidText = processes.Count == 1
            ? string.Format(loc["Gpu.Manage.Pid"], first.Pid)
            : string.Format(loc["Gpu.Manage.ProcessCount"], processes.Count);
        return new GpuAppGroupItem
        {
            Key = group.Key,
            DisplayName = display,
            DetailText = detail,
            UsageText = usage.HasValue ? $"{usage.Value:0.#}%" : loc["Common.Dash"],
            SortUsage = usage ?? -1,
            PidText = pidText,
            PidToolTip = string.Format(loc["Gpu.Manage.Pid"], pids),
            CloseLabel = loc["Gpu.Manage.EndApp"],
            CloseToolTip = string.Format(loc["Gpu.Manage.EndAppTip"], display),
            Processes = processes,
        };
    }

    private void UpdateButtons()
    {
        var loc = AppServices.Loc;
        var activity = _selected?.Activity;
        bool hasProcesses = activity is { Processes.Count: > 0 } && !activity.IsPoweredOff;
        int selectedCount = hasProcesses
            ? _groupItems.Where(i => i.IsSelected).Sum(i => i.Processes.Count)
            : 0;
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
        if (e.OriginalSource is DependencyObject source &&
            FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) is not null) return;
        if (sender is FrameworkElement { DataContext: GpuAppGroupItem item })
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
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !_busy && _groupItems.Count > 0)
        {
            foreach (var item in _groupItems) item.IsSelected = true;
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

    private void AutoRefreshToggle_Click(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshToggle.IsChecked == true && !_closing) _autoRefreshTimer.Start();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = false;
        await RefreshInternalAsync();
    }

    private async void CloseGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _closing || sender is not FrameworkElement { DataContext: GpuAppGroupItem group }) return;
        if (_selected?.Activity is not { } activity || activity.IsPoweredOff || group.Processes.Count == 0) return;
        var loc = AppServices.Loc;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmCloseApp.Title"],
                string.Format(loc["Gpu.ConfirmCloseApp.Message"], group.DisplayName)))
            return;
        await CloseProcessesCoreAsync(group.Processes);
    }

    private async void CloseSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is not { Processes.Count: > 0 } activity || activity.IsPoweredOff) return;
        var loc = AppServices.Loc;
        var selected = _groupItems.Where(i => i.IsSelected).SelectMany(i => i.Processes).ToList();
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
            _selectedKeys.Clear();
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
