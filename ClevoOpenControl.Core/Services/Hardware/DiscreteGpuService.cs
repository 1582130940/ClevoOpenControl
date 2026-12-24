// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

public enum DiscreteGpuBlockReason
{
    None,
    Unsupported,
    IntegratedGpu,
    OsNotSupported,
    NoIntegratedGpu,
    ModeNotHybrid,
    DisplayConnected,
    DisplayUnknown,
    PoweredOff,
    Cooldown,
    NotAdministrator,
    DeviceUnavailable,
}

public sealed class DiscreteGpuProcessInfo
{
    public int Pid { get; init; }
    public string Name { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public double? GpuUsagePercent { get; set; }
}

/// <summary>Power state, display attachment and user apps for one display adapter.</summary>
public sealed class GpuAdapterActivity
{
    public string DeviceInstanceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsDiscrete { get; init; }
    public GpuPowerState PowerState { get; init; } = GpuPowerState.Unknown;
    public bool DisplayStateKnown { get; init; }
    public bool DisplayConnected { get; init; }
    public IReadOnlyList<DiscreteGpuProcessInfo> Processes { get; init; } = [];
    public int AppCount => Processes
        .Select(p => string.IsNullOrWhiteSpace(p.Path) ? p.Name : p.Path)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Count();
    public bool IsPoweredOff => PowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
}

public sealed record DiscreteGpuActionResult(
    bool Success,
    DiscreteGpuBlockReason BlockReason = DiscreteGpuBlockReason.None,
    int ClosedCount = 0,
    int RequestedCount = 0);

/// <summary>
/// OS-level GPU activity and power management: lists user apps per display adapter (NVIDIA
/// process list when available plus Windows GPU Engine counters), closes them gracefully, and
/// briefly restarts the discrete PnP display device so Windows moves remaining clients to the
/// integrated GPU and the discrete GPU can enter D3. Activity listing works for integrated and
/// discrete adapters in every GPU mode; restart is limited to a discrete GPU in Hybrid or Dynamic
/// mode with no display attached. Works with NVIDIA, AMD and Intel adapters through native
/// Windows APIs; no vendor driver or EC/WMI call is required and the device is never left disabled.
/// </summary>
public sealed class DiscreteGpuService : IDisposable
{
    private bool _disposed;

    /// <summary>Returns the discrete adapter's current power state without waking it.</summary>
    public GpuPowerState GetDiscretePowerState() => _power.GetState();

    /// <summary>Returns one adapter's power state without waking it (used by the GPU selector).</summary>
    public GpuPowerState GetAdapterPowerState(GpuDeviceInfo gpu)
    {
        if (AppEnvironment.IsSafeMode) return GpuPowerState.Active;
        return _power.GetState(new GpuAdapterInfo(gpu.Id, gpu.Name, gpu.Luid, gpu.PhysAddr));
    }

    private const int Windows10Version2004Build = 19041;
    private static readonly TimeSpan RestartCooldown = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AdapterCacheLifetime = TimeSpan.FromSeconds(5);
    private static readonly ConcurrentDictionary<string, string> DisplayNameCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "MemCompression", "smss.exe", "csrss.exe", "wininit.exe",
        "winlogon.exe", "services.exe", "lsass.exe", "svchost.exe", "dwm.exe", "explorer.exe",
        "fontdrvhost.exe", "audiodg.exe", "conhost.exe", "SearchHost.exe",
        "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "TextInputHost.exe",
        "ApplicationFrameHost.exe", "SystemSettings.exe", "LockApp.exe", "RuntimeBroker.exe",
        "ClevoOpenControl.exe", "ClevoOpenControl.SetupHelper.exe",
    };

    private readonly HardwareService _hardware;
    private readonly DgpuPowerService _power = new();
    private readonly GpuPerfCounterSampler _perfSampler = new();
    private readonly SemaphoreSlim _restartGate = new(1, 1);
    private readonly object _adapterGate = new();
    private IReadOnlyList<GpuAdapterInfo> _adapters = [];
    private DateTime _adaptersAtUtc = DateTime.MinValue;
    private DateTime _lastRestartUtc = DateTime.MinValue;

    internal DiscreteGpuService(HardwareService hardware)
    {
        _hardware = hardware;
    }

    /// <summary>True when the current machine has a discrete display adapter.</summary>
    public bool IsSupported
    {
        get
        {
            if (AppEnvironment.IsSafeMode) return true;
            var caps = _hardware.Capabilities;
            if (!caps.HasDiscreteGpu) return false;
            return _power.GetAdapter() is not null;
        }
    }

    /// <summary>True when at least one display GPU is present (integrated or discrete).</summary>
    public bool HasGpuActivity
    {
        get
        {
            if (AppEnvironment.IsSafeMode) return true;
            var caps = _hardware.Capabilities;
            if (caps.HasIntegratedGpu || caps.HasDiscreteGpu) return true;
            return GetAdapters().Count > 0;
        }
    }

    /// <summary>
    /// Whether the GPU mode allows powering the discrete GPU down on demand. Hybrid and Dynamic
    /// use the iGPU for display output; Integrated already disables the dGPU and Discrete keeps it
    /// attached to the display.
    /// </summary>
    public bool IsModeEligible
    {
        get
        {
            if (AppEnvironment.IsSafeMode) return true;
            var caps = _hardware.Capabilities;
            if (!caps.HasDiscreteGpu) return false;
            if (!caps.HasGpuSwitch) return true;
            var info = _hardware.GetGpuSwitchInfo();
            return info is not null && info.CurrentMode is GpuMode.Hybrid or GpuMode.Dynamic;
        }
    }

    /// <summary>
    /// Reads power state, display attachment and user apps for every present display adapter.
    /// A sleeping or disabled GPU is not polled further so it is never woken by the query.
    /// </summary>
    public async Task<IReadOnlyList<GpuAdapterActivity>> GetAdapterActivitiesAsync(bool includeProcesses = true)
    {
        if (AppEnvironment.IsSafeMode) return CreateMockActivities();
        return await Task.Run(() =>
        {
            var activities = new List<GpuAdapterActivity>();
            foreach (var adapter in GetAdapters())
                activities.Add(BuildActivity(adapter, includeProcesses));
            return (IReadOnlyList<GpuAdapterActivity>)activities;
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads one adapter's activity. The GPU management dialog uses this to load process
    /// details only for the selected adapter instead of enumerating every GPU on each open.
    /// </summary>
    public async Task<GpuAdapterActivity?> GetAdapterActivityAsync(string deviceInstanceId, bool includeProcesses = true)
    {
        if (AppEnvironment.IsSafeMode)
            return CreateMockActivities().FirstOrDefault(a =>
                string.Equals(a.DeviceInstanceId, deviceInstanceId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(deviceInstanceId)) return null;
        return await Task.Run(() =>
        {
            var adapter = GetAdapters().FirstOrDefault(a =>
                string.Equals(a.DeviceInstanceId, deviceInstanceId, StringComparison.OrdinalIgnoreCase));
            return adapter is null ? null : BuildActivity(adapter, includeProcesses);
        }).ConfigureAwait(false);
    }

    private GpuAdapterActivity BuildActivity(GpuAdapterInfo adapter, bool includeProcesses)
    {
        var state = _power.GetState(adapter);
        if (state != GpuPowerState.Active)
        {
            // D3/disabled/unknown: do not query vendor tools or counters because that can
            // wake the GPU, so a missing or disabled device is never brought back up.
            return new GpuAdapterActivity
            {
                DeviceInstanceId = adapter.DeviceInstanceId,
                Name = adapter.Name,
                IsDiscrete = adapter.IsDiscrete,
                PowerState = state,
            };
        }

        bool displayKnown = false, displayConnected = false;
        bool? nativeDisplay = DisplayPathService.IsDisplayAttached(adapter.Luid);
        if (nativeDisplay.HasValue)
        {
            displayKnown = true;
            displayConnected = nativeDisplay.Value;
        }
        else if (adapter.IsDiscrete && OsHardwareProvider.IsNvidiaGpuName(adapter.Name) &&
                 ResolveNvidiaSmi() is { } smiForDisplay)
        {
            // Fall back to nvidia-smi only when the native display path query is unavailable.
            (displayKnown, displayConnected) = QueryDisplayActive(smiForDisplay);
        }

        var processes = includeProcesses ? QueryProcesses(adapter) : [];
        return new GpuAdapterActivity
        {
            DeviceInstanceId = adapter.DeviceInstanceId,
            Name = adapter.Name,
            IsDiscrete = adapter.IsDiscrete,
            PowerState = state,
            DisplayStateKnown = displayKnown,
            DisplayConnected = displayConnected,
            Processes = processes,
        };
    }

    /// <summary>
    /// Returns the activity shown in the Dashboard summary: the active GPU mode's primary
    /// adapter (discrete unless the machine is in Integrated GPU mode). Process details are
    /// collected only for that primary adapter.
    /// </summary>
    public async Task<GpuAdapterActivity> GetPrimaryActivityAsync(bool includeProcesses = true)
    {
        var states = await GetAdapterActivitiesAsync(includeProcesses: false).ConfigureAwait(false);
        if (states.Count == 0) return new GpuAdapterActivity();
        bool preferIntegrated = false;
        if (!AppEnvironment.IsSafeMode && _hardware.Capabilities.HasGpuSwitch)
            preferIntegrated = _hardware.GetGpuSwitchInfo()?.CurrentMode == GpuMode.Integrated;
        var primary = preferIntegrated
            ? states.FirstOrDefault(a => !a.IsDiscrete)
            : states.FirstOrDefault(a => a.IsDiscrete);
        primary ??= states[0];
        if (!includeProcesses) return primary;
        var full = await GetAdapterActivityAsync(primary.DeviceInstanceId, includeProcesses: true).ConfigureAwait(false);
        return full ?? primary;
    }

    public DiscreteGpuBlockReason GetRestartBlockReason(GpuAdapterActivity activity)
    {
        if (!activity.IsDiscrete) return DiscreteGpuBlockReason.IntegratedGpu;
        if (AppEnvironment.IsSafeMode) return DiscreteGpuBlockReason.None;
        if (!IsSupported) return DiscreteGpuBlockReason.Unsupported;
        // pnputil /restart-device was added in Windows 10 version 2004 (build 19041).
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, Windows10Version2004Build))
            return DiscreteGpuBlockReason.OsNotSupported;
        if (!IsModeEligible) return DiscreteGpuBlockReason.ModeNotHybrid;
        if (!_hardware.Capabilities.HasIntegratedGpu) return DiscreteGpuBlockReason.NoIntegratedGpu;
        if (!IsAdministrator()) return DiscreteGpuBlockReason.NotAdministrator;
        if (activity.PowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled)
            return DiscreteGpuBlockReason.PoweredOff;
        if (activity.PowerState != GpuPowerState.Active)
            return DiscreteGpuBlockReason.DeviceUnavailable;
        if (!activity.DisplayStateKnown)
            return DiscreteGpuBlockReason.DisplayUnknown;
        if (activity.DisplayConnected)
            return DiscreteGpuBlockReason.DisplayConnected;
        if (DateTime.UtcNow - _lastRestartUtc < RestartCooldown)
            return DiscreteGpuBlockReason.Cooldown;
        string? deviceId = string.IsNullOrWhiteSpace(activity.DeviceInstanceId)
            ? _power.GetDeviceInstanceId()
            : activity.DeviceInstanceId;
        if (string.IsNullOrWhiteSpace(deviceId) ||
            !deviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
            return DiscreteGpuBlockReason.DeviceUnavailable;
        return DiscreteGpuBlockReason.None;
    }

    /// <summary>
    /// Closes the given user processes gracefully first and force-closes ones that do not exit.
    /// Protected shell and system processes are always skipped.
    /// </summary>
    public async Task<DiscreteGpuActionResult> CloseProcessesAsync(IReadOnlyList<DiscreteGpuProcessInfo> processes)
    {
        if (processes.Count == 0) return new DiscreteGpuActionResult(true);
        if (AppEnvironment.IsSafeMode)
            return new DiscreteGpuActionResult(true, ClosedCount: processes.Count, RequestedCount: processes.Count);

        return await Task.Run(() =>
        {
            var targets = new List<Process>();
            foreach (var info in processes)
            {
                try
                {
                    var process = Process.GetProcessById(info.Pid);
                    string? currentPath = null;
                    try { currentPath = process.MainModule?.FileName; } catch { }
                    string name = string.IsNullOrWhiteSpace(currentPath) ? info.Name : Path.GetFileName(currentPath);
                    if (string.IsNullOrWhiteSpace(currentPath) ||
                        !currentPath.Equals(info.Path, StringComparison.OrdinalIgnoreCase) ||
                        IsProtected(info.Pid, name, currentPath))
                    {
                        process.Dispose();
                        continue;
                    }
                    targets.Add(process);
                }
                catch
                {
                    // Process already exited or is inaccessible.
                }
            }

            if (targets.Count == 0)
                return new DiscreteGpuActionResult(false, ClosedCount: 0, RequestedCount: processes.Count);

            foreach (var process in targets)
            {
                try { process.CloseMainWindow(); } catch { }
            }
            WaitForExit(targets, 1500);
            foreach (var process in targets)
            {
                if (HasExited(process)) continue;
                try { process.Kill(entireProcessTree: false); } catch { }
            }
            WaitForExit(targets, 1500);

            int closed = targets.Count(HasExited);
            foreach (var process in targets) process.Dispose();
            if (closed != targets.Count)
                AppEnvironment.Log($"GPU apps partially closed: {closed}/{targets.Count}");
            return new DiscreteGpuActionResult(closed == targets.Count, ClosedCount: closed, RequestedCount: processes.Count);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Briefly restarts the discrete display device with pnputil. Requires Windows 10 2004 or
    /// later, Hybrid/Dynamic mode, an integrated GPU, no display attached to the dGPU, an
    /// active GPU, administrator rights and a 10 second cooldown.
    /// </summary>
    public async Task<DiscreteGpuActionResult> RestartDeviceAsync()
    {
        if (AppEnvironment.IsSafeMode) return new DiscreteGpuActionResult(true);
        var discrete = await GetDiscreteActivityAsync().ConfigureAwait(false);
        if (discrete is null)
            return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.Unsupported);
        var reason = GetRestartBlockReason(discrete);
        if (reason != DiscreteGpuBlockReason.None)
            return new DiscreteGpuActionResult(false, reason);
        if (!await _restartGate.WaitAsync(0).ConfigureAwait(false))
            return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.Cooldown);

        try
        {
            discrete = await GetDiscreteActivityAsync().ConfigureAwait(false);
            if (discrete is null)
                return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.Unsupported);
            reason = GetRestartBlockReason(discrete);
            if (reason != DiscreteGpuBlockReason.None)
                return new DiscreteGpuActionResult(false, reason);
            string? deviceId = string.IsNullOrWhiteSpace(discrete.DeviceInstanceId)
                ? _power.GetDeviceInstanceId()
                : discrete.DeviceInstanceId;
            if (string.IsNullOrWhiteSpace(deviceId) ||
                !deviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
                return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.DeviceUnavailable);

            _lastRestartUtc = DateTime.UtcNow;
            bool ok = await Task.Run(() => RestartDevice(deviceId)).ConfigureAwait(false);
            if (!ok) return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.DeviceUnavailable);
            // Wait for the device node to come back as started instead of assuming success from
            // the exit code alone; leave the failure visible if Windows did not re-enable it.
            var state = GpuPowerState.Unknown;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(500).ConfigureAwait(false);
                state = _power.GetState();
                if (state is GpuPowerState.Active or GpuPowerState.D3Sleep) break;
                if (state == GpuPowerState.Disabled) break;
            }
            if (state is not (GpuPowerState.Active or GpuPowerState.D3Sleep))
            {
                AppEnvironment.Log($"Discrete GPU did not return cleanly after restart-device: {deviceId}, state={state}");
                return new DiscreteGpuActionResult(false, DiscreteGpuBlockReason.DeviceUnavailable);
            }
            return new DiscreteGpuActionResult(true);
        }
        finally
        {
            _restartGate.Release();
        }
    }

    private async Task<GpuAdapterActivity?> GetDiscreteActivityAsync()
    {
        var activities = await GetAdapterActivitiesAsync(includeProcesses: false).ConfigureAwait(false);
        return activities.FirstOrDefault(a => a.IsDiscrete);
    }

    internal IEnumerable<GpuPowerState> CoolingStates()
    {
        if (_disposed || AppEnvironment.IsSafeMode) yield break;
        foreach (var device in GetAdapters())
            if (device.IsDiscrete) yield return _power.GetState(device);
    }

    private IReadOnlyList<GpuAdapterInfo> GetAdapters()
    {
        lock (_adapterGate)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _adaptersAtUtc >= AdapterCacheLifetime)
            {
                _adapters = GpuAdapterEnumerator.EnumerateDisplayAdapters()
                    .OrderByDescending(a => a.IsDiscrete)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _adaptersAtUtc = now;
            }
            return _adapters;
        }
    }

    private static bool RestartDevice(string deviceId)
    {
        try
        {
            string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            var psi = new ProcessStartInfo(pnputil)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/restart-device");
            psi.ArgumentList.Add(deviceId);
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var stdoutTask = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
            var stderrTask = ProcessOutput.ReadBoundedAsync(proc.StandardError);
            if (!proc.WaitForExit(20000))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                AppEnvironment.Log($"pnputil restart-device timed out: {deviceId}");
                return false;
            }
            try { Task.WaitAll([stdoutTask, stderrTask], 2000); } catch { }
            string stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            string stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            if (proc.ExitCode == 0) return true;
            string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            AppEnvironment.Log($"pnputil restart-device failed (exit {proc.ExitCode}): {detail.Trim()}");
            return false;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Discrete GPU restart failed", ex);
            return false;
        }
    }

    private static (bool Known, bool Connected) QueryDisplayActive(string nvidiaSmi)
    {
        if (!RunNvidiaSmi(nvidiaSmi, ["--query-gpu=display_active", "--format=csv,noheader"], out var output))
            return (false, false);
        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string value = raw.Trim();
            if (value.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) return (true, true);
            if (value.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) return (true, false);
        }
        return (false, false);
    }

    private List<DiscreteGpuProcessInfo> QueryProcesses(GpuAdapterInfo? adapter)
    {
        var result = new Dictionary<int, DiscreteGpuProcessInfo>();

        // Start the NVIDIA query concurrently with the Windows GPU Engine counters: both are
        // independent and nvidia-smi has process-start overhead, so overlapping them removes
        // the sequential delay when the management dialog opens.
        Task<List<DiscreteGpuProcessInfo>>? nvidiaTask = null;
        if (adapter is not null && OsHardwareProvider.IsNvidiaGpuName(adapter.Name) && ResolveNvidiaSmi() is { } smi)
            nvidiaTask = Task.Run(() => QueryNvidiaProcesses(smi));

        // Windows GPU Engine counters are vendor-neutral and list every process with an engine
        // instance on this adapter, including D3D games that vendor compute lists may omit.
        if (adapter is { Luid: not null })
        {
            try
            {
                string[] instances = _perfSampler.GetCachedInstanceNames();
                var seenPids = new HashSet<int>();
                foreach (string instance in instances)
                {
                    if (!adapter.MatchesPerfCounterInstance(instance)) continue;
                    int pid = GpuRulesNative.ParsePerfCounterPid(instance);
                    if (pid <= 4 || pid == Environment.ProcessId || !seenPids.Add(pid)) continue;
                    if (TryResolveProcess(pid, null, out var info)) result[pid] = info;
                }
                var usage = _perfSampler.SampleProcessUtilization(inst => adapter.MatchesPerfCounterInstance(inst));
                foreach (var (pid, percent) in usage)
                    if (result.TryGetValue(pid, out var info)) info.GpuUsagePercent = percent;
            }
            catch { }
        }

        // NVIDIA's process list also covers compute contexts; merge it for NVIDIA adapters only.
        if (nvidiaTask is not null)
        {
            try
            {
                foreach (var info in nvidiaTask.GetAwaiter().GetResult())
                    result.TryAdd(info.Pid, info);
            }
            catch { }
        }

        return result.Values
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Pid)
            .ToList();
    }

    private static bool TryResolveProcess(int pid, string? fallbackPath, out DiscreteGpuProcessInfo info)
    {
        info = null!;
        try
        {
            using var process = Process.GetProcessById(pid);
            string? modulePath = null;
            try { modulePath = process.MainModule?.FileName; } catch { }
            string path = !string.IsNullOrWhiteSpace(modulePath)
                ? modulePath
                : (fallbackPath is not null && Path.IsPathRooted(fallbackPath) ? fallbackPath : string.Empty);
            if (string.IsNullOrWhiteSpace(path)) return false;
            string name = string.IsNullOrWhiteSpace(modulePath) ? process.ProcessName : Path.GetFileName(path);
            if (IsProtected(pid, name, path)) return false;
            info = new DiscreteGpuProcessInfo { Pid = pid, Name = name, DisplayName = ResolveDisplayName(name, path), Path = path };
            return true;
        }
        catch
        {
            // Process exited between the GPU snapshot and this lookup.
            return false;
        }
    }

    private static string ResolveDisplayName(string name, string path)
    {
        if (DisplayNameCache.TryGetValue(path, out var cached)) return cached;
        string resolved = name;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(version.FileDescription)) resolved = version.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(version.ProductName)) resolved = version.ProductName.Trim();
        }
        catch { }
        if (DisplayNameCache.Count > 2048) DisplayNameCache.Clear();
        DisplayNameCache[path] = resolved;
        return resolved;
    }

    private static List<DiscreteGpuProcessInfo> QueryNvidiaProcesses(string nvidiaSmi)
    {
        var result = new List<DiscreteGpuProcessInfo>();
        if (!RunNvidiaSmi(nvidiaSmi,
                ["--query-compute-apps=pid,process_name", "--format=csv,noheader"], out var output))
            return result;

        var seen = new HashSet<int>();
        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("No running", StringComparison.OrdinalIgnoreCase)) continue;
            int comma = line.IndexOf(',');
            if (comma <= 0) continue;
            if (!int.TryParse(line[..comma].Trim(), out int pid) || pid <= 4 || pid == Environment.ProcessId) continue;
            if (!seen.Add(pid)) continue;
            string reported = line[(comma + 1)..].Trim().Trim('"');
            if (TryResolveProcess(pid, reported, out var info)) result.Add(info);
        }
        return result;
    }

    private static bool IsProtected(int pid, string name, string path)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return true;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return true;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return true;
        if (ProtectedNames.Contains(name) || ProtectedNames.Contains(Path.GetFileName(path))) return true;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windows) &&
            path.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static void WaitForExit(List<Process> processes, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline && processes.Any(p => !HasExited(p)))
            Thread.Sleep(100);
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; } catch { return true; }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string? ResolveNvidiaSmi() => NvidiaSmiLocator.Find();

    private static bool RunNvidiaSmi(string executable, IReadOnlyList<string> arguments, out string output)
    {
        output = string.Empty;
        try
        {
            var psi = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in arguments) psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var stdoutTask = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
            var stderrTask = ProcessOutput.ReadBoundedAsync(proc.StandardError);
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                return false;
            }
            try { Task.WaitAll([stdoutTask, stderrTask], 2000); } catch { }
            output = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _power.Dispose(); } catch { }
        try { _perfSampler.Dispose(); } catch { }
        try { _restartGate.Dispose(); } catch { }
    }

    private static IReadOnlyList<GpuAdapterActivity> CreateMockActivities() =>
    [
        new GpuAdapterActivity
        {
            DeviceInstanceId = @"PCI\SAFE\GPU0",
            Name = SafeModeData.GpuName,
            IsDiscrete = true,
            PowerState = GpuPowerState.Active,
            DisplayStateKnown = true,
            DisplayConnected = false,
            Processes =
            [
                new DiscreteGpuProcessInfo { Pid = 4200, Name = "example-game.exe", DisplayName = "Example Game", Path = @"C:\Program Files\Example\example-game.exe", GpuUsagePercent = 24.6 },
                new DiscreteGpuProcessInfo { Pid = 1820, Name = "chrome.exe", DisplayName = "Google Chrome", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", GpuUsagePercent = 8.4 },
                new DiscreteGpuProcessInfo { Pid = 38904, Name = "chrome.exe", DisplayName = "Google Chrome", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", GpuUsagePercent = 1.7 },
                new DiscreteGpuProcessInfo { Pid = 5120, Name = "example-browser.exe", DisplayName = "Example Browser", Path = @"C:\Program Files\Example\example-browser.exe", GpuUsagePercent = 3.1 },
            ],
        },
        new GpuAdapterActivity
        {
            DeviceInstanceId = @"PCI\SAFE\GPU1",
            Name = SafeModeData.IntegratedGpuName,
            IsDiscrete = false,
            PowerState = GpuPowerState.Active,
            DisplayStateKnown = true,
            DisplayConnected = true,
            Processes =
            [
                new DiscreteGpuProcessInfo { Pid = 5120, Name = "example-browser.exe", DisplayName = "Example Browser", Path = @"C:\Program Files\Example\example-browser.exe", GpuUsagePercent = 2.4 },
            ],
        },
    ];
}
