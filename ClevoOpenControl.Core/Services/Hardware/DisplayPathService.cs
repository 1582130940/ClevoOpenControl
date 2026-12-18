// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Reads the active display paths through QueryDisplayConfig (Windows 7+) and maps them to
/// adapter LUIDs. This detects whether a display is attached to a specific GPU without vendor
/// tools such as nvidia-smi, so it works for NVIDIA, AMD and Intel adapters alike.
/// </summary>
internal static class DisplayPathService
{
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const int ErrorInsufficientBuffer = 122;
    private const int DisplayConfigModeInfoSize = 64;

    /// <summary>Returns true when an active display path uses the adapter with the given LUID.</summary>
    public static bool? IsDisplayAttached(ulong? adapterLuid)
    {
        if (adapterLuid is null) return null;
        if (!TryGetActiveAdapterLuids(out var active)) return null;
        return active.Contains(adapterLuid.Value);
    }

    private static bool TryGetActiveAdapterLuids(out HashSet<ulong> activeLuids)
    {
        activeLuids = [];
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
                    return false;
                if (pathCount == 0) return true;
                if (pathCount > 1024 || modeCount > 4096) return false;

                var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                IntPtr modes = modeCount > 0
                    ? Marshal.AllocHGlobal((int)modeCount * DisplayConfigModeInfoSize)
                    : IntPtr.Zero;
                try
                {
                    uint returnedPaths = pathCount;
                    uint returnedModes = modeCount;
                    int result = QueryDisplayConfig(QdcOnlyActivePaths, ref returnedPaths, paths,
                        ref returnedModes, modes, IntPtr.Zero);
                    if (result == ErrorInsufficientBuffer) continue;
                    if (result != 0) return false;
                    for (int i = 0; i < returnedPaths; i++)
                    {
                        AddLuid(activeLuids, paths[i].sourceInfo.adapterId);
                        AddLuid(activeLuids, paths[i].targetInfo.adapterId);
                    }
                    return true;
                }
                finally
                {
                    if (modes != IntPtr.Zero) Marshal.FreeHGlobal(modes);
                }
            }
            return false;
        }
        catch { return false; }
    }

    private static void AddLuid(HashSet<ulong> set, LUID luid) =>
        set.Add(((ulong)(uint)luid.HighPart << 32) | luid.LowPart);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public int rotation;
        public int scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathInfoArray, ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray, IntPtr currentTopologyId);
}
