// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;
using static ClevoOpenControl.Services.DisplayModeService;

namespace ClevoOpenControl.Tests;

// No Windows, native runtime, display settings or UI calls: the path and GDI replies are fixtures.
internal static class DisplayModeTests
{
    internal static void Run()
    {
        var adapter = new LUID { LowPart = 1 };
        var source = new DisplayId(adapter, 0);
        var panel = new DisplayPath(new(adapter, 10), source, true, true, true, new(2560, 1600, 165));
        var external = new DisplayPath(new(adapter, 11), source, true, true, false, new(3840, 2160, 240));
        var off = panel with { Active = false, Signal = external.Signal };
        var other = panel with { Target = new(new LUID { LowPart = 2 }, panel.Target.Id) };
        Check(SelectPanel([external], true) is null && SelectPanel([external], false) is null &&
            SelectPanel([off, external], true) is null && SelectPanel([off with { Present = false }], false) is null,
            "No internal target, or an inactive/absent one, must not expose an active source");
        Check(SelectPanel([panel, other], true) is null &&
            SelectPanel([panel, panel with { Source = new DisplayId(adapter, 1) }], true) is null &&
            SelectPanel([off, other with { Active = false }], false) is null && SelectPanel([panel, off], false) is null,
            "Ambiguous panels or a topology change must not select the first target");
        var inactive = SelectPanel([external, off, off with { Source = new DisplayId(adapter, 1) }], false);
        Check(inactive is { Source: null, Signal: null } && inactive.Target == panel.Target,
            "An inactive target inherited an external source, signal or duplicate routing");
        var clone = SelectPanel([external, panel], true);
        Check(clone is { Source: null } && clone.Signal == panel.Signal,
            "A cloned panel must use only its own target signal, not shared GDI modes");
        Check(SelectPanel([external with { Source = new DisplayId(adapter, 1) }, panel], true) == panel,
            "An independent active panel was lost when another monitor was connected");

        var preferred = new DisplayModeOption(2560, 1600, 165);
        DisplayModeSnapshot ReadTarget(InternalDisplay display) => ReadSnapshot(display,
            _ => throw new InvalidOperationException("Read GDI current mode for a target-only path"),
            _ => throw new InvalidOperationException("Enumerated modes for a target-only path"));
        var offSnapshot = ReadTarget(new("", "Panel", PreferredMode: preferred));
        Check(!offSnapshot.Available && !offSnapshot.CanApply && !offSnapshot.HasResolution && !offSnapshot.HasRefreshRate &&
            offSnapshot.PreferredMode == preferred && offSnapshot.Modes.Count == 0 && offSnapshot.DeviceName.Length == 0,
            "A preferred mode became a current or writable mode");
        var unnamed = ReadTarget(new("", "", panel.Signal));
        Check(!unnamed.CanApply && unnamed.DisplayName.Length == 0 && unnamed.Width == 2560 && unnamed.RefreshRate == 165,
            "A failed target label lookup should not erase a verified internal signal");
        var cloned = ReadTarget(new("", "Panel", panel.Signal));
        Check(!cloned.CanApply && cloned.Width == 2560 && cloned.Height == 1600 && cloned.RefreshRate == 165,
            "The target-only signal was lost or became writable");

        var active = new InternalDisplay("FAKE", "Panel");
        var current = new DisplayModeOption(1920, 1200, 60);
        var writable = ReadSnapshot(active, _ => current, _ => [preferred, current]);
        Check(writable.CanApply && writable.Width == 1920 && writable.RefreshRate == 60,
            "The active current mode was replaced by a higher one");
        foreach (var modes in new DisplayModeOption[][] { [], [preferred] })
        {
            var readOnly = ReadSnapshot(active, _ => current, _ => modes);
            Check(!readOnly.CanApply && !readOnly.Available && readOnly.Width == 1920 && readOnly.RefreshRate == 60 &&
                readOnly.DisplayName == "Panel" && readOnly.Modes.Count == 0,
                "An unreadable or mismatched mode list fabricated a match or erased a valid current value");
        }
        var missing = ReadSnapshot(active, _ => null, _ => [preferred, current]);
        var partial = ReadSnapshot(active, _ => current with { RefreshRate = 1 }, _ => [preferred, current]);
        Check(!missing.CanApply && !missing.HasResolution && !missing.HasRefreshRate && missing.DisplayName == "Panel" &&
            !partial.CanApply && partial.HasResolution && !partial.HasRefreshRate,
            "A missing current mode or driver-default refresh was filled from the mode list");
        Check(RefreshHz(60000, 1001) == 60 && RefreshHz(0, 1) == 0 && RefreshHz(165, 0) == 0 &&
            PanelName(" Model ", null) == "Model" && PanelName(null, @"\\?\DISPLAY#ABC0123#instance") == "ABC0123" &&
            PanelName(null, @"\\?\DISPLAY#Default_Monitor#instance") == "",
            "Invalid timing or an unverified device path was presented as panel data");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
