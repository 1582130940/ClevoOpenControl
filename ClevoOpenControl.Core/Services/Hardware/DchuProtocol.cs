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
/// Every call is fenced: command/sub-command allow-lists, payload size and range checks,
/// duplicate suppression, and sliding-window read/write rate limits run before the DLL call.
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
    // Central EC fence. Every DCHU call is serialized by LoadGate; mutating calls additionally
    // pass command allow-lists, payload range checks, duplicate suppression and sliding-window
    // rate limits. The caps are far above normal polling but stop runaway loops before they can
    // flood the EC command channel.
    private const int MaxCommandWritesPerWindow = 200;
    private const int MaxCommandReadsPerWindow = 1200;
    private const int MaxAppWritesPerWindow = 600;
    private const long FenceWindowMs = 10_000;
    private const long CommandWriteCooldownMs = 2_000;
    private const long CommandReadCooldownMs = 1_000;
    private const long AppWriteCooldownMs = 1_000;
    private static readonly Queue<long> CommandWriteTicks = new();
    private static readonly Queue<long> CommandReadTicks = new();
    private static readonly Queue<long> AppWriteTicks = new();
    private static long _commandWriteBlockedUntil;
    private static long _commandReadBlockedUntil;
    private static long _appWriteBlockedUntil;
    private static long _lastFenceLog;
    private static readonly Dictionary<string, (uint Hash, long Tick)> RecentMutations = new();
    private static readonly Dictionary<string, byte[]> RecentPackageOutputs = new(StringComparer.Ordinal);
    private static string _lastMutationKey = string.Empty;
    private static readonly Dictionary<(int Page, int Offset), (byte[] Data, long Tick)> RecentAppWrites = new();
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

    /// <summary>Must be called while holding LoadGate.</summary>
    private static bool AllowWindowLocked(Queue<long> ticks, int max, long windowMs,
        ref long blockedUntil, long cooldownMs, string label)
    {
        long now = Environment.TickCount64;
        if (now < blockedUntil)
        {
            if (now - _lastFenceLog >= 1_000)
            {
                _lastFenceLog = now;
                AppEnvironment.Log($"EC fence: {label} cooling down");
            }
            return false;
        }
        while (ticks.Count > 0 && now - ticks.Peek() >= windowMs)
            ticks.Dequeue();
        if (ticks.Count >= max)
        {
            blockedUntil = now + cooldownMs;
            if (now - _lastFenceLog >= 1_000)
            {
                _lastFenceLog = now;
                AppEnvironment.Log($"EC fence: {label} exceeded {max} calls in {windowMs / 1000} s; blocking {cooldownMs / 1000} s");
            }
            return false;
        }
        ticks.Enqueue(now);
        return true;
    }

    private static bool AllowCommandWriteLocked() =>
        AllowWindowLocked(CommandWriteTicks, MaxCommandWritesPerWindow, FenceWindowMs,
            ref _commandWriteBlockedUntil, CommandWriteCooldownMs, "command writes");

    private static bool AllowCommandReadLocked() =>
        AllowWindowLocked(CommandReadTicks, MaxCommandReadsPerWindow, FenceWindowMs,
            ref _commandReadBlockedUntil, CommandReadCooldownMs, "command reads");

    private static bool AllowAppWriteLocked() =>
        AllowWindowLocked(AppWriteTicks, MaxAppWritesPerWindow, FenceWindowMs,
            ref _appWriteBlockedUntil, AppWriteCooldownMs, "AppSettings writes");

    /// <summary>Must be called while holding LoadGate. Returns true when the same write was just applied.</summary>
    private static bool IsDuplicateMutationLocked(string key, uint hash, int duplicateWindowMs)
    {
        long now = Environment.TickCount64;
        if (RecentMutations.TryGetValue(key, out var last) &&
            last.Hash == hash && now - last.Tick < duplicateWindowMs)
        {
            return true;
        }
        return false;
    }

    /// <summary>Must be called while holding LoadGate after the native call succeeded.</summary>
    private static void RecordMutationLocked(string key, uint hash)
    {
        // Duplicate suppression only covers two identical consecutive commands. Any different
        // mutation in between (for example restoring auto before a manual duty) clears history
        // so a needed state-changing command is never skipped.
        if (!string.Equals(_lastMutationKey, key, StringComparison.Ordinal))
        {
            RecentMutations.Clear();
            RecentPackageOutputs.Clear();
            _lastMutationKey = key;
        }
        if (RecentMutations.Count > 256)
        {
            RecentMutations.Clear();
            RecentPackageOutputs.Clear();
        }
        RecentMutations[key] = (hash, Environment.TickCount64);
    }

    private static uint HashPayload(int seed, byte[] data, int length)
    {
        uint hash = unchecked((uint)seed * 2166136261u);
        for (int i = 0; i < length; i++)
        {
            hash ^= data[i];
            hash = unchecked(hash * 16777619u);
        }
        return hash;
    }

    private static bool ValidateAppRange(int page, int offset, int length)
    {
        int pageCount = AppSettingsCapacity / PacketSize;
        if (page < 0 || page >= pageCount) return false;
        if (offset < 0 || offset >= PacketSize) return false;
        if (length <= 0 || length > PacketSize) return false;
        return offset + length <= PacketSize;
    }

    private static bool ValidateLinearRange(int address, int length)
    {
        if (address < 0 || address >= AppSettingsCapacity) return false;
        if (length <= 0 || length > PacketSize) return false;
        return address % PacketSize + length <= PacketSize;
    }

    private static bool ValidateSetData(int cmd, byte[] payload, int length)
    {
        if (length <= 0 || length > PacketSize || length != payload.Length) return false;
        uint value = length >= 4
            ? (uint)(payload[0] | (payload[1] << 8) | (payload[2] << 16))
            : 0;
        byte sub = length >= 4 ? payload[3] : (byte)0;
        switch (cmd)
        {
            case 4:
                // PK04(1) manual fan duty packet, EC command 0xC1.
                if (length != PacketSize) return false;
                if (payload[0] != 1 || payload[1] is < 1 or > 4 || payload[6] != 0xC1) return false;
                for (int i = 3; i < PacketSize; i++)
                    if (i != 6 && payload[i] != 0) return false;
                return true;
            case 34:
                // SetCCD (camera): 4-byte little-endian 0/1, sub-command 0.
                return length == 4 && sub == 0 && value <= 1;
            case 103:
                // Legacy keyboard RGB/15-color controller packet. Only the controller's known
                // sub-commands are accepted; the payload is a 24-bit value.
                if (length != 4) return false;
                return sub is 0xE0 or 0xF0 or 0xF1 or 0xF2 or 0xF4 or 0x70 or 0x10 or 0x33 or 0xB0 or 0x80 or 0xA0;
            case 121:
                // P001 system-control channel: only the commands this app uses.
                if (length != 4) return false;
                return sub switch
                {
                    1 => value is 0 or 1 or 2 or 5 or 6,              // fan mode D7
                    14 => value <= 255,                               // fan offset raw percent
                    24 => value == 0 || ((value & 0xFF) == 0xFF && (value >> 8) is >= 5 and <= 43200), // sleep timer
                    25 => value <= 0xFF && (value & ~0xC3u) == 0,     // power mode + turbo/DTT bits
                    _ => false,
                };
            case 0x69:
                // Return fan channels to firmware automatic control: bitmask bits 0..3 only.
                if (length != 4) return false;
                return value is >= 1 and <= 0x0F;
            default:
                return false;
        }
    }

    private static bool IsAllowedPackage(int subCommand) => subCommand is
        1 or 8 or 21 or 22 or 24 or 25 or 30 or 31 or 40 or 41 or 42 or 43 or 44 or 54 or 55;

    private static bool IsMutatingPackage(int subCommand) => subCommand is
        22 or 25 or 31 or 41 or 43 or 44 or 54 or 55;

    private static int PackageDuplicateWindow(int subCommand) => subCommand switch
    {
        22 => 500,
        31 => 300,
        41 or 43 => 300,
        25 => 50,
        44 => 30,
        54 or 55 => 100,
        _ => 50,
    };

    private static bool IsAbsentTable(byte[] data, int offset)
    {
        for (int i = 0; i < 112; i++)
            if (data[offset + i] != 0) return false;
        return true;
    }

    private static bool ValidateFanTableBlock(byte[] data, int offset)
    {
        if (offset < 0 || offset + 112 > data.Length) return false;
        if (data[offset] == 0) return IsAbsentTable(data, offset);
        int maxRpm = (data[offset + 10] << 8) | data[offset + 11];
        if (maxRpm <= 0 || maxRpm > 20000) return false;
        int previousTemp = -1;
        for (int j = 0; j < 10; j++)
        {
            int temp = data[offset + 32 + j];
            if (temp > 100 || temp <= previousTemp) return false;
            if (data[offset + 22 + j] > 100) return false;
            int fallingRpm = (data[offset + 42 + j * 2] << 8) | data[offset + 43 + j * 2];
            int risingRpm = (data[offset + 62 + j * 2] << 8) | data[offset + 63 + j * 2];
            if (fallingRpm > maxRpm || risingRpm > maxRpm) return false;
            previousTemp = temp;
        }
        return true;
    }

    private static bool ValidateFanTablePair(byte[] data)
    {
        bool firstAbsent = IsAbsentTable(data, 16);
        bool secondAbsent = IsAbsentTable(data, 128);
        if (firstAbsent && secondAbsent) return false;
        return ValidateFanTableBlock(data, 16) && ValidateFanTableBlock(data, 128);
    }

    private static bool ValidatePackageInput(int subCommand, byte[]? input)
    {
        if (!IsAllowedPackage(subCommand)) return false;
        if (input is not null && input.Length > PacketSize) return false;
        switch (subCommand)
        {
            case 22:
                return input is { Length: >= 2 } && input[1] is >= 1 and <= 4;
            case 25:
                return input is { Length: >= 6 } &&
                       input[1] is >= 1 and <= 2 &&
                       input[2] is >= 1 and <= 2 &&
                       input[3] is >= 1 and <= 2;
            case 31:
                return input is { Length: >= 4 } &&
                       input[1] <= 1 &&
                       input[2] is >= 1 and <= 100 &&
                       input[3] is >= 1 and <= 100 &&
                       input[2] < input[3];
            case 41:
            case 43:
                return input is { Length: 256 } && ValidateFanTablePair(input);
            case 44:
                return input is { Length: >= 37 } &&
                       input[1] is >= 1 and <= 7 &&
                       input[2] is >= 1 and <= 3 &&
                       input[16] <= 4;
            case 55:
                return input is { Length: >= 2 } && input[1] is 0 or 8;
            default:
                return true;
        }
    }

    private static bool IsEcVersionRequest(byte[] payload)
    {
        if (payload.Length != PacketSize) return false;
        if (payload[0] != 1 || payload[1] is < 1 or > 3 || payload[6] != 222) return false;
        for (int i = 0; i < PacketSize; i++)
            if (i != 0 && i != 1 && i != 6 && payload[i] != 0) return false;
        return true;
    }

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

    // ---------------------------------------------------------------------
    // Compatibility read helpers
    // ---------------------------------------------------------------------
    public static bool TryGetBuffer(int cmd, out byte[] buffer)
    {
        buffer = new byte[PacketSize];
        if (cmd is not (12 or 13 or 18))
        {
            AppEnvironment.Log($"EC fence: GetDCHU_Data_Buffer({cmd}) is not an allowed read command");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getBuffer is null) return false;
        var native = IntPtr.Zero;
        try
        {
            native = AllocateOutput();
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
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
        if (cmd is not (16 or 82 or 96 or 122))
        {
            AppEnvironment.Log($"EC fence: GetDCHU_Data_Integer({cmd}) is not an allowed read command");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getInteger is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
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
        data = [];
        if (!ValidateAppRange(package, subCommand, length))
        {
            AppEnvironment.Log($"EC fence: ReadAppSettings({package},{subCommand},{length}) out of range");
            return false;
        }
        data = new byte[length];
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _readSettings is null) return false;
        var native = IntPtr.Zero;
        try
        {
            native = AllocateOutput();
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
                int status = _readSettings(package, subCommand, length, native);
                if (status != AppSettingsCapacity)
                {
                    data = new byte[length];
                    return false;
                }
                var raw = ReadOutput(native);
                Array.Copy(raw, data, length);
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
        if (payload is null || !ValidateAppRange(package, subCommand, payload.Length))
        {
            AppEnvironment.Log($"EC fence: WriteAppSettings({package},{subCommand}) out of range");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _writeSettings is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowAppWriteLocked()) return false;
                long now = Environment.TickCount64;
                var key = (package, subCommand);
                if (RecentAppWrites.TryGetValue(key, out var last) &&
                    now - last.Tick < 50 && last.Data.AsSpan().SequenceEqual(payload))
                    return true;
                int status = _writeSettings(package, subCommand, payload.Length, payload);
                if (status == 1)
                {
                    if (RecentAppWrites.Count > 256) RecentAppWrites.Clear();
                    RecentAppWrites[key] = (payload.ToArray(), now);
                }
                return status == 1;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"WriteAppSettings({package},{subCommand}) failed", ex);
            return false;
        }
    }

    public static bool TrySetData(int cmd, byte[]? payload) => TrySetData(cmd, payload, payload?.Length ?? 0);

    public static bool TrySetData(int cmd, byte[]? payload, int length)
    {
        if (payload is null || !ValidateSetData(cmd, payload, length))
        {
            AppEnvironment.Log($"EC fence: SetDCHU_Data({cmd}, len={length}) rejected by command/payload validation");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setData is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandWriteLocked()) return false;
                string key = cmd switch
                {
                    4 => $"pk04:{payload[1]}",
                    103 => $"kb103:{payload[3]:X2}",
                    121 => $"sys121:{payload[3]}",
                    34 => "cmd34",
                    0x69 => "cmd69",
                    _ => $"cmd{cmd}",
                };
                int duplicateWindow = cmd switch
                {
                    4 => 80,
                    103 => 15,
                    121 => 40,
                    34 => 100,
                    0x69 => 60,
                    _ => 50,
                };
                uint hash = HashPayload(cmd, payload, length);
                if (IsDuplicateMutationLocked(key, hash, duplicateWindow)) return true;
                int status = _setData(cmd, payload, length);
                // 0 = transport failure; negative/Ones rejected (EC unavailable can return 0xFFFFFFFF).
                if (status > 0)
                {
                    RecordMutationLocked(key, hash);
                    return true;
                }
                return false;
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
        if (subCommand < 0 || subCommand > 255 || !ValidatePackageInput(subCommand, input))
        {
            AppEnvironment.Log($"EC fence: package {subCommand} rejected by command/payload validation");
            return false;
        }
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
                uint packageHash = 0;
                string packageKey = string.Empty;
                if (IsMutatingPackage(subCommand))
                {
                    if (!AllowCommandWriteLocked()) return false;
                    packageKey = $"pkg:{subCommand}";
                    packageHash = HashPayload(subCommand, inBuf, PacketSize);
                    if (IsDuplicateMutationLocked(packageKey, packageHash, PackageDuplicateWindow(subCommand)))
                    {
                        if (RecentPackageOutputs.TryGetValue(packageKey, out var cached) && cached.Length == PacketSize)
                            Array.Copy(cached, output, PacketSize);
                        return true;
                    }
                }
                else if (!AllowCommandReadLocked())
                {
                    return false;
                }
                int status = _setDataEx(4, inBuf, PacketSize, native);
                if (status != 4) return false;
                var raw = ReadOutput(native);
                if (raw[PacketSize] != raw[0]) return false;
                Array.Copy(raw, output, PacketSize);
                if (IsMutatingPackage(subCommand))
                {
                    RecordMutationLocked(packageKey, packageHash);
                    RecentPackageOutputs[packageKey] = output.ToArray();
                }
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
        if (!IsEcVersionRequest(payload))
        {
            AppEnvironment.Log("EC fence: raw package request is not the allowed EC version query");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setDataEx is null) return false;
        var native = IntPtr.Zero;
        try
        {
            var inBuf = new byte[PacketSize];
            Array.Copy(payload, inBuf, Math.Min(payload.Length, inBuf.Length));
            native = AllocateOutput();
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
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
    public static bool TryReadAppLinear(int address, int length, out byte[] data)
    {
        data = [];
        if (!ValidateLinearRange(address, length))
        {
            AppEnvironment.Log($"EC fence: ReadAppSettings linear {address}+{length} out of range");
            return false;
        }
        return TryReadApp(address / PacketSize, address % PacketSize, length, out data);
    }

    public static bool TryWriteAppLinear(int address, byte[] payload)
    {
        if (payload is null || !ValidateLinearRange(address, payload.Length))
        {
            AppEnvironment.Log($"EC fence: WriteAppSettings linear {address} out of range");
            return false;
        }
        return TryWriteApp(address / PacketSize, address % PacketSize, payload);
    }

    public static bool WriteAppLinearByte(int address, byte value)
    {
        byte[] data = [value];
        return TryWriteAppLinear(address, data);
    }

    public static bool WriteAppLinearBytes(int address, params byte[] value) =>
        TryWriteAppLinear(address, value);

    public static bool SetSubCommand(int cmd, int subCommand, uint value)
    {
        if (cmd <= 0 || subCommand is < 0 or > 255 || value > 0xFFFFFFu)
        {
            AppEnvironment.Log($"EC fence: SetSubCommand({cmd},{subCommand},0x{value:X}) out of range");
            return false;
        }
        var data = new byte[4];
        data[0] = (byte)(value & 0xFF);
        data[1] = (byte)((value >> 8) & 0xFF);
        data[2] = (byte)((value >> 16) & 0xFF);
        data[3] = (byte)subCommand;
        return TrySetData(cmd, data);
    }
}
