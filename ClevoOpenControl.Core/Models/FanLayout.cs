// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services.Hardware;
namespace ClevoOpenControl.Models;

/// <summary>Physical EC slots, never dense fan ordinals: CPU, GPU1, GPU2, SYS.</summary>
public readonly record struct FanLayout
{
    public int ManualMask { get; }
    public int FirmwareMask { get; }
    public bool IsLegacy { get; }
    public bool IsSoftwareOnly { get; }
    public bool IsIncomplete { get; }
    public bool ScheduleAllowed { get; }
    // A classic table can omit SYS. It is editable, but cannot drive all manual slots.
    public bool CanSchedule => ScheduleAllowed && ManualMask != 0 && (CurveMask & ManualMask) == ManualMask;
    public int CurveMask => IsIncomplete ? 0 : IsSoftwareOnly ? ManualMask : FirmwareMask;

    internal FanLayout(HardwareCapabilities caps)
    {
        if (!caps.HasFanControl) return;
        ScheduleAllowed = caps.AllowSoftwareFanCurve;
        ManualMask = caps.FanChannelMask & CapabilityMasks.FanChannelAll;
        IsLegacy = caps.HasLegacyFanTable && caps.FanCurvePointCount == FanCurve.LegacyPointCount;
        FirmwareMask = IsLegacy ? caps.FanCurveChannelMask & 0x07
            : !caps.HasLegacyFanTable && caps.FanCurvePointCount == FanCurve.PointCount
                ? caps.FanCurveChannelMask & 0x0F : 0;
        // No table protocol was confirmed. Only explicit active control can use local curves.
        IsIncomplete = caps.FanTableReadIncomplete || (FirmwareMask != 0 &&
            (FirmwareMask & ManualMask) != (ManualMask & (IsLegacy ? 7 : 15)));
        IsSoftwareOnly = caps.AllowSoftwareFanCurve && !IsIncomplete && ManualMask != 0 &&
            caps.FanCurvePointCount == 0 && !caps.HasLegacyFanTable;
    }

    public static IEnumerable<int> Slots(int mask)
    {
        for (int slot = 0; slot < 4; slot++)
            if ((mask & (1 << slot)) != 0) yield return slot;
    }
}
