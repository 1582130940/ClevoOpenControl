// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Queries the discrete GPU power state (D0/D3) through CfgMgr32 DEVPKEY_Device_PowerData
/// without waking it, so periodic telemetry can skip vendor telemetry and LHM polling while a
/// hybrid GPU is asleep. The discrete adapter is selected by its PnP friendly name, so this
/// works for NVIDIA, AMD and Intel discrete GPUs alike.
/// </summary>
public sealed class DgpuPowerService : IDisposable
{
    private const uint DnStarted = 0x00000008;
    private const uint CmProbDisabled = 22;
    private const int PowerStateD3 = 4;
    private static readonly TimeSpan DiscoveryCache = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private GpuAdapterInfo? _adapter;
    private DateTime _lastDiscoveryUtc = DateTime.MinValue;
    private bool _disposed;

    /// <summary>Returns the selected discrete display adapter, or null when none is present.</summary>
    public GpuAdapterInfo? GetAdapter()
    {
        if (AppEnvironment.IsSafeMode)
            return new GpuAdapterInfo(@"PCI\VEN_10DE&DEV_0000", "NVIDIA GeForce RTX (safe mode)", null, null);
        lock (_gate)
        {
            if (_disposed) return null;
            return GetAdapterLocked();
        }
    }

    private GpuAdapterInfo? GetAdapterLocked()
    {
        try
        {
            if (_adapter is null || DateTime.UtcNow - _lastDiscoveryUtc > DiscoveryCache)
            {
                _lastDiscoveryUtc = DateTime.UtcNow;
                _adapter = GpuAdapterEnumerator.EnumerateDisplayAdapters().FirstOrDefault(a => a.IsDiscrete);
            }
            return _adapter;
        }
        catch { return null; }
    }

    /// <summary>PnP device instance ID of the discrete display adapter, or null when unavailable.</summary>
    public string? GetDeviceInstanceId() => GetAdapter()?.DeviceInstanceId;

    /// <summary>Returns the current dGPU power state without waking the GPU.</summary>
    public GpuPowerState GetState()
    {
        if (AppEnvironment.IsSafeMode) return GpuPowerState.Active;
        lock (_gate)
        {
            if (_disposed) return GpuPowerState.Unknown;
            var adapter = GetAdapterLocked();
            if (adapter is null) return GpuPowerState.Unknown;
            var state = QueryStateLocked(adapter);
            if (state == GpuPowerState.Unknown)
            {
                _adapter = null;
                _lastDiscoveryUtc = DateTime.MinValue;
            }
            return state;
        }
    }

    /// <summary>Returns the current power state of a specific display adapter (integrated or discrete).</summary>
    public GpuPowerState GetState(GpuAdapterInfo adapter)
    {
        if (AppEnvironment.IsSafeMode) return GpuPowerState.Active;
        lock (_gate)
        {
            if (_disposed) return GpuPowerState.Unknown;
            return QueryStateLocked(adapter);
        }
    }

    private static GpuPowerState QueryStateLocked(GpuAdapterInfo adapter)
    {
        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, adapter.DeviceInstanceId, 0) != 0)
                return GpuPowerState.Unknown;
            if (CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) != 0)
                return GpuPowerState.Unknown;
            if (problem == CmProbDisabled || (status & DnStarted) == 0)
                return GpuPowerState.Disabled;
            var key = DevPkeyDevicePowerData;
            uint size = 64;
            var buffer = new byte[size];
            if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buffer, ref size, 0) == 0 && size >= 8)
            {
                int currentPowerState = BitConverter.ToInt32(buffer, 4);
                if (currentPowerState == PowerStateD3) return GpuPowerState.D3Sleep;
                if (currentPowerState > 0 && currentPowerState < PowerStateD3) return GpuPowerState.Active;
            }
            // Node exists and is started; if the power property is unavailable treat it as active
            // so telemetry still works on drivers that do not expose DEVPKEY_Device_PowerData.
            return GpuPowerState.Active;
        }
        catch
        {
            return GpuPowerState.Unknown;
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    private static readonly DEVPROPKEY DevPkeyDevicePowerData = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 32,
    };

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[]? propertyBuffer, ref uint propertyBufferSize, int flags);
}
