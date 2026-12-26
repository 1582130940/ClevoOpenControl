// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Base class for event-backed listeners: the backend starts when the first subscriber
/// attaches and stops when the last one leaves, so unused listeners do not poll or hold
/// background resources.
/// </summary>
public abstract class AutoListener<TEventArgs> : IDisposable where TEventArgs : EventArgs
{
    private readonly object _listenerGate = new();
    private readonly Func<bool> _canStart;
    private EventHandler<TEventArgs>? _handlers;
    private bool _started;
    private bool _disposed;

    protected AutoListener(Func<bool>? canStart = null) => _canStart = canStart ?? (() => true);

    public bool IsStarted
    {
        get { lock (_listenerGate) return _started; }
    }

    protected void AddSubscriber(EventHandler<TEventArgs>? handler)
    {
        if (handler is null) return;
        lock (_listenerGate)
        {
            if (_disposed) return;
            _handlers += handler;
            if (!_started && _canStart()) _started = StartCore();
        }
    }

    protected void RemoveSubscriber(EventHandler<TEventArgs>? handler)
    {
        if (handler is null) return;
        lock (_listenerGate)
        {
            _handlers -= handler;
            if (_started && _handlers is null)
            {
                _started = false;
                StopCore();
            }
        }
    }

    public void Restart()
    {
        lock (_listenerGate)
        {
            if (_disposed || _handlers is null) return;
            if (_started)
            {
                _started = false;
                StopCore();
            }
            if (_canStart()) _started = StartCore();
        }
    }

    protected void RaiseEvent(TEventArgs args) => Volatile.Read(ref _handlers)?.Invoke(this, args);

    protected abstract bool StartCore();
    protected abstract void StopCore();

    public void Dispose()
    {
        lock (_listenerGate)
        {
            if (_disposed) return;
            _disposed = true;
            _handlers = null;
            if (_started)
            {
                _started = false;
                StopCore();
            }
        }
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeCore() { }
}
