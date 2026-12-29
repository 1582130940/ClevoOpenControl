// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Pure supervision rules for the asynchronous LibreHardwareMonitor sampler: exponential
/// failure backoff, hung-pass detection and stale-read grace. I/O and timing stay in
/// LhmSensorService so these decisions can be unit-tested deterministically.
/// </summary>
internal static class LhmSupervisionRules
{
    internal const int RetryBaseMs = TelemetryCadence.LhmRetryBaseMs;
    internal const int RetryMaxMs = TelemetryCadence.LhmFailureCooldownMs;
    internal const int MaxConcurrentSamples = 2;

    internal static int RetryDelayMs(int consecutiveFailures)
    {
        if (consecutiveFailures <= 0) return 0;
        int exponent = Math.Clamp(consecutiveFailures - 1, 0, 4);
        return Math.Min(RetryMaxMs, RetryBaseMs << exponent);
    }

    internal static bool IsHung(long nowMs, long startedMs, int watchdogMs) =>
        startedMs > 0 && nowMs >= startedMs && nowMs - startedMs >= watchdogMs;

    internal static bool CanServeStale(long nowMs, long expiresMs, int graceMs) =>
        expiresMs > 0 && nowMs >= 0 && nowMs < expiresMs + graceMs;

    /// <summary>Bounds abandoned native calls so a permanently stuck driver cannot spawn threads forever.</summary>
    internal static bool CanStartSample(int inFlight) => inFlight < MaxConcurrentSamples;
}
