// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy DCHU integer fan info/duty used by older NH5xAx-class firmware when package 12
/// telemetry is unavailable. GetDCHU_Data_Integer(0x63/0x64) returns duty in byte 0 and
/// temperature in byte 2; SetDCHU_Data(0x68, [fan1, fan2, max, 0]) writes all channels.
/// </summary>
internal static class DchuIntegerFanCodec
{
    internal const int MinPlausibleTempC = 10;
    internal const int MaxPlausibleTempC = 110;
    internal const int ChannelMask = 0x03; // CPU + GPU

    internal static bool TryDecodeInfo(int value, out int dutyRaw, out int temperatureC)
    {
        dutyRaw = value & 0xFF;
        temperatureC = (value >> 16) & 0xFF;
        return temperatureC is >= MinPlausibleTempC and <= MaxPlausibleTempC;
    }

    internal static int RawToPercent(int raw) => (raw * 100 + 127) / 255;

    internal static byte PercentToRaw(int percent) =>
        (byte)Math.Clamp((Math.Clamp(percent, 0, 100) * 255 + 50) / 100, 0, 255);

    /// <summary>Whole-group duty write; the third fan mirrors the faster of the two confirmed fans.</summary>
    internal static byte[] BuildDutyPayload(int firstPercent, int secondPercent)
    {
        byte first = PercentToRaw(firstPercent);
        byte second = PercentToRaw(secondPercent);
        return [first, second, Math.Max(first, second), 0];
    }

    /// <summary>Reads both fans and maps them onto the package-12 buffer layout expected by the shared decoder.</summary>
    internal static bool TryReadTelemetry(out byte[] buffer, out int reportedMask)
    {
        buffer = new byte[DchuConstants.PacketSize];
        reportedMask = 0;
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryGetInteger(DchuConstants.Commands.LegacyFanInfoCpu, out int cpu) ||
            !DchuProtocol.TryGetInteger(DchuConstants.Commands.LegacyFanInfoGpu, out int gpu) ||
            !TryDecodeInfo(cpu, out int cpuDuty, out int cpuTemp) ||
            !TryDecodeInfo(gpu, out int gpuDuty, out int gpuTemp)) return false;
        buffer[16] = (byte)(cpuDuty & 0xFF);
        buffer[19] = (byte)(gpuDuty & 0xFF);
        buffer[18] = (byte)(cpuTemp & 0xFF);
        buffer[21] = (byte)(gpuTemp & 0xFF);
        reportedMask = ChannelMask;
        return true;
    }

    internal static bool TryReadDutyPercent(out int cpuDuty, out int gpuDuty)
    {
        cpuDuty = gpuDuty = 0;
        if (!TryReadTelemetry(out var buffer, out _)) return false;
        cpuDuty = RawToPercent(buffer[16]);
        gpuDuty = RawToPercent(buffer[19]);
        return true;
    }
}
