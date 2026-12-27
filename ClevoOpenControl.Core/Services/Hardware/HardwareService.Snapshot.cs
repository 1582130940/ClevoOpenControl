// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    private static string CapabilitySnapshotPath =>
        Path.Combine(AppEnvironment.AppDataDir, HardwareCapabilitySnapshot.FileName);

    /// <summary>Writes the latest probe result for the next process in a UI/shell handoff.</summary>
    internal void SaveCapabilitySnapshot()
    {
        if (AppEnvironment.IsSafeMode || !IsInitialized) return;
        var snapshot = new HardwareCapabilitySnapshot
        {
            Version = AppEnvironment.VersionOnly,
            Capabilities = Capabilities,
            LegacyKeyboardType = _legacyKbType,
            ChargeChannelValue = (int)_chargeChannel,
            GpuCapabilitiesDeferred = Volatile.Read(ref _gpuCapabilitiesDeferred) != 0,
        };
        if (!HardwareCapabilitySnapshot.TryWrite(CapabilitySnapshotPath, snapshot))
            AppEnvironment.Log("Capability snapshot save failed");
    }

    /// <summary>
    /// Restores a probe result saved by the peer process in the same UI/shell handoff. Rejects
    /// other versions and incomplete documents so a cold start or damaged file falls back to
    /// the full probe.
    /// </summary>
    internal bool TryLoadCapabilitySnapshot()
    {
        if (AppEnvironment.IsSafeMode) return false;
        if (!HardwareCapabilitySnapshot.TryRead(CapabilitySnapshotPath, out var snapshot) || snapshot is null) return false;
        if (!string.Equals(snapshot.Version, AppEnvironment.VersionOnly, StringComparison.Ordinal)) return false;
        var caps = snapshot.Capabilities;
        if (caps.IsSafeMode ||
            caps.Gpus is null || caps.AcpiDevices is null || caps.ProcessorClasses is null ||
            caps.ChargeStartCandidates is null || caps.ChargeStopCandidates is null ||
            !Enum.IsDefined(typeof(ChargeChannel), snapshot.ChargeChannelValue) ||
            string.IsNullOrWhiteSpace(caps.CpuName))
            return false;
        lock (_hardwareWriteGate)
        {
            Capabilities = caps;
            _legacyKbType = snapshot.LegacyKeyboardType;
            _chargeChannel = (ChargeChannel)snapshot.ChargeChannelValue;
            Volatile.Write(ref _gpuCapabilitiesDeferred, snapshot.GpuCapabilitiesDeferred ? 1 : 0);
            IsInitialized = true;
        }
        return true;
    }
}
