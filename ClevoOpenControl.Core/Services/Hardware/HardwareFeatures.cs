// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Capability-gated feature wrappers. Each wrapper receives its dependencies explicitly.</summary>
public sealed class HardwareFeatures
{
    public HardwareFeatures(HardwareService hardware, SettingsService settings)
    {
        PowerMode = new PowerModeFeature(hardware);
        PcieAspm = new PcieAspmFeature(hardware, settings);
        AntiDust = new AntiDustFeature(hardware);
        AirplaneMode = new AirplaneModeFeature(hardware);
    }

    public IFeature<PowerMode> PowerMode { get; }
    public IFeature<PcieAspmPreference> PcieAspm { get; }
    public IFeature<bool> AntiDust { get; }
    public IFeature<bool> AirplaneMode { get; }
}

public sealed class PowerModeFeature(HardwareService hardware) : IFeature<PowerMode>
{
    public bool IsSupported => hardware.Capabilities.CanSwitchPowerMode;

    public IReadOnlyList<PowerMode> GetAllStates() => hardware.GetAvailablePowerModes();

    public bool TryGetState(out PowerMode state) => hardware.TryGetPowerMode(out state);

    public PowerWriteResult SetState(PowerMode state) =>
        IsSupported && Enum.IsDefined(state) && GetAllStates().Contains(state) && hardware.SetPowerMode(state)
            ? new PowerWriteResult(PowerWriteStatus.Verified)
            : new PowerWriteResult(PowerWriteStatus.NotWritten);
}

public sealed class PcieAspmFeature(HardwareService hardware, SettingsService settings) : IFeature<PcieAspmPreference>
{
    public bool IsSupported => hardware.Capabilities.HasPcieAspmControl;

    public IReadOnlyList<PcieAspmPreference> GetAllStates() => Enum.GetValues<PcieAspmPreference>();

    public bool TryGetState(out PcieAspmPreference state)
    {
        state = settings.Current.PcieAspm;
        return IsSupported;
    }

    public PowerWriteResult SetState(PcieAspmPreference state)
    {
        if (!IsSupported || !Enum.IsDefined(state)) return new(PowerWriteStatus.NotWritten, "ASPM");
        var previous = settings.Current.PcieAspm;
        if (state == previous) return new(PowerWriteStatus.Verified);
        if (!settings.Update(s => s.PcieAspm = state))
            return new(PowerWriteStatus.NotWritten, "ASPM", PreferenceNotSaved: true);
        var result = hardware.ApplyPcieAspm(state);
        if (result.Success) return result;
        return settings.Update(s => s.PcieAspm = previous) ? result : result with { PreferenceNotSaved = true };
    }
}

public sealed class AntiDustFeature(HardwareService hardware) : IFeature<bool>
{
    public bool IsSupported => hardware.Capabilities.HasAntiDustFan;

    public IReadOnlyList<bool> GetAllStates() => [false, true];

    public bool TryGetState(out bool state)
    {
        state = hardware.AntiDustActive;
        return IsSupported;
    }

    public PowerWriteResult SetState(bool state)
    {
        if (!IsSupported) return new(PowerWriteStatus.NotWritten, "AntiDust");
        if (state == hardware.AntiDustActive) return new(PowerWriteStatus.Verified);
        return (state ? hardware.StartAntiDust() : hardware.StopAntiDust())
            ? new(PowerWriteStatus.Verified)
            : new(PowerWriteStatus.NotWritten, "AntiDust");
    }
}

public sealed class AirplaneModeFeature(HardwareService hardware) : IFeature<bool>
{
    public bool IsSupported => hardware.Capabilities.ShowAirplaneControl;

    public IReadOnlyList<bool> GetAllStates() => [false, true];

    public bool TryGetState(out bool state)
    {
        state = hardware.ReadAirplaneMode();
        return IsSupported;
    }

    public PowerWriteResult SetState(bool state) =>
        IsSupported && hardware.Capabilities.HasWirelessAdapter && hardware.SetAirplaneMode(state)
            ? new PowerWriteResult(PowerWriteStatus.Verified)
            : new PowerWriteResult(PowerWriteStatus.NotWritten);
}
