// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using Microsoft.UI;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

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
    public double PidColumnWidth { get; set; } = double.NaN;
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

/// <summary>Process row surface that mirrors selection and hover without template triggers.</summary>
public sealed class GpuProcessRow : Grid
{
    private GpuAppGroupItem? _item;
    private bool _pointerOver;

    public GpuProcessRow()
    {
        Background = new SolidColorBrush(Colors.Transparent);
        BorderBrush = new SolidColorBrush(Colors.Transparent);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(4);
        Padding = new Thickness(6, 5, 6, 5);
        Margin = new Thickness(0, 0, 0, 4);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        PointerEntered += (_, _) => { _pointerOver = true; UpdateVisual(); };
        PointerExited += (_, _) => { _pointerOver = false; UpdateVisual(); };
        DataContextChanged += (_, e) => Attach(e.NewValue as GpuAppGroupItem);
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            Attach(DataContext as GpuAppGroupItem);
            UpdateVisual();
        };
        Unloaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            Attach(null);
            _pointerOver = false;
        };
        ActualThemeChanged += (_, _) => UpdateVisual();
    }

    private void Attach(GpuAppGroupItem? item)
    {
        if (ReferenceEquals(_item, item)) { UpdateVisual(); return; }
        if (_item is not null) _item.PropertyChanged -= OnItemPropertyChanged;
        _item = item;
        if (_item is not null) _item.PropertyChanged += OnItemPropertyChanged;
        UpdateVisual();
    }

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (UiThread.HasAccess) UpdateVisual();
        else UiThread.Post(UpdateVisual);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GpuAppGroupItem.IsSelected)) UpdateVisual();
    }

    private void UpdateVisual()
    {
        if (_item?.IsSelected == true)
        {
            Background = ThemeResources.Brush(this, "ControlFillColorTertiaryBrush", Color.FromArgb(102, 128, 128, 128));
            BorderBrush = ThemeResources.Brush(this, "AccentFillColorDefaultBrush", Color.FromArgb(255, 0x00, 0x78, 0xD4));
        }
        else if (_pointerOver)
        {
            Background = ThemeResources.Brush(this, "ControlFillColorSecondaryBrush", Color.FromArgb(51, 128, 128, 128));
            BorderBrush = new SolidColorBrush(Colors.Transparent);
        }
        else
        {
            Background = new SolidColorBrush(Colors.Transparent);
            BorderBrush = new SolidColorBrush(Colors.Transparent);
        }
    }
}

/// <summary>
/// GPU activity and management dialog: shows every present display adapter's power state,
/// display attachment and user apps grouped by application, with per-app GPU usage. Closing
/// apps works for any adapter; restarting the discrete PnP device is limited to a discrete GPU
/// in Hybrid or Dynamic mode with no display attached.
/// </summary>
public partial class DiscreteGpuWindow : Window, IDialogResult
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
    private readonly UiPeriodicTimer _autoRefreshTimer;

    public bool? DialogResult { get; set; }

    public DiscreteGpuWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, 624, 480, 562, 0,
            resizable: false, showInTaskbar: true, showMinimize: false, center: true, backdrop: true, border: true, titleBar: DialogTitleBar);
        ApplyLanguage();
        _autoRefreshTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.DiscreteGpuRefreshMs),
            async () =>
            {
                if (AutoRefreshToggle.IsOn && !_busy && !_closing)
                    await RefreshInternalAsync(silent: true);
            });
        RootGrid.Loaded += async (_, _) =>
        {
            if (AutoRefreshToggle.IsOn) _autoRefreshTimer.Start();
            // Render adapter power/display state immediately, then fill in the selected
            // adapter's process list (the slow GPU Engine / nvidia-smi portion) asynchronously.
            await RefreshInternalAsync(includeProcesses: false);
            if (!_closing) await LoadSelectedProcessesAsync();
        };
        Closed += (_, _) => { _closing = true; _autoRefreshTimer.Stop(); };
        AppWindow.Closing += (_, args) =>
        {
            if (_busy)
            {
                args.Cancel = true;
                return;
            }
            _closing = true;
            _autoRefreshTimer.Stop();
        };
    }

    public Visibility InfoBarVisibility(bool open) => open ? Visibility.Visible : Visibility.Collapsed;

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        Title = DialogTitleBar.Title = loc["Gpu.Manage.Title"];
        SubtitleText.Text = loc["Gpu.Manage.Subtitle"];
        AdapterLabel.Text = loc["Gpu.Manage.Adapter"];
        ProcessTitle.Text = loc["Gpu.Manage.ProcessTitle"];
        RefreshButton.Content = loc["Common.Refresh"];
        AutoRefreshLabel.Text = loc["Gpu.Manage.AutoRefresh"];
        ToolTipService.SetToolTip(AutoRefreshToggle, loc["Gpu.Manage.AutoRefreshTip"]);
        CloseSelectedButton.Content = string.Format(loc["Gpu.Manage.CloseSelected"], 0);
        CloseAppsButton.Content = loc["Gpu.Manage.CloseAllApps"];
        RestartGpuButton.Content = loc["Gpu.Manage.RestartGpu"];
        CloseButton.Content = loc["Common.OK"];
        NoProcessesText.Text = loc["Gpu.Manage.NoProcesses"];
    }

    public async Task<bool?> ShowDialogAsync(Window? owner = null) => await WindowHelper.ShowDialogAsync(this, owner);

    public Task<bool?> ShowDialogForOwner(Window? owner = null) => ShowDialogAsync(owner);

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
                ToolTipService.SetToolTip(AdapterCombo, selected?.Activity.Name);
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
                ShowResult(InfoBarSeverity.Warning, AppServices.Loc["Common.Failed"], string.Empty);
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
        try
        {
            if (option.Activity.PowerState == GpuPowerState.Active)
                UpdateProcessView(AppServices.Loc["Common.Checking"]);
            UpdateButtons();
            var full = await AppServices.Hardware.DiscreteGpu.GetAdapterActivityAsync(deviceId, includeProcesses: true);
            if (_closing || _selected is null || !ReferenceEquals(_selected, option)) return;
            if (full is not null)
            {
                option.Activity = full;
                RenderSelected(AppServices.Hardware.DiscreteGpu);
            }
            else UpdateProcessView(AppServices.Loc["Common.Failed"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU process refresh failed", ex);
            if (!_closing && ReferenceEquals(_selected, option)) UpdateProcessView(AppServices.Loc["Common.Failed"]);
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
        ToolTipService.SetToolTip(AdapterCombo, option.Activity.Name);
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
        Render(activity);
    }

    private void Render(GpuAdapterActivity activity)
    {
        var loc = AppServices.Loc;
        _groupItems.Clear();
        var groups = activity.Processes
            .GroupBy(p => string.IsNullOrWhiteSpace(p.Path) ? p.Name : p.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => CreateGroup(g, loc))
            .OrderByDescending(g => g.SortUsage)
            .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        double pidWidth = ThemeResources.MeasureMaxTextWidth(groups.Select(g => g.PidText), ThemeResources.Style("MetricLabelStyle"));
        double pidColWidth = pidWidth > 0 ? pidWidth : double.NaN;
        foreach (var group in groups)
        {
            group.PidColumnWidth = pidColWidth;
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
        ProcessList.ItemsSource = null;
        ProcessList.ItemsSource = _groupItems;
        UpdateProcessView();
    }

    private void UpdateProcessView(string? status = null)
    {
        var loc = AppServices.Loc;
        bool hasProcesses = status is null && _groupItems.Count > 0;
        ProcessTitle.Text = hasProcesses
            ? $"{loc["Gpu.Manage.ProcessTitle"]} ({_groupItems.Count})"
            : loc["Gpu.Manage.ProcessTitle"];
        NoProcessesText.Text = status ?? loc["Gpu.Manage.NoProcesses"];
        NoProcessesText.Visibility = hasProcesses ? Visibility.Collapsed : Visibility.Visible;
        ProcessScroll.Visibility = hasProcesses ? Visibility.Visible : Visibility.Collapsed;
        FitToContent();
    }

    /// <summary>
    /// Keeps the dialog height fitted to the process list up to the work area, like the
    /// original auto-sized window, so the outer ScrollViewer never shows a second scrollbar.
    /// </summary>
    private void FitToContent()
    {
        if (!RootGrid.IsLoaded) return;
        WindowHelper.FitHeightToContent(this, RootGrid, minHeight: 480);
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
        bool hasProcesses = ProcessScroll.Visibility == Visibility.Visible &&
            activity is { Processes.Count: > 0 } && !activity.IsPoweredOff;
        int selectedCount = hasProcesses
            ? _groupItems.Where(i => i.IsSelected).Sum(i => i.Processes.Count)
            : 0;
        CloseSelectedButton.Content = string.Format(loc["Gpu.Manage.CloseSelected"], selectedCount);
        CloseSelectedButton.IsEnabled = !_busy && selectedCount > 0;
        ToolTipService.SetToolTip(CloseSelectedButton, selectedCount > 0 ? null : loc["Gpu.Manage.CloseSelectedTip"]);
        CloseAppsButton.IsEnabled = !_busy && hasProcesses;
        RestartGpuButton.IsEnabled = !_busy && activity is not null && _blockReason == DiscreteGpuBlockReason.None;
        RefreshButton.IsEnabled = !_busy;
        CloseButton.IsEnabled = !_busy;
        ToolTipService.SetToolTip(CloseAppsButton, hasProcesses ? null : NoProcessesText.Text);
        ToolTipService.SetToolTip(RestartGpuButton, _blockReason == DiscreteGpuBlockReason.None
            ? null
            : string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(_blockReason)));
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

    private void ProcessRow_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GpuAppGroupItem item } row) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        if (e.OriginalSource is DependencyObject source &&
            FindAncestor<ButtonBase>(source) is not null) return;
        item.IsSelected = !item.IsSelected;
        e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.A && IsControlDown() && !IsModifierDown(VirtualKey.Shift) &&
            !IsModifierDown(VirtualKey.Menu) && !_busy && ProcessScroll.Visibility == Visibility.Visible)
        {
            foreach (var item in _groupItems) item.IsSelected = true;
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape && !_busy && !_closing)
        {
            e.Handled = true;
            RequestClose();
        }
    }

    private static bool IsControlDown() => IsModifierDown(VirtualKey.Control);

    private static bool IsModifierDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    private void ShowResult(InfoBarSeverity severity, string title, string message)
    {
        ResultBar.Severity = severity;
        ResultBar.Title = title;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
        FitToContent();
    }

    private void AutoRefreshToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshToggle.IsOn && !_closing) _autoRefreshTimer.Start();
        else _autoRefreshTimer.Stop();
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
                string.Format(loc["Gpu.ConfirmCloseApp.Message"], group.DisplayName), loc["Gpu.Action.CloseApp"], loc["Common.Cancel"]))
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
                string.Format(loc["Gpu.ConfirmCloseSelected.Message"], selected.Count), loc["Gpu.Action.CloseSelected"], loc["Common.Cancel"]))
            return;
        await CloseProcessesCoreAsync(selected);
    }

    private async void CloseAppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _selected?.Activity is not { Processes.Count: > 0 } activity || activity.IsPoweredOff) return;
        var loc = AppServices.Loc;
        var processes = activity.Processes;
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmClose.Title"],
                string.Format(loc["Gpu.ConfirmClose.Message"], processes.Count), loc["Gpu.Action.CloseAll"], loc["Common.Cancel"]))
            return;
        await CloseProcessesCoreAsync(processes);
    }

    private async Task CloseProcessesCoreAsync(IReadOnlyList<DiscreteGpuProcessInfo> processes)
    {
        var loc = AppServices.Loc;
        _busy = true;
        UpdateButtons();
        ShowResult(InfoBarSeverity.Informational, loc["Gpu.Manage.Closing"], string.Empty);
        try
        {
            var result = await AppServices.Hardware.DiscreteGpu.CloseProcessesAsync(processes);
            string title = result.Success
                ? loc["Gpu.Result.Closed"]
                : loc["Gpu.Result.ClosePartial"];
            ShowResult(result.Success
                    ? InfoBarSeverity.Success
                    : InfoBarSeverity.Warning,
                string.Format(title, result.ClosedCount, result.RequestedCount),
                string.Empty);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Close GPU apps failed", ex);
            ShowResult(InfoBarSeverity.Warning, loc["Common.Failed"], string.Empty);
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
        if (!await FluentDialog.ConfirmAsync(loc["Gpu.ConfirmRestart.Title"], loc["Gpu.ConfirmRestart.Message"], loc["Gpu.Action.Restart"], loc["Common.Cancel"]))
            return;

        _busy = true;
        UpdateButtons();
        ShowResult(InfoBarSeverity.Informational, loc["Gpu.Manage.Restarting"], string.Empty);
        try
        {
            var result = await AppServices.Hardware.DiscreteGpu.RestartDeviceAsync();
            if (result.Success)
            {
                ShowResult(InfoBarSeverity.Success, loc["Gpu.Result.Restarted"], string.Empty);
            }
            else if (result.BlockReason != DiscreteGpuBlockReason.None)
            {
                ShowResult(InfoBarSeverity.Warning,
                    string.Format(loc["Gpu.Block.Format"], BlockReasonTextValue(result.BlockReason)), string.Empty);
            }
            else
            {
                ShowResult(InfoBarSeverity.Warning, loc["Gpu.Result.RestartFailed"], string.Empty);
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Discrete GPU restart UI failed", ex);
            ShowResult(InfoBarSeverity.Warning, loc["Gpu.Result.RestartFailed"], loc["Common.Failed"]);
        }
        finally
        {
            _busy = false;
            await RefreshInternalAsync();
        }
    }

    private void RequestClose()
    {
        if (_closing || _busy) return;
        _closing = true;
        _autoRefreshTimer.Stop();
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => RequestClose();
}
