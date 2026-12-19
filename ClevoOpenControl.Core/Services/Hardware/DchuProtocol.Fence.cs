// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

public static partial class DchuProtocol
{
    private const int MaxCommandWritesPerWindow = 200;
    private const int MaxCommandReadsPerWindow = 1200;
    private const int MaxAppWritesPerWindow = 600;
    private const long FenceWindowMs = 10_000;
    private const long CommandWriteCooldownMs = 2_000;
    private const long CommandReadCooldownMs = 1_000;
    private const long AppWriteCooldownMs = 1_000;
    private static readonly Queue<long> CommandWriteTicks = new();
    private static readonly Queue<long> CommandReadTicks = new();
    private static readonly Queue<long> AppWriteTicks = new();
    private static long _commandWriteBlockedUntil;
    private static long _commandReadBlockedUntil;
    private static long _appWriteBlockedUntil;
    private static long _lastFenceLog;
    private static readonly Dictionary<string, (uint Hash, long Tick)> RecentMutations = new();
    private static readonly Dictionary<string, byte[]> RecentPackageOutputs = new(StringComparer.Ordinal);
    private static string _lastMutationKey = string.Empty;
    private static readonly Dictionary<(int Page, int Offset), (byte[] Data, long Tick)> RecentAppWrites = new();

    /// <summary>Must be called while holding LoadGate.</summary>
    private static bool AllowWindowLocked(Queue<long> ticks, int max, long windowMs,
        ref long blockedUntil, long cooldownMs, string label)
    {
        long now = Environment.TickCount64;
        if (now < blockedUntil)
        {
            if (now - _lastFenceLog >= 1_000)
            {
                _lastFenceLog = now;
                AppEnvironment.Log($"EC fence: {label} cooling down");
            }
            return false;
        }
        while (ticks.Count > 0 && now - ticks.Peek() >= windowMs)
            ticks.Dequeue();
        if (ticks.Count >= max)
        {
            blockedUntil = now + cooldownMs;
            if (now - _lastFenceLog >= 1_000)
            {
                _lastFenceLog = now;
                AppEnvironment.Log($"EC fence: {label} exceeded {max} calls in {windowMs / 1000} s; blocking {cooldownMs / 1000} s");
            }
            return false;
        }
        ticks.Enqueue(now);
        return true;
    }

    private static bool AllowCommandWriteLocked() =>
        AllowWindowLocked(CommandWriteTicks, MaxCommandWritesPerWindow, FenceWindowMs,
            ref _commandWriteBlockedUntil, CommandWriteCooldownMs, "command writes");

    private static bool AllowCommandReadLocked() =>
        AllowWindowLocked(CommandReadTicks, MaxCommandReadsPerWindow, FenceWindowMs,
            ref _commandReadBlockedUntil, CommandReadCooldownMs, "command reads");

    private static bool AllowAppWriteLocked() =>
        AllowWindowLocked(AppWriteTicks, MaxAppWritesPerWindow, FenceWindowMs,
            ref _appWriteBlockedUntil, AppWriteCooldownMs, "AppSettings writes");

    /// <summary>Must be called while holding LoadGate. Returns true when the same write was just applied.</summary>
    private static bool IsDuplicateMutationLocked(string key, uint hash, int duplicateWindowMs)
    {
        long now = Environment.TickCount64;
        if (RecentMutations.TryGetValue(key, out var last) &&
            last.Hash == hash && now - last.Tick < duplicateWindowMs)
        {
            return true;
        }
        return false;
    }

    /// <summary>Must be called while holding LoadGate after the native call succeeded.</summary>
    private static void RecordMutationLocked(string key, uint hash)
    {
        // Duplicate suppression only covers two identical consecutive commands. Any different
        // mutation in between (for example restoring auto before a manual duty) clears history
        // so a needed state-changing command is never skipped.
        if (!string.Equals(_lastMutationKey, key, StringComparison.Ordinal))
        {
            RecentMutations.Clear();
            RecentPackageOutputs.Clear();
            _lastMutationKey = key;
        }
        if (RecentMutations.Count > 256)
        {
            RecentMutations.Clear();
            RecentPackageOutputs.Clear();
        }
        RecentMutations[key] = (hash, Environment.TickCount64);
    }

    private static uint HashPayload(int seed, byte[] data, int length)
    {
        uint hash = unchecked((uint)seed * 2166136261u);
        for (int i = 0; i < length; i++)
        {
            hash ^= data[i];
            hash = unchecked(hash * 16777619u);
        }
        return hash;
    }
}
