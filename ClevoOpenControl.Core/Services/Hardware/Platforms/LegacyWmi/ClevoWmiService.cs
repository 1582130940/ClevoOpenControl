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
                    var prop = inParams.Properties["Data"];
                    inParams["Data"] = prop?.Type == CimType.UInt16 ? (ushort)argument.Value : argument.Value;
                }
                outParams = inParams is null
                    ? instance.InvokeMethod(method, null, null)
                    : instance.InvokeMethod(method, inParams, null);
                // CLEVO_GET methods return their reply in Data or Data1 depending on firmware.
                data = outParams?.Properties["Data"]?.Value;
                if (data is null) data = outParams?.Properties["Data1"]?.Value;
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
        if (sub == 0xF7)
            return (packet & 0xFFu) <= 1 && (packet & 0x00FFFF00u) == 0;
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

    /// <summary>Reads the next queued CLEVO_EVENT Fn hotkey code through CLEVO_GET.GetEvent.</summary>
    internal static bool TryGetEvent(out uint code)
    {
        code = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetEvent")) return false;
        lock (Gate)
        {
            if (!TryInvokeRaw("GetEvent", null, null, out var data) || data is null) return false;
            try { code = Convert.ToUInt32(data); return true; }
            catch { return false; }
        }
    }

    /// <summary>Reads the legacy FlexiCharger state packed as enabled | start &lt;&lt; 8 | stop &lt;&lt; 16.</summary>
    internal static bool TryReadChargingStatus(out uint raw)
    {
        raw = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetChargingStatus")) return false;
        lock (Gate)
        {
            if (!TryInvokeRaw("GetChargingStatus", null, null, out var data) || data is null) return false;
            try { raw = Convert.ToUInt32(data); return true; }
            catch { return false; }
        }
    }

    /// <summary>Invokes CLEVO_GET.TalkECTime with a packed sub-command; success replies 118.</summary>
    internal static bool TryTalkEcTime(uint packet, out uint reply)
    {
        reply = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("TalkECTime")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            if (!TryInvokeRaw("TalkECTime", packet, null, out var data) || data is null) return false;
            try { reply = Convert.ToUInt32(data); return true; }
            catch { return false; }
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

    /// <summary>Sends SystemControlFunction sub-command 25 or falls back to SetCPUPerformance.</summary>
    internal static bool TrySetLegacyPowerMode(PowerMode mode)
    {
        int value = LegacyWmiRules.ToLegacyPowerMode(mode);
        if (value < 0 || AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        if (HasMethod("SystemControlFunction"))
        {
            lock (Gate)
            {
                if (!AllowWmiWriteLocked()) return false;
                return TryInvokeRaw("SystemControlFunction",
                    LegacyWmiRules.SystemControlPacket(25, (uint)value), null, out _);
            }
        }
        if (HasMethod("SetCPUPerformance"))
        {
            lock (Gate)
            {
                if (!AllowWmiWriteLocked()) return false;
                return TryInvokeRaw("SetCPUPerformance", (uint)value, null, out _);
            }
        }
        return false;
    }

    /// <summary>Reads the legacy CPU performance profile via CLEVO_GET.GetCPUPerformance.</summary>
    internal static bool TryReadLegacyPowerMode(out PowerMode mode)
    {
        mode = default;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetCPUPerformance")) return false;
        if (!TryInvoke("GetCPUPerformance", null, out var raw)) return false;
        if (LegacyWmiRules.FromLegacyCpuPerformance(raw) is not PowerMode parsed) return false;
        mode = parsed;
        return true;
    }

    /// <summary>Applies manual fan duties via CLEVO_GET.SetFanDuty (packed 0..255 bytes).</summary>
    internal static bool TrySetLegacyFanDuty(int fan1Percent, int fan2Percent, int fan3Percent = 0)
    {
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SetFanDuty")) return false;
        uint packed = LegacyWmiRules.PackFanDuty(fan1Percent, fan2Percent, fan3Percent);
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetFanDuty", packed, null, out _);
        }
    }

    /// <summary>Releases manual fan duty back to firmware auto via CLEVO_GET.SetFanAutoDuty.</summary>
    internal static bool TrySetLegacyFanAutoDuty(int mask = 0x0F)
    {
        int clamped = mask & 0x0F;
        if (clamped == 0 || AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SetFanAutoDuty")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetFanAutoDuty", (uint)clamped, null, out _);
        }
    }

    internal static bool TryReadLegacyTouchpad(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetTouchPadState")) return false;
        if (!TryInvoke("GetTouchPadState", null, out var raw)) return false;
        enabled = LegacyWmiRules.DecodeLegacyToggle(raw);
        return true;
    }

    internal static bool TrySetLegacyTouchpad(bool enabled)
    {
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SetTP")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetTP", enabled ? 1u : 0u, null, out _);
        }
    }

    internal static bool TryReadLegacyCamera(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("GetPowerStateForCamera")) return false;
        if (!TryInvoke("GetPowerStateForCamera", null, out var raw)) return false;
        enabled = LegacyWmiRules.DecodeLegacyToggle(raw);
        return true;
    }

    internal static bool TrySetLegacyCamera(bool enabled)
    {
        if (AppEnvironment.IsSafeMode || !IsAvailable() || !HasMethod("SetCamera")) return false;
        lock (Gate)
        {
            if (!AllowWmiWriteLocked()) return false;
            return TryInvokeRaw("SetCamera", enabled ? 1u : 0u, null, out _);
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
            if (TryInvoke("Fan1Info", null, out var f1))
            {
                bool hasFan2 = TryInvoke("Fan2Info", null, out var f2);
                uint f3 = 0;
                bool hasFan3 = HasMethod("Fan3Info") && TryInvoke("Fan3Info", null, out f3);
                uint f4 = 0;
                bool hasFan4 = HasMethod("Fan4Info") && TryInvoke("Fan4Info", null, out f4);
                int observedMask = 1 | (hasFan2 ? 2 : 0) | (hasFan3 ? 4 : 0) | (hasFan4 ? 8 : 0);
                reportedMask = legacyMask != 0 ? legacyMask & observedMask : observedMask;
                if (reportedMask == 0) reportedMask = 1;
                // The low byte is the raw 0..255 duty; the shared decoder converts to 0..100 percent.
                buffer[16] = (byte)(f1 & 0xFF);
                buffer[19] = (byte)(f2 & 0xFF);
                buffer[22] = (byte)(f3 & 0xFF);
                buffer[38] = (byte)(f4 & 0xFF);
                buffer[18] = (byte)((f1 >> 16) & 0xFF);
                buffer[21] = (byte)((f2 >> 16) & 0xFF);
                buffer[24] = (byte)((f3 >> 16) & 0xFF);
                buffer[40] = (byte)((f4 >> 16) & 0xFF);
            }
            else if (TryReadIndividualLegacyFansLocked(buffer, out int individualMask))
            {
                reportedMask = legacyMask != 0 ? legacyMask & individualMask : individualMask;
                if (reportedMask == 0) reportedMask = individualMask;
            }
            else
            {
                return false;
            }

            hasRpm = TryInvoke("GetFan12RPM", null, out var rpms);
            if (hasRpm)
            {
                WriteTachWord(buffer, 2, (ushort)(rpms & 0xFFFF));
                WriteTachWord(buffer, 4, (ushort)((rpms >> 16) & 0xFFFF));
            }
            if (HasMethod("GetFan34RPM") && TryInvoke("GetFan34RPM", null, out var rpms34))
            {
                // Package 12 stores Fan 3 period at [6..7] and Fan 4 period at [36..37].
                WriteTachWord(buffer, 6, (ushort)(rpms34 & 0xFFFF));
                WriteTachWord(buffer, 36, (ushort)((rpms34 >> 16) & 0xFFFF));
                hasRpm = true;
            }
            return true;
        }
    }

    private static void WriteTachWord(byte[] buffer, int offset, ushort raw)
    {
        int counter = LegacyWmiRules.DecodeTachCounter(raw);
        buffer[offset] = (byte)((counter >> 8) & 0xFF);
        buffer[offset + 1] = (byte)(counter & 0xFF);
    }

    private static bool TryReadIndividualLegacyFansLocked(byte[] buffer, out int mask)
    {
        mask = 0;
        bool any = false;
        if (HasMethod("GetCPUFANDuty") && TryInvoke("GetCPUFANDuty", null, out var d1))
        {
            buffer[16] = (byte)(d1 & 0xFF);
            mask |= 1;
            any = true;
        }
        if (HasMethod("GetVGA1FANDuty") && TryInvoke("GetVGA1FANDuty", null, out var d2))
        {
            buffer[19] = (byte)(d2 & 0xFF);
            mask |= 2;
            any = true;
        }
        if (HasMethod("GetVGA2FANDuty") && TryInvoke("GetVGA2FANDuty", null, out var d3))
        {
            buffer[22] = (byte)(d3 & 0xFF);
            mask |= 4;
            any = true;
        }
        if (HasMethod("GetCPUtemp") && TryInvoke("GetCPUtemp", null, out var t1))
        {
            buffer[18] = (byte)(t1 & 0xFF);
            any = true;
        }
        if (HasMethod("GetVGA1temp") && TryInvoke("GetVGA1temp", null, out var t2))
        {
            buffer[21] = (byte)(t2 & 0xFF);
            any = true;
        }
        if (HasMethod("GetVGA2temp") && TryInvoke("GetVGA2temp", null, out var t3))
        {
            buffer[24] = (byte)(t3 & 0xFF);
            any = true;
        }
        return any && mask != 0;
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
