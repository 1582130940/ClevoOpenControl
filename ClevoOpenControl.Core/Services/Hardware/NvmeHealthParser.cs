// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Reads the temperature sensors from an NVMe SMART/health log page (512 bytes).</summary>
public static class NvmeHealthParser
{
    public static bool TryReadTemperatures(ReadOnlySpan<byte> logPage, out double primaryC, out double? secondaryC)
    {
        primaryC = 0;
        secondaryC = null;
        if (logPage.Length < 7) return false;
        double? composite = Kelvin(logPage[1] | (logPage[2] << 8));
        double? sensor1 = Kelvin(logPage[3] | (logPage[4] << 8));
        double? sensor2 = Kelvin(logPage[5] | (logPage[6] << 8));
        double? primary = composite ?? sensor1;
        if (primary is null) return false;
        primaryC = primary.Value;
        if (sensor2 is { } second && System.Math.Abs(second - primaryC) >= 0.5)
            secondaryC = second;
        return true;
    }

    private static double? Kelvin(int kelvin)
    {
        if (kelvin is < 250 or > 400) return null;
        double c = kelvin - 273.15;
        return c is > -10 and < 125 ? c : null;
    }
}
