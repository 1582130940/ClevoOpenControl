// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Management;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read/write fallback through the Clevo ACPI WMI interface (root\WMI: CLEVO_GET).
/// Older Clevo models expose fan telemetry, SetKBLED and SystemControlFunction here even
/// when the DCHU package channel is unavailable or rejects a request. Reference behavior:
/// Clevo ControlPanel (WMI fallback) and CppKeyboardColour (SetKBLED).
/// Every call is late-bound and failures return false, so unsupported models stay hidden.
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

    public static bool IsAvailable()
    {
        if (AppEnvironment.IsSafeMode) return false;
        lock (Gate)
        {
            if (_checked) return _instancePath is not null;
            _checked = true;
            try
            {
                using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT __PATH FROM CLEVO_GET");
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
                {
                    var path = obj["__PATH"]?.ToString();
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

    private static bool TryInvoke(string method, uint? argument, out uint result)
    {
        result = 0;
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        lock (Gate)
        {
            try
            {
                using var cls = new ManagementClass("root\\WMI", "CLEVO_GET", null);
                using var inParams = argument.HasValue ? cls.GetMethodParameters(method) : null;
                if (inParams is not null) inParams["Data"] = argument!.Value;
                using var outParams = argument.HasValue
                    ? cls.InvokeMethod(method, inParams, null)
                    : cls.InvokeMethod(method, null, null);
                if (outParams is not null && outParams.Properties["Data"]?.Value is { } value)
                {
                    try { result = Convert.ToUInt32(value); } catch { result = 0; }
                }
                return true;
            }
            catch (Exception ex) when (ex is ManagementException or InvalidOperationException or UnauthorizedAccessException)
            {
                return false;
            }
            catch { return false; }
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
            return TryInvoke("SetKBLED", packet, out _);
        }
    }

    /// <summary>Reads fan telemetry through Fan1Info/Fan2Info/GetFan12RPM (read-only).</summary>
    public static bool TryReadFanTelemetry(out byte[] buffer, out int reportedMask, out bool hasRpm)
    {
        reportedMask = 0;
        hasRpm = false;
        buffer = new byte[256];
        if (AppEnvironment.IsSafeMode || !IsAvailable()) return false;
        // WMI does not expose a multi-field snapshot; holding the gate across the three calls
        // prevents two callers (telemetry and tray status) from interleaving their fan channels.
        lock (Gate)
        {
            if (!TryInvoke("Fan1Info", null, out var f1)) return false;
            reportedMask = TryInvoke("Fan2Info", null, out var f2) ? 3 : 1;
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
}
