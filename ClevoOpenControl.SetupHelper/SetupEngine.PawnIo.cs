// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ClevoOpenControl.Services;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ClevoOpenControl.SetupHelper;

public static partial class SetupEngine
{
    private static int HandlePawnIo(string baseDir, bool dryRun, Action<string, bool?> setStatus,
        Action<string> log, Action markReboot, bool required = false)
    {
        if (!required && !CpuIdentity.NeedsPawnIo)
        {
            setStatus(SetupText.T("PawnNotRequired"), true);
            return 0;
        }

        int Report(string message, bool? ok)
        {
            setStatus(message, ok);
            log(message);
            return !dryRun && ok == false ? 1 : 0;
        }

        setStatus(SetupText.T("PawnChecking"), null);
        string directory = Path.Combine(baseDir, "drivers");
        string installer = Path.Combine(directory, "PawnIO_setup.exe");
        var before = ReadPawnState();
        if (!File.Exists(installer))
            return Report(SetupText.T("PawnMissing"), before.DeviceOpen == true);

        var info = FileVersionInfo.GetVersionInfo(installer);
        var expected = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        string versionFile = Path.Combine(directory, "PawnIO.version");
        if (expected.Major == 0 || (File.Exists(versionFile) &&
            (!Version.TryParse(File.ReadAllText(versionFile).Trim(), out var pinned) || DriverPolicy.Normalize(pinned) != expected)))
            return Report(SetupText.T("PawnUnverified"), false);

        var action = DriverPolicy.Pawn(true, expected, before);
        if (action == DriverAction.Skip)
        {
            string msg = before.RecordsKnown && before.Version is not null
                ? SetupText.T("PawnUpToDate", before.Version) : SetupText.T("PawnShared");
            setStatus(msg, true);
            log(before.RecordsKnown && before.Version is not null
                ? SetupText.T("LogCurrent", "PawnIO", before.Version) : $"PawnIO: {msg}");
            return 0;
        }
        log(SetupText.T("LogPawnIo", expected, before.Version?.ToString() ?? "—"));
        if (action == DriverAction.Review) return Report(SetupText.T("PawnUnverified"), false);
        if (dryRun) return Report(SetupText.T("DryRunSkipped"), null);

        setStatus(action == DriverAction.Install ? SetupText.T("PawnInstalling", expected)
            : SetupText.T("PawnUpdating", before.Version!, expected), null);
        const string arguments = "-install -silent";
        log(SetupText.T("LogInstall", installer, arguments));
        int code = RunProcess(installer, arguments, out var output);
        log(SetupText.T("LogExit", "PawnIO_setup.exe", code) + (string.IsNullOrWhiteSpace(output) ? "" : " — " + Truncate(output, 300)));
        if (code is not (0 or 183 or 3010)) return Report(SetupText.T("PawnFailed", code), false);
        if (code == 3010 || DetectRebootRequired(output))
        {
            markReboot();
            return Report(SetupText.T("FinishedReboot"), null);
        }

        // Already installed (183) and a successful exit both require a usable device.
        // Never repeat a shared driver installation just because registration is delayed.
        var verified = DriverPolicy.VerifyPawn(expected, ReadPawnState, () => Thread.Sleep(400));
        if (verified is not PawnState after) return Report(SetupText.T("PawnUnverified"), false);
        return Report(after.RecordsKnown && after.Version is not null
            ? SetupText.T("PawnInstalled", after.Version) : SetupText.T("PawnShared"), true);
    }

    private static PawnState ReadPawnState()
    {
        Version? version = null;
        bool known = true;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var entry = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                if (entry is null) continue;
                if (!Version.TryParse(entry.GetValue("DisplayVersion") as string, out var parsed))
                {
                    known = false;
                    continue;
                }
                var found = DriverPolicy.Normalize(parsed);
                if (version is not null && found != version) known = false;
                version = found;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                known = false;
            }
        }
        var binding = ReadBinding(DriverFamily.Pawn.HardwareId);
        return DriverPolicy.ResolvePawn(binding, new(version, ProbePawnDevice(), ServicePresent("PawnIO"), known));
    }

    // ROOT device instance names are not necessarily hardware IDs. Match the
    // HardwareID list, not the friendly name or a disconnected registry entry.
    private static IReadOnlyList<string>? PawnInstances()
    {
        var devices = BridgeInventory.PresentDevices("ROOT");
        if (devices is null) return null;
        var matches = new List<string>();
        bool uncertain = false;
        foreach (string instance in devices)
        {
            try
            {
                using var node = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}");
                if (node is null) { uncertain = true; continue; }
                if (node.GetValue("HardwareID") is string[] ids &&
                    ids.Contains(DriverFamily.Pawn.HardwareId, StringComparer.OrdinalIgnoreCase)) matches.Add(instance);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                uncertain = true;
            }
        }
        // A positive match is independently verified by its bound package. A failed
        // enumeration without a match is not enough evidence to install a second copy.
        return uncertain && matches.Count == 0 ? null : matches;
    }

    // Check the same two device paths as COC without loading any module. Access denied
    // or a busy endpoint is not proof that a shared installation is missing.
    private static bool? ProbePawnDevice()
    {
        bool? result = false;
        foreach (string path in ClevoHardware.PawnIoDevicePaths)
        {
            using var handle = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (!handle.IsInvalid) return true;
            if (Marshal.GetLastWin32Error() is not (2 or 3)) result = null;
        }
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr attributes, uint disposition, uint flags, IntPtr template);
}
