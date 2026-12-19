// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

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
            if (_module != IntPtr.Zero) return true;
            long now = Environment.TickCount64;
            if (_loadAttempted && now < _loadRetryAfterTicks) return false;
            _loadAttempted = true;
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
            // Allow a later retry (for example after the driver package finishes installing).
            _loadRetryAfterTicks = now + 5000;
            AppEnvironment.Log("InsydeDCHU.dll not found or missing required exports");
            return false;
        }
    }

    private static T? GetExport<T>(IntPtr module, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(module, name, out var address)) return null;
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    /// <summary>
    /// Candidate order: the app's private DCHU folder (the full InsydeDCHU.dll extracted from the
    /// local OEM package at build/install time), then the CCDCHUService image directory from the
    /// Windows driver store. The Control Center installation folder is never used.
    /// Candidates providing SetDCHU_DataEx are preferred.
    /// </summary>
    private static IEnumerable<string> EnumerateCandidates()
    {
        var ordered = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!ordered.Contains(path, StringComparer.OrdinalIgnoreCase)) ordered.Add(path);
        }

        // 1. App-private DCHU directory (does not depend on Control Center being installed).
        Add(Path.Combine(AppContext.BaseDirectory, "DCHU", "InsydeDCHU.dll"));
        // 2. Installed CCDCHUService service image directory (driver store package).
        var serviceDir = ServiceDirectory();
        if (serviceDir is not null) Add(Path.Combine(serviceDir, "InsydeDCHU.dll"));
        // 3. Any acpibridge package under DriverStore (driver's own package directories).
        try
        {
            var repository = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "DriverStore", "FileRepository");
            if (Directory.Exists(repository))
            {
                foreach (var dir in Directory.EnumerateDirectories(repository, "acpi*.*")
                             .OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var path = Path.Combine(dir, "InsydeDCHU.dll");
                    if (File.Exists(path)) Add(path);
                }
            }
        }
        catch { }
        // 4. Legacy app-local copies, if any.
        Add(Path.Combine(AppContext.BaseDirectory, "InsydeDCHU.dll"));
        Add(Path.Combine(AppContext.BaseDirectory, "Native", "InsydeDCHU.dll"));

        var withEx = new List<string>();
        var withoutEx = new List<string>();
        foreach (var path in ordered)
        {
            if (!File.Exists(path)) continue;
            if (HasExport(path, "SetDCHU_DataEx")) withEx.Add(path);
            else withoutEx.Add(path);
        }
        return withEx.Concat(withoutEx);
    }

    private static string? ServiceDirectory()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\CCDCHUService");
            var image = key?.GetValue("ImagePath")?.ToString();
            if (!string.IsNullOrWhiteSpace(image))
            {
                image = image.Trim().Trim('"');
                if (image.StartsWith(@"\??\", StringComparison.Ordinal)) image = image[4..];
                if (image.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                    image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), image[@"\SystemRoot\".Length..]);
                image = Environment.ExpandEnvironmentVariables(image);
                var dir = Path.GetDirectoryName(image);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
        }
        catch { }
        return null;
    }

    private static bool HasExport(string path, string export)
    {
        if (!NativeLibrary.TryLoad(path, out var handle)) return false;
        try { return NativeLibrary.TryGetExport(handle, export, out _); }
        finally { try { NativeLibrary.Free(handle); } catch { } }
    }

}
