// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// PnP identity of a display or compute accelerator adapter. The LUID and physical address are
/// the same values Windows uses in "GPU Engine" and "GPU Adapter Memory" performance counter
/// instance names, so they work for NVIDIA, AMD and Intel drivers without vendor SDKs.
/// </summary>
public sealed record GpuAdapterInfo(string DeviceInstanceId, string Name, ulong? Luid, uint? PhysAddr)
{
    public bool IsDiscrete => OsHardwareProvider.IsDiscreteGpuName(Name);

    public string? LuidToken => Luid is { } luid
        ? $"luid_0x{(uint)(luid >> 32):X8}_0x{(uint)luid:X8}"
        : null;

    public bool MatchesPerfCounterInstance(string instanceName)
    {
        if (string.IsNullOrEmpty(instanceName)) return false;
        string? token = LuidToken;
        if (token is null || !instanceName.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        if (PhysAddr is { } phys)
        {
            string physToken = $"phys_{phys}";
            int at = instanceName.IndexOf(physToken, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            int end = at + physToken.Length;
            if (end < instanceName.Length && char.IsDigit(instanceName[end])) return false;
        }
        return true;
    }

    public bool MatchesLuid(uint lowPart, int highPart) =>
        Luid is { } luid && (int)(luid >> 32) == highPart && (uint)luid == lowPart;
}

internal static class GpuAdapterEnumerator
{
    private static readonly Guid DisplayClassGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly Guid ComputeAcceleratorClassGuid = new("f01a9d53-3ff6-48d2-9f97-c8a7004be10c");
    private static readonly Guid DevicePropertyFmtId = new("60b193cb-5276-4d0f-96fc-f173abad3ec6");
    private static readonly Guid DeviceFmtId = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly DEVPROPKEY DeviceFriendlyNameKey = new() { fmtid = DeviceFmtId, pid = 14 };
    private static readonly DEVPROPKEY DeviceLuidKey = new() { fmtid = DevicePropertyFmtId, pid = 2 };
    private static readonly DEVPROPKEY DevicePhysAddrKey = new() { fmtid = DevicePropertyFmtId, pid = 3 };
    private const uint DigcfPresent = 0x00000002;
    private const uint CmGetIdListFilterPresent = 0x100;
    private const uint CmGetIdListFilterClass = 0x200;
    private const uint SpdrpFriendlyName = 0x0000000C;
    private const uint DevPropTypeString = 18;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>Present, non-virtual display adapters with their perf counter LUIDs.</summary>
    public static List<GpuAdapterInfo> EnumerateDisplayAdapters()
    {
        var result = new List<GpuAdapterInfo>();
        try
        {
            uint length = 0;
            int status = CM_Get_Device_ID_List_SizeW(out length, DisplayClassGuid.ToString("B"),
                CmGetIdListFilterPresent | CmGetIdListFilterClass);
            if (status != 0 || length == 0 || length > 65536) return result;
            var buffer = new char[length];
            status = CM_Get_Device_ID_ListW(DisplayClassGuid.ToString("B"), buffer, length,
                CmGetIdListFilterPresent | CmGetIdListFilterClass);
            if (status != 0) return result;
            int start = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i] != '\0') continue;
                if (i > start)
                {
                    string id = new string(buffer, start, i - start);
                    string? name = ReadFriendlyNameFromRegistry(id);
                    if (!string.IsNullOrWhiteSpace(name) && !OsHardwareProvider.IsVirtualGpuName(name) &&
                        CM_Locate_DevNodeW(out uint devInst, id, 0) == 0)
                    {
                        result.Add(new GpuAdapterInfo(id, name.Trim(),
                            ReadUInt64Property(devInst, DeviceLuidKey),
                            ReadUInt32Property(devInst, DevicePhysAddrKey)));
                    }
                }
                start = i + 1;
            }
        }
        catch { }
        return result;
    }

    /// <summary>Present ComputeAccelerator devices (Intel AI Boost, AMD NPU, other NPUs).</summary>
    public static List<GpuAdapterInfo> EnumerateComputeAccelerators()
    {
        var result = new List<GpuAdapterInfo>();
        try
        {
            var classGuid = ComputeAcceleratorClassGuid;
            IntPtr set = SetupDiGetClassDevsW(ref classGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent);
            if (set == InvalidHandle || set == IntPtr.Zero) return result;
            try
            {
                for (uint index = 0; index < 64; index++)
                {
                    var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
                    string? instanceId = ReadSetupDiInstanceId(set, ref data);
                    if (string.IsNullOrWhiteSpace(instanceId)) continue;
                    string name = ReadFriendlyNameFromRegistry(instanceId) ??
                                  ReadSetupDiString(set, ref data, DeviceFriendlyNameKey) ?? "NPU";
                    ulong? luid = ReadSetupDiUInt64(set, ref data, DeviceLuidKey);
                    uint? phys = ReadSetupDiUInt32(set, ref data, DevicePhysAddrKey);
                    result.Add(new GpuAdapterInfo(instanceId, name.Trim(), luid, phys));
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        catch { }
        return result;
    }

    /// <summary>
    /// Device Manager resolves friendly names from the driver INF (DriverDesc). The registry
    /// stores the same text under the device's driver class key, avoiding SetupDi string
    /// properties that fail with ERROR_INVALID_DATA for INF-backed display/NPU devices.
    /// </summary>
    private static string? ReadFriendlyNameFromRegistry(string instanceId)
    {
        try
        {
            using var dev = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
            if (dev is null) return null;
            string? friendly = dev.GetValue("FriendlyName")?.ToString();
            if (!string.IsNullOrWhiteSpace(friendly)) return friendly.Trim();
            string? driver = dev.GetValue("Driver")?.ToString();
            if (!string.IsNullOrWhiteSpace(driver))
            {
                using var cls = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
                string? desc = cls?.GetValue("DriverDesc")?.ToString();
                if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
            }
            string? deviceDesc = dev.GetValue("DeviceDesc")?.ToString();
            if (!string.IsNullOrWhiteSpace(deviceDesc))
            {
                int semi = deviceDesc.LastIndexOf(';');
                return (semi >= 0 ? deviceDesc[(semi + 1)..] : deviceDesc).Trim();
            }
        }
        catch { }
        return null;
    }

    private static ulong? ReadUInt64Property(uint devInst, DEVPROPKEY key)
    {
        uint size = 8;
        var buffer = new byte[8];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buffer, ref size, 0) != 0 || size < 8) return null;
        return BitConverter.ToUInt64(buffer, 0);
    }

    private static uint? ReadUInt32Property(uint devInst, DEVPROPKEY key)
    {
        uint size = 4;
        var buffer = new byte[4];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out _, buffer, ref size, 0) != 0 || size < 4) return null;
        return BitConverter.ToUInt32(buffer, 0);
    }

    private static string? ReadSetupDiString(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        if (SetupDiGetDevicePropertyW(set, ref data, ref key, out uint type, null, 0, out uint required, 0))
            return null;
        if (required == 0 || required > 4096) return null;
        var buffer = new byte[required];
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buffer, required, out required, 0)) return null;
        if (type != DevPropTypeString) return null;
        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static ulong? ReadSetupDiUInt64(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[8];
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out uint required, 0) ||
            required < 8)
            return null;
        return BitConverter.ToUInt64(buffer, 0);
    }

    private static uint? ReadSetupDiUInt32(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[4];
        if (!SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out uint required, 0) ||
            required < 4)
            return null;
        return BitConverter.ToUInt32(buffer, 0);
    }

    private static string? ReadSetupDiInstanceId(IntPtr set, ref SP_DEVINFO_DATA data)
    {
        var buffer = new byte[1024];
        if (SetupDiGetDeviceInstanceIdW(set, ref data, buffer, (uint)buffer.Length, out uint required) &&
            required > 0)
            return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid classGuid;
        public uint devInst;
        public IntPtr reserved;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint bufferLen, string? filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint bufferLen, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[]? propertyBuffer, ref uint propertyBufferSize, int flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
        ref DEVPROPKEY propertyKey, out uint propertyType, [Out] byte[]? propertyBuffer, uint propertyBufferSize,
        out uint requiredSize, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
        [Out] byte[] deviceInstanceId, uint deviceInstanceIdSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
}
