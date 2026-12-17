// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Queries the discrete NVIDIA GPU power state (D0/D3) through CfgMgr32
/// DEVPKEY_Device_PowerData without waking it, so periodic telemetry can skip
/// nvidia-smi / NVAPI polling while a hybrid GPU is asleep.
/// </summary>
public sealed class DgpuPowerService : IDisposable
{
    private static readonly Guid DisplayClassGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private const uint CmGetIdListFilterPresent = 0x100;
    private const uint CmGetIdListFilterClass = 0x200;
    private const uint DnStarted = 0x00000008;
    private const uint CmProbDisabled = 22;
    private const int PowerStateD3 = 4;
    private static readonly TimeSpan DiscoveryCache = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private string? _nvidiaDeviceId;
    private DateTime _lastDiscoveryUtc = DateTime.MinValue;
    private bool _disposed;

    /// <summary>Returns the current dGPU power state without waking the GPU.</summary>
    public GpuPowerState GetState()
    {
        if (AppEnvironment.IsSafeMode) return GpuPowerState.Active;
        lock (_gate)
        {
            if (_disposed) return GpuPowerState.Unknown;
            try
            {
                if (_nvidiaDeviceId is null || DateTime.UtcNow - _lastDiscoveryUtc > DiscoveryCache)
                {
                    _lastDiscoveryUtc = DateTime.UtcNow;
                    _nvidiaDeviceId = FindNvidiaDeviceId();
                }
                if (string.IsNullOrEmpty(_nvidiaDeviceId)) return GpuPowerState.Unknown;
                if (CM_Locate_DevNodeW(out uint devInst, _nvidiaDeviceId, 0) != 0)
                {
                    _nvidiaDeviceId = null;
                    _lastDiscoveryUtc = DateTime.MinValue;
                    return GpuPowerState.Unknown;
                }
                if (CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == 0)
                {
                    if (problem == CmProbDisabled || (status & DnStarted) == 0)
                        return GpuPowerState.Disabled;
                }
                else
                {
                    _nvidiaDeviceId = null;
                    _lastDiscoveryUtc = DateTime.MinValue;
                    return GpuPowerState.Unknown;
                }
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
    }

    private static string? FindNvidiaDeviceId()
    {
        try
        {
            uint length = 0;
            int status = CM_Get_Device_ID_List_SizeW(out length, DisplayClassGuid.ToString("B"),
                CmGetIdListFilterPresent | CmGetIdListFilterClass);
            if (status != 0 || length == 0 || length > 65536) return null;
            var buffer = new char[length];
            status = CM_Get_Device_ID_ListW(DisplayClassGuid.ToString("B"), buffer, length,
                CmGetIdListFilterPresent | CmGetIdListFilterClass);
            if (status != 0) return null;
            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] != '\0') continue;
                if (i > start)
                {
                    string id = new string(buffer, start, i - start);
                    if (id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)) return id;
                }
                start = i + 1;
            }
        }
        catch { }
        return null;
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
    private static extern int CM_Get_Device_ID_List_SizeW(out uint bufferLen, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint bufferLen, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[]? propertyBuffer, ref uint propertyBufferSize, int flags);
}
