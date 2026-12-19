// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using ClevoOpenControl.Services;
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
///    then removes strictly older matching driver packages not bound to a present device.
/// </summary>
public static class SetupEngine
{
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

    /// <summary>
    /// Installer hardware gate: requires every ACPI device declared by the bundled AcpiBridge INF
    /// files. Runs before driver installation and does not write any log or user data files.
    /// </summary>
    public static int CheckAcpiHardwareOnly(string baseDir, bool prompt)
    {
        var missing = HardwareGate.GetMissing(baseDir);
        if (missing.Count == 0) return 0;
        if (prompt)
        {
            string separator = SetupText.T("ListSeparator");
            string message = SetupText.T("AcpiGateMessage", string.Join(separator, missing));
            MessageBoxW(IntPtr.Zero, message, SetupText.T("AcpiGateTitle"),
                0x00000010u | 0x00010000u | 0x00040000u);
        }
        return 1;
    }

    public static int Run(SetupOptions options, Action<SetupReport>? report)
    {
        lock (LogGate) LogBuffer.Clear();
        string baseDir = AppContext.BaseDirectory;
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
        void MarkReboot() { rebootRequired = true; }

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
            RepairPrivateDchu(baseDir, options.DryRun, AddLog);
            exit |= HandlePawnIo(baseDir, options.DryRun, SetPawn, AddLog, MarkReboot);
            exit |= HandleAcpiBridge(baseDir, options.DryRun, SetAcpi, AddLog, MarkReboot);
            exit |= HandleCoreComponents(baseDir, options.DryRun, SetComponents, AddLog, MarkReboot);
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
    // Required components (DCHU DLL, ACPI devices, CCDDCHUService, PawnIO)
    // ------------------------------------------------------------------
    private static void RepairPrivateDchu(string baseDir, bool dryRun, Action<string> log)
    {
        string target = Path.Combine(baseDir, "DCHU", "InsydeDCHU.dll");
        if (File.Exists(target)) return;
        string fallback = Path.Combine(baseDir, "drivers", "AcpiBridge1", "InsydeDCHU.dll");
        if (!File.Exists(fallback))
        {
            log(SetupText.T("LogDchuMissing", target));
            return;
        }
        if (dryRun)
        {
            log(SetupText.T("DryRunSkippedItem", @"DCHU\InsydeDCHU.dll"));
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(fallback, target, overwrite: true);
            log(SetupText.T("LogDchuRestored", target));
        }
        catch (Exception ex)
        {
            log(SetupText.T("LogDchuMissing", ex.Message));
        }
    }

    private static int HandleCoreComponents(string baseDir, bool dryRun, Action<string, bool?> setStatus, Action<string> log, Action markReboot)
    {
        setStatus(SetupText.T("ComponentsChecking"), null);
        var missing = new List<string>();
        var missingDrivers = new List<string>();
        string dchuPath = Path.Combine(baseDir, "DCHU", "InsydeDCHU.dll");
        if (!File.Exists(dchuPath)) missing.Add(@"DCHU\InsydeDCHU.dll");

        var requiredAcpiIds = HardwareGate.GetRequiredIds(baseDir);
        var presentAcpiIds = requiredAcpiIds.Where(HardwareGate.DeviceExists).ToList();
        foreach (var id in requiredAcpiIds)
        {
            if (!presentAcpiIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                missing.Add(id);
        }
        foreach (var deviceId in presentAcpiIds)
        {
            bool bound = ReadInstalledDriverVersion(deviceId) is not null && !string.IsNullOrWhiteSpace(ReadBoundInfName(deviceId));
            if (!bound) missingDrivers.Add(deviceId);
        }

        bool serviceExists = ServiceKeyExists("CCDCHUService");
        if (!serviceExists) missing.Add("CCDCHUService");
        if (dryRun) return ReportComponents(BuildMissingList(missing, missingDrivers), dryRun, setStatus, log);

        if (missingDrivers.Count > 0)
        {
            // A device may remain after the original Control Center uninstaller removed the driver.
            foreach (var target in AcpiTargets)
            {
                if (!presentAcpiIds.Contains(target.DeviceId, StringComparer.OrdinalIgnoreCase)) continue;
                string infPath = Path.Combine(baseDir, "drivers", target.PackageDir, target.InfName);
                if (!File.Exists(infPath)) continue;
                log(SetupText.T("LogInstall", "pnputil.exe", $"/add-driver \"{infPath}\" /install"));
                RunProcess("pnputil.exe", $"/add-driver \"{infPath}\" /install", out _);
            }
            // /scan-devices was added in Windows 10 version 2004; /add-driver /install already
            // binds matching devices on older builds that still support the app.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                RunProcess("pnputil.exe", "/scan-devices", out _);
            Thread.Sleep(1500);
            missingDrivers.RemoveAll(deviceId =>
                ReadInstalledDriverVersion(deviceId) is not null && !string.IsNullOrWhiteSpace(ReadBoundInfName(deviceId)));
        }

        if (!ServiceKeyExists("CCDCHUService") && presentAcpiIds.Contains(@"ACPI\CLV0002", StringComparer.OrdinalIgnoreCase))
        {
            string infPath = Path.Combine(baseDir, "drivers", "AcpiBridge1", "AcpiBridge1.Inf");
            if (File.Exists(infPath))
            {
                RunProcess("pnputil.exe", $"/add-driver \"{infPath}\" /install", out _);
                Thread.Sleep(1000);
            }
        }
        if (ServiceKeyExists("CCDCHUService"))
        {
            missing.RemoveAll(m => m == "CCDCHUService");
            if (!ServiceRunning("CCDCHUService"))
            {
                RunProcess("sc.exe", "start CCDCHUService", out _);
                Thread.Sleep(1500);
                if (!ServiceRunning("CCDCHUService")) missing.Add(SetupText.T("ServiceNotRunning", "CCDCHUService"));
            }
        }

        if (CpuIdentity.NeedsPawnIo && (ReadPawnIoInstalledVersion() is null || !TryOpenPawnIoDevice()))
        {
            if (!missing.Any(m => m == "PawnIO")) missing.Add("PawnIO");
        }
        return ReportComponents(BuildMissingList(missing, missingDrivers), dryRun, setStatus, log);
    }

    private static List<string> BuildMissingList(List<string> missing, List<string> missingDrivers)
    {
        var result = new List<string>(missing);
        foreach (var deviceId in missingDrivers)
            result.Add(SetupText.T("MissingDriver", deviceId));
        return result;
    }

    private static int ReportComponents(List<string> missing, bool dryRun, Action<string, bool?> setStatus, Action<string> log)
    {
        if (missing.Count == 0)
        {
            setStatus(SetupText.T("ComponentsReady"), true);
            log(SetupText.T("LogComponentsReady"));
            return 0;
        }
        string list = string.Join(SetupText.T("ListSeparator"), missing);
        setStatus(SetupText.T("ComponentsMissing", list), false);
        log(SetupText.T("ComponentsMissing", list));
        return dryRun ? 0 : 1;
    }

    private static bool ServiceKeyExists(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key is not null;
        }
        catch { return false; }
    }

    private static bool ServiceRunning(string serviceName)
    {
        try
        {
            int code = RunProcess("sc.exe", $"query \"{serviceName}\"", out var output);
            return code == 0 && output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool TryOpenPawnIoDevice()
    {
        foreach (var path in new[] { @"\\.\PawnIO", @"\\?\GLOBALROOT\Device\PawnIO" })
        {
            IntPtr handle = CreateFileW(path, 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
            {
                CloseHandle(handle);
                return true;
            }
        }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    // ------------------------------------------------------------------
    // PawnIO
    // ------------------------------------------------------------------
    private static int HandlePawnIo(string baseDir, bool dryRun, Action<string, bool?> setStatus, Action<string> log, Action markReboot)
    {
        if (!CpuIdentity.NeedsPawnIo)
        {
            // PawnIO serves the Intel telemetry modules and the read-only AMD family 17h-1Ah
            // module; older/other platforms do not need the kernel driver.
            setStatus(SetupText.T("PawnNotRequired"), true);
            return 0;
        }
        string setup = Path.Combine(baseDir, "drivers", "PawnIO_setup.exe");
        if (!File.Exists(setup))
        {
            setStatus(SetupText.T("PawnMissing"), null);
            log(SetupText.T("PawnMissing"));
            return 0;
        }
        setStatus(SetupText.T("PawnChecking"), null);
        Version expected = ReadPawnIoExpectedVersion(baseDir, setup);
        Version? installed = ReadPawnIoInstalledVersion();
        log(SetupText.T("LogPawnIo", expected, installed?.ToString() ?? SetupText.T("NotInstalled")));
        if (installed is not null && installed >= expected)
        {
            setStatus(SetupText.T("PawnUpToDate", expected), true);
            log(SetupText.T("PawnUpToDate", expected));
            return 0;
        }
        string arguments = "-install -silent";
        setStatus(installed is null ? SetupText.T("PawnInstalling", expected) : SetupText.T("PawnUpdating", expected, installed), null);
        if (dryRun)
        {
            setStatus(SetupText.T("DryRunSkipped"), true);
            log(SetupText.T("DryRunSkipped"));
            return 0;
        }
        log(SetupText.T("LogInstall", setup, arguments));
        int code = RunProcess(setup, arguments, out var output);
        log(SetupText.T("LogExit", "PawnIO_setup.exe", code) + (string.IsNullOrWhiteSpace(output) ? string.Empty : " — " + Truncate(output, 300)));
        if (code is 0 or 183 or 3010)
        {
            bool reboot = code == 3010 || DetectRebootRequired(output);
            if (reboot) markReboot();
            string status = SetupText.T("PawnInstalled", expected);
            setStatus(reboot ? SetupText.T("StatusWithReboot", status) : status, true);
            return 0;
        }
        log(SetupText.T("LogRetry"));
        code = RunProcess(setup, arguments, out output);
        log(SetupText.T("LogExit", "PawnIO_setup.exe", code) + (string.IsNullOrWhiteSpace(output) ? string.Empty : " — " + Truncate(output, 300)));
        if (code is 0 or 183 or 3010)
        {
            bool reboot = code == 3010 || DetectRebootRequired(output);
            if (reboot) markReboot();
            string status = SetupText.T("PawnInstalled", expected);
            setStatus(reboot ? SetupText.T("StatusWithReboot", status) : status, true);
            return 0;
        }
        setStatus(SetupText.T("PawnFailed", code), false);
        return 1;
    }

    private static Version ReadPawnIoExpectedVersion(string baseDir, string setup)
    {
        try
        {
            string versionFile = Path.Combine(baseDir, "drivers", "PawnIO.version");
            if (File.Exists(versionFile))
            {
                var text = File.ReadAllText(versionFile).Trim();
                if (Version.TryParse(text, out var v)) return v;
            }
            var info = FileVersionInfo.GetVersionInfo(setup);
            if (Version.TryParse($"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}", out var fv))
                return fv;
        }
        catch { }
        return new Version(2, 2, 0, 0);
    }

    private static Version? ReadPawnIoInstalledVersion()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                if (key?.GetValue("DisplayVersion") is string s && Version.TryParse(s, out var v)) return v;
            }
            catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------
    // Clevo Insyde AcpiBridge
    // ------------------------------------------------------------------
    private sealed record AcpiDriverTarget(string DeviceId, string PackageDir, string InfName, string OriginalInfName);

    private static readonly AcpiDriverTarget[] AcpiTargets =
    [
        new(@"ACPI\CLV0001", "AcpiBridge", "AcpiBridge.Inf", "acpibridge.inf"),
        new(@"ACPI\CLV0002", "AcpiBridge1", "AcpiBridge1.Inf", "acpibridge1.inf"),
    ];

    private static int HandleAcpiBridge(string baseDir, bool dryRun, Action<string, bool?> setStatus, Action<string> log, Action markReboot)
    {
        setStatus(SetupText.T("AcpiChecking"), null);
        int exit = 0;
        bool anyUpdated = false, anyWarning = false;
        var presentDevices = AcpiTargets.Where(t => DeviceExists(t.DeviceId)).Select(t => t.DeviceId).ToList();
        if (presentDevices.Count == 0)
        {
            setStatus(SetupText.T("AcpiNoDevice"), null);
            log(SetupText.T("AcpiNoDevice"));
            return 0;
        }
        log(SetupText.T("LogAcpi", string.Join(SetupText.T("ListSeparator"), presentDevices)));

        foreach (var target in AcpiTargets)
        {
            if (!presentDevices.Contains(target.DeviceId)) continue;
            string infPath = Path.Combine(baseDir, "drivers", target.PackageDir, target.InfName);
            if (!File.Exists(infPath))
            {
                anyWarning = true;
                log(SetupText.T("LogWarn", target.DeviceId, SetupText.T("AcpiNoPayload") + " (" + infPath + ")"));
                continue;
            }
            string infText = File.ReadAllText(infPath);
            if (!infText.Contains(target.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                anyWarning = true;
                log(SetupText.T("LogWarn", target.DeviceId, SetupText.T("AcpiMismatch")));
                continue;
            }
            Version? bundled = ParseInfDriverVersion(infText);
            Version? installed = ReadInstalledDriverVersion(target.DeviceId);
            log(SetupText.T("LogVersions", target.DeviceId, bundled?.ToString() ?? "?", installed?.ToString() ?? "-"));
            if (bundled is null)
            {
                anyWarning = true;
                log(SetupText.T("LogWarn", target.DeviceId, SetupText.T("AcpiNoVersion")));
                exit |= 1;
                continue;
            }
            if (installed is not null && installed >= bundled)
            {
                setStatus(SetupText.T("AcpiCurrent", installed), true);
                log(SetupText.T("LogCurrent", target.DeviceId, installed));
                continue;
            }
            if (dryRun)
            {
                setStatus(SetupText.T("DryRunSkipped"), true);
                log(SetupText.T("LogWarn", target.DeviceId, SetupText.T("DryRunSkipped")));
                continue;
            }
            setStatus(SetupText.T("AcpiUpdating", installed?.ToString() ?? SetupText.T("NotInstalled"), bundled), null);
            log(SetupText.T("LogInstall", "pnputil.exe", $"/add-driver \"{infPath}\" /install"));
            int code = RunProcess("pnputil.exe", $"/add-driver \"{infPath}\" /install", out var output);
            log(SetupText.T("LogExit", "pnputil add-driver", code) + (string.IsNullOrWhiteSpace(output) ? string.Empty : " — " + Truncate(output, 300)));
            bool reboot = code == 3010 || DetectRebootRequired(output);
            if (code != 0 && code != 3010)
            {
                setStatus(SetupText.T("AcpiFailed", code), false);
                exit |= 1;
                continue;
            }
            if (reboot) markReboot();
            anyUpdated = true;
            string updatedStatus = SetupText.T("AcpiUpdated", bundled);
            setStatus(reboot ? SetupText.T("StatusWithReboot", updatedStatus) : updatedStatus, true);

            // Remove strictly older matching packages that are no longer bound to any present device.
            try
            {
                var boundInfs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var device in presentDevices)
                {
                    var bound = ReadBoundInfName(device);
                    if (!string.IsNullOrWhiteSpace(bound)) boundInfs.Add(bound);
                }
                foreach (var pkg in EnumerateDriverPackages())
                {
                    if (!pkg.OriginalName.Equals(target.OriginalInfName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (boundInfs.Contains(pkg.PublishedName)) continue;
                    if (pkg.Version is null || pkg.Version >= bundled) continue;
                    log(SetupText.T("LogRemoveOld", target.DeviceId, pkg.PublishedName, pkg.Version));
                    RunProcess("pnputil.exe", $"/delete-driver {pkg.PublishedName} /uninstall", out _);
                }
            }
            catch (Exception ex) { log(SetupText.T("LogWarn", target.DeviceId, ex.Message)); }
        }
        if (!anyUpdated && !anyWarning && presentDevices.Count > 0)
        {
            var installed = ReadInstalledDriverVersion(presentDevices[0]);
            if (installed is not null) setStatus(SetupText.T("AcpiCurrent", installed), true);
        }
        else if (anyWarning && !anyUpdated)
        {
            setStatus(SetupText.T("AcpiNoPayload"), null);
        }
        return exit;
    }

    private static bool DeviceExists(string instancePrefix)
    {
        try
        {
            var parts = instancePrefix.Split('\\');
            string path = $@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}";
            using var k = Registry.LocalMachine.OpenSubKey(path);
            return k is not null;
        }
        catch { return false; }
    }

    private static Version? ParseInfDriverVersion(string infText)
    {
        var m = Regex.Match(infText, @"DriverVer\s*=\s*(\d{2})/(\d{2})/(\d{4})\s*,\s*([0-9\.]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        return Version.TryParse(m.Groups[4].Value, out var v) ? v : null;
    }

    private sealed record InstalledDriverInfo(Version? Version, string? InfName);

    /// <summary>
    /// Reads the bound driver version and INF name straight from the device's Enum key and
    /// Control\Class driver key. This is milliseconds instead of seconds for the WMI
    /// Win32_PnPSignedDriver query; WMI is kept only as a fallback for unusual setups.
    /// </summary>
    private static InstalledDriverInfo ReadInstalledDriverInfo(string instancePrefix)
    {
        try
        {
            var parts = instancePrefix.Split('\\');
            if (parts.Length < 2) return new InstalledDriverInfo(null, null);
            using var devices = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}");
            if (devices is not null)
            {
                foreach (var instance in devices.GetSubKeyNames())
                {
                    using var dev = devices.OpenSubKey(instance);
                    if (dev?.GetValue("Driver") is not string driverKey || string.IsNullOrWhiteSpace(driverKey)) continue;
                    using var cls = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverKey}");
                    if (cls is null) continue;
                    string? versionText = cls.GetValue("DriverVersion") as string;
                    string? inf = cls.GetValue("InfPath") as string;
                    if (string.IsNullOrWhiteSpace(inf)) continue;
                    Version.TryParse(versionText, out var version);
                    return new InstalledDriverInfo(version, Path.GetFileName(inf));
                }
            }
        }
        catch { }
        try
        {
            string escaped = instancePrefix.Replace("\\", "\\\\");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT DriverVersion, InfName FROM Win32_PnPSignedDriver WHERE DeviceID LIKE '{escaped}%'");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
            {
                Version.TryParse(obj["DriverVersion"]?.ToString(), out var v);
                var inf = obj["InfName"]?.ToString();
                return new InstalledDriverInfo(v, string.IsNullOrWhiteSpace(inf) ? null : Path.GetFileName(inf));
            }
        }
        catch { }
        return new InstalledDriverInfo(null, null);
    }

    private static Version? ReadInstalledDriverVersion(string instancePrefix) =>
        ReadInstalledDriverInfo(instancePrefix).Version;

    private static string? ReadBoundInfName(string instancePrefix) =>
        ReadInstalledDriverInfo(instancePrefix).InfName;

    private sealed record DriverPackage(string PublishedName, string OriginalName, Version? Version);

    private static IEnumerable<DriverPackage> EnumerateDriverPackages()
    {
        var result = new List<DriverPackage>();
        if (RunProcess("pnputil.exe", "/enum-drivers", out var output) != 0) return result;
        var blocks = output.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var published = Regex.Match(block, @"(?:Published Name|发布名称|發佈名稱)\s*:\s*(\S+)", RegexOptions.IgnoreCase);
            var original = Regex.Match(block, @"(?:Original Name|原始名称|原始名稱)\s*:\s*(\S+)", RegexOptions.IgnoreCase);
            var version = Regex.Match(block, @"(?:Driver Version|驱动程序版本|驅動程式版本)\s*:\s*([0-9\.]+)", RegexOptions.IgnoreCase);
            if (!published.Success || !original.Success) continue;
            Version.TryParse(version.Success ? version.Groups[1].Value : string.Empty, out var v);
            result.Add(new DriverPackage(Path.GetFileName(published.Groups[1].Value), original.Groups[1].Value, v));
        }
        return result;
    }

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
