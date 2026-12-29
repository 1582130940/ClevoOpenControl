// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ClevoOpenControl.Services;

/// <summary>System notification delivered by the core service event stream.</summary>
public sealed class CoreSystemEventArgs : EventArgs
{
    public CoreSystemEventArgs(string kind, int arg)
    {
        Kind = kind;
        Arg = arg;
    }

    public string Kind { get; }
    public int Arg { get; }
}

/// <summary>
/// Client side of the resident COC Core Service process. The service owns settings
/// persistence, runtime policy evaluation and the native DCHU/PawnIO transports; the UI
/// talks to it over a per-session named pipe with a user-scoped token and falls back to
/// the in-process path only when the service is unavailable (isolated diagnostics or
/// safe mode). The connection is re-established in the background after a UI restart or
/// a service restart.
/// </summary>
public static class CoreServiceClient
{
    public const int ProtocolVersion = 3;
    // The UI process launches this executable as a direct child process. Task Manager
    // aggregates the child under the UI application while the UI process owns a visible
    // window (the main window or the hidden process-group anchor).
    private const string CoreServiceExe = "coc-core-service.exe";
    private const string TokenFileName = "core-service.token";
    private const int WatchdogIntervalMs = 15_000;
    private const int WatchdogRetryMs = 15_000;
    private const int DefaultRequestTimeoutMs = 10_000;

    private static int _requestTimeoutMs = DefaultRequestTimeoutMs;

    /// <summary>Command exchange timeout. A stuck core request is aborted and the pipe reconnected.</summary>
    internal static int RequestTimeoutMs
    {
        get => Volatile.Read(ref _requestTimeoutMs);
        set => Volatile.Write(ref _requestTimeoutMs, Math.Clamp(value, 50, 120_000));
    }

    private static readonly object Gate = new();
    private static NamedPipeClientStream? _pipe;
    private static StreamReader? _reader;
    private static StreamWriter? _writer;
    private static Process? _serviceProcess;
    private static Timer? _watchdog;
    private static string _pipeName = string.Empty;
    private static string _settingsFile = string.Empty;
    private static string _logDirectory = string.Empty;
    private static string _tokenFile = string.Empty;
    private static string _token = string.Empty;
    private static string _servicePath = string.Empty;
    private static string _clientPath = string.Empty;
    private static volatile bool _active;
    private static volatile bool _everActive;
    private static bool _watchdogEnabled;
    private static bool _shutdownRequested;
    private static bool _noHardware;
    private static long _nextRetryTicks;
    private static NamedPipeClientStream? _eventPipe;
    private static StreamReader? _eventReader;
    private static StreamWriter? _eventWriter;
    private static Thread? _eventThread;
    private static int _eventGeneration;
    private static bool _hotkeySubscribed;
    private static bool _eventStreamWanted;
    private static volatile bool _eventStreamConnected;
    private static int _connectionGeneration;
    private static int _serverPid;

    public static bool IsActive => _active;
    /// <summary>True once this UI process has connected to the core service in this run.</summary>
    public static bool EverActive => _everActive;
    /// <summary>Monotonic counter incremented each time the client attaches to a new core service instance.</summary>
    internal static int ConnectionGeneration => Volatile.Read(ref _connectionGeneration);
    /// <summary>True while the subscribed core event stream pipe is connected.</summary>
    public static bool EventStreamConnected => _eventStreamConnected;
    /// <summary>Fn hotkey events pushed by the core service event stream.</summary>
    public static event EventHandler<FnHotkeyEventArgs>? FnHotkeyReceived;
    /// <summary>System power, display, preference and session notifications from the core service.</summary>
    public static event EventHandler<CoreSystemEventArgs>? SystemEventReceived;
    internal static string? LastError { get; private set; }

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    /// <summary>Starts the core service for the current user session or attaches to an existing one.</summary>
    public static bool EnsureStarted(string settingsFile, string logDirectory)
    {
        if (AppEnvironment.IsSafeMode)
        {
            LastError = "safe mode uses in-process services";
            return false;
        }
        string clientPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ClevoOpenControl.exe");
        return EnsureStartedCore(settingsFile, logDirectory, DefaultPipeName(), DefaultTokenFile(), clientPath, noHardware: false);
    }

    /// <summary>Starts the real core service with an isolated pipe/profile (integration tests).</summary>
    internal static bool EnsureStartedForTests(string settingsFile, string logDirectory, string pipeName, string tokenFile)
    {
        string clientPath = Environment.ProcessPath ?? string.Empty;
        return EnsureStartedCore(settingsFile, logDirectory, pipeName, tokenFile, clientPath, noHardware: true);
    }

    private static bool EnsureStartedCore(string settingsFile, string logDirectory, string pipeName,
        string tokenFile, string clientPath, bool noHardware)
    {
        lock (Gate)
        {
            if (_active && _pipeName == pipeName && PingLocked())
            {
                if (_eventStreamWanted && _eventThread is not { IsAlive: true })
                    StartEventThreadLocked();
                return true;
            }
            bool differentInstance = _pipeName.Length > 0 && _pipeName != pipeName;
            if (differentInstance)
            {
                _hotkeySubscribed = false;
                _eventStreamWanted = false;
                _eventGeneration++;
                CloseEventPipeLocked();
                _eventThread = null;
            }
            ClosePipeLocked();
            if (differentInstance) CloseProcessLocked(kill: true);
            _noHardware = noHardware;
            _settingsFile = settingsFile;
            _logDirectory = logDirectory;
            _tokenFile = tokenFile;
            _clientPath = clientPath;
            string? token = LoadOrCreateToken(tokenFile);
            if (token is null)
            {
                LastError ??= "could not create core service token";
                AppEnvironment.LogOnce("core-service-token", "Core service token unavailable: " + LastError);
                return false;
            }
            _token = token;
            _servicePath = Path.Combine(AppContext.BaseDirectory, CoreServiceExe);
            _pipeName = pipeName;
            if (!File.Exists(_servicePath))
            {
                LastError = $"core service not found: {_servicePath}";
                AppEnvironment.LogOnce("core-service-missing", LastError);
                return false;
            }
            _watchdogEnabled = true;
            StartWatchdogLocked();
            if (!ConnectOrStartLocked(TimeSpan.FromSeconds(5)))
            {
                CloseProcessLocked(kill: true);
                _nextRetryTicks = Environment.TickCount64 + WatchdogRetryMs;
                AppEnvironment.LogOnce("core-service-start", $"Could not start core service: {LastError}");
                return false;
            }
            _active = true;
            _everActive = true;
            _shutdownRequested = false;
            if (_hotkeySubscribed)
                TryRequestLocked("hotkeys.start", Array.Empty<string>(), out _, out _, out _);
            if (_eventStreamWanted) StartEventThreadLocked();
            AppEnvironment.Log($"Core service connected ({_pipeName}, pid={_serviceProcess?.Id ?? 0})");
            return true;
        }
    }

    internal static void ShutdownForTests()
    {
        lock (Gate)
        {
            _watchdogEnabled = false;
            StopWatchdogLocked();
            if (_active) TryRequestLocked("shutdown", Array.Empty<string>(), out _, out _, out _);
            _hotkeySubscribed = false;
            _eventStreamWanted = false;
            _eventGeneration++;
            CloseEventPipeLocked();
            _eventThread = null;
            ClosePipeLocked();
            CloseProcessLocked(kill: true);
            _active = false;
            _shutdownRequested = false;
        }
    }

    /// <summary>Drops the UI pipe without stopping the service (recreation/reconnect test).</summary>
    internal static void DetachForTests()
    {
        lock (Gate)
        {
            _watchdogEnabled = false;
            StopWatchdogLocked();
            ClosePipeLocked();
            _active = false;
        }
    }

    /// <summary>Asks the core service to shut down and releases the pipe.</summary>
    public static void Shutdown(bool releaseFan = true)
    {
        lock (Gate)
        {
            _watchdogEnabled = false;
            StopWatchdogLocked();
            if (!AppEnvironment.IsSafeMode && _pipeName.Length > 0 && _token.Length > 0 &&
                !_shutdownRequested && (!_active || _pipe is null))
            {
                if (ConnectExistingLocked(_pipeName, TimeSpan.FromMilliseconds(300)) && HandshakeLocked())
                    _active = true;
                else
                    ClosePipeLocked();
            }
            if (!_active && _serviceProcess is null && _pipe is null)
            {
                _shutdownRequested = false;
                return;
            }
            if (_active && !_shutdownRequested)
            {
                _shutdownRequested = true;
                var args = releaseFan ? Array.Empty<string>() : new[] { "0" };
                TryRequestLocked("shutdown", args, out _, out _, out _);
            }
            _hotkeySubscribed = false;
            _eventStreamWanted = false;
            _eventGeneration++;
            CloseEventPipeLocked();
            _eventThread = null;
            ClosePipeLocked();
            CloseProcessLocked(kill: true);
            _active = false;
            _shutdownRequested = false;
        }
    }

    /// <summary>One background liveness check; called by the watchdog timer.</summary>
    internal static void CheckHealth()
    {
        lock (Gate)
        {
            if (!_watchdogEnabled || AppEnvironment.IsSafeMode) return;
            if (_active && PingLocked())
            {
                if (_eventStreamWanted && _eventPipe is null && _eventThread is not { IsAlive: true })
                    StartEventThreadLocked();
                return;
            }
            ClosePipeLocked();
            _active = false;
            if (_serviceProcess is { HasExited: true }) CloseProcessLocked(kill: false);
            long now = Environment.TickCount64;
            if (now < _nextRetryTicks) return;
            if (!ConnectOrStartLocked(TimeSpan.FromSeconds(2)))
            {
                _nextRetryTicks = now + WatchdogRetryMs;
                return;
            }
            _active = true;
            _everActive = true;
            _shutdownRequested = false;
            if (_hotkeySubscribed)
                TryRequestLocked("hotkeys.start", Array.Empty<string>(), out _, out _, out _);
            if (_eventStreamWanted) StartEventThreadLocked();
            AppEnvironment.LogOnce("core-service-reconnect", $"Core service reconnected ({_pipeName})");
        }
    }

    private static void StartWatchdogLocked()
    {
        _watchdog ??= new Timer(_ => CheckHealth(), null, WatchdogIntervalMs, WatchdogIntervalMs);
    }

    private static void StopWatchdogLocked()
    {
        try { _watchdog?.Dispose(); } catch { }
        _watchdog = null;
    }

    private static string DefaultPipeName()
    {
        uint session = 0;
        try
        {
            if (!ProcessIdToSessionId((uint)Environment.ProcessId, out session)) session = 0;
        }
        catch { session = 0; }
        return $"ClevoOpenControl.CoreService.{session}";
    }

    private static string DefaultTokenFile() =>
        Path.Combine(AppEnvironment.UserDataRoot, TokenFileName);

    private static string? LoadOrCreateToken(string tokenFile)
    {
        try
        {
            if (AppEnvironment.IsReparsePointOrParent(tokenFile))
            {
                LastError = "core service token path is a reparse point";
                return null;
            }
            if (File.Exists(tokenFile))
            {
                var info = new FileInfo(tokenFile);
                if (info.Length is > 0 and <= 1024)
                {
                    string existing = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();
                    if (IsValidToken(existing)) return existing;
                }
            }
            string? directory = Path.GetDirectoryName(tokenFile);
            if (!string.IsNullOrEmpty(directory))
            {
                if (AppEnvironment.IsReparsePoint(directory))
                {
                    LastError = "core service token directory is a reparse point";
                    return null;
                }
                Directory.CreateDirectory(directory);
            }
            byte[] random = RandomNumberGenerator.GetBytes(32);
            string token = Convert.ToBase64String(random).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string temp = tokenFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, token, new UTF8Encoding(false));
                try
                {
                    File.Move(temp, tokenFile, overwrite: false);
                    return token;
                }
                catch (IOException)
                {
                    // Another process may have published a token first; reuse its file.
                    try
                    {
                        var info = new FileInfo(tokenFile);
                        if (info.Exists && info.Length is > 0 and <= 1024)
                        {
                            string existing = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();
                            if (IsValidToken(existing)) return existing;
                        }
                    }
                    catch { }
                    File.Move(temp, tokenFile, true);
                    return token;
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
    }

    private static bool IsValidToken(string token) =>
        token.Length is >= 16 and <= 256 && token.All(c => c is >= '!' and <= '~' and not '\t');

    private static bool ConnectOrStartLocked(TimeSpan timeout)
    {
        if (ConnectExistingLocked(_pipeName, TimeSpan.FromMilliseconds(200)))
        {
            if (HandshakeLocked()) return true;
            ClosePipeLocked();
        }
        if (string.IsNullOrEmpty(_token) || string.IsNullOrEmpty(_clientPath))
        {
            LastError = "core service credentials are not initialized";
            return false;
        }
        if (_serviceProcess is { HasExited: false })
        {
            // Never replace a live process handle with a duplicate that will lose the
            // single-instance mutex race. The watchdog keeps retrying the existing pipe.
            LastError = "core service process is alive but not accepting connections";
            return false;
        }
        if (_serviceProcess is { HasExited: true }) CloseProcessLocked(kill: false);
        try
        {
            var logFile = string.IsNullOrWhiteSpace(_logDirectory) ? string.Empty : Path.Combine(_logDirectory, "core-service.log");
            var start = new ProcessStartInfo
            {
                FileName = _servicePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            start.ArgumentList.Add("--pipe");
            start.ArgumentList.Add(_pipeName);
            start.ArgumentList.Add("--app-dir");
            start.ArgumentList.Add(AppContext.BaseDirectory);
            start.ArgumentList.Add("--version");
            start.ArgumentList.Add(AppEnvironment.VersionOnly);
            start.ArgumentList.Add("--idle-timeout-ms");
            start.ArgumentList.Add("300000");
            if (_noHardware) start.ArgumentList.Add("--no-hardware");
            start.ArgumentList.Add("--token-file");
            start.ArgumentList.Add(_tokenFile);
            start.ArgumentList.Add("--client-path");
            start.ArgumentList.Add(_clientPath);
            if (!string.IsNullOrWhiteSpace(_settingsFile))
            {
                start.ArgumentList.Add("--settings");
                start.ArgumentList.Add(_settingsFile);
            }
            if (!string.IsNullOrWhiteSpace(logFile))
            {
                start.ArgumentList.Add("--log");
                start.ArgumentList.Add(logFile);
            }
            _serviceProcess = Process.Start(start);
            if (_serviceProcess is null)
            {
                LastError = "process start returned null";
                return false;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (ConnectExistingLocked(_pipeName, TimeSpan.FromMilliseconds(200)))
            {
                if (HandshakeLocked()) return true;
                ClosePipeLocked();
            }
            if (_serviceProcess.HasExited)
            {
                int exitCode = _serviceProcess.ExitCode;
                CloseProcessLocked(kill: false);
                // Another service may have won the single-instance pipe race.
                if (ConnectExistingLocked(_pipeName, TimeSpan.FromMilliseconds(1000)) && HandshakeLocked())
                    return true;
                ClosePipeLocked();
                LastError = $"core service exited with code {exitCode}";
                return false;
            }
            Thread.Sleep(50);
        }
        LastError = "timed out waiting for the core service pipe";
        return false;
    }

    private static bool ConnectExistingLocked(string pipeName, TimeSpan timeout)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect((int)Math.Max(1, timeout.TotalMilliseconds));
            _pipe = pipe;
            pipe = null;
            _reader = new StreamReader(_pipe, new UTF8Encoding(false, true), false, 64 * 1024, leaveOpen: true);
            _writer = new StreamWriter(_pipe, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
            return true;
        }
        catch (Exception ex)
        {
            try { pipe?.Dispose(); } catch { }
            LastError = ex.Message;
            ClosePipeLocked();
            return false;
        }
    }

    private static bool HandshakeLocked()
    {
        if (!TryRequestLocked("hello",
                new[]
                {
                    ProtocolVersion.ToString(), EncodeText(AppEnvironment.VersionOnly), EncodeText("ui"), _token,
                },
                out var fields, out _, out var message))
        {
            LastError = message;
            return false;
        }
        if (fields.Length < 1 || !int.TryParse(fields[0], out int protocol) || protocol != ProtocolVersion)
        {
            LastError = "core service protocol mismatch";
            ClosePipeLocked();
            return false;
        }
        int serverPid = fields.Length >= 2 && int.TryParse(fields[1], out int parsedPid) ? parsedPid : 0;
        if (serverPid <= 0 || serverPid != _serverPid)
        {
            _serverPid = serverPid;
            Interlocked.Increment(ref _connectionGeneration);
        }
        return true;
    }

    private static bool PingLocked()
    {
        return TryRequestLocked("ping", Array.Empty<string>(), out _, out _, out _);
    }

    private static void ClosePipeLocked()
    {
        var writer = _writer;
        var reader = _reader;
        var pipe = _pipe;
        _writer = null;
        _reader = null;
        _pipe = null;
        // Closing the pipe first aborts any pending async read/write so disposing the
        // wrappers cannot block on a stalled peer.
        try { pipe?.Dispose(); } catch { }
        try { writer?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
    }

    private static void CloseProcessLocked(bool kill)
    {
        if (_serviceProcess is null) return;
        if (kill)
        {
            try
            {
                if (!_serviceProcess.HasExited)
                {
                    if (!_serviceProcess.WaitForExit(2000)) _serviceProcess.Kill(entireProcessTree: false);
                }
            }
            catch { }
        }
        try { _serviceProcess.Dispose(); } catch { }
        _serviceProcess = null;
    }

    private static bool TryRequestLocked(string op, string[] args, out string[] fields, out string errorCode, out string errorMessage)
    {
        fields = Array.Empty<string>();
        errorCode = string.Empty;
        errorMessage = string.Empty;
        if (_pipe is null || _writer is null || _reader is null) return false;
        long deadline = Environment.TickCount64 + RequestTimeoutMs;
        try
        {
            string line = args.Length == 0 ? op : op + "\t" + string.Join("\t", args);
            Task writeTask = SendLineAsync(_writer, line + "\n");
            if (!WaitTask(writeTask, deadline))
            {
                return TimedOutLocked(op, out errorCode, out errorMessage);
            }
            Task<string?> readTask = _reader.ReadLineAsync();
            if (!WaitTask(readTask, deadline))
            {
                return TimedOutLocked(op, out errorCode, out errorMessage);
            }
            string? response = readTask.GetAwaiter().GetResult();
            if (response is null)
            {
                errorCode = "closed";
                errorMessage = "core service closed the IPC pipe";
                ClosePipeLocked();
                _active = false;
                return false;
            }
            string[] parts = response.Split('\t');
            if (parts.Length > 0 && parts[0] == "ok")
            {
                fields = parts.Length > 1 ? parts[1..] : Array.Empty<string>();
                return true;
            }
            if (parts.Length >= 2 && parts[0] == "err")
            {
                errorCode = parts[1];
                errorMessage = parts.Length >= 3 ? DecodeText(parts[2]) : errorCode;
                return false;
            }
            errorCode = "protocol";
            errorMessage = "malformed core service response";
            return false;
        }
        catch (Exception ex)
        {
            errorCode = "io";
            errorMessage = ex.GetBaseException().Message;
            ClosePipeLocked();
            _active = false;
            return false;
        }
    }

    private static async Task SendLineAsync(StreamWriter writer, string line)
    {
        await writer.WriteAsync(line).ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }

    private static bool WaitTask(Task task, long deadline)
    {
        int remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
        if (task.Wait(remaining)) return true;
        ObserveFault(task);
        return false;
    }

    private static void ObserveFault(Task task) =>
        task.ContinueWith(static completed => _ = completed.Exception,
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static bool TimedOutLocked(string op, out string errorCode, out string errorMessage)
    {
        errorCode = "timeout";
        errorMessage = $"core service request timed out: {op}";
        LastError = errorMessage;
        AppEnvironment.LogOnce("core-service-timeout-" + op, "Core service request timed out; reconnecting (" + op + ")");
        ClosePipeLocked();
        _active = false;
        return false;
    }

    internal readonly record struct CoreFanSample(
        int Fan1Rpm, int Fan2Rpm, int Fan3Rpm, int Fan4Rpm,
        int Fan1Duty, int Fan2Duty, int Fan3Duty, int Fan4Duty,
        int CpuTempC, int GpuTempC, int Gpu2TempC, int SysTempC);

    /// <summary>Reads the EC fan telemetry sample decoded and cached by the core service.</summary>
    internal static bool TryGetFanSample(bool fresh, out CoreFanSample sample)
    {
        sample = default;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("fan.sample", new[] { fresh ? "1" : "0" }, out var fields, out _, out _) ||
                fields.Length < 1 || (fields[0] != "0" && fields[0] != "1"))
                return false;
            if (fields[0] == "0") return false;
            if (fields.Length < 13) return false;
            var values = new int[12];
            for (int i = 0; i < values.Length; i++)
            {
                if (!int.TryParse(fields[i + 1], out values[i])) return false;
            }
            sample = new CoreFanSample(
                values[0], values[1], values[2], values[3],
                values[4], values[5], values[6], values[7],
                values[8], values[9], values[10], values[11]);
            return true;
        }
    }

    // ------------------------------------------------------------------
    // CPU temperature
    // ------------------------------------------------------------------
    internal static bool TryGetCpuTemperature(int vendor, string cpuName, out double temperatureC,
        bool directSupported = true)
    {
        temperatureC = 0;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("cpu.temp",
                    new[] { vendor.ToString(), EncodeText(cpuName ?? string.Empty), Bool(directSupported) },
                    out var fields, out _, out _) ||
                fields.Length < 2 || fields[0] != "1" || !long.TryParse(fields[1], out long milli))
                return false;
            temperatureC = milli / 1000.0;
            return true;
        }
    }

    // ------------------------------------------------------------------
    // Background fan scheduler and tray telemetry
    // ------------------------------------------------------------------
    internal readonly record struct CoreFanScheduleStatus(
        bool Active, int CurrentDuty, double? LastCpuTemperatureC, double? LastGpuTemperatureC,
        string Error, bool ReleasePending, int PowerMode, bool Software, int ManualMask);

    internal readonly record struct CoreTrayStatus(
        int PowerMode, int FanMode, double? CpuTemperatureC, double? CpuPowerW,
        int GpuState, double? GpuTemperatureC, double? GpuPowerW,
        int Fan1Rpm, int Fan2Rpm, int Fan3Rpm, int Fan4Rpm);

    internal static bool TryStartFanSchedule(int layoutFlags, int manualMask, int powerMode, bool software,
        int offset, int cpuVendor, string cpuName, string curves, out string error)
    {
        error = string.Empty;
        if (!_active) { error = "core service is not connected"; return false; }
        lock (Gate)
        {
            var args = new[]
            {
                layoutFlags.ToString(), manualMask.ToString(), powerMode.ToString(), Bool(software),
                offset.ToString(), cpuVendor.ToString(), EncodeText(cpuName ?? string.Empty),
                EncodeText(curves ?? string.Empty),
            };
            return TryRequestLocked("fan.schedule.start", args, out _, out _, out error);
        }
    }

    internal static bool TryStopFanSchedule(bool release, out bool released, out string error)
    {
        released = true;
        error = string.Empty;
        if (!_active) { error = "core service is not connected"; return false; }
        lock (Gate)
        {
            if (!TryRequestLocked("fan.schedule.stop", new[] { Bool(release) }, out var fields, out _, out error) ||
                fields.Length < 1)
                return false;
            released = ParseBool(fields[0], out bool value) ? value : false;
            return true;
        }
    }

    internal static bool TryGetFanScheduleStatus(out CoreFanScheduleStatus status)
    {
        status = default;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("fan.schedule.status", Array.Empty<string>(), out var fields, out _, out _) ||
                fields.Length < 9)
                return false;
            if (!ParseBool(fields[0], out bool active) || !int.TryParse(fields[1], out int duty) ||
                !long.TryParse(fields[2], out long cpuMilli) || !long.TryParse(fields[3], out long gpuMilli) ||
                !ParseBool(fields[5], out bool releasePending) || !int.TryParse(fields[6], out int powerMode) ||
                !ParseBool(fields[7], out bool software) || !int.TryParse(fields[8], out int manualMask))
                return false;
            string error = DecodeText(fields[4]);
            status = new CoreFanScheduleStatus(active, duty,
                cpuMilli >= 0 ? cpuMilli / 1000.0 : null,
                gpuMilli >= 0 ? gpuMilli / 1000.0 : null,
                error, releasePending, powerMode, software, manualMask);
            return true;
        }
    }

    internal static bool TryGetTrayStatus(int cpuVendor, string cpuName, int flags, out CoreTrayStatus status)
    {
        status = default;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("tray.status",
                    new[] { cpuVendor.ToString(), EncodeText(cpuName ?? string.Empty), flags.ToString() },
                    out var fields, out _, out _) ||
                fields.Length < 11)
                return false;
            var numbers = new int[11];
            for (int i = 0; i < numbers.Length; i++)
                if (!int.TryParse(fields[i], out numbers[i])) return false;
            status = new CoreTrayStatus(
                numbers[0], numbers[1],
                numbers[2] >= 0 ? numbers[2] / 1000.0 : null,
                numbers[3] >= 0 ? numbers[3] / 1000.0 : null,
                numbers[4],
                numbers[5] >= 0 ? numbers[5] / 1000.0 : null,
                numbers[6] >= 0 ? numbers[6] / 1000.0 : null,
                numbers[7], numbers[8], numbers[9], numbers[10]);
            return true;
        }
    }

    // ------------------------------------------------------------------
    // Event stream (hotkeys and system events) and hotkey listener control
    // ------------------------------------------------------------------
    internal static bool EnsureEventStream()
    {
        lock (Gate)
        {
            _eventStreamWanted = true;
            if (!_active) return false;
            if (_eventThread is { IsAlive: true }) return true;
            return StartEventThreadLocked();
        }
    }

    internal static bool StartHotkeySubscription()
    {
        lock (Gate)
        {
            if (!_active) return false;
            if (!TryRequestLocked("hotkeys.start", Array.Empty<string>(), out _, out _, out _))
                return false;
            _hotkeySubscribed = true;
            _eventStreamWanted = true;
            if (_eventThread is { IsAlive: true }) return true;
            return StartEventThreadLocked();
        }
    }

    internal static void RememberHotkeySubscription()
    {
        lock (Gate)
        {
            _hotkeySubscribed = true;
            _eventStreamWanted = true;
        }
    }

    internal static void StopHotkeySubscription()
    {
        lock (Gate)
        {
            _hotkeySubscribed = false;
        }
    }

    internal static bool RestartHotkeys()
    {
        lock (Gate)
        {
            if (!_active) return false;
            bool ok = TryRequestLocked("hotkeys.restart", Array.Empty<string>(), out _, out _, out _);
            if (_eventStreamWanted && _eventPipe is null && _eventThread is not { IsAlive: true })
                StartEventThreadLocked();
            return ok;
        }
    }

    internal static bool TryGetHotkeyStatus(out bool running, out string status)
    {
        running = false;
        status = string.Empty;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("hotkeys.status", Array.Empty<string>(), out var fields, out _, out _) ||
                fields.Length < 2 || !ParseBool(fields[0], out running))
                return false;
            status = DecodeText(fields[1]);
            return true;
        }
    }

    private static bool StartEventThreadLocked()
    {
        if (!_active || _pipeName.Length == 0 || _token.Length == 0) return false;
        int generation = ++_eventGeneration;
        CloseEventPipeLocked();
        string pipeName = _pipeName;
        string token = _token;
        string version = EncodeText(AppEnvironment.VersionOnly);
        string role = EncodeText("ui");
        var thread = new Thread(() => RunEventStream(generation, pipeName, version, role, token))
        {
            IsBackground = true,
            Name = "CoreServiceEvents",
        };
        _eventThread = thread;
        thread.Start();
        return true;
    }

    private static void RunEventStream(int generation, string pipeName, string version, string role, string token)
    {
        NamedPipeClientStream? pipe = null;
        StreamReader? reader = null;
        StreamWriter? writer = null;
        try
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            pipe.Connect(2000);
            reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 64 * 1024, leaveOpen: true);
            writer = new StreamWriter(pipe, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
            long deadline = Environment.TickCount64 + RequestTimeoutMs;
            Task writeHello = SendLineAsync(writer, "hello\t" + ProtocolVersion + "\t" + version + "\t" + role + "\t" + token + "\n");
            if (!WaitTask(writeHello, deadline)) return;
            Task<string?> readHello = reader.ReadLineAsync();
            if (!WaitTask(readHello, deadline)) return;
            string? response = readHello.GetAwaiter().GetResult();
            if (response is null || !response.StartsWith("ok", StringComparison.Ordinal)) return;
            Task writeSub = SendLineAsync(writer, "events.subscribe\n");
            if (!WaitTask(writeSub, deadline)) return;
            Task<string?> readSub = reader.ReadLineAsync();
            if (!WaitTask(readSub, deadline)) return;
            response = readSub.GetAwaiter().GetResult();
            if (response is null || !response.StartsWith("ok", StringComparison.Ordinal)) return;
            lock (Gate)
            {
                if (generation != _eventGeneration || !_active) return;
                _eventPipe = pipe;
                _eventReader = reader;
                _eventWriter = writer;
                _eventStreamConnected = true;
            }
            while (true)
            {
                string? line = reader.ReadLineAsync().GetAwaiter().GetResult();
                if (line is null) break;
                if (!line.StartsWith("event\t", StringComparison.Ordinal)) continue;
                string[] parts = line.Split('\t');
                if (parts.Length < 3) continue;
                if (parts[1] == "hotkey" && parts.Length >= 5 &&
                    int.TryParse(parts[2], out int code) && int.TryParse(parts[3], out int data) &&
                    int.TryParse(parts[4], out int raw))
                {
                    try { FnHotkeyReceived?.Invoke(null, new FnHotkeyEventArgs { Code = code, Data = data, Raw = raw }); }
                    catch (Exception ex) { AppEnvironment.Log("Core service hotkey handler failed", ex); }
                }
                else if (parts[1] == "system" && parts.Length >= 4 && int.TryParse(parts[3], out int value))
                {
                    try { SystemEventReceived?.Invoke(null, new CoreSystemEventArgs(parts[2], value)); }
                    catch (Exception ex) { AppEnvironment.Log("Core service system event handler failed", ex); }
                }
            }
        }
        catch (Exception)
        {
            // A closed pipe is expected during shutdown or reconnect.
        }
        finally
        {
            // Close the async pipe before the stream wrappers so any blocked read aborts
            // immediately without waiting on a stalled peer.
            try { pipe?.Dispose(); } catch { }
            try { writer?.Dispose(); } catch { }
            try { reader?.Dispose(); } catch { }
            lock (Gate)
            {
                if (generation == _eventGeneration)
                {
                    _eventPipe = null;
                    _eventReader = null;
                    _eventWriter = null;
                    _eventStreamConnected = false;
                }
            }
        }
    }

    private static void CloseEventPipeLocked()
    {
        var writer = _eventWriter;
        var reader = _eventReader;
        var pipe = _eventPipe;
        _eventWriter = null;
        _eventReader = null;
        _eventPipe = null;
        _eventStreamConnected = false;
        try { pipe?.Dispose(); } catch { }
        try { writer?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
    }

    private static string EncodeText(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string DecodeText(string field)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(field)); }
        catch { return string.Empty; }
    }

    private static string Bool(bool value) => value ? "1" : "0";

    private static bool ParseBool(string field, out bool value)
    {
        if (field == "1") { value = true; return true; }
        if (field == "0") { value = false; return true; }
        value = false;
        return false;
    }

    // ------------------------------------------------------------------
    // Settings document ownership
    // ------------------------------------------------------------------
    internal static bool TryLoadSettings(out FileReadStatus status, out string json) =>
        TryLoadSettings(out status, out json, out _);

    internal static bool TryLoadSettings(out FileReadStatus status, out string json, out long generation)
    {
        status = FileReadStatus.Failed;
        json = string.Empty;
        generation = 0;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("settings.get", Array.Empty<string>(), out var fields, out _, out _))
                return false;
            if (fields.Length < 3 || !long.TryParse(fields[0], out generation)) return false;
            switch (fields[1])
            {
                case "ok":
                    try
                    {
                        byte[] data = Convert.FromBase64String(fields[2]);
                        json = Encoding.UTF8.GetString(data).TrimStart('\uFEFF');
                        status = FileReadStatus.Ok;
                    }
                    catch { status = FileReadStatus.Failed; }
                    break;
                case "missing": status = FileReadStatus.Missing; break;
                case "unsafe": status = FileReadStatus.Unsafe; break;
                case "too_large": status = FileReadStatus.TooLarge; break;
                default: status = FileReadStatus.Failed; break;
            }
            return true;
        }
    }

    internal static bool TrySaveSettings(string json)
    {
        if (!_active) return false;
        lock (Gate)
        {
            return TryRequestLocked("settings.put", new[] { Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) },
                out _, out _, out _);
        }
    }

    internal static bool TrySaveSettings(string json, long expectedGeneration, out long generation, out bool conflict)
    {
        conflict = false;
        generation = expectedGeneration;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("settings.put",
                    new[]
                    {
                        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
                        expectedGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    },
                    out var fields, out var errorCode, out _))
            {
                conflict = errorCode == "conflict";
                return false;
            }
            return fields.Length >= 1 && long.TryParse(fields[0], out generation);
        }
    }

    // ------------------------------------------------------------------
    // Runtime policy
    // ------------------------------------------------------------------
    public static bool TryEvaluateRuntime(RuntimePolicyInput input, out RuntimePolicyPlan plan)
    {
        plan = default;
        if (!_active) return false;
        lock (Gate)
        {
            var args = new[]
            {
                Bool(input.WindowVisible), Bool(input.EfficiencyEnabled), Bool(input.FanWorkActive),
                Bool(input.TelemetryIdle), Bool(input.AppForeground), Bool(input.SafeMode),
                Bool(input.StartupComplete), ((long)Math.Max(0, input.IdleTime.TotalMilliseconds)).ToString(),
                ((long)Math.Max(0, input.SinceLastTrim.TotalMilliseconds)).ToString(),
            };
            if (!TryRequestLocked("runtime.evaluate", args, out var fields, out _, out _) || fields.Length < 4)
                return false;
            if (!ParseBool(fields[0], out bool background) || !ParseBool(fields[1], out bool pause) ||
                !ParseBool(fields[2], out bool trimAfter) || !ParseBool(fields[3], out bool trimIdle))
                return false;
            plan = new RuntimePolicyPlan(background, pause, trimAfter, trimIdle);
            return true;
        }
    }

    // ------------------------------------------------------------------
    // DCHU transport (called by DchuProtocol.Native when the service is active)
    // ------------------------------------------------------------------
    internal static bool TryGetDchuInfo(out bool loaded, out bool hasPackage, out string path)
    {
        loaded = false;
        hasPackage = false;
        path = string.Empty;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.info", Array.Empty<string>(), out var fields, out _, out _) || fields.Length < 3)
                return false;
            if (!ParseBool(fields[0], out loaded) || !ParseBool(fields[1], out hasPackage)) return false;
            path = DecodeText(fields[2]);
            return true;
        }
    }

    internal static int DchuGetInteger(int cmd, ref int value)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.get_integer", new[] { cmd.ToString(), value.ToString() }, out var fields, out _, out _) ||
                fields.Length < 2 || !int.TryParse(fields[0], out int status) || !int.TryParse(fields[1], out int result))
                return 0;
            value = result;
            return status;
        }
    }

    internal static int DchuGetBuffer(int cmd, IntPtr buffer)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.get_buffer", new[] { cmd.ToString() }, out var fields, out _, out _) ||
                fields.Length < 2 || !int.TryParse(fields[0], out int status))
                return 0;
            if (!CopyBase64(fields[1], buffer, 4096)) return 0;
            return status;
        }
    }

    internal static int DchuReadSettings(int page, int offset, int length, IntPtr buffer)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.read_settings",
                    new[] { page.ToString(), offset.ToString(), length.ToString() }, out var fields, out _, out _) ||
                fields.Length < 2 || !int.TryParse(fields[0], out int status))
                return 0;
            if (!CopyBase64(fields[1], buffer, 4096)) return 0;
            return status;
        }
    }

    internal static int DchuWriteSettings(int page, int offset, int length, byte[] payload)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.write_settings",
                    new[] { page.ToString(), offset.ToString(), length.ToString(), Convert.ToBase64String(payload) },
                    out var fields, out _, out _) || fields.Length < 1 || !int.TryParse(fields[0], out int status))
                return 0;
            return status;
        }
    }

    internal static int DchuSetData(int cmd, byte[] payload, int length)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.set_data",
                    new[] { cmd.ToString(), Convert.ToBase64String(payload), length.ToString() },
                    out var fields, out _, out _) || fields.Length < 1 || !int.TryParse(fields[0], out int status))
                return 0;
            return status;
        }
    }

    internal static int DchuSetDataEx(int cmd, byte[] payload, int length, IntPtr output)
    {
        if (!_active) return 0;
        lock (Gate)
        {
            if (!TryRequestLocked("dchu.set_data_ex",
                    new[] { cmd.ToString(), Convert.ToBase64String(payload), length.ToString() },
                    out var fields, out _, out _) || fields.Length < 2 || !int.TryParse(fields[0], out int status))
                return 0;
            if (!CopyBase64(fields[1], output, 4096)) return 0;
            return status;
        }
    }

    private static bool CopyBase64(string field, IntPtr destination, int expectedLength)
    {
        if (destination == IntPtr.Zero) return false;
        try
        {
            byte[] data = Convert.FromBase64String(field);
            if (data.Length != expectedLength) return false;
            Marshal.Copy(data, 0, destination, data.Length);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // PawnIO transport
    // ------------------------------------------------------------------
    internal static bool TryPawnIoPresent(out bool present)
    {
        present = false;
        if (!_active) return false;
        lock (Gate)
        {
            if (!TryRequestLocked("pawnio.present", Array.Empty<string>(), out var fields, out _, out _) ||
                fields.Length < 1 || !ParseBool(fields[0], out present))
                return false;
            return true;
        }
    }

    internal static bool TryPawnIoLoad(string moduleFileName, out int session, out string error) =>
        TryPawnIoLoad(moduleFileName, out session, out _, out error);

    internal static bool TryPawnIoLoad(string moduleFileName, out int session, out int generation, out string error)
    {
        session = 0;
        generation = 0;
        error = string.Empty;
        if (!_active) { error = "core service is not connected"; return false; }
        lock (Gate)
        {
            if (!TryRequestLocked("pawnio.load", new[] { EncodeText(moduleFileName) }, out var fields, out _, out var message))
            {
                error = message;
                return false;
            }
            if (fields.Length < 1 || !int.TryParse(fields[0], out session))
            {
                error = "malformed PawnIO load response";
                return false;
            }
            generation = Volatile.Read(ref _connectionGeneration);
            return true;
        }
    }

    internal static bool TryPawnIoExecute(int session, string name, ulong[]? input, int outputLength, out ulong[] output)
    {
        output = new ulong[Math.Max(0, outputLength)];
        if (!_active) return false;
        var inputBytes = new byte[(input?.Length ?? 0) * 8];
        if (input is not null)
        {
            for (int i = 0; i < input.Length; i++)
                BitConverter.GetBytes(input[i]).CopyTo(inputBytes, i * 8);
        }
        lock (Gate)
        {
            if (!TryRequestLocked("pawnio.execute",
                    new[] { session.ToString(), EncodeText(name), Convert.ToBase64String(inputBytes), outputLength.ToString() },
                    out var fields, out _, out _) || fields.Length < 2)
                return false;
            if (!int.TryParse(fields[0], out int count) || count != outputLength) return false;
            try
            {
                byte[] data = Convert.FromBase64String(fields[1]);
                if (data.Length != outputLength * 8) return false;
                for (int i = 0; i < outputLength; i++)
                    output[i] = BitConverter.ToUInt64(data, i * 8);
                return true;
            }
            catch { return false; }
        }
    }

    internal static void PawnIoClose(int session)
    {
        if (!_active || session <= 0) return;
        lock (Gate)
        {
            TryRequestLocked("pawnio.close", new[] { session.ToString() }, out _, out _, out _);
        }
    }

    /// <summary>Attaches to an already-running pipe for isolated IPC tests without spawning a service.</summary>
    internal static bool ConnectExistingForTests(string pipeName, string token, string clientPath, int timeoutMs)
    {
        lock (Gate)
        {
            ClosePipeLocked();
            _watchdogEnabled = false;
            _noHardware = true;
            _pipeName = pipeName;
            _token = token;
            _clientPath = clientPath;
            _settingsFile = string.Empty;
            _logDirectory = string.Empty;
            RequestTimeoutMs = timeoutMs;
            if (!ConnectExistingLocked(pipeName, TimeSpan.FromSeconds(1)) || !HandshakeLocked())
            {
                ClosePipeLocked();
                _active = false;
                return false;
            }
            _active = true;
            _everActive = true;
            return true;
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _watchdogEnabled = false;
            StopWatchdogLocked();
            _hotkeySubscribed = false;
            _eventStreamWanted = false;
            _eventGeneration++;
            CloseEventPipeLocked();
            _eventThread = null;
            ClosePipeLocked();
            CloseProcessLocked(kill: true);
            _active = false;
            _everActive = false;
            _shutdownRequested = false;
            _noHardware = false;
            _nextRetryTicks = 0;
            _eventStreamConnected = false;
            _serverPid = 0;
            Interlocked.Increment(ref _connectionGeneration);
            LastError = null;
            _pipeName = string.Empty;
            _settingsFile = string.Empty;
            _logDirectory = string.Empty;
            _tokenFile = string.Empty;
            _token = string.Empty;
            _servicePath = string.Empty;
            _clientPath = string.Empty;
            _requestTimeoutMs = DefaultRequestTimeoutMs;
        }
    }
}
