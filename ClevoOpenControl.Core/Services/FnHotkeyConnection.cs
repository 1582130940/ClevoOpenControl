// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

internal interface IFnHotkeySource : IDisposable
{
    bool IsDirect { get; }
    string StatusText { get; }
    bool Register();
    bool Pump(CancellationToken token, int timeout, Action<int> receive);
}

/// <summary>One listener generation. Opening a handle alone is not a successful subscription.</summary>
internal sealed class FnHotkeyConnection(Func<bool> enable, Func<byte, bool> setReady) : IDisposable
{
    private bool? _enabled;
    private int _enableAttempts;
    private int _readyAttempts;
    private const int RetryLimit = 3;
    internal const int ReenableIntervalMs = 60_000;
    internal IFnHotkeySource? Source { get; private set; }
    internal bool EnableFailed => _enabled == false;

    // Keep a live OutLog subscription until a replacement has actually registered. Log
    // rotation and probes of an unavailable device must not cause additional EC writes.
    internal bool TryAttach(IFnHotkeySource candidate, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || Source?.IsDirect == true ||
                (candidate.IsDirect && _readyAttempts >= RetryLimit) || !candidate.Register() || token.IsCancellationRequested)
                return false;

            // Attempts are driven by successful subscriptions, never by idle timeouts.
            if (_enabled != true && _enableAttempts < RetryLimit)
            {
                _enableAttempts++;
                _enabled = enable();
            }
            if ((candidate.IsDirect && EnableFailed) || token.IsCancellationRequested) return false;
            if (candidate.IsDirect && !setReady(1))
            {
                _readyAttempts++;
                return false;
            }

            if (candidate.IsDirect) _readyAttempts = 0;
            var previous = Source;
            Source = candidate;
            previous?.Dispose();
            return true;
        }
        finally
        {
            if (Source != candidate) candidate.Dispose();
        }
    }

    internal void Disconnect(bool bridgeLost = false)
    {
        var source = Source;
        Source = null;
        if (bridgeLost)
        {
            _enabled = null;
            _enableAttempts = _readyAttempts = 0;
        }
        try
        {
            // Only the exclusive device owner that successfully asserted readiness may
            // clear it. Do so before closing the device, not after another owner can open it.
            if (source?.IsDirect == true) setReady(0);
        }
        finally { source?.Dispose(); }
    }

    // Some EC commands clear the firmware event enable without dropping the ACPI handle,
    // so the direct listener renews it periodically. The log fallback never writes.
    internal bool Reenable()
    {
        if (Source?.IsDirect != true) return false;
        _enabled = enable();
        return _enabled == true;
    }

    internal static int BackoffMs(int failures) => Math.Min(30_000, 1_000 << Math.Clamp(failures, 0, 5));

    public void Dispose() => Disconnect();
}
