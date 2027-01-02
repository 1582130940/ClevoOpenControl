// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>Verified refers to the addressed store, never to an effective CPU limit.</summary>
public enum PowerWriteStatus { NotWritten, Stale, Verified, Restored, Partial }

public readonly record struct PowerWriteResult(PowerWriteStatus Status, string? Target = null, bool PreferenceNotSaved = false)
{
    // A failed local preference save does not invalidate a verified device read-back.
    public bool Success => Status == PowerWriteStatus.Verified;
}

/// <summary>The page-6 edit baseline, including fields not represented by a UI value.</summary>
public sealed class DchuPowerProfile
{
    internal DchuPowerProfile(byte[] block, int? pl1, int? pl2, float? time)
    {
        Block = block;
        Pl1 = pl1;
        Pl2 = pl2;
        Pl1Time = time;
    }

    internal byte[] Block { get; }
    public int? Pl1 { get; }
    public int? Pl2 { get; }
    public float? Pl1Time { get; }
    public bool Matches(DchuPowerProfile? other) => other is not null && Block.AsSpan().SequenceEqual(other.Block);
}

/// <summary>Named hardware limits shared by power pages, validation and vendor I/O.</summary>
public static class PowerLimits
{
    public const int DchuMaxWatts = 4095;
    public const double LivePlMaxWatts = 4096.0;
    public const int PlTimeMaxSeconds = 128;
    public const int GpuMaxWatts = 1000;
    public const double GpuToleranceWatts = 0.5;
}

/// <summary>Only page 6 bytes 32..44. The caller holds the hardware write gate.</summary>
internal static class PowerLimitTransaction
{
    internal const int Start = 32;
    internal const int Length = 13;
    internal const int MinWatts = 1;
    internal const int MaxWatts = PowerLimits.DchuMaxWatts;
    internal static ReadOnlySpan<int> TimeOptions =>
        [1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, PowerLimits.PlTimeMaxSeconds];

    internal static bool ValidRequest(int pl1, int pl2, float? time) =>
        pl1 >= MinWatts && pl1 <= pl2 && pl2 <= MaxWatts &&
        (time is not float t || (t is >= 1 and <= PowerLimits.PlTimeMaxSeconds && t == (int)t && TimeOptions.Contains((int)t)));

    internal static bool ValidSnapshot(byte[]? block) => block is { Length: Length } && block[0] <= 1;

    internal static PowerWriteResult Save(int pl1, int pl2, float? time, byte[]? expected,
        Func<byte[]?> read, Func<int, byte[], bool> write, Func<byte[], bool> verify, Func<bool> savePreference)
    {
        var result = SaveProfile(pl1, pl2, time, expected, read, write, verify);
        if (!result.Success) return result;

        // Still under the caller's gate, but outside the device rollback boundary.
        try { return result with { PreferenceNotSaved = !savePreference() }; }
        catch (Exception) { return result with { PreferenceNotSaved = true }; }
    }

    private static PowerWriteResult SaveProfile(int pl1, int pl2, float? time, byte[]? expected,
        Func<byte[]?> read, Func<int, byte[], bool> write, Func<byte[], bool> verify)
    {
        if (!ValidRequest(pl1, pl2, time)) return new(PowerWriteStatus.NotWritten, "DCHU 6");
        byte[] before;
        try
        {
            var snapshot = read();
            if (!ValidSnapshot(snapshot)) return new(PowerWriteStatus.NotWritten, "DCHU 6/32");
            before = snapshot!.ToArray();
            if (expected is not null && !before.AsSpan().SequenceEqual(expected))
                return new(PowerWriteStatus.Stale, "DCHU 6/32");
        }
        catch (Exception ex) { return new(PowerWriteStatus.NotWritten, $"DCHU 6/32 ({ex.GetType().Name})"); }

        // The save flag must be the last forward write. A transport can fail after
        // modifying a field, so even failure of the first write needs checking.
        string target = "DCHU 6/33";
        var staged = before.ToArray();
        bool Put(int offset, byte[] value)
        {
            target = $"DCHU 6/{offset}";
            value.CopyTo(staged, offset - Start);
            if (!write(offset, value)) return false;
            // A deduplicated or ignored field can report success. Do not advance
            // to the next field (especially the commit flag) on an unverified write.
            return offset == Start || staged.AsSpan().SequenceEqual(read());
        }
        try
        {
            if (Put(33, BitConverter.GetBytes(pl1)) && Put(37, BitConverter.GetBytes(pl2)) &&
                (!time.HasValue || Put(41, BitConverter.GetBytes(time.Value))) && Put(32, [1]))
            {
                target = "DCHU 6/32–44";
                var actual = read();
                if (actual is not null && staged.AsSpan().SequenceEqual(actual) && verify(actual))
                    return new(PowerWriteStatus.Verified);
            }
        }
        catch (Exception ex) { target += $" ({ex.GetType().Name})"; }

        // Do not trust a successful transport status (including a deduplicated
        // write). Check the original bytes, not just decoded watts or time.
        bool OriginalBytesPresent()
        {
            try { return before.AsSpan().SequenceEqual(read()); }
            catch { return false; }
        }
        if (!OriginalBytesPresent())
        {
            try { write(Start, before.ToArray()); }
            catch { /* A failed transport can still have restored the block. */ }
            if (!OriginalBytesPresent()) return new(PowerWriteStatus.Partial, target);
        }
        return new(PowerWriteStatus.Restored, target);
    }
}
