// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ClevoOpenControl.Services;
using Microsoft.Win32;

namespace ClevoOpenControl.SetupHelper;

public static partial class SetupEngine
{
    private static readonly string DriverStore = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
    private static readonly string SystemInf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");

    // Never remove a device, service or file directly. The non-forced SetupAPI call also
    // protects bindings on disconnected devices and changes after our last check.
    private static bool CleanSupersededPackages(IEnumerable<DriverFamily> families, Action<string> log)
    {
        bool complete = true;
        foreach (var family in families)
        {
            try
            {
                var folders = Directory.GetDirectories(DriverStore, family.InfName + "_amd64_*", SearchOption.TopDirectoryOnly);
                if (folders.Length < 2) continue;
                PublishedDriver? Current()
                {
                    var binding = ReadBinding(family.HardwareId);
                    if (!binding.Bound || !DriverRetention.PublishedName(binding.InfName) || binding.Instance is null ||
                        !DeviceStarted(binding.Instance)) return null;
                    if (family == DriverFamily.Pawn && ProbePawnDevice() != true) return null;
                    if (family == DriverFamily.Bridge1 && !ServiceRunning("CCDCHUService")) return null;
                    var path = new StringBuilder(260);
                    if (!SetupGetInfDriverStoreLocationW(Path.Combine(SystemInf, binding.InfName!), IntPtr.Zero,
                            IntPtr.Zero, path, path.Capacity, out _)) return null;
                    var package = ReadPackage(family, path.ToString());
                    return package is not null && package.PublishedName.Equals(binding.InfName, StringComparison.OrdinalIgnoreCase) &&
                        DriverPolicy.Normalize(package.Version) == DriverPolicy.Normalize(binding.Version!) ? package : null;
                }

                var active = Current();
                if (active is null)
                {
                    log(SetupText.T("DriverCleanupDeferred", family.InfName));
                    complete = false;
                    continue;
                }
                var candidates = new List<PublishedDriver>();
                foreach (string directory in folders)
                {
                    string path = Path.Combine(directory, family.InfName);
                    if (string.Equals(path, active.StorePath, StringComparison.OrdinalIgnoreCase)) continue;
                    var package = ReadPackage(family, path);
                    if (package is not null) candidates.Add(package);
                    else
                    {
                        log(SetupText.T("DriverCleanupDeferred", Path.GetFileName(directory)));
                        complete = false;
                    }
                }
                bool Remove(PublishedDriver package)
                {
                    if (!SetupUninstallOEMInfW(package.PublishedName, 0, IntPtr.Zero))
                    {
                        int error = Marshal.GetLastWin32Error();
                        log(SetupText.T("LogExit", package.PublishedName, error));
                        return false;
                    }
                    // File.Exists hides access errors. Require a confirmed absence instead.
                    try { _ = File.GetAttributes(Path.Combine(SystemInf, package.PublishedName)); return false; }
                    catch (FileNotFoundException) { }
                    log(SetupText.T("DriverRemoved", package.PublishedName, package.Version));
                    return true;
                }
                if (!DriverRetention.Prune(active, candidates, Current,
                    candidate => ReadPackage(family, candidate.StorePath), ServiceReferencesPackage, Remove))
                {
                    log(SetupText.T("DriverCleanupDeferred", family.InfName));
                    complete = false;
                }
            }
            catch (Exception ex)
            {
                log(SetupText.T("LogWarn", family.InfName, ex.Message));
                complete = false;
            }
        }
        return complete;
    }

    private static PublishedDriver? ReadPackage(DriverFamily family, string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (directory is null || !string.Equals(Path.GetDirectoryName(directory), DriverStore, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(directory).StartsWith(family.InfName + "_amd64_", StringComparison.OrdinalIgnoreCase) ||
            AppEnvironment.IsReparsePointOrParent(path) || !File.Exists(path)) return null;
        string text = File.ReadAllText(path);
        var version = DriverRetention.MatchInf(family, Path.GetFileName(path), text);
        if (version is null) return null;
        var published = new StringBuilder(260);
        if (!SetupGetInfPublishedNameW(path, published, published.Capacity, out _)) return null;
        string full = published.ToString();
        string name = Path.GetFileName(full);
        if (!DriverRetention.PublishedName(name) || !string.Equals(Path.GetDirectoryName(full), SystemInf, StringComparison.OrdinalIgnoreCase))
            return null;
        // A published name can be reused. Both directions must identify the same store INF.
        var resolved = new StringBuilder(260);
        if (!SetupGetInfDriverStoreLocationW(full, IntPtr.Zero, IntPtr.Zero, resolved, resolved.Capacity, out _) ||
            !path.Equals(resolved.ToString(), StringComparison.OrdinalIgnoreCase)) return null;
        var signer = new SignerInfo { Size = Marshal.SizeOf<SignerInfo>() };
        if (!SetupVerifyInfFileW(path, IntPtr.Zero, ref signer) || string.IsNullOrWhiteSpace(signer.Signer)) return null;
        return new(family, name, version, path, signer.Signer);
    }

    private static bool ServiceReferencesPackage(PublishedDriver candidate)
    {
        using var service = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{candidate.Family.Service}");
        if (service?.GetValue("ImagePath") is not string image || string.IsNullOrWhiteSpace(image)) return true;
        string directory = Path.GetFileName(Path.GetDirectoryName(candidate.StorePath))!;
        return image.Replace('/', '\\').Contains(directory + @"\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool DeviceStarted(string instance) =>
        CM_Locate_DevNodeW(out uint node, instance, 0) == 0 &&
        CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == 0 &&
        (status & 0x8) != 0 && problem == 0; // DN_STARTED

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SignerInfo
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Catalog;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Signer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string SignerVersion;
        internal uint Score;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string id, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupGetInfDriverStoreLocationW(string file, IntPtr platform, IntPtr locale,
        StringBuilder buffer, int capacity, out uint required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupGetInfPublishedNameW(string path, StringBuilder buffer, int capacity, out uint required);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupVerifyInfFileW(string path, IntPtr platform, ref SignerInfo signer);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetupUninstallOEMInfW(string name, uint flags, IntPtr reserved);
}
