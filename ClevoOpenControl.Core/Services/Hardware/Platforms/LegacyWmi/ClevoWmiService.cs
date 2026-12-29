// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Management;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy Clevo CLEVO_GET WMI interface (ACPI\PNP0C14): fan telemetry, fan modes, four-point
/// curves, keyboard LED and white-keyboard brightness used by Control Center 2.0 era AMI/Insyde
/// platforms when DCHU is unavailable. Every call is late-bound and failures return false, so
/// unsupported models stay hidden.
/// </summary>
public static class ClevoWmiService
{
    private static readonly object Gate = new();
    private const int MaxWmiWritesPerWindow = 30;
    private const long WmiWindowMs = 10_000;
    private static readonly Queue<long> WmiWriteTicks = new();
    private static long _wmiWriteBlockedUntil;
    private static long _lastWmiWriteLog;
    private static bool _checked;
    private static string? _instancePath;
    private static HashSet<string>? _methods;
    private static int? _legacyFanMask;

    public static bool IsAvailable()
    {
        if (AppEnvironment.IsSafeMode) return false;
        lock (Gate)
        {
            if (_checked) return _instancePath is not null;
            _checked = true;
            try
            {
                using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM CLEVO_GET");
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
                {
                    string? path = obj.Path?.RelativePath;
                    if (string.IsNullOrWhiteSpace(path)) path = obj["__RELPATH"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        _instancePath = path;
                        break;
                    }
                }
            }
            catch { _instancePath = null; }
            return _instancePath is not null;
        }
    }

    private static ManagementObject? CreateInstance()
    {
        if (_instancePath is null) return null;
        try { return new ManagementObject("root\\WMI", _instancePath, null); }
        catch { return null; }
    }

    internal static bool HasMethod(string method)
    {
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        lock (Gate)
        {
            if (_methods is not null) return _methods.Contains(method);
            var methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var cls = new ManagementClass("root\\WMI", "CLEVO_GET", null);
                cls.Get();
                foreach (MethodData item in cls.Methods)
                    if (!string.IsNullOrWhiteSpace(item.Name)) methods.Add(item.Name);
            }
            catch { }
            _methods = methods;
            return _methods.Contains(method);
        }
    }

    private static bool TryInvokeRaw(string method, uint? argument, byte[]? bytesArgument, out object? data)
    {
        data = null;
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        try
        {
            using var instance = CreateInstance();
            if (instance is null) return false;
            ManagementBaseObject? inParams = null;
            ManagementBaseObject? outParams = null;
            try
            {
                if (bytesArgument is not null)
                {
                    inParams = instance.GetMethodParameters(method);
                    if (inParams is null) return false;
                    inParams["Bytes"] = bytesArgument;
                }
                else if (argument.HasValue)
                {
                    inParams = instance.GetMethodParameters(method);
                    if (inParams is null) return false;
                    inParams["Data"] = argument.Value;
                }
                outParams = inParams is null
                    ? instance.InvokeMethod(method, null, null)
                    : instance.InvokeMethod(method, inParams, null);
                data = outParams?.Properties["Data"]?.Value;
                return true;
            }
            finally
            {
                outParams?.Dispose();
                inParams?.Dispose();
            }
        }
        catch (Exception ex) when (ex is ManagementException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
        catch { return false; }
    }

    private static bool TryInvoke(string method, uint? argument, out uint result)
    {
        result = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        lock (Gate)
        {
            if (!TryInvokeRaw(method, argument, null, out var data)) return false;
            if (data is not null)
            {
                try { result = Convert.ToUInt32(data); } catch { result = 0; }
            }
            return true;
        }
    }

    private static bool AllowWmiWriteLocked()
    {
        long now = Environment.TickCount64;
        if (now < _wmiWriteBlockedUntil)
        {
            if (now - _lastWmiWriteLog >= 1_000)
            {
                _lastWmiWriteLog = now;
                AppEnvironment.Log("EC fence: CLEVO_GET WMI write cooling down");
            }
            return false;
        }
        while (WmiWriteTicks.Count > 0 && now - WmiWriteTicks.Peek() >= WmiWindowMs)
            WmiWriteTicks.Dequeue();
        if (WmiWriteTicks.Count >= MaxWmiWritesPerWindow)
        {
            _wmiWriteBlockedUntil = now + 2_000;
            if (now - _lastWmiWriteLog >= 1_000)
            {
                _lastWmiWriteLog = now;
                AppEnvironment.Log($"EC fence: CLEVO_GET WMI writes exceeded {MaxWmiWritesPerWindow} in {WmiWindowMs / 1000} s; blocking 2 s");
            }
            return false;
        }
        WmiWriteTicks.Enqueue(now);
        return true;
    }

    private static bool IsAllowedLegacyPacket(uint packet)
    {
        byte sub = (byte)((packet >> 24) & 0xFF);
        return sub is 0xE0 or 0xF0 or 0xF1 or 0xF2 or 0xF4 or 0x70 or 0x10 or 0x33 or 0xB0 or 0x80 or 0xA0;
    }

    /// <summary>Sends a raw 32-bit SetKBLED packet (same layout as SetDCHU_Data(103, ...)).</summary>
    public static bool TrySendKbLed(uint packet)
    {
        if (!IsAllowedLegacyPacket(packet))
        {
            AppEnvironment.Log($"EC fence: CLEVO_GET SetKBLED packet 0x{packet:X8} rejected");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetKBLED", packet, null, out _);
        }
    }

    private static byte[]? ReadEmbeddedBytes(ManagementBaseObject embedded)
    {
        try
        {
            object? direct = embedded.Properties["bytes"]?.Value;
            if (direct is byte[] bytes) return bytes;
            foreach (PropertyData property in embedded.Properties)
                if (string.Equals(property.Name, "bytes", StringComparison.OrdinalIgnoreCase) &&
                    property.Value is byte[] value) return value;
        }
        catch { }
        return null;
    }

    /// <summary>Reads the legacy 255-byte EC buffer (12 = GetECLiveInfo, 13 = PackageReadEC).</summary>
    internal static bool TryReadLegacyBuffer(int command, out byte[] buffer)
    {
        buffer = [];
        string method = command switch
        {
            12 => "GetECLiveInfo",
            13 => "PackageReadEC",
            _ => string.Empty,
        };
        if (method.Length == 0 || AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod(method)) return false;
        lock (Gate)
        {
            if (!TryInvokeRaw(method, null, null, out var data)) return false;
            byte[]? bytes = data switch
            {
                byte[] raw => raw,
                ManagementBaseObject embedded => ReadEmbeddedBytes(embedded),
                _ => null,
            };
            int minimum = command == 12 ? 41 : 40;
            if (bytes is null || bytes.Length < minimum) return false;
            var result = new byte[256];
            Array.Copy(bytes, result, Math.Min(bytes.Length, result.Length));
            if (command == 13 && result[12] is >= 1 and <= 4)
                _legacyFanMask = LegacyWmiRules.FanMask(result[12]);
            buffer = result;
            return true;
        }
    }

    private static int LegacyFanMaskLocked()
    {
        if (_legacyFanMask is int known) return known;
        int mask = 0;
        if (TryReadLegacyBuffer(13, out var package))
            mask = LegacyWmiRules.FanMask(LegacyWmiRules.FanCount(package, null));
        if (mask == 0 && HasMethod("GetFANCount") && TryInvoke("GetFANCount", null, out var raw) && raw is >= 1 and <= 4)
            mask = LegacyWmiRules.FanMask((int)raw);
        if (mask != 0) _legacyFanMask = mask;
        return mask;
    }

    internal static bool TryReadLegacyFeature(int command, out uint value)
    {
        value = 0;
        string method = command switch
        {
            122 => "BiosSpecialFeature",
            82 => "BIOS_special_feature_list",
            56 => "GetFANCount",
            _ => string.Empty,
        };
        if (method.Length == 0 || !HasMethod(method)) return false;
        return TryInvoke(method, null, out value);
    }

    /// <summary>Sends SystemControlFunction sub-command 1 (fan mode) with the legacy mode value.</summary>
    internal static bool TrySetLegacyFanMode(FanMode mode)
    {
        int value = LegacyWmiRules.ToLegacyMode(mode);
        if (value < 0 || AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SystemControlFunction")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SystemControlFunction",
                LegacyWmiRules.SystemControlPacket(1, (uint)value), null, out _);
        }
    }

    /// <summary>Sends SystemControlFunction sub-command 25 (power mode) with the legacy mode value.</summary>
    internal static bool TrySetLegacyPowerMode(PowerMode mode)
    {
        int value = LegacyWmiRules.ToLegacyPowerMode(mode);
        if (value < 0 || AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SystemControlFunction")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SystemControlFunction",
                LegacyWmiRules.SystemControlPacket(25, (uint)value), null, out _);
        }
    }

    /// <summary>Reads the EC fan table and live telemetry through legacy CLEVO_GET methods.</summary>
    public static bool TryReadFanTelemetry(out byte[] buffer, out int reportedMask, out bool hasRpm)
    {
        buffer = new byte[256];
        reportedMask = 0;
        hasRpm = false;
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        // WMI does not expose a multi-field snapshot; holding the gate across calls prevents
        // telemetry and tray status from interleaving their fan channels.
        lock (Gate)
        {
            int legacyMask = LegacyFanMaskLocked();
            if (TryReadLegacyBuffer(12, out var live))
            {
                Array.Copy(live, buffer, Math.Min(live.Length, buffer.Length));
                reportedMask = legacyMask;
                hasRpm = true;
                return true;
            }
            if (!TryInvoke("Fan1Info", null, out var f1)) return false;
            bool hasFan2 = TryInvoke("Fan2Info", null, out var f2);
            reportedMask = legacyMask != 0 ? legacyMask & (hasFan2 ? 3 : 1) : hasFan2 ? 3 : 1;
            if (reportedMask == 0) reportedMask = 1;
            hasRpm = TryInvoke("GetFan12RPM", null, out var rpms);
            // The low byte is the raw 0..255 duty; the shared decoder converts to 0..100 percent.
            buffer[16] = (byte)(f1 & 0xFF);
            buffer[19] = (byte)(f2 & 0xFF);
            buffer[18] = (byte)((f1 >> 16) & 0xFF);
            buffer[21] = (byte)((f2 >> 16) & 0xFF);
            ushort raw1 = (ushort)(rpms & 0xFFFF);
            ushort raw2 = (ushort)((rpms >> 16) & 0xFFFF);
            // WMI returns a tach counter; convert to the 16-bit period layout used by package 12.
            int counter1 = raw1 > 0 ? (int)Math.Round(2156250.0 / raw1) : 0;
            int counter2 = raw2 > 0 ? (int)Math.Round(2156250.0 / raw2) : 0;
            buffer[2] = (byte)((counter1 >> 8) & 0xFF);
            buffer[3] = (byte)(counter1 & 0xFF);
            buffer[4] = (byte)((counter2 >> 8) & 0xFF);
            buffer[5] = (byte)(counter2 & 0xFF);
            return true;
        }
    }

    /// <summary>Writes the 255-byte legacy four-point fan curve payload (PackageWriteEC).</summary>
    internal static bool TryWriteLegacyFanTable(byte[] payload)
    {
        if (payload is null || payload.Length < 255 || AppEnvironment.IsSafeMode || !IsAvailable() ||
            !HasMethod("PackageWriteEC")) return false;
        var bytes = new byte[255];
        Array.Copy(payload, bytes, bytes.Length);
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("PackageWriteEC", null, bytes, out _);
        }
    }

    internal static bool TryReadLegacyWhiteBrightness(out int level)
    {
        level = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetWhiteLedKB")) return false;
        lock (Gate)
        {
            if (!TryInvoke("GetWhiteLedKB", null, out var raw) || raw > 5) return false;
            level = (int)raw;
            return true;
        }
    }

    internal static bool TrySetLegacyWhiteBrightness(int level)
    {
        if (level is < 0 or > 5 || AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SetWhiteLedKB")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetWhiteLedKB", (uint)level, null, out _);
        }
    }
}
