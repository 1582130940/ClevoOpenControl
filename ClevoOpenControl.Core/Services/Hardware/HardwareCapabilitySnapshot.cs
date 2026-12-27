// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text.Json;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Handoff cache of the most recent successful capability probe. The background shell and the
/// on-demand UI share the same running core service and hardware session, so a process that
/// takes over from the other role does not repeat the expensive WMI/DCHU/PawnIO/NVML probe
/// burst. The file is only read on an explicit handoff path; cold starts always probe.
/// </summary>
internal sealed class HardwareCapabilitySnapshot
{
    public const int CurrentSchema = 1;
    public const string FileName = "runtime-capabilities.json";
    public const long MaxBytes = 256 * 1024;

    public int Schema { get; set; } = CurrentSchema;
    public string Version { get; set; } = string.Empty;
    public HardwareCapabilities Capabilities { get; set; } = new();
    public int LegacyKeyboardType { get; set; }
    public int ChargeChannelValue { get; set; }
    public bool GpuCapabilitiesDeferred { get; set; }

    public static bool TryWrite(string path, HardwareCapabilitySnapshot snapshot)
    {
        try
        {
            AppFile.WriteAllTextAtomic(path, JsonSerializer.Serialize(snapshot, AppJson.Options));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRead(string path, out HardwareCapabilitySnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            if (AppFile.TryReadJson(path, out snapshot, AppJson.Options, MaxBytes) != FileReadStatus.Ok)
                return false;
            if (snapshot is null || snapshot.Schema != CurrentSchema ||
                string.IsNullOrWhiteSpace(snapshot.Version) || snapshot.Capabilities is null)
            {
                snapshot = null;
                return false;
            }
            return true;
        }
        catch
        {
            snapshot = null;
            return false;
        }
    }
}
