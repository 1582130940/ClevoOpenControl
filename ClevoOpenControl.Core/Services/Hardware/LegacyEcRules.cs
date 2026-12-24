// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Raw ACPI-EC snapshot from the older Clevo fan interface (no DCHU/WMI required).</summary>
internal readonly record struct ClevoEcStatus(
    byte CpuTemp,
    byte GpuTemp,
    int Fan1Counter,
    int Fan2Counter,
    int Fan3Counter,
    byte CpuDuty,
    byte GpuDuty);

/// <summary>
/// Pure rules for the older Clevo EC fan protocol used before DCHU and CLEVO_GET WMI:
/// CPU/GPU temperatures at 0x07/0xCD, tach counters at 0xD0..0xD3 and 0xE0/0xE1,
/// duties at 0xCE/0xCF and fan control through EC command 0x99.
/// </summary>
internal static class LegacyEcRules
{
    internal const byte EcStatusPort = 0x66;
    internal const byte EcDataPort = 0x62;
    internal const byte EcReadCommand = 0x80;
    internal const byte EcFanCommand = 0x99;

    internal const byte RegCpuTemp = 0x07;
    internal const byte RegGpuTemp = 0xCD;
    internal const byte RegCpuDuty = 0xCE;
    internal const byte RegGpuDuty = 0xCF;
    internal const byte RegFan1High = 0xD0;
    internal const byte RegFan1Low = 0xD1;
    internal const byte RegFan2High = 0xD2;
    internal const byte RegFan2Low = 0xD3;
    internal const byte RegFan3High = 0xE0;
    internal const byte RegFan3Low = 0xE1;

    internal const int MaxFanChannels = 3;

    /// <summary>
    /// Resolves the physical fan count. A WMI-reported count wins; otherwise one CPU fan plus
    /// one fan per discrete GPU (two discrete GPUs use the third fan channel).
    /// </summary>
    internal static int FanCount(int? reported, int discreteGpuCount)
    {
        if (reported is >= 1 and <= MaxFanChannels) return reported.Value;
        int count = 1;
        if (discreteGpuCount >= 1) count++;
        if (discreteGpuCount >= 2) count++;
        return Math.Min(count, MaxFanChannels);
    }

    internal static int FanMask(int? reported, int discreteGpuCount) =>
        (1 << FanCount(reported, discreteGpuCount)) - 1;

    /// <summary>Packs EC status into the shared 41+ byte fan telemetry layout (package 12 compatible).</summary>
    internal static byte[] BuildTelemetryBuffer(ClevoEcStatus status)
    {
        var buffer = new byte[256];
        WriteCounter(buffer, 2, status.Fan1Counter);
        WriteCounter(buffer, 4, status.Fan2Counter);
        WriteCounter(buffer, 6, status.Fan3Counter);
        buffer[16] = status.CpuDuty;
        buffer[18] = status.CpuTemp;
        buffer[19] = status.GpuDuty;
        buffer[21] = status.GpuTemp;
        return buffer;
    }

    private static void WriteCounter(byte[] buffer, int offset, int counter)
    {
        int value = Math.Clamp(counter, 0, 0xFFFF);
        buffer[offset] = (byte)(value >> 8);
        buffer[offset + 1] = (byte)(value & 0xFF);
    }

    /// <summary>EC command 0x99 + [fan index (1-based), raw duty] for manual fan duty.</summary>
    internal static byte[] FanDutyPacket(int channel, int percent)
    {
        int raw = Math.Clamp((Math.Clamp(percent, 0, 100) * 255 + 50) / 100, 0, 255);
        return [EcFanCommand, (byte)(channel + 1), (byte)raw];
    }

    /// <summary>EC command 0x99 + [0xFF, fan index (1-based)] returns one channel to firmware auto.</summary>
    internal static byte[] FanAutoPacket(int channel) => [EcFanCommand, 0xFF, (byte)(channel + 1)];

    internal static bool SupportsFanMode(FanMode mode) => mode is FanMode.Auto or FanMode.Max;
}
