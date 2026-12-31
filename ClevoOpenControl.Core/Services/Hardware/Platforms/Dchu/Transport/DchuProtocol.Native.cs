// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

public static partial class DchuProtocol
{
    private delegate int GetIntegerFn(int cmd, ref int value);
    private delegate int GetBufferFn(int cmd, IntPtr buffer);
    private delegate int ReadSettingsFn(int page, int offset, int length, IntPtr buffer);
    private delegate int WriteSettingsFn(int page, int offset, int length, byte[] buffer);
    private delegate int SetDataFn(int cmd, byte[] buffer, int length);
    private delegate int SetDataExFn(int cmd, byte[] buffer, int length, IntPtr output);

    private static readonly object LoadGate = new();
    private static bool _loadAttempted;
    private static long _loadRetryAfterTicks;
    private static IntPtr _module;
    private static DchuAcpiBridge? _directBridge;
    private static bool _remoteLoaded;
    private static string? _loadedPath;
    private static GetIntegerFn? _getInteger;
    private static GetBufferFn? _getBuffer;
    private static ReadSettingsFn? _readSettings;
    private static WriteSettingsFn? _writeSettings;
    private static SetDataFn? _setData;
    private static SetDataExFn? _setDataEx;

    public static string? LoadedPath => _loadedPath;
    public static bool HasPackageChannel => _setDataEx is not null;

    private static bool EnsureLoaded()
    {
        lock (LoadGate)
        {
            if (_module != IntPtr.Zero || _directBridge is not null) return true;
            if (CoreServiceClient.IsActive)
            {
                if (_remoteLoaded) return true;
                if (!CoreServiceClient.TryGetDchuInfo(out bool loaded, out bool hasPackage, out string path)) return false;
                if (!loaded) return false;
                _getInteger = RemoteGetInteger;
                _getBuffer = RemoteGetBuffer;
                _readSettings = RemoteReadSettings;
                _writeSettings = RemoteWriteSettings;
                _setData = RemoteSetData;
                _setDataEx = hasPackage ? RemoteSetDataEx : null;
                _remoteLoaded = true;
                _loadedPath = string.IsNullOrWhiteSpace(path) ? "core service" : path;
                return true;
            }
            // Once the core service has owned DCHU in this UI process, a temporary pipe
            // disconnect must fail closed instead of loading the DLL into the UI process.
            if (_remoteLoaded || CoreServiceClient.EverActive) return false;
            long now = Environment.TickCount64;
            if (_loadAttempted && now < _loadRetryAfterTicks) return false;
            _loadAttempted = true;
            // Prefer direct AcpiBridge.sys IOCTL (0x322400 / 0x32240C) without InsydeDCHU.dll.
            if (DchuAcpiBridge.TryDiscover() is { } bridge)
            {
                _directBridge = bridge;
                _getInteger = bridge.GetInteger;
                _getBuffer = bridge.GetBuffer;
                _readSettings = bridge.ReadSettings;
                _writeSettings = bridge.WriteSettings;
                _setData = bridge.SetData;
                _setDataEx = bridge.SetDataEx;
                _loadedPath = "AcpiBridge IOCTL (direct)";
                return true;
            }
            foreach (var candidate in EnumerateCandidates())
            {
                if (!File.Exists(candidate)) continue;
                if (!NativeLibrary.TryLoad(candidate, out var handle)) continue;
                try
                {
                    var getInt = GetExport<GetIntegerFn>(handle, "GetDCHU_Data_Integer");
                    var getBuf = GetExport<GetBufferFn>(handle, "GetDCHU_Data_Buffer");
                    var readApp = GetExport<ReadSettingsFn>(handle, "ReadAppSettings");
                    var writeApp = GetExport<WriteSettingsFn>(handle, "WriteAppSettings");
                    var setData = GetExport<SetDataFn>(handle, "SetDCHU_Data");
                    if (getInt is null || getBuf is null || readApp is null || writeApp is null || setData is null)
                    {
                        NativeLibrary.Free(handle);
                        continue;
                    }
                    var setDataEx = GetExport<SetDataExFn>(handle, "SetDCHU_DataEx");
                    if (setDataEx is null)
                        AppEnvironment.Log($"InsydeDCHU has no SetDCHU_DataEx; package features disabled: {candidate}");
                    _getInteger = getInt;
                    _getBuffer = getBuf;
                    _readSettings = readApp;
                    _writeSettings = writeApp;
                    _setData = setData;
                    _setDataEx = setDataEx;
                    _loadedPath = candidate;
                    _module = handle;
                    return true;
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log($"InsydeDCHU candidate rejected: {candidate}", ex);
                    try { NativeLibrary.Free(handle); } catch { }
                }
            }
            // Allow a later retry if the private DCHU payload appears (for example after reinstall).
            _loadRetryAfterTicks = now + 5000;
            AppEnvironment.Log("InsydeDCHU.dll not found or missing required exports");
            return false;
        }
    }


    private static int RemoteGetInteger(int cmd, ref int value)
    {
        int result = value;
        int status = CoreServiceClient.DchuGetInteger(cmd, ref result);
        value = result;
        return status;
    }

    private static int RemoteGetBuffer(int cmd, IntPtr buffer) => CoreServiceClient.DchuGetBuffer(cmd, buffer);

    private static int RemoteReadSettings(int page, int offset, int length, IntPtr buffer) =>
        CoreServiceClient.DchuReadSettings(page, offset, length, buffer);

    private static int RemoteWriteSettings(int page, int offset, int length, byte[] buffer) =>
        CoreServiceClient.DchuWriteSettings(page, offset, length, buffer);

    private static int RemoteSetData(int cmd, byte[] buffer, int length) =>
        CoreServiceClient.DchuSetData(cmd, buffer, length);

    private static int RemoteSetDataEx(int cmd, byte[] buffer, int length, IntPtr output) =>
        CoreServiceClient.DchuSetDataEx(cmd, buffer, length, output);

    private static T? GetExport<T>(IntPtr module, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(module, name, out var address)) return null;
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    /// <summary>
    /// Only app-private copies are candidates. The InsydeDCHU.dll inside the AcpiBridge1 driver
    /// package is an older build without SetDCHU_DataEx and belongs to the installed CCDCHUService;
    /// the app never loads it, so the driver copy is installation-only.
    /// </summary>
    private static IEnumerable<string> EnumerateCandidates()
    {
        var ordered = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!ordered.Contains(path, StringComparer.OrdinalIgnoreCase)) ordered.Add(path);
        }

        // 1. App-private DCHU directory (package-capable build bundled with the app).
        Add(Path.Combine(AppContext.BaseDirectory, "DCHU", "InsydeDCHU.dll"));
        // 2. Legacy app-local copies, if any.
        Add(Path.Combine(AppContext.BaseDirectory, "InsydeDCHU.dll"));
        Add(Path.Combine(AppContext.BaseDirectory, "Native", "InsydeDCHU.dll"));
        return ordered;
    }

}
