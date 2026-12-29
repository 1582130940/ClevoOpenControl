// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy Clevo EC transport for pre-DCHU platforms without a usable CLEVO_GET WMI package
/// interface. Uses the signed PawnIO LpcACPIEC module (ports 0x62/0x66 only) under the
/// Global\Access_EC mutex, replacing the obsolete NTPort/dpmemio drivers.
/// </summary>
internal sealed class ClevoEcService : IDisposable
{
    private const int MaxWritesPerWindow = 30;
    private const long WriteWindowMs = 10_000;
    private const int WaitSpins = 50;
    private const int MutexTimeoutMs = 100;

    private readonly object _gate = new();
    private readonly Queue<long> _writeTicks = new();
    private PawnIoDevice? _device;
    private Mutex? _mutex;
    private bool _initAttempted;
    private bool _disposed;
    private long _writeBlockedUntil;
    private long _lastWriteLog;

    internal bool IsAvailable
    {
        get
        {
            lock (_gate) return EnsureOpenLocked();
        }
    }

    private bool EnsureOpenLocked()
    {
        if (_disposed) return false;
        if (_device is not null) return true;
        if (_initAttempted) return false;
        _initAttempted = true;
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            _mutex = new Mutex(false, @"Global\Access_EC");
        }
        catch
        {
            _mutex = null;
        }
        _device = PawnIoDevice.TryLoadModule("LpcACPIEC.bin", out var error);
        if (_device is null)
        {
            AppEnvironment.Log("Legacy EC: " + error);
            return false;
        }
        return true;
    }

    private bool TryEnterLocked(out bool held)
    {
        held = false;
        if (_mutex is null) return true;
        try
        {
            try { held = _mutex.WaitOne(MutexTimeoutMs); }
            catch (AbandonedMutexException) { held = true; }
            return held;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return false;
        }
    }

    private bool TryReadPortLocked(byte port, out byte value)
    {
        value = 0;
        if (_device is null || !_device.TryExecute("ioctl_pio_read", [port], 1, out var output)) return false;
        value = (byte)output[0];
        return true;
    }

    private bool TryWritePortLocked(byte port, byte value) =>
        _device is not null && _device.TryExecute("ioctl_pio_write", [port, value], 0, out _);

    private bool WaitIbfClearLocked()
    {
        for (int i = 0; i < WaitSpins; i++)
        {
            if (!TryReadPortLocked(LegacyEcRules.EcStatusPort, out byte status)) return false;
            if ((status & 0x02) == 0) return true;
            Thread.Sleep(1);
        }
        return false;
    }

    private bool WaitObfSetLocked()
    {
        for (int i = 0; i < WaitSpins; i++)
        {
            if (!TryReadPortLocked(LegacyEcRules.EcStatusPort, out byte status)) return false;
            if ((status & 0x01) != 0) return true;
            Thread.Sleep(1);
        }
        return false;
    }

    private bool TryReadRamLocked(byte address, out byte value)
    {
        value = 0;
        if (!WaitIbfClearLocked() || !TryWritePortLocked(LegacyEcRules.EcStatusPort, LegacyEcRules.EcReadCommand)) return false;
        if (!WaitIbfClearLocked() || !TryWritePortLocked(LegacyEcRules.EcDataPort, address)) return false;
        if (!WaitObfSetLocked()) return false;
        return TryReadPortLocked(LegacyEcRules.EcDataPort, out value);
    }

    private bool TryCommandLocked(byte command, byte first, byte second)
    {
        if (!WaitIbfClearLocked() || !TryWritePortLocked(LegacyEcRules.EcStatusPort, command)) return false;
        if (!WaitIbfClearLocked() || !TryWritePortLocked(LegacyEcRules.EcDataPort, first)) return false;
        if (!WaitIbfClearLocked() || !TryWritePortLocked(LegacyEcRules.EcDataPort, second)) return false;
        return WaitIbfClearLocked();
    }

    private bool TryRunLocked<T>(Func<T> action, out T result)
    {
        result = default!;
        lock (_gate)
        {
            if (!EnsureOpenLocked()) return false;
            if (!TryEnterLocked(out bool held)) return false;
            try
            {
                result = action();
                return true;
            }
            finally
            {
                if (held)
                {
                    try { _mutex?.ReleaseMutex(); } catch { }
                }
            }
        }
    }

    private bool TryReadStatusLocked(out ClevoEcStatus status)
    {
        status = default;
        if (!TryReadRamLocked(LegacyEcRules.RegCpuTemp, out byte cpuTemp) ||
            !TryReadRamLocked(LegacyEcRules.RegGpuTemp, out byte gpuTemp) ||
            !TryReadRamLocked(LegacyEcRules.RegFan1High, out byte fan1High) ||
            !TryReadRamLocked(LegacyEcRules.RegFan1Low, out byte fan1Low) ||
            !TryReadRamLocked(LegacyEcRules.RegFan2High, out byte fan2High) ||
            !TryReadRamLocked(LegacyEcRules.RegFan2Low, out byte fan2Low) ||
            !TryReadRamLocked(LegacyEcRules.RegFan3High, out byte fan3High) ||
            !TryReadRamLocked(LegacyEcRules.RegFan3Low, out byte fan3Low) ||
            !TryReadRamLocked(LegacyEcRules.RegCpuDuty, out byte cpuDuty) ||
            !TryReadRamLocked(LegacyEcRules.RegGpuDuty, out byte gpuDuty))
            return false;
        status = new ClevoEcStatus(
            cpuTemp, gpuTemp,
            (fan1High << 8) | fan1Low,
            (fan2High << 8) | fan2Low,
            (fan3High << 8) | fan3Low,
            cpuDuty, gpuDuty);
        return true;
    }

    /// <summary>Probes the legacy EC registers; requires a plausible CPU temperature byte.</summary>
    internal bool TryProbe(out ClevoEcStatus status)
    {
        status = default;
        ClevoEcStatus captured = default;
        bool ok = TryRunLocked(() => TryReadStatusLocked(out captured), out bool read) && read;
        if (!ok || FanTelemetryNative.PlausibleTemp(captured.CpuTemp) < 0) return false;
        status = captured;
        return true;
    }

    /// <summary>Reads temperatures, tach counters and duties in one mutex-held sequence.</summary>
    internal bool TryReadFanTelemetry(out byte[] buffer, out ClevoEcStatus status)
    {
        status = default;
        ClevoEcStatus captured = default;
        bool ok = TryRunLocked(() => TryReadStatusLocked(out captured), out bool read) && read;
        buffer = ok ? LegacyEcRules.BuildTelemetryBuffer(captured) : [];
        status = captured;
        return ok;
    }

    internal bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        byte value = 0;
        bool ok = TryRunLocked(() => TryReadRamLocked(LegacyEcRules.RegCpuTemp, out value), out bool read) && read;
        if (!ok) return false;
        int temp = FanTelemetryNative.PlausibleTemp(value);
        if (temp < 0) return false;
        temperatureC = temp;
        return true;
    }

    private bool AllowWriteLocked()
    {
        long now = Environment.TickCount64;
        if (now < _writeBlockedUntil)
        {
            if (now - _lastWriteLog >= 1_000)
            {
                _lastWriteLog = now;
                AppEnvironment.Log("EC fence: legacy EC write cooling down");
            }
            return false;
        }
        while (_writeTicks.Count > 0 && now - _writeTicks.Peek() >= WriteWindowMs)
            _writeTicks.Dequeue();
        if (_writeTicks.Count >= MaxWritesPerWindow)
        {
            _writeBlockedUntil = now + 2_000;
            if (now - _lastWriteLog >= 1_000)
            {
                _lastWriteLog = now;
                AppEnvironment.Log($"EC fence: legacy EC writes exceeded {MaxWritesPerWindow} in {WriteWindowMs / 1000} s; blocking 2 s");
            }
            return false;
        }
        _writeTicks.Enqueue(now);
        return true;
    }

    private bool TrySendPacketLocked(byte[] packet)
    {
        if (packet is not [var command, var first, var second]) return false;
        return TryCommandLocked(command, first, second);
    }

    private bool TryWriteLocked(Func<bool> action)
    {
        lock (_gate)
        {
            if (!EnsureOpenLocked() || !AllowWriteLocked()) return false;
            if (!TryEnterLocked(out bool held)) return false;
            try
            {
                return action();
            }
            finally
            {
                if (held) { try { _mutex?.ReleaseMutex(); } catch { } }
            }
        }
    }

    /// <summary>Applies Auto or 100% Max to the physical fan channels in one EC transaction window.</summary>
    internal bool TrySetFanMode(FanMode mode, int channelMask)
    {
        if (!LegacyEcRules.SupportsFanMode(mode) || channelMask is <= 0 or > 0x07) return false;
        return TryWriteLocked(() =>
        {
            bool all = true;
            for (int channel = 0; channel < LegacyEcRules.MaxFanChannels; channel++)
            {
                if ((channelMask & (1 << channel)) == 0) continue;
                var packet = mode == FanMode.Max
                    ? LegacyEcRules.FanDutyPacket(channel, 100)
                    : LegacyEcRules.FanAutoPacket(channel);
                all &= TrySendPacketLocked(packet);
            }
            if (all) return true;
            // A partial manual write can leave one channel at 100%; hand every attempted channel back.
            for (int channel = 0; channel < LegacyEcRules.MaxFanChannels; channel++)
                if ((channelMask & (1 << channel)) != 0)
                    TrySendPacketLocked(LegacyEcRules.FanAutoPacket(channel));
            return false;
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _device?.Dispose(); } catch { }
            _device = null;
            try { _mutex?.Dispose(); } catch { }
            _mutex = null;
        }
    }
}
