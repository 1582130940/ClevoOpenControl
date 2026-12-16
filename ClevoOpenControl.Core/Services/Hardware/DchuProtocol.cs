// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Safe wrapper around InsydeDCHU.dll. Resolution follows Colorful Control Center's
/// verified contract: prefer the DLL that ships beside CCDCHUService (the installed
/// AcpiBridge driver package) and validate the required exports before use.
/// Package calls use the 1025-byte output container required by SetDCHU_DataEx
/// because the DLL appends a copy of the first payload byte after the 256-byte packet.
/// </summary>
public static class DchuProtocol
{
    private const int AppSettingsCapacity = 4096;
    private const int PacketSize = 256;
    private const int ExOutputCapacity = 1025; // 0x40C: 256B payload + trailing copy + container padding

    private static readonly byte[] CapabilityRequestPrefix = [8];

    private delegate int GetIntegerFn(int cmd, ref int value);
    private delegate int GetBufferFn(int cmd, IntPtr buffer);
    private delegate int ReadSettingsFn(int page, int offset, int length, IntPtr buffer);
    private delegate int WriteSettingsFn(int page, int offset, int length, byte[] buffer);
    private delegate int SetDataFn(int cmd, byte[] buffer, int length);
    private delegate int SetDataExFn(int cmd, byte[] buffer, int length, IntPtr output);

    private static readonly object LoadGate = new();
    private static bool _loaded;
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
        if (_loaded) return _module != IntPtr.Zero;
        lock (LoadGate)
        {
            if (_loaded) return _module != IntPtr.Zero;
            _loaded = true;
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
                    _module = handle;
                    _loadedPath = candidate;
                    _getInteger = getInt;
                    _getBuffer = getBuf;
                    _readSettings = readApp;
                    _writeSettings = writeApp;
                    _setData = setData;
                    _setDataEx = setDataEx;
                    AppEnvironment.Log($"Loaded InsydeDCHU from {candidate} (packageEx={setDataEx is not null})");
                    return true;
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log($"InsydeDCHU candidate rejected: {candidate}", ex);
                    try { NativeLibrary.Free(handle); } catch { }
                }
            }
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

    // ---------------------------------------------------------------------
    // Compatibility read helpers
    // ---------------------------------------------------------------------
    public static bool TryGetBuffer(int cmd, out byte[] buffer)
    {
        buffer = new byte[PacketSize];
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getBuffer is null) return false;
        var native = IntPtr.Zero;
        try
        {
            native = AllocateOutput();
            lock (LoadGate)
            {
                int status = _getBuffer(cmd, native);
                if (status != cmd) return false;
                var raw = ReadOutput(native);
                // DLL copies the first byte after the 256-byte payload.
                if (raw[PacketSize] != raw[0]) return false;
                Array.Copy(raw, buffer, PacketSize);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Buffer({cmd}) unavailable", ex);
            return false;
        }
        finally { if (native != IntPtr.Zero) Marshal.FreeHGlobal(native); }
    }

    public static bool TryGetInteger(int cmd, out int value)
    {
        value = 0;
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getInteger is null) return false;
        try
        {
            lock (LoadGate)
            {
                int result = value;
                int status = _getInteger(cmd, ref result);
                // Verified contract: GetDCHU_Data_Integer echoes the payload; 0 means failure.
                if (status == 0 || status == cmd || status != result) return false;
                value = result;
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Integer({cmd}) unavailable", ex);
            return false;
        }
    }

    public static bool TryReadApp(int package, int subCommand, int length, out byte[] data)
    {
        data = new byte[Math.Max(1, length)];
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _readSettings is null) return false;
        var native = IntPtr.Zero;
        try
        {
            native = AllocateOutput();
            lock (LoadGate)
            {
                int status = _readSettings(package, subCommand, length, native);
                if (status != AppSettingsCapacity)
                {
                    data = new byte[Math.Max(1, length)];
                    return false;
                }
                var raw = ReadOutput(native);
                Array.Copy(raw, data, Math.Min(length, raw.Length));
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"ReadAppSettings({package},{subCommand}) unavailable", ex);
            return false;
        }
        finally { if (native != IntPtr.Zero) Marshal.FreeHGlobal(native); }
    }

    public static bool TryWriteApp(int package, int subCommand, byte[] payload)
    {
        if (AppEnvironment.IsSafeMode || payload.Length == 0 || !EnsureLoaded() || _writeSettings is null) return false;
        try
        {
            lock (LoadGate)
            {
                int status = _writeSettings(package, subCommand, payload.Length, payload);
                return status == 1;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"WriteAppSettings({package},{subCommand}) failed", ex);
            return false;
        }
    }

    public static bool TrySetData(int cmd, byte[] payload) => TrySetData(cmd, payload, payload.Length);

    public static bool TrySetData(int cmd, byte[] payload, int length)
    {
        if (AppEnvironment.IsSafeMode || payload.Length == 0 || length <= 0 || !EnsureLoaded() || _setData is null) return false;
        try
        {
            length = Math.Min(length, payload.Length);
            lock (LoadGate)
            {
                int status = _setData(cmd, payload, length);
                // 0 = transport failure; negative/Ones rejected (EC unavailable can return 0xFFFFFFFF).
                return status > 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_Data({cmd}) failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Clevo package command channel (SetDCHU_DataEx command 4). <paramref name="subCommand"/>
    /// is written into payload byte 0, matching CC's SetWMIPackageEx layout. Output is
    /// validated against the 1025-byte container copy so an unfilled output is rejected.
    /// </summary>
    public static bool TryPackage(int subCommand, byte[]? input, out byte[] output)
    {
        output = new byte[PacketSize];
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setDataEx is null) return false;
        var native = IntPtr.Zero;
        try
        {
            var inBuf = new byte[PacketSize];
            if (input is not null)
                Array.Copy(input, inBuf, Math.Min(input.Length, inBuf.Length));
            inBuf[0] = (byte)subCommand;
            native = AllocateOutput();
            lock (LoadGate)
            {
                int status = _setDataEx(4, inBuf, PacketSize, native);
                if (status != 4) return false;
                var raw = ReadOutput(native);
                if (raw[PacketSize] != raw[0]) return false;
                Array.Copy(raw, output, PacketSize);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_DataEx(4,{subCommand}) failed", ex);
            return false;
        }
        finally { if (native != IntPtr.Zero) Marshal.FreeHGlobal(native); }
    }

    /// <summary>
    /// Sends an already-built 256-byte packet through SetDCHU_DataEx(4, ...) without
    /// overwriting byte 0. FnKey's EC version query uses [1, batch, 0, 0, 0, 0, 222];
    /// its response is returned in bytes 1..5 (byte 0 is the transport status).
    /// </summary>
    public static bool TryPackageRaw(byte[] payload, out byte[] output)
    {
        output = new byte[PacketSize];
        if (AppEnvironment.IsSafeMode || payload.Length == 0 || !EnsureLoaded() || _setDataEx is null) return false;
        var native = IntPtr.Zero;
        try
        {
            var inBuf = new byte[PacketSize];
            Array.Copy(payload, inBuf, Math.Min(payload.Length, inBuf.Length));
            native = AllocateOutput();
            lock (LoadGate)
            {
                int status = _setDataEx(4, inBuf, PacketSize, native);
                if (status != 4) return false;
                var raw = ReadOutput(native);
                if (raw[PacketSize] != raw[0]) return false;
                Array.Copy(raw, output, PacketSize);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("SetDCHU_DataEx(4, raw packet) failed", ex);
            return false;
        }
        finally { if (native != IntPtr.Zero) Marshal.FreeHGlobal(native); }
    }

    /// <summary>
    /// Reads the EC firmware version string exactly like FnKey does: three package 222 packets
    /// with payload [1, batch, 0, 0, 0, 0, 222] return five ASCII bytes each, prefixed with "1.".
    /// </summary>
    public static bool TryReadEcVersion(out string version)
    {
        version = string.Empty;
        if (AppEnvironment.IsSafeMode)
        {
            version = "1.00.00";
            return true;
        }
        try
        {
            var bytes = new byte[24];
            for (int batch = 1; batch <= 3; batch++)
            {
                var payload = new byte[256];
                payload[0] = 1;
                payload[1] = (byte)batch;
                payload[6] = 222;
                if (!TryPackageRaw(payload, out var response)) return false;
                for (int i = 0; i < 5; i++) bytes[(batch - 1) * 5 + i] = response[1 + i];
            }
            string text = System.Text.Encoding.ASCII.GetString(bytes).Split('$')[0].Trim('\0', ' ');
            if (text.Length == 0 || text.Any(c => c < 0x20 || c > 0x7E)) return false;
            version = "1." + text;
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("EC version read failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Reads firmware Fn-lock support/state (package subcommand 24). Response byte 0 is
    /// 1 when Fn Lock is enabled, 2 when disabled, anything else means unsupported.
    /// </summary>
    public static bool TryReadFnLock(out bool supported, out bool locked)
    {
        supported = false;
        locked = false;
        if (AppEnvironment.IsSafeMode)
        {
            supported = true;
            locked = false;
            return true;
        }
        if (!TryPackage(24, null, out var response)) return false;
        if (response[0] is not (1 or 2)) return false;
        supported = true;
        locked = response[0] == 1;
        return true;
    }

    /// <summary>
    /// Live BIOS capability packet via SetDCHU_DataEx(4) with request byte 0 = 8.
    /// Matches upstream behavior: never trust the stale page-7 AppSettings cache.
    /// </summary>
    public static bool TryGetCapabilities(out byte[] capabilityPacket)
    {
        capabilityPacket = new byte[PacketSize];
        if (!TryPackage(8, CapabilityRequestPrefix, out var packet)) return false;
        if (packet.All(b => b == 0)) return false;
        // Known versions: 0.0 (legacy) or 1.0 (extended); other headers are rejected.
        if (!(packet[0] == 0 && packet[1] == 0) && !(packet[0] == 1 && packet[1] == 0)) return false;
        capabilityPacket = packet;
        return true;
    }

    private static IntPtr AllocateOutput()
    {
        var ptr = Marshal.AllocHGlobal(ExOutputCapacity);
        // Sentinel layout lets us detect an untouched output buffer reliably.
        var seed = new byte[ExOutputCapacity];
        Array.Fill(seed, (byte)0xA5);
        seed[PacketSize] = 0x5A;
        Marshal.Copy(seed, 0, ptr, seed.Length);
        return ptr;
    }

    private static byte[] ReadOutput(IntPtr ptr)
    {
        var raw = new byte[ExOutputCapacity];
        Marshal.Copy(ptr, raw, 0, raw.Length);
        return raw;
    }

    // Helpers for fixed-size writes.
    public static bool WriteAppByte(int package, int subCommand, byte value)
    {
        byte[] data = [value];
        return TryWriteApp(package, subCommand, data);
    }

    public static bool WriteAppBytes(int package, int subCommand, params byte[] value) =>
        TryWriteApp(package, subCommand, value);

    // CC 4.0 refers to many Application Settings by a 16-bit linear address (package = addr / 256, sub = addr % 256).
    public static bool TryReadAppLinear(int address, int length, out byte[] data) =>
        TryReadApp(address / 256, address % 256, length, out data);

    public static bool TryWriteAppLinear(int address, byte[] payload) =>
        TryWriteApp(address / 256, address % 256, payload);

    public static bool WriteAppLinearByte(int address, byte value)
    {
        byte[] data = [value];
        return TryWriteAppLinear(address, data);
    }

    public static bool WriteAppLinearBytes(int address, params byte[] value) =>
        TryWriteAppLinear(address, value);

    public static bool SetSubCommand(int cmd, int subCommand, uint value)
    {
        var data = new byte[4];
        data[0] = (byte)(value & 0xFF);
        data[1] = (byte)((value >> 8) & 0xFF);
        data[2] = (byte)((value >> 16) & 0xFF);
        data[3] = (byte)subCommand;
        return TrySetData(cmd, data);
    }
}
