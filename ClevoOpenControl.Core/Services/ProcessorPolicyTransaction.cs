// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

public enum ProcessorPolicyKind { Epp, MaxFrequency }

/// <summary>Inclusive, step-aligned writable range. Zero may be a separate unlimited setting.</summary>
public readonly record struct ProcessorPolicyRange(int Min, int Max, int Step, bool AllowUnlimited)
{
    public bool Contains(int value) => (AllowUnlimited && value == 0) ||
        (Step > 0 && value >= Min && value <= Max && (value - Min) % Step == 0);

    // The slider moves in legal positions, not MHz. Position zero can stand
    // alone, so the first positive position never enters the gap below Min.
    public int LastPosition => (Max - Min) / Step + (AllowUnlimited ? 1 : 0);

    public int? PositionOf(int value) => !Contains(value) ? null : AllowUnlimited && value == 0 ? 0 :
        (value - Min) / Step + (AllowUnlimited ? 1 : 0);

    public int ValueAt(int position)
    {
        if (position < 0 || position > LastPosition) throw new ArgumentOutOfRangeException(nameof(position));
        if (AllowUnlimited && position == 0) return 0;
        return Min + (position - (AllowUnlimited ? 1 : 0)) * Step;
    }

    internal static ProcessorPolicyRange? Create(ProcessorPolicyKind kind, uint min, uint max, uint step, int classMaxMhz)
    {
        if (min > max || step is 0 or > int.MaxValue) return null;
        bool frequency = kind == ProcessorPolicyKind.MaxFrequency;
        if (frequency)
        {
            if (classMaxMhz < WindowsProcessorPolicyService.MaxFrequencyMinMhz) return null;
            max = Math.Min(max, (uint)Math.Min(classMaxMhz, WindowsProcessorPolicyService.MaxFrequencyCeilingMhz));
        }
        else if (max > 10_000) return null;
        if (min > max) return null;
        // Keep the grid anchored at the Windows minimum, even when the app or
        // the class imposes a tighter limit. Do not silently round user input.
        bool unlimited = frequency && min == 0;
        max -= (max - min) % step;
        if (frequency && min < WindowsProcessorPolicyService.MaxFrequencyMinMhz)
        {
            uint delta = WindowsProcessorPolicyService.MaxFrequencyMinMhz - min;
            min += (delta + step - 1) / step * step;
        }
        if (min > max || (!unlimited && min == max)) return null;
        return new((int)min, (int)max, (int)step, unlimited);
    }
}

public sealed record ProcessorPolicyReading(Guid Scheme, ProcessorPolicyKind Kind, int EfficiencyClass,
    int? Ac, int? Dc, ProcessorPolicyRange? Range)
{
    public bool Editable => Scheme != Guid.Empty && Ac.HasValue && Dc.HasValue && Range.HasValue;
    public bool Accepts(int ac, int dc) => Editable && Range is { } range &&
        (ac == Ac || range.Contains(ac)) && (dc == Dc || range.Contains(dc));
}

public readonly record struct ProcessorPolicyChange(ProcessorPolicyReading Original, int Ac, int Dc);

internal interface IProcessorPolicyStore
{
    Guid ActiveScheme();
    int? Read(Guid scheme, Guid setting, bool ac);
    bool Write(Guid scheme, Guid setting, bool ac, int value);
    bool Activate(Guid scheme);
    ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz);
}

internal readonly record struct PolicyWrite(Guid Scheme, Guid Setting, string Name, int Ac, int Dc,
    int? ExpectedAc = null, int? ExpectedDc = null, int MaxIndex = int.MaxValue);

/// <summary>One active-plan transaction, also used by multi-plan core parking.</summary>
internal static class ProcessorPolicyTransaction
{
    private readonly record struct Index(PolicyWrite Pair, bool Ac, int Before, int Requested)
    {
        internal string Target => $"{Pair.Name} {(Ac ? "AC" : "DC")}";
    }

    internal static PowerWriteResult Apply(IProcessorPolicyStore store, Guid active, IReadOnlyList<PolicyWrite> pairs,
        Action<string>? log = null, string label = "Processor policy")
    {
        if (active == Guid.Empty || pairs.Count == 0) return new(PowerWriteStatus.NotWritten);
        var snapshot = new List<Index>(pairs.Count * 2);
        var attempted = new List<Index>();
        bool activationAttempted = false;
        string target = "Windows";
        bool IsActive() => store.ActiveScheme() == active;
        int? Read(Index index) => store.Read(index.Pair.Scheme, index.Pair.Setting, index.Ac);
        bool Unchanged(Index index)
        {
            int? current = Read(index);
            if (current == index.Before) return true;
            log?.Invoke($"{label} changed at {index.Target}: expected={index.Before}, current={current}");
            return false;
        }
        bool VerifyRequested()
        {
            foreach (var index in snapshot)
            {
                target = index.Target;
                if (Read(index) != index.Requested) return false;
            }
            target = "Windows";
            return IsActive();
        }

        try
        {
            if (!IsActive()) return new(PowerWriteStatus.Stale);
            var seen = new HashSet<(Guid, Guid)>();
            foreach (var pair in pairs)
            {
                if (pair.Scheme == Guid.Empty || pair.Setting == Guid.Empty || pair.Ac < 0 || pair.Dc < 0 ||
                    pair.Ac > pair.MaxIndex || pair.Dc > pair.MaxIndex ||
                    !seen.Add((pair.Scheme, pair.Setting))) return new(PowerWriteStatus.NotWritten, pair.Name);
                foreach (bool ac in new[] { true, false })
                {
                    target = $"{pair.Name} {(ac ? "AC" : "DC")}";
                    if (store.Read(pair.Scheme, pair.Setting, ac) is not int before || before < 0 || before > pair.MaxIndex)
                        return new(PowerWriteStatus.NotWritten, target);
                    if ((ac ? pair.ExpectedAc : pair.ExpectedDc) is int expected && before != expected)
                    {
                        log?.Invoke($"{label} changed at {target}: expected={expected}, current={before}");
                        return new(PowerWriteStatus.Stale, target);
                    }
                    snapshot.Add(new(pair, ac, before, ac ? pair.Ac : pair.Dc));
                }
            }
            // Preflight is complete for *all* classes and both power sources.
            foreach (var index in snapshot)
            {
                if (index.Before == index.Requested) continue;
                target = index.Target;
                if (!IsActive() || !Unchanged(index))
                    return attempted.Count == 0 ? new(PowerWriteStatus.Stale, target) : Restore();
                attempted.Add(index); // Windows may change the index even on failure.
                if (!store.Write(index.Pair.Scheme, index.Pair.Setting, index.Ac, index.Requested) ||
                    Read(index) != index.Requested) return Restore();
            }
            if (!VerifyRequested()) return attempted.Count == 0 ? new(PowerWriteStatus.Stale, target) : Restore();
            if (attempted.Count > 0)
            {
                // Never reactivate a plan the user has just switched away from.
                activationAttempted = true;
                if (!store.Activate(active) || !VerifyRequested()) return Restore();
            }
            return new(PowerWriteStatus.Verified);
        }
        catch (Exception ex)
        {
            target += $" ({ex.GetType().Name})";
            return attempted.Count == 0 ? new(PowerWriteStatus.NotWritten, target) : Restore();
        }

        PowerWriteResult Restore()
        {
            // Reverse only attempted writes. An unexpected third value belongs to
            // someone else; never overwrite it just to force a clean rollback.
            for (int i = attempted.Count - 1; i >= 0; i--)
            {
                var index = attempted[i];
                try
                {
                    if (Read(index) == index.Requested)
                        store.Write(index.Pair.Scheme, index.Pair.Setting, index.Ac, index.Before);
                }
                catch { /* Verify separately, and continue restoring other indices. */ }
            }
            try
            {
                bool restored = !activationAttempted || (IsActive() && store.Activate(active));
                foreach (var index in snapshot) restored &= Read(index) == index.Before;
                if (restored && (!activationAttempted || IsActive())) return new(PowerWriteStatus.Restored, target);
            }
            catch { /* An unverifiable restore must remain visible to the caller. */ }
            return new(PowerWriteStatus.Partial, target);
        }
    }
}
