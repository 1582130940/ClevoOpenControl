// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>A single CfgMgr32 snapshot. Null means the query failed, not an empty bus.</summary>
public sealed class BridgeInventory
{
    private readonly Dictionary<string, string[]> _instances;
    public IReadOnlyList<string> DeviceIds { get; }
    public bool Supported => DeviceIds.Count != 0;

    private BridgeInventory(IEnumerable<string> instances)
    {
        var all = instances.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _instances = ClevoHardware.CoreAcpiIds.ToDictionary(id => id,
            id => all.Where(instance => instance.Length > id.Length + 1 &&
                instance.StartsWith(id + @"\", StringComparison.OrdinalIgnoreCase)).ToArray(),
            StringComparer.OrdinalIgnoreCase);
        DeviceIds = ClevoHardware.CoreAcpiIds.Where(id => _instances[id].Length > 0).ToArray();
    }

    public IReadOnlyList<string> Instances(string deviceId) => _instances.GetValueOrDefault(deviceId) ?? [];

    internal static BridgeInventory? FromInstances(IEnumerable<string>? instances) =>
        instances is null ? null : new BridgeInventory(instances);

    public static BridgeInventory? Detect() => FromInstances(PresentDevices("ACPI"));

    public static string[]? PresentDevices(string enumerator)
    {
        if (AppEnvironment.IsSafeMode) return null;
        const uint flags = 0x100 | 0x1; // CM_GETIDLIST_FILTER_PRESENT | ENUMERATOR
        for (int attempt = 0; attempt < 2; ++attempt)
        {
            if (CM_Get_Device_ID_List_SizeW(out uint length, enumerator, flags) != 0 || length is 0 or > 1048576)
                return null;
            var buffer = new char[length];
            int status = CM_Get_Device_ID_ListW(enumerator, buffer, length, flags);
            if (status == 0x1A) continue; // CR_BUFFER_SMALL during a device change
            if (status != 0) return null;
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return null;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
}
