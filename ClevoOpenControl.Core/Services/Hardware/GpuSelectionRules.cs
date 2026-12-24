// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Pure selection rules shared by telemetry sampling and the dashboard GPU selector.</summary>
internal static class GpuSelectionRules
{
    internal static GpuTelemetryReading? Resolve(IReadOnlyList<GpuTelemetryReading> readings,
        string? selectedId, string? primaryName)
    {
        if (readings.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(selectedId))
        {
            var selected = readings.FirstOrDefault(r =>
                string.Equals(r.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (selected is not null) return selected;
        }
        if (!string.IsNullOrWhiteSpace(primaryName))
        {
            var primary = readings.FirstOrDefault(r => OsHardwareProvider.GpuNamesMatch(r.Name, primaryName));
            if (primary is not null) return primary;
        }
        return readings.FirstOrDefault(r => r.IsDiscrete) ?? readings[0];
    }

    internal static int MatchLhmEntry(IReadOnlyList<LhmGpuEntry> entries, HashSet<int> used, string gpuName)
    {
        for (int i = 0; i < entries.Count; i++)
            if (!used.Contains(i) && OsHardwareProvider.GpuNamesMatch(entries[i].Name, gpuName)) return i;
        return -1;
    }
}
