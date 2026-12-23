// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class NvidiaPowerTests
{
    internal static void Run() => ParsePowerLimit();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void ParsePowerLimit()
    {
        Check(NvidiaParseNative.TryParsePowerCsv("150.00, 150.00, 150.00, 5.00, 175.00", true, out var info),
            "Default power CSV must parse");
        Check(info.CurrentW == 150 && info.ActiveW == 150 && info.RequestedW == 150 && info.EnforcedW == 150 &&
              info.DefaultW == 150 && info.MinW == 5 && info.MaxW == 175 && info.IsConfigurable &&
              !info.HasDistinctRequest && !info.CanReset,
            "Default GPU power state must report 150 W current, 175 W maximum and 150 W default");

        Check(NvidiaParseNative.TryParsePowerCsv("175.00, 175.00, 150.00, 5.00, 175.00", true, out info),
            "External 175 W CSV must parse");
        Check(info.CurrentW == 175 && info.ActiveW == 175 && info.RequestedW == 175 &&
              !info.HasDistinctRequest && info.CanReset && info.DiffersFromCurrent(150),
            "A GPU already at 175 W must report 175 W current and allow resetting to 150 W");

        Check(NvidiaParseNative.TryParsePowerCsv("150.00, 175.00, 150.00, 5.00, 175.00", true, out info),
            "Stale request CSV must parse");
        Check(info.CurrentW == 175 && info.ActiveW == 175 && info.RequestedW == 150 && info.EnforcedW == 175 &&
              info.HasDistinctRequest && info.CanReset && info.DiffersFromCurrent(150) && !info.DiffersFromCurrent(175),
            "The enforced 175 W ceiling must win over a stale 150 W request");

        Check(NvidiaParseNative.TryParsePowerCsv("N/A, 150.00, 150.00, 5.00, 175.00", true, out info),
            "N/A request CSV must parse");
        Check(info.CurrentW == 150 && info.RequestedW is null && info.EnforcedW == 150 &&
              !info.HasDistinctRequest && info.ActiveW == 175 && info.CanReset &&
              info.DiffersFromCurrent(150) && !info.DiffersFromCurrent(175),
            "Without a software request an N/A dynamic-TGP laptop reports the maximum writable ceiling as active");

        Check(NvidiaParseNative.TryParsePowerCsv("150.00, 150.00, 150.00, 150.00, 150.00", true, out info),
            "Locked power CSV must parse");
        Check(!info.IsConfigurable, "min == max must not be reported as configurable dynamic TDP");

        Check(NvidiaParseNative.TryParsePowerCsv("150.00, 0.00, 150.00, 5.00, 175.00", true, out info),
            "Invalid enforced CSV must fall back");
        Check(info.CurrentW == 150 && info.EnforcedW is null,
            "An invalid enforced value must not discard a valid request or default");

        const string details = """
GPU Power Readings
    Current Power Limit         : 175.00 W
    Requested Power Limit       : 150.00 W
    Default Power Limit         : 150.00 W
    Min Power Limit             : 5.00 W
    Max Power Limit             : 175.00 W
""";
        Check(NvidiaParseNative.TryParsePowerDetails(details, out info), "Power details must parse");
        Check(info.CurrentW == 175 && info.EnforcedW == 175 && info.RequestedW == 150 &&
              info.MaxW == 175 && info.IsConfigurable && info.HasDistinctRequest,
            "Details output must map Current Power Limit to the enforced active ceiling");
    }
}
