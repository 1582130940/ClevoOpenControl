// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Host-side effects that the per-key MCU cannot generate on its own:
/// - Blink: per-LED frame blinking driven by a timer. Custom variant uses the saved
///   120-LED colour matrix; random variant generates new per-LED colours every cycle.
/// - Ripple / FadeInOut: low-level keyboard hook that forwards key presses to the MCU as
///   command 7 (ripple) or 8 (fade) events; the MCU animates the spread itself.
/// </summary>
public sealed class PerKeyEffectEngine : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmQuit = 0x0012;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int LlkhfExtended = 0x01;
    private const int QueueCapacity = 128;

    private readonly object _gate = new();
    private readonly object _frameLock = new();
    private readonly HashSet<int> _held = new();
    private readonly Func<bool>? _isAsleep;
    private readonly int[] _blinkFrame = new int[120];
    private int[] _blinkMatrix = [];
    private volatile bool _blinkOn;
    private volatile bool _blinkFrameValid;
    private PerKeyHidService? _hid;
    private KeyboardEffect _effect;
    private bool _blinkRandom;
    private bool _custom;
    private bool _enabled;
    private int _color;
    private volatile int _brightness;
    private volatile int _speedIndex;
    private volatile bool _running;
    private CancellationTokenSource? _cts;
    private Thread? _worker;
    private Thread? _hookThread;
    private Thread? _eventWorker;
    private uint _hookThreadId;
    private LowLevelKeyboardProc? _hookProc;
    private IntPtr _hook;
    private BlockingCollection<byte>? _events;
    private ManualResetEventSlim? _hookReady;
    private volatile bool _hookFailed;

    public PerKeyEffectEngine(Func<bool>? isAsleep = null)
    {
        _isAsleep = isAsleep;
    }

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    /// <summary>
    /// Returns the current blink frame so the UI preview can mirror the hardware exactly:
    /// the on/off phase and (for random blink) the per-LED colours currently displayed.
    /// </summary>
    public bool TryGetBlinkFrame(out bool on, out int[] colors)
    {
        // Uses a dedicated snapshot lock so UI rendering never blocks on HID I/O.
        lock (_frameLock)
        {
            if (!_running || !_blinkFrameValid)
            {
                on = false;
                colors = [];
                return false;
            }
            on = _blinkOn;
            colors = (int[])_blinkFrame.Clone();
            return true;
        }
    }

    private bool IsAsleep()
    {
        try { return _isAsleep?.Invoke() ?? false; }
        catch { return false; }
    }

    public KeyboardEffect Effect
    {
        get { lock (_gate) return _effect; }
    }

    /// <summary>
    /// Starts software blink. <paramref name="randomPerKey"/> selects new random per-LED colours
    /// each cycle; otherwise the supplied 120-colour matrix is used.
    /// </summary>
    public bool StartBlink(IReadOnlyList<int> matrix, bool randomPerKey, int brightness, int speed, bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        Stop();
        lock (_gate)
        {
            var hid = PerKeyHidService.TryOpen(out var error);
            if (hid is null)
            {
                AppEnvironment.Log("Per-key blink HID open failed: " + error);
                return false;
            }
            _hid = hid;
            _effect = KeyboardEffect.Blink;
            _blinkRandom = randomPerKey;
            _custom = !randomPerKey;
            _enabled = enabled;
            _brightness = Math.Clamp(brightness, 0, 4);
            _speedIndex = Math.Clamp(speed - 1, 0, 2);
            _cts = new CancellationTokenSource();
            _running = true;
            _blinkOn = false;
            lock (_frameLock) { _blinkFrameValid = false; }
            _blinkMatrix = new int[120];
            for (int i = 0; i < 120; i++)
                _blinkMatrix[i] = i < matrix.Count ? matrix[i] & 0xFFFFFF : 0;

            // Enter static mode first; blink is then driven by toggling the brightness level.
            bool ok = hid.TrySend(0, 12, 0, 0, 0);
            if (ok) Thread.Sleep(100);
            if (ok && _enabled && _brightness > 0)
            {
                var frame = PrepareBlinkFrame(_blinkRandom);
                ok = SendMatrix(hid, frame);
                ok &= hid.TrySend(9, (byte)LightingRulesNative.PerKeyBrightnessRaw(_brightness), (byte)_speedIndex, 0, 0);
                _blinkOn = ok;
            }
            else
            {
                PrepareBlinkFrame(false);
                ok &= hid.TrySend(9, 0, 0, 0, 0);
            }
            if (!ok)
            {
                AppEnvironment.Log("Per-key blink initialization failed");
                StopLockedFields();
                return false;
            }
            var token = _cts.Token;
            _worker = new Thread(() => BlinkLoop(token)) { IsBackground = true, Name = "PerKeyBlink" };
            _worker.Start();
            return true;
        }
    }

    /// <summary>
    /// Starts an event-driven ripple or fade effect. The keyboard hook and the MCU writer run on
    /// their own threads; key events are queued so the hook callback never performs I/O.
    /// </summary>
    public bool StartReactive(KeyboardEffect effect, bool custom, int color, int brightness, int speed, bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (effect is not (KeyboardEffect.Ripple or KeyboardEffect.FadeInOut)) return false;
        Stop();
        bool started = true;
        lock (_gate)
        {
            var hid = PerKeyHidService.TryOpen(out var error);
            if (hid is null)
            {
                AppEnvironment.Log("Per-key reactive HID open failed: " + error);
                return false;
            }
            _hid = hid;
            _effect = effect;
            _custom = custom;
            _enabled = enabled;
            _color = color & 0xFFFFFF;
            _brightness = Math.Clamp(brightness, 0, 4);
            _speedIndex = Math.Clamp(speed - 1, 0, 2);
            _cts = new CancellationTokenSource();
            _events = new BlockingCollection<byte>(new ConcurrentQueue<byte>(), QueueCapacity);
            _hookReady = new ManualResetEventSlim(false);
            _hookFailed = false;
            _running = true;
            _held.Clear();

            // MCU setup: command 7 enters the ripple/fade engine; brightness + speed follow.
            bool setup = hid.TrySend(7, 0, 0, 0, 0);
            byte level = enabled ? (byte)LightingRulesNative.PerKeyBrightnessRaw(_brightness) : (byte)0;
            byte speedByte = enabled ? (byte)_speedIndex : (byte)0;
            setup &= hid.TrySend(9, level, speedByte, 0, 0);
            if (!setup)
            {
                AppEnvironment.Log($"Per-key {effect} setup failed");
                StopLockedFields();
                return false;
            }

            var token = _cts.Token;
            _eventWorker = new Thread(() => ReactiveOutputLoop(token)) { IsBackground = true, Name = "PerKeyReactiveOut" };
            _eventWorker.Start();
            _hookThread = new Thread(KeyboardHookThread) { IsBackground = true, Name = "PerKeyReactiveHook" };
            _hookThread.Start();
            bool ready = _hookReady.Wait(TimeSpan.FromSeconds(2));
            if (ready && !_hookFailed) return true;
            AppEnvironment.Log($"Per-key {effect} keyboard hook failed to start");
            started = false;
        }
        if (!started)
        {
            // Worker threads were already started; stop and join them normally instead of
            // disposing their CTS/event collection while they may still be running.
            Stop();
            return false;
        }
        return true;
    }

    /// <summary>Stops any running effect and releases its HID handle / keyboard hook.</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        BlockingCollection<byte>? events;
        Thread? eventWorker, worker, hookThread;
        ManualResetEventSlim? hookReady;
        uint hookThreadId;
        lock (_gate)
        {
            if (!_running && _hid is null && _worker is null && _hookThread is null && _eventWorker is null && _cts is null)
                return;
            _running = false;
            cts = _cts; _cts = null;
            events = _events; _events = null;
            eventWorker = _eventWorker; _eventWorker = null;
            worker = _worker; _worker = null;
            hookThread = _hookThread; _hookThread = null;
            hookReady = _hookReady; _hookReady = null;
            hookThreadId = _hookThreadId;
            _hookThreadId = 0;
        }

        try { cts?.Cancel(); } catch { }
        try { events?.CompleteAdding(); } catch { }
        try { hookReady?.Set(); } catch { }
        if (hookThreadId != 0)
        {
            try { PostThreadMessageW(hookThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
        JoinQuietly(eventWorker);
        JoinQuietly(worker);
        JoinQuietly(hookThread);
        bool eventWorkerAlive = eventWorker is { IsAlive: true };
        bool workerAlive = worker is { IsAlive: true };
        bool hookThreadAlive = hookThread is { IsAlive: true };

        lock (_gate)
        {
            // Never leave the keyboard dark if a blink cycle happened to end in the off phase.
            if (_effect == KeyboardEffect.Blink && _enabled && _brightness > 0 && _hid is not null)
            {
                try { _hid.TrySend(9, (byte)LightingRulesNative.PerKeyBrightnessRaw(Math.Clamp(_brightness, 0, 4)), (byte)_speedIndex, 0, 0); } catch { }
            }
            _blinkOn = false;
            lock (_frameLock) { _blinkFrameValid = false; }
            try { _hid?.Dispose(); } catch { }
            _hid = null;
            // A timed-out hook thread still owns the native callback and hook handle; keep the
            // delegate rooted and let the thread's finally block unhook so the OS cannot call
            // into a collected delegate or an already-cleared hook handle.
            if (!hookThreadAlive)
            {
                _hook = IntPtr.Zero;
                _hookProc = null;
            }
            // Do not dispose synchronization objects while a worker may still be using them.
            if (!eventWorkerAlive) { try { events?.Dispose(); } catch { } }
            if (!workerAlive && !eventWorkerAlive) { try { cts?.Dispose(); } catch { } }
            try { hookReady?.Dispose(); } catch { }
        }
    }

    /// <summary>Cleans up fields synchronously; only valid before worker threads are started.</summary>
    private void StopLockedFields()
    {
        _running = false;
        _blinkOn = false;
        lock (_frameLock) { _blinkFrameValid = false; }
        try { _cts?.Cancel(); } catch { }
        try { _events?.CompleteAdding(); } catch { }
        _events = null;
        try { _hookReady?.Dispose(); } catch { }
        _hookReady = null;
        try { _hid?.Dispose(); } catch { }
        _hid = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _worker = null;
        _eventWorker = null;
        _hookThread = null;
        _hook = IntPtr.Zero;
        _hookProc = null;
        _hookThreadId = 0;
    }

    private static void JoinQuietly(Thread? thread)
    {
        if (thread is null || !thread.IsAlive) return;
        try { thread.Join(1500); } catch { }
    }

    private void BlinkLoop(CancellationToken token)
    {
        bool on = true;
        bool pausedBySleep = false;
        int consecutiveFailures = 0;
        while (!token.IsCancellationRequested)
        {
            if (IsAsleep())
            {
                pausedBySleep = true;
                if (token.WaitHandle.WaitOne(400)) break;
                continue;
            }
            if (pausedBySleep)
            {
                pausedBySleep = false;
                lock (_gate)
                {
                    if (!_running || _hid is null) break;
                    try
                    {
                        if (!_enabled || _brightness <= 0)
                        {
                            _blinkOn = false;
                            _hid.TrySend(9, 0, 0, 0, 0);
                        }
                        else
                        {
                            on = true;
                            var frame = PrepareBlinkFrame(_blinkRandom);
                            bool wakeOk = SendMatrix(_hid, frame);
                            wakeOk &= _hid.TrySend(9, (byte)LightingRulesNative.PerKeyBrightnessRaw(_brightness), (byte)_speedIndex, 0, 0);
                            _blinkOn = wakeOk;
                            if (wakeOk) consecutiveFailures = 0;
                        }
                    }
                    catch (Exception ex) { AppEnvironment.Log("Per-key blink wake failed", ex); }
                }
            }
            int speed = _speedIndex;
            int period = speed switch { 0 => 900, 1 => 720, _ => 560 };
            int wait = on ? (int)(period * 0.52) : (int)(period * 0.48);
            if (token.WaitHandle.WaitOne(wait)) break;
            on = !on;
            lock (_gate)
            {
                if (!_running || _hid is null) break;
                try
                {
                    bool ok = true;
                    if (!_enabled || _brightness <= 0)
                    {
                        _blinkOn = false;
                        ok = _hid.TrySend(9, 0, 0, 0, 0);
                    }
                    else if (on)
                    {
                        var frame = PrepareBlinkFrame(_blinkRandom);
                        ok = SendMatrix(_hid, frame);
                        ok &= _hid.TrySend(9, (byte)LightingRulesNative.PerKeyBrightnessRaw(_brightness), (byte)_speedIndex, 0, 0);
                        _blinkOn = ok;
                    }
                    else
                    {
                        ok = _hid.TrySend(9, 0, 0, 0, 0);
                        _blinkOn = false;
                    }
                    if (!ok)
                    {
                        consecutiveFailures++;
                        if (consecutiveFailures >= 5)
                        {
                            AppEnvironment.Log("Per-key blink stopped after repeated HID write failures");
                            _running = false;
                            break;
                        }
                    }
                    else consecutiveFailures = 0;
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log("Per-key blink tick failed", ex);
                    if (++consecutiveFailures >= 5)
                    {
                        _running = false;
                        break;
                    }
                }
            }
        }
    }

    private int[] PrepareBlinkFrame(bool randomPerKey)
    {
        var frame = new int[120];
        if (randomPerKey)
        {
            for (int i = 0; i < 120; i++)
            {
                var c = RandomHueColor();
                frame[i] = (c.R << 16) | (c.G << 8) | c.B;
            }
        }
        else
        {
            for (int i = 0; i < 120; i++)
                frame[i] = i < _blinkMatrix.Length ? _blinkMatrix[i] : 0;
        }
        lock (_frameLock)
        {
            Array.Copy(frame, _blinkFrame, 120);
            _blinkFrameValid = true;
        }
        return frame;
    }

    private static bool SendMatrix(PerKeyHidService hid, int[] matrix)
    {
        for (int i = 0; i < 120; i++)
        {
            int rgb = i < matrix.Length ? matrix[i] & 0xFFFFFF : 0;
            byte cell = (byte)(((i / 20) << 5) | (i % 20));
            if (!hid.TrySend(1, cell, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)))
                return false;
        }
        return true;
    }

    private static (byte R, byte G, byte B) RandomHueColor()
    {
        double hue = Random.Shared.NextDouble() * 360.0;
        const double s = 0.84, v = 1.0;
        double c = v * s;
        double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
        double m = v - c;
        double r, g, b;
        if (hue < 60) { r = c; g = x; b = 0; }
        else if (hue < 120) { r = x; g = c; b = 0; }
        else if (hue < 180) { r = 0; g = c; b = x; }
        else if (hue < 240) { r = 0; g = x; b = c; }
        else if (hue < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return ((byte)Math.Clamp((r + m) * 255, 0, 255),
                (byte)Math.Clamp((g + m) * 255, 0, 255),
                (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private void ReactiveOutputLoop(CancellationToken token)
    {
        var events = _events;
        if (events is null) return;
        int consecutiveFailures = 0;
        try
        {
            foreach (byte key in events.GetConsumingEnumerable(token))
            {
                lock (_gate)
                {
                    if (!_running || _hid is null) continue;
                    byte cmd = _effect == KeyboardEffect.Ripple ? (byte)7 : (byte)8;
                    bool ok;
                    if (_custom)
                    {
                        ok = _hid.TrySend(cmd, key, (byte)((_color >> 16) & 0xFF),
                            (byte)((_color >> 8) & 0xFF), (byte)(_color & 0xFF));
                    }
                    else
                    {
                        ok = _hid.TrySend(cmd, 0xFF, key, 0, 0);
                    }
                    if (!ok)
                    {
                        AppEnvironment.Log($"Per-key {_effect} event send failed (key=0x{key:X2})");
                        if (++consecutiveFailures >= 5)
                        {
                            AppEnvironment.Log($"Per-key {_effect} stopped after repeated HID write failures");
                            _running = false;
                            break;
                        }
                    }
                    else consecutiveFailures = 0;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { AppEnvironment.Log("Per-key reactive output failed", ex); }
    }

    private void KeyboardHookThread()
    {
        _hookThreadId = GetCurrentThreadId();
        _hookProc = KeyboardProc;
        try
        {
            _hook = SetWindowsHookExW(WhKeyboardLl, _hookProc, GetModuleHandleW(null), 0);
            if (_hook == IntPtr.Zero)
            {
                _hookFailed = true;
                AppEnvironment.Log($"SetWindowsHookEx(WH_KEYBOARD_LL) failed: Win32={Marshal.GetLastWin32Error()}");
                _hookReady?.Set();
                return;
            }
            _hookReady?.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            _hookFailed = true;
            AppEnvironment.Log("Per-key keyboard hook thread failed", ex);
            _hookReady?.Set();
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hook); } catch { }
                _hook = IntPtr.Zero;
            }
            _hookThreadId = 0;
        }
    }

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int msg = wParam.ToInt32();
                bool down = msg is WmKeyDown or WmSysKeyDown;
                bool up = msg is WmKeyUp or WmSysKeyUp;
                if (down || up)
                {
                    var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int scan = DecodeScan(info);
                    if (scan != 0)
                    {
                        if (down)
                        {
                            // Ignore auto-repeat: only the initial key-down triggers an event.
                            if (_held.Add(scan)) OnKeyDown((byte)MapScanKey(scan));
                        }
                        else _held.Remove(scan);
                    }
                }
            }
            catch { }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private void OnKeyDown(byte key)
    {
        var events = _events;
        if (events is null || events.IsAddingCompleted) return;
        try { events.TryAdd(key); } catch { }
    }

    private static int DecodeScan(KBDLLHOOKSTRUCT info)
    {
        uint raw = info.scanCode;
        if (raw == 0 || raw > 255) return 0;
        if (info.vkCode == 19) return 0xE11D;
        uint scan = raw;
        if ((info.vkCode == 255 || (info.flags & LlkhfExtended) != 0) &&
            info.vkCode != 144 && info.vkCode != 161)
        {
            scan |= 0xE000;
        }
        return (int)scan;
    }

    private static int MapScanKey(int scan)
    {
        if (scan == 0xE036) return 0x36;
        if ((scan >> 8) == 0xE0) return (scan & 0xFF) | 0x80;
        return scan & 0xFF;
    }

    public void Dispose()
    {
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessageW(uint idThread, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
