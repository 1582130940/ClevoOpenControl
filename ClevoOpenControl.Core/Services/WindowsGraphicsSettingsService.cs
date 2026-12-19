// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Hardware-accelerated GPU scheduling (HAGS) state and toggle. Reads the live WDDM 2.7
/// adapter capability through D3DKMT (falling back to HwSchMode) and writes the standard
/// HwSchMode registry value, which takes effect after a restart.
/// </summary>
public static class WindowsGraphicsSettingsService
{
    private const string GraphicsDriversKey = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";

    private readonly record struct HagsCaps(bool Supported, bool Enabled);
    private static readonly Lazy<HagsCaps?> AdapterCaps = new(QueryAdapterHagsCaps);

    /// <summary>
    /// HAGS requires Windows 10 version 2004 (WDDM 2.7) and a driver whose adapter reports the
    /// WDDM 2.7 hardware scheduling capability. Both are checked before showing the toggle.
    /// </summary>
    public static bool IsSupported =>
        AppEnvironment.IsSafeMode ||
        (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
         AdapterCaps.Value is { Supported: true });

    /// <summary>Returns the configured HAGS state from HwSchMode, or the live driver state when unset.</summary>
    public static bool TryReadHags(out bool enabled)
    {
        if (AppEnvironment.IsSafeMode)
        {
            enabled = true;
            return true;
        }
        enabled = false;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(GraphicsDriversKey);
            if (key?.GetValue("HwSchMode") is { } raw)
            {
                enabled = Convert.ToInt32(raw) == 2;
                return true;
            }
        }
        catch { }
        if (AdapterCaps.Value is { } caps)
        {
            enabled = caps.Enabled;
            return true;
        }
        return false;
    }

    public static bool SetHags(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!IsSupported) return false;
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(GraphicsDriversKey);
            key.SetValue("HwSchMode", enabled ? 2 : 1, RegistryValueKind.DWord);
            using var verify = Registry.LocalMachine.OpenSubKey(GraphicsDriversKey);
            return Convert.ToInt32(verify?.GetValue("HwSchMode") ?? 0) == (enabled ? 2 : 1);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("HAGS setting failed", ex);
            return false;
        }
    }

    // WDDM 2.7 caps: bit0 = hardware scheduling supported, bit1 = currently enabled.
    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint hAdapter;
        public uint LuidLow;
        public int LuidHigh;
        public uint NumOfSources;
        public int PresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public int Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 args);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO args);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER args);

    private static HagsCaps? QueryAdapterHagsCaps()
    {
        try
        {
            var probe = new D3DKMT_ENUMADAPTERS2();
            int probeStatus = D3DKMTEnumAdapters2(ref probe);
            if (probe.NumAdapters == 0) return null;
            if (probeStatus != 0 && probe.NumAdapters > 64) return null;
            int capacity = (int)Math.Min(probe.NumAdapters, 64u);
            if (capacity <= 0) return null;
            int size = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
            var args = new D3DKMT_ENUMADAPTERS2
            {
                NumAdapters = (uint)capacity,
                pAdapters = Marshal.AllocHGlobal(checked(size * capacity)),
            };
            try
            {
                if (D3DKMTEnumAdapters2(ref args) != 0) return null;
                int count = (int)Math.Min(args.NumAdapters, (uint)capacity);
                bool found = false, supported = false, enabled = false;
                for (int i = 0; i < count; i++)
                {
                    var adapter = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(IntPtr.Add(args.pAdapters, i * size));
                    IntPtr data = Marshal.AllocHGlobal(4);
                    try
                    {
                        Marshal.WriteInt32(data, 0);
                        var query = new D3DKMT_QUERYADAPTERINFO
                        {
                            hAdapter = adapter.hAdapter,
                            Type = 70, // KMTQAITYPE_WDDM_2_7_CAPS
                            pPrivateDriverData = data,
                            PrivateDriverDataSize = 4,
                        };
                        if (D3DKMTQueryAdapterInfo(ref query) == 0)
                        {
                            int flags = Marshal.ReadInt32(data);
                            if ((flags & 1) != 0)
                            {
                                found = true;
                                supported = true;
                                if ((flags & 2) != 0) enabled = true;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(data);
                        var close = new D3DKMT_CLOSEADAPTER { hAdapter = adapter.hAdapter };
                        D3DKMTCloseAdapter(ref close);
                    }
                }
                return found ? new HagsCaps(supported, enabled) : null;
            }
            finally { Marshal.FreeHGlobal(args.pAdapters); }
        }
        catch { return null; }
    }
}
