// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using Microsoft.Win32;

namespace ClevoOpenControl.SetupHelper;

public sealed record SetupReport(
    string PawnIoStatus, bool? PawnIoOk,
    string ComponentsStatus, bool? ComponentsOk,
    string AcpiStatus, bool? AcpiOk,
    string LogLine, string NewLogLine,
    bool Running, bool Done, int ExitCode, bool RebootRequired);

/// <summary>
/// Driver setup engine shared by silent installer runs and the GUI helper:
///  - installs/updates PawnIO when missing or older than the bundled version;
///  - updates Insyde AcpiBridge drivers (ACPI\CLV0001 / ACPI\CLV0002) when a newer matching INF is bundled,
///    then verifies the active bindings before retiring unused, strictly older packages.
/// </summary>
public static partial class SetupEngine
{
    internal const int CleanupIncomplete = 2;
    private static readonly object LogGate = new();
    private static readonly StringBuilder LogBuffer = new();
    private static string? _logFile;

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static void Log(string message, Action<string>? emit)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        lock (LogGate) LogBuffer.AppendLine(line);
        emit?.Invoke(line);
    }

    // An older Clevo without CLV0001/CLV0002 devices, DCHU or CLEVO_GET uses the EC ports.
    // Require zero bridge devices so a modern machine with an unbound bridge still gets repaired.
    private static bool IsLegacyEcPlatform(BridgeInventory? bridges) =>
        bridges is { Supported: false } && !ClevoWmiService.IsAvailable() && ClevoHardware.HasPciSignature();

    // An unbound device is still present and is precisely what setup needs to repair.
    public static int CheckAcpiHardwareOnly(bool prompt)
    {
        var bridges = BridgeInventory.Detect();
        if (bridges is { Supported: true } || ClevoWmiService.IsAvailable() || IsLegacyEcPlatform(bridges)) return 0;
        if (prompt)
            MessageBoxW(IntPtr.Zero, GateFailure(bridges), SetupText.T("AcpiGateTitle"),
                0x00000010u | 0x00010000u | 0x00040000u);
        return 1;
    }

    internal static string ResolvePayloadRoot(string appDirectory)
    {
        string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
        if (File.Exists(Path.Combine(baseDir, "DCHU", "InsydeDCHU.dll")) &&
            Directory.Exists(Path.Combine(baseDir, "drivers"))) return baseDir;
        string? parent = Path.GetDirectoryName(baseDir);
        if (!string.IsNullOrEmpty(parent) &&
            File.Exists(Path.Combine(parent, "DCHU", "InsydeDCHU.dll")) &&
            Directory.Exists(Path.Combine(parent, "drivers"))) return parent;
        return baseDir;
    }

    private static string GateFailure(BridgeInventory? bridges) => bridges is null
        ? SetupText.T("AcpiQueryFailed")
        : SetupText.T("AcpiGateMessage", string.Join(SetupText.T("ListSeparator"), ClevoHardware.CoreAcpiIds));

    public static int Run(SetupOptions options, Action<SetupReport>? report)
    {
        lock (LogGate) LogBuffer.Clear();
        string baseDir = ResolvePayloadRoot(AppContext.BaseDirectory);
        _logFile = Path.Combine(AppEnvironment.LogDir, "setup-helper.log");
        try { Directory.CreateDirectory(Path.GetDirectoryName(_logFile)!); } catch { }

        string pawnStatus = SetupText.T("Ready");
        string componentsStatus = SetupText.T("Ready");
        string acpiStatus = SetupText.T("Ready");
        bool? pawnOk = null, componentsOk = null, acpiOk = null;
        int exit = 0;
        bool rebootRequired = false;
        var logLines = new List<string>();
        string lastLine = string.Empty;

        void Emit(bool done = false, bool running = true) => report?.Invoke(new SetupReport(
            pawnStatus, pawnOk, componentsStatus, componentsOk, acpiStatus, acpiOk, string.Join("\n", logLines), lastLine, running, done, exit, rebootRequired));
        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddLog(string line)
        {
            lastLine = line;
            logLines.Add(line);
            if (logLines.Count > 400) logLines.RemoveRange(0, logLines.Count - 400);
            Emit();
        }

        void SetPawn(string status, bool? ok) { pawnStatus = status; pawnOk = ok; Emit(); }
        void SetComponents(string status, bool? ok) { componentsStatus = status; componentsOk = ok; Emit(); }
        void SetAcpi(string status, bool? ok) { acpiStatus = status; acpiOk = ok; Emit(); }

        try
        {
            Log(SetupText.T("LogStarted", IsAdministrator() ? SetupText.T("Yes") : SetupText.T("No"), options.DryRun ? SetupText.T("Yes") : SetupText.T("No")), AddLog);
            if (!IsAdministrator() && !options.DryRun)
            {
                AddLog(SetupText.T("AdminNeeded"));
                exit = 5;
                pawnStatus = SetupText.T("FinishedWarn");
                componentsStatus = SetupText.T("FinishedWarn");
                acpiStatus = SetupText.T("FinishedWarn");
                Emit(done: true, running: false);
                return exit;
            }
            var bridges = BridgeInventory.Detect();
            bool legacyWmi = bridges is not { Supported: true } && ClevoWmiService.IsAvailable();
            bool legacyEc = !legacyWmi && IsLegacyEcPlatform(bridges);
            if (bridges is not { Supported: true } && !legacyWmi && !legacyEc)
            {
                string reason = GateFailure(bridges);
                SetAcpi(reason, false);
                SetComponents(SetupText.T("FinishedWarn"), false);
                AddLog(reason);
                exit = 1;
                return exit;
            }
            IReadOnlyList<string> bridgeIds = bridges?.DeviceIds ?? [];
            try
            {
                exit |= HandlePawnIo(baseDir, options.DryRun, SetPawn, AddLog, () => pending.Add("PawnIO"), legacyEc);
            }
            catch (Exception ex)
            {
                SetPawn(SetupText.T("PawnUnverified"), false);
                AddLog(SetupText.T("LogWarn", "PawnIO", ex.Message));
                exit = 1;
            }
            if (legacyWmi || legacyEc)
            {
                // CLEVO_GET and legacy EC platforms do not use AcpiBridge or DCHU; only PawnIO is needed.
                SetAcpi(SetupText.T("Ready"), true);
                rebootRequired = pending.Count != 0;
                bool pawnNeeded = legacyEc || CpuIdentity.NeedsPawnIo;
                bool pawnReady = !pawnNeeded || pending.Contains("PawnIO") || ProbePawnDevice() == true;
                if (pawnReady)
                {
                    SetComponents(SetupText.T(rebootRequired ? "FinishedReboot" : "ComponentsReady"),
                        rebootRequired ? null : true);
                    if (!rebootRequired) AddLog(SetupText.T("LogComponentsReady"));
                }
                else
                {
                    SetComponents(SetupText.T("PawnUnverified"), false);
                    AddLog(SetupText.T("PawnUnverified"));
                    exit = 1;
                }
            }
            else
            {
                exit |= HandleAcpiBridge(baseDir, options, SetAcpi, AddLog, pending, bridgeIds);
                rebootRequired = pending.Count != 0;
                exit |= HandleCoreComponents(baseDir, options.DryRun, SetComponents, AddLog, pending, exit == 0, bridgeIds);
                if (exit == 0 && !options.DryRun && !rebootRequired)
                {
                    var families = bridgeIds.Select(id => id == ClevoHardware.AcpiBridge1Id
                        ? DriverFamily.Bridge1 : DriverFamily.Bridge).ToList();
                    if (CpuIdentity.NeedsPawnIo) families.Add(DriverFamily.Pawn);
                    if (!CleanSupersededPackages(families, AddLog))
                    {
                        SetComponents(SetupText.T("DriverCleanupPartial"), null);
                        exit = CleanupIncomplete;
                    }
                }
            }
            if (rebootRequired) Log(SetupText.T("LogRebootRequired"), AddLog);
            Log(exit == 0 ? SetupText.T("LogCompleted", 0) : SetupText.T("LogCompleted", exit), AddLog);
        }
        catch (Exception ex)
        {
            Log(SetupText.T("LogFatal", ex), AddLog);
            exit = 1;
        }
        finally
        {
            bool complete = pawnOk == true && componentsOk == true && acpiOk == true;
            if (!options.DryRun && (exit != 0 || rebootRequired || !complete))
                AppendLogRotating(_logFile, LogBuffer.ToString());
            Emit(done: true, running: false);
        }
        return exit;
    }

    private const long MaxLogBytes = 256 * 1024;

    /// <summary>Appends the run log, rotating to setup-helper.log.1 once the file exceeds 256 KB.</summary>
    private static void AppendLogRotating(string? path, string text)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(text)) return;
        if (AppEnvironment.IsReparsePointOrParent(path)) return;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(text) > MaxLogBytes)
            {
                var backup = path + ".1";
                try
                {
                    if (AppEnvironment.IsReparsePoint(backup)) return;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(path, backup);
                }
                catch { try { File.WriteAllText(path, string.Empty); } catch { } }
            }
            // Skip identical back-to-back runs (e.g. repeated installer retries) to avoid disk spam.
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                var tail = File.ReadAllText(path, Encoding.UTF8);
                if (tail.EndsWith(text, StringComparison.Ordinal)) return;
            }
            File.AppendAllText(path, text, Encoding.UTF8);
        }
        catch { }
    }

    // ------------------------------------------------------------------
    // Final health check. Do not resubmit both INFs when one bridge is missing.
    // ------------------------------------------------------------------
    private static int HandleCoreComponents(string baseDir, bool dryRun, Action<string, bool?> setStatus,
        Action<string> log, IReadOnlySet<string> pending, bool stepsOk, IReadOnlyList<string> presentIds)
    {
        setStatus(SetupText.T("ComponentsChecking"), null);
        var missing = new List<string>();
        string dchuPath = Path.Combine(baseDir, "DCHU", "InsydeDCHU.dll");
        if (!File.Exists(dchuPath))
        {
            // The DLL in AcpiBridge1 belongs to the service, not to the application.
            log(SetupText.T("LogDchuMissing", dchuPath));
            missing.Add("DCHU/InsydeDCHU.dll");
        }
        bool serviceBound = false;
        foreach (var id in presentIds)
        {
            if (pending.Contains(id)) continue;
            var binding = ReadBinding(id);
            if (!binding.Bound) missing.Add(SetupText.T("MissingDriver", id));
            else if (id == ClevoHardware.AcpiBridge1Id) serviceBound = true;
        }
        if (serviceBound)
        {
            if (ServicePresent("CCDCHUService") != true) missing.Add("CCDCHUService");
            else if (!ServiceRunning("CCDCHUService"))
            {
                if (!dryRun)
                {
                    RunProcess("sc.exe", "start CCDCHUService", out _);
                    Thread.Sleep(1500);
                }
                if (dryRun || !ServiceRunning("CCDCHUService"))
                    missing.Add(SetupText.T("ServiceNotRunning", "CCDCHUService"));
            }
        }
        if (CpuIdentity.NeedsPawnIo && !pending.Contains("PawnIO") && ProbePawnDevice() != true)
            missing.Add("PawnIO");
        bool rebootRequired = pending.Count != 0;
        if (missing.Count == 0 && !stepsOk)
        {
            setStatus(SetupText.T("FinishedWarn"), false);
            return 1;
        }
        if (missing.Count == 0)
        {
            setStatus(SetupText.T(rebootRequired ? "FinishedReboot" : "ComponentsReady"), rebootRequired ? null : true);
            if (!rebootRequired) log(SetupText.T("LogComponentsReady"));
            return 0;
        }
        string message = SetupText.T("ComponentsMissing", string.Join(SetupText.T("ListSeparator"), missing));
        setStatus(message, false);
        log(message);
        return dryRun ? 0 : 1;
    }

    private static bool? ServicePresent(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key is not null;
        }
        catch { return null; }
    }

    private static bool ServiceRunning(string serviceName) =>
        RunProcess("sc.exe", $"query {serviceName}", out var output) == 0 &&
        output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);

    private static int RunProcess(string fileName, string arguments, out string output)
    {
        try
        {
            var psi = new ProcessStartInfo(AppEnvironment.SystemTool(fileName), arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) { output = SetupText.T("ProcessFailedToStart"); return -1; }
            // Drain both pipes concurrently so neither side can block on a full buffer.
            var stdoutTask = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
            var stderrTask = ProcessOutput.ReadBoundedAsync(proc.StandardError);
            if (!proc.WaitForExit(180_000))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll([stdoutTask, stderrTask], 2000); } catch { }
                output = SetupText.T("ProcessTimeout");
                return -2;
            }
            try { Task.WaitAll([stdoutTask, stderrTask], 3000); } catch { }
            string stdout = ReadCompleted(stdoutTask);
            string stderr = ReadCompleted(stderrTask);
            output = (stdout + " " + stderr).Trim();
            return proc.ExitCode;
        }
        catch (Exception ex) { output = ex.Message; return -1; }
    }

    private static string ReadCompleted(Task<string> task)
    {
        try { return task.Wait(2000) ? task.Result : string.Empty; }
        catch { return string.Empty; }
    }

    private static bool DetectRebootRequired(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;
        string[] needles =
        [
            "restart required", "reboot required", "restart the system", "restart the computer",
            "reboot the system", "reboot the computer", "restart your computer",
            "需要重新启动", "需要重新啟動", "必须重新启动", "必須重新啟動", "需要重启", "需要重啟",
            "再起動", "재시작",
        ];
        return needles.Any(n => output.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
