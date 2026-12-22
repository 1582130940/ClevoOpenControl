// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class ProcessorPolicyEditorTests
{
    internal static void Run()
    {
        var classes = ProcessorFrequencyService.SafeModeClasses();
        var scheme = Guid.NewGuid();
        var loc = LocalizationService.Instance;
        const ProcessorPolicyKind frequency = ProcessorPolicyKind.MaxFrequency;
        const ProcessorPolicyKind epp = ProcessorPolicyKind.Epp;
        var p = new ProcessorPolicyEditor(new(scheme, frequency, 1, 0, 3200, new(100, 4900, 100, true)), classes[0], loc);
        var e = new ProcessorPolicyEditor(new(scheme, frequency, 0, 3900, 0, new(100, 4300, 100, true)), classes[1], loc);
        var efficiency = new ProcessorPolicyEditor(new(scheme, epp, 1, 25, 50, new(0, 100, 5, false)), classes[0], loc);
        var partial = new ProcessorPolicyEditor(new(scheme, epp, 0, 40, null, new(0, 100, 1, false)), classes[1], loc);
        ProcessorPolicyEditor[] rows = [p, e, efficiency, partial];
        ProcessorPolicyChange[] Changes(ProcessorPolicyKind kind) => ProcessorPolicyEditor.Changes(rows, kind);
        Check(Changes(frequency).Length == 0 && Changes(epp).Length == 0 && !partial.Reading.Editable &&
            partial.Ac == "40" && partial.Dc == loc["Common.NotAvailable"], "Read-only or unchanged input became a write");
        Check(p.RangeTip == $"0 / 100–4900 MHz · {loc.Format("Power.Policy.Step", 100)}" &&
            efficiency.RangeTip == $"0–100 · {loc.Format("Power.Policy.Step", 5)}" && partial.RangeTip == loc["Common.NotAvailable"],
            "Per-class tips must retain the limits, step and optional unlimited value");
        efficiency.Ac = "26";
        Check(Changes(epp).Length == 0 && efficiency.Ac == "26" && efficiency.AcPosition == 5,
            "Removing range labels must not round or apply an off-step EPP draft");
        efficiency.Ac = "25";
        p.Ac = "4800";
        efficiency.DcPosition = 12;
        Check(Changes(frequency).SequenceEqual([new ProcessorPolicyChange(p.Reading, 4800, 3200)]) &&
            Changes(epp).SequenceEqual([new ProcessorPolicyChange(efficiency.Reading, 25, 60)]),
            "A single-class edit must preserve the other source, class and policy");
        e.Dc = "4600";
        Check(Changes(frequency).Length == 0 && e.Dc == "4600" && e.DcPosition == 0,
            "A lower class ceiling must reject the entire group without rounding the text");
        e.Dc = "3299";
        Check(Changes(frequency).Length == 0, "An off-step draft silently skipped its core class");
        e.Dc = "3300";
        Check(Changes(frequency).SequenceEqual([new ProcessorPolicyChange(p.Reading, 4800, 3200),
            new ProcessorPolicyChange(e.Reading, 3900, 3300)]), "The two core classes lost their individual values");
        p.AcPosition = 0;
        Check(Changes(frequency).Length == 1 && Changes(frequency)[0].Original == e.Reading,
            "An unchanged unlimited preset was submitted again");
        var restored = new ProcessorPolicyEditor(e.Reading, classes[1], loc, e);
        var changed = new ProcessorPolicyEditor(e.Reading with { Scheme = Guid.NewGuid() }, classes[1], loc, e);
        Check(restored.Dc == "3300" && changed.Dc == "0", "A draft crossed power plans or was lost after an unrelated edit");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
