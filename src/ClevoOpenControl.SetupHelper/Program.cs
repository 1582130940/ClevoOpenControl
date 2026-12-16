// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClevoOpenControl.SetupHelper;

/// <summary>
/// Post-install helper used by FluentSetup and the settings page:
///  - installs/updates PawnIO only when missing or older than the bundled version;
///  - updates the Clevo Insyde AcpiBridge drivers for ACPI\CLV0001 and ACPI\CLV0002 when a
///    matching newer INF is bundled, and removes strictly older matching packages that are no
///    longer bound to either device.
/// </summary>
internal static class Program
{
    private static readonly StringBuilder LogBuffer = new();
    private static string? _logFile;

    private static int Main(string[] args)
    {
        bool interactive = args.Contains("--interactive", StringComparer.OrdinalIgnoreCase);
        bool dryRun = args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);
        bool fromApp = args.Contains("--from-app", StringComparer.OrdinalIgnoreCase);
        string baseDir = AppContext.BaseDirectory;
        _logFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClevoOpenControl", "logs", "setup-helper.log");
        try { Directory.CreateDirectory(Path.GetDirectoryName(_logFile)!); } catch { }

        int exit = 0;
        try
        {
            Log($"Setup helper started (interactive={interactive}, dryRun={dryRun}, admin={IsAdmin()}) dir={baseDir}");
            exit |= HandlePawnIo(baseDir, dryRun);
            exit |= HandleAcpiBridge(baseDir, dryRun);
            Log(exit == 0 ? "Setup helper completed successfully" : $"Setup helper completed with errors ({exit})");
        }
        catch (Exception ex)
        {
            Log("Fatal: " + ex);
            exit = 1;
        }
        finally
        {
            try { File.AppendAllText(_logFile, LogBuffer.ToString(), Encoding.UTF8); } catch { }
            if (interactive)
            {
                Console.WriteLine();
                Console.WriteLine(exit == 0 ? "Completed. Press Enter to close." : "Finished with warnings/errors. Press Enter to close.");
                Console.ReadLine();
            }
        }
        return exit;
    }

    private static bool IsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static void Log(string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        Console.WriteLine(line);
        LogBuffer.AppendLine(line);
    }

    // ------------------------------------------------------------------
    // PawnIO
    // ------------------------------------------------------------------
    private static int HandlePawnIo(string baseDir, bool dryRun)
    {
        string setup = Path.Combine(baseDir, "drivers", "PawnIO_setup.exe");
        if (!File.Exists(setup))
        {
            Log("PawnIO: bundled installer not found, skipping (an existing installation is left untouched).");
            return 0;
        }

        Version expected = ReadPawnIoExpectedVersion(baseDir, setup);
        Version? installed = ReadPawnIoInstalledVersion();
        Log($"PawnIO: expected={expected}, installed={installed?.ToString() ?? "none"}");
        if (installed is not null && installed >= expected)
        {
            Log("PawnIO: already up to date, skipping installation.");
            return 0;
        }

        string arguments = "-install -silent";
        Log($"PawnIO: {(installed is null ? "installing" : "updating")} with '{setup}' {arguments}");
        if (dryRun) return 0;

        int code = RunProcess(setup, arguments, out var output);
        Log($"PawnIO: exit code {code}");
        if (!string.IsNullOrWhiteSpace(output)) Log("PawnIO output: " + output.Trim());
        if (code is 0 or 183)
        {
            Log("PawnIO: installation completed (183 means already installed).");
            return 0;
        }
        // Retry once interactively on failure.
        Log("PawnIO: silent installation failed, retrying with '-install'.");
        code = RunProcess(setup, "-install", out output);
        if (!string.IsNullOrWhiteSpace(output)) Log("PawnIO output: " + output.Trim());
        if (code is 0 or 183) return 0;
        Log($"PawnIO: installation failed (exit {code}).");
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
    // Clevo Insyde AcpiBridge (ACPI\CLV0001 and ACPI\CLV0002)
    // ------------------------------------------------------------------
    private sealed record AcpiDriverTarget(string DeviceId, string PackageDir, string InfName, string OriginalInfName);

    private static readonly AcpiDriverTarget[] AcpiTargets =
    [
        new(@"ACPI\CLV0001", "AcpiBridge", "AcpiBridge.Inf", "acpibridge.inf"),
        new(@"ACPI\CLV0002", "AcpiBridge1", "AcpiBridge1.Inf", "acpibridge1.inf"),
    ];

    private static int HandleAcpiBridge(string baseDir, bool dryRun)
    {
        int exit = 0;
        var presentDevices = AcpiTargets.Where(t => DeviceExists(t.DeviceId)).Select(t => t.DeviceId).ToList();
        if (presentDevices.Count == 0)
        {
            Log("AcpiBridge: neither ACPI\\CLV0001 nor ACPI\\CLV0002 is present, skipping.");
            return 0;
        }
        Log("AcpiBridge: present devices = " + string.Join(", ", presentDevices));

        foreach (var target in AcpiTargets)
        {
            if (!presentDevices.Contains(target.DeviceId)) continue;
            string infPath = Path.Combine(baseDir, "drivers", target.PackageDir, target.InfName);
            if (!File.Exists(infPath))
            {
                Log($"AcpiBridge: {target.DeviceId}: bundled INF not found at {infPath}, skipping (existing driver kept).");
                continue;
            }

            string infText = File.ReadAllText(infPath);
            if (!infText.Contains(target.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                Log($"AcpiBridge: {target.DeviceId}: INF hardware IDs do not match, skipping.");
                continue;
            }

            Version? bundled = ParseInfDriverVersion(infText);
            Version? installed = ReadInstalledDriverVersion(target.DeviceId);
            string boundInf = ReadBoundInfName(target.DeviceId) ?? "unknown";
            Log($"AcpiBridge: {target.DeviceId}: bundled={bundled?.ToString() ?? "unknown"}, installed={installed?.ToString() ?? "none"}, bound={boundInf}");
            if (bundled is null)
            {
                Log($"AcpiBridge: {target.DeviceId}: could not parse DriverVer from INF, skipping.");
                exit |= 1;
                continue;
            }
            if (installed is not null && installed >= bundled)
            {
                Log($"AcpiBridge: {target.DeviceId}: installed driver is already current, skipping.");
                continue;
            }

            Log($"AcpiBridge: {target.DeviceId}: installing newer driver '{infPath}'");
            if (dryRun) continue;
            int code = RunProcess("pnputil.exe", $"/add-driver \"{infPath}\" /install", out var output);
            Log($"AcpiBridge: {target.DeviceId}: pnputil add-driver exit code {code}");
            if (!string.IsNullOrWhiteSpace(output)) Log("pnputil: " + output.Trim());
            if (code != 0)
            {
                exit |= 1;
                continue;
            }

            // Remove strictly older matching driver packages that are no longer bound to any present device.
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
                    Log($"AcpiBridge: {target.DeviceId}: removing older driver package {pkg.PublishedName} ({pkg.Version})");
                    int del = RunProcess("pnputil.exe", $"/delete-driver {pkg.PublishedName} /uninstall", out var delOut);
                    Log($"AcpiBridge: delete-driver {pkg.PublishedName} exit code {del} {(del == 0 ? "" : delOut.Trim())}");
                }
            }
            catch (Exception ex) { Log($"AcpiBridge: {target.DeviceId}: old package cleanup warning: " + ex.Message); }
        }
        return exit;
    }

    private static bool DeviceExists(string instancePrefix)
    {
        try
        {
            // Enum key is ACPI\CLV0002 -> registry path SYSTEM\CurrentControlSet\Enum\ACPI\CLV0002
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

    private static Version? ReadInstalledDriverVersion(string instancePrefix)
    {
        try
        {
            string escaped = instancePrefix.Replace("\\", "\\\\");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT DriverVersion FROM Win32_PnPSignedDriver WHERE DeviceID LIKE '{escaped}%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (Version.TryParse(obj["DriverVersion"]?.ToString(), out var v)) return v;
            }
        }
        catch (Exception ex) { Log("AcpiBridge: WMI version query failed: " + ex.Message); }
        return null;
    }

    private static string? ReadBoundInfName(string instancePrefix)
    {
        try
        {
            string escaped = instancePrefix.Replace("\\", "\\\\");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT InfName FROM Win32_PnPSignedDriver WHERE DeviceID LIKE '{escaped}%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                var inf = obj["InfName"]?.ToString();
                if (!string.IsNullOrWhiteSpace(inf)) return Path.GetFileName(inf);
            }
        }
        catch { }
        return null;
    }

    private sealed record DriverPackage(string PublishedName, string OriginalName, Version? Version);

    private static IEnumerable<DriverPackage> EnumerateDriverPackages()
    {
        var result = new List<DriverPackage>();
        if (RunProcess("pnputil.exe", "/enum-drivers", out var output) != 0) return result;
        var blocks = output.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            var published = Regex.Match(block, @"(?:Published Name|发布名称)\s*:\s*(\S+)", RegexOptions.IgnoreCase);
            var original = Regex.Match(block, @"(?:Original Name|原始名称)\s*:\s*(\S+)", RegexOptions.IgnoreCase);
            var version = Regex.Match(block, @"(?:Driver Version|驱动程序版本)\s*:\s*([0-9\.]+)", RegexOptions.IgnoreCase);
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
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) { output = "Failed to start"; return -1; }
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(180_000)) { try { proc.Kill(true); } catch { } output = "Timeout"; return -2; }
            output = (stdout + " " + stderr).Trim();
            return proc.ExitCode;
        }
        catch (Exception ex) { output = ex.Message; return -1; }
    }
}
