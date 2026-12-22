// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

public sealed partial class CcCleanupService
{
    // Publisher ID comes from the Fn hotkeys PFN in AcpiBridge1.inf. A publisher prefix
    // alone could also select unrelated Clevo apps, driver packages and their user data.
    private const string AppxPublisher = "6h6z29zh29qx0";
    private static readonly string[] AppxNames =
    [
        "CLEVOCO.FnhotkeysandOSD", "CLEVOCO.ControlCenter", "CLEVOCO.ControlCenter3.0",
        "CLEVOCO.ControlCenter4.0", "CLEVOCO.CC30", "CLEVOCO.CC40", "CLEVOCO.FanSpeedSetting",
        "CLEVOCO.LEDKeyboardSetting", "CLEVOCO.BatteryPackUtility", "CLEVOCO.BatteryUtility",
        "CLEVOCO.Flexikey", "CLEVOCO.EnergySave", "CLEVOCO.GPUOverclocking",
        "CLEVOCO.CPUOverclocking", "Clevo.ControlCenter", "ControlCenter",
    ];

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetStagedPackagePathByFullName(string packageFullName, ref uint pathLength, StringBuilder path);

    private static bool IsStagedPackage(string directory)
    {
        var path = new StringBuilder(32768);
        uint length = (uint)path.Capacity;
        int code = GetStagedPackagePathByFullName(Path.GetFileName(directory), ref length, path);
        if (code is 2 or 3 or 1168 or 15700) return false;
        if (code != 0) throw new Win32Exception(code);
        return directory.Equals(path.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static void UninstallAppxPackages(CleanupResult result)
    {
        // Query both sets and validate every candidate before the first removal. Never
        // take a successful but empty query as permission to remove package data.
        const string script = """
            $ErrorActionPreference = 'Stop'
            $names = @(@@NAMES@@)
            $publisher = '@@PUBLISHER@@'
            function InstalledCc {
                Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name }
            }
            function ProvisionedCc {
                Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName }
            }
            try {
                $installed = @(InstalledCc)
                $provisioned = @(ProvisionedCc)
                $suspect = $false
                foreach ($p in $installed) {
                    $parts = $p.PackageFullName -split '_'
                    if ($p.PackageFamilyName -ne ($p.Name + '_' + $publisher) -or $parts.Count -ne 5 -or
                        $parts[0] -ne $p.Name -or $parts[-1] -ne $publisher) {
                        Write-Output ('SUSPECT|' + $p.PackageFullName); $suspect = $true
                    }
                }
                foreach ($p in $provisioned) {
                    $parts = $p.PackageName -split '_'
                    if ($parts.Count -ne 5 -or $parts[0] -ne $p.DisplayName -or $parts[-1] -ne $publisher) {
                        Write-Output ('SUSPECT|' + $p.PackageName); $suspect = $true
                    }
                }
                if ($suspect) { exit 1 }
                foreach ($p in $installed) {
                    Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction Stop | Out-Null
                    Write-Output ('REMOVED|' + $p.PackageFullName + '|' + $p.InstallLocation)
                }
                foreach ($p in $provisioned) {
                    Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction Stop | Out-Null
                    Write-Output ('DEPROVISIONED|' + $p.PackageName)
                }
                foreach ($p in @(InstalledCc)) { Write-Output ('REMAINS|' + $p.PackageFullName) }
                foreach ($p in @(ProvisionedCc)) { Write-Output ('REMAINS|' + $p.PackageName) }
                Write-Output ('CC_QUERY_COMPLETE|' + ($installed.Count + $provisioned.Count))
            } catch { Write-Output ('FAILED|AppX query or removal: ' + $_.Exception.Message); exit 1 }
            """;
        Attempt(result, "CC AppX cleanup", () =>
        {
            string shell = AppEnvironment.FindPowerShell() ?? throw new FileNotFoundException("PowerShell not found");
            RequireLocalPath(shell);
            var psi = new ProcessStartInfo(shell);
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command" })
                psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add(script.Replace("@@NAMES@@", string.Join(",", AppxNames.Select(n => "'" + n + "'")))
                .Replace("@@PUBLISHER@@", AppxPublisher));
            var (code, output, error) = RunTool(psi);
            RecordAppxRemoval(result, code, output, error, ProgramFiles);
        });
    }

    internal static void RecordAppxRemoval(CleanupResult result, int code, string output, string error, string pf)
    {
        var removed = new List<(string FullName, string Family, string? Location)>();
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (code != 0 || !string.IsNullOrWhiteSpace(error))
            AddFailure(result, $"AppX PowerShell exit {code}: {FirstLine(error)}");
        foreach (string line in lines)
        {
            if (line.StartsWith("SUSPECT|", StringComparison.Ordinal))
            {
                result.SuspiciousProducts++;
                AddFailure(result, "Unverified AppX product: " + line[8..]);
            }
            else if (line.StartsWith("REMOVED|", StringComparison.Ordinal) || line.StartsWith("DEPROVISIONED|", StringComparison.Ordinal))
            {
                var fields = line.Split('|');
                var parts = fields[1].Split('_');
                if (fields.Length != (fields[0] == "REMOVED" ? 3 : 2) || parts.Length != 5 ||
                    !AppxNames.Contains(parts[0], StringComparer.OrdinalIgnoreCase) ||
                    !parts[4].Equals(AppxPublisher, StringComparison.OrdinalIgnoreCase) ||
                    !Version.TryParse(parts[1], out var version) || version.Revision < 0 ||
                    fields[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    AddFailure(result, "Invalid AppX removal record: " + line);
                    continue;
                }
                removed.Add((fields[1], parts[0] + "_" + AppxPublisher, fields.Length == 3 ? fields[2] : null));
            }
            else if (!line.StartsWith("CC_QUERY_COMPLETE|", StringComparison.Ordinal)) AddFailure(result, "AppX: " + line);
        }
        if (lines.Length != removed.Count + 1 || lines[^1] != $"CC_QUERY_COMPLETE|{removed.Count}")
            AddFailure(result, "AppX query or verification incomplete; package data retained");
        if (result.Errors.Count != 0) return;
        result.AppxInventoryEmpty = removed.Count == 0;
        foreach (var package in removed)
        {
            result.RestartRecommended = true;
            result.Actions.Add("Removed AppX package " + package.FullName);
            // Deprovisioning affects future profiles, not evidence of an installed app.
            if (package.Location is null) continue;
            result.ConfirmedUninstalls++;
            result.RemovedAppxFamilies.Add(package.Family);
            if (package.Location.Equals(Path.Combine(pf, "WindowsApps", package.FullName), StringComparison.OrdinalIgnoreCase))
                result.RemovedDirectories.Add(package.Location);
        }
    }

    private static void RemoveAppxData(CleanupResult result)
    {
        if (result.RemovedAppxFamilies.Count == 0) return;
        Attempt(result, "CC AppX local package data", () =>
        {
            string local = SpecialFolder(Environment.SpecialFolder.LocalApplicationData);
            foreach (string family in result.RemovedAppxFamilies)
            {
                string dir = Path.Combine(local, "Packages", family);
                Attempt(result, "AppX leftover " + dir, () => RemoveOwnedFolder(result, dir));
            }
        });
    }

    private const string UninstallRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string MachineProducts = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\S-1-5-18\Products\";
    private const string InstallerProducts = @"SOFTWARE\Classes\Installer\Products\";

    internal static bool IsValidProductCode(string? code) => code is { Length: 38 } &&
        Guid.TryParseExact(code, "B", out var guid) && guid != Guid.Empty &&
        code.Equals(guid.ToString("B"), StringComparison.OrdinalIgnoreCase);

    // Machine InstallProperties are indexed by Windows Installer's packed product GUID,
    // not the display name. Never enumerate or delete global Installer\Products/Features.
    internal static string PackedProductCode(string code)
    {
        if (!IsValidProductCode(code)) throw new ArgumentException("invalid MSI product code", nameof(code));
        char[] chars = Guid.ParseExact(code, "B").ToString("N").ToUpperInvariant().ToCharArray();
        Array.Reverse(chars, 0, 8);
        Array.Reverse(chars, 8, 4);
        Array.Reverse(chars, 12, 4);
        for (int i = 16; i < chars.Length; i += 2) (chars[i], chars[i + 1]) = (chars[i + 1], chars[i]);
        return new string(chars);
    }

    private static string TextValue(RegistryKey key, string name) =>
        (key.GetValue(name, null, Raw) as string)?.Trim() ?? string.Empty;

    internal enum ProductMatch { Unrelated, Suspicious, Verified }

    internal static ProductMatch MatchProduct(string display, string publisher, bool machine)
    {
        if (!CleanupRulesNative.IsControlCenterDisplayCandidate(display)) return ProductMatch.Unrelated;
        return machine && CleanupRulesNative.IsControlCenterEntry(display, publisher)
            ? ProductMatch.Verified : ProductMatch.Suspicious;
    }

    private static string InstallLocation(RegistryKey key) => TextValue(key, "InstallLocation").Trim('"').TrimEnd('\\');

    private static string RequireMachineMsi(string packedCode, string display, string directory)
    {
        using var props = Registry.LocalMachine.OpenSubKey(MachineProducts + packedCode + @"\InstallProperties");
        if (props is null || !TextValue(props, "DisplayName").Equals(display, StringComparison.OrdinalIgnoreCase) ||
            !CleanupRulesNative.IsControlCenterEntry(display, TextValue(props, "Publisher")))
            throw new IOException("MSI machine product or publisher does not match the uninstall registration");
        using var product = Registry.LocalMachine.OpenSubKey(InstallerProducts + packedCode);
        if (product is not null && !TextValue(product, "ProductName").Equals(display, StringComparison.OrdinalIgnoreCase))
            throw new IOException("MSI product name conflicts with the machine registration");
        string machineDir = InstallLocation(props);
        if (machineDir.Length == 0) return directory;
        if (directory.Length != 0 && !machineDir.Equals(directory, StringComparison.OrdinalIgnoreCase))
            throw new IOException("MSI installation directories disagree");
        return machineDir;
    }

    private static bool LooksLikeCcInstallDir(string path) =>
        CleanupRulesNative.LooksLikeCcInstallDir(path, ProgramFiles, ProgramFilesX86) &&
        !AppEnvironment.IsSameOrUnder(AppEnvironment.InstallDirectory, path);

    internal static bool IsTrustedUninstallerPath(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        if (exe.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Path.IsPathFullyQualified(exe)) return false;
        string? dir = Path.GetDirectoryName(exe);
        return dir is not null && LooksLikeCcInstallDir(dir) &&
               Path.GetFileName(exe).ToLowerInvariant() is "unins000.exe" or "unins.exe" or "uninst.exe" or "uninstall.exe";
    }

    private sealed record ClassicProduct(RegistryView View, string Id, string Display, string Directory,
        string? Packed, string Exe, string Args);

    private static HashSet<string> ClassicDirectories(IEnumerable<ClassicProduct> products) =>
        products.Select(p => p.Directory).Where(d => d.Length != 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static List<ClassicProduct> ReadClassicProducts(CleanupResult result, bool forShield)
    {
        var products = new List<ClassicProduct>();
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int errors = result.Errors.Count;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                string label = $"{hive} {view} Uninstall";
                Attempt(result, label, () =>
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = root.OpenSubKey(UninstallRoot);
                    if (uninstall is null) return;
                    foreach (string id in uninstall.GetSubKeyNames())
                    {
                        Attempt(result, label + @"\" + id, () =>
                        {
                            using var key = uninstall.OpenSubKey(id);
                            if (key is null) return;
                            string display = TextValue(key, "DisplayName");
                            string publisher = TextValue(key, "Publisher");
                            var match = MatchProduct(display, publisher, hive == RegistryHive.LocalMachine);
                            if (match == ProductMatch.Unrelated)
                            {
                                string dir = InstallLocation(key);
                                if (dir.Length != 0 && LooksLikeCcInstallDir(dir)) conflicts.Add(dir);
                                return;
                            }
                            try
                            {
                                if (match != ProductMatch.Verified)
                                    throw new IOException($"unverified publisher or per-user registration: {display} ({publisher})");
                                products.Add(ReviewMachineEntry(key, view, id, forShield));
                            }
                            catch
                            {
                                result.SuspiciousProducts++;
                                throw;
                            }
                        });
                    }
                });
            }
        foreach (string dir in conflicts)
        {
            if (!result.RemovedDirectories.Contains(dir) && !products.Any(p => dir.Equals(p.Directory, StringComparison.OrdinalIgnoreCase))) continue;
            result.SuspiciousProducts++;
            AddFailure(result, "CC install directory shared with another registration: " + dir);
        }
        if (forShield && errors != result.Errors.Count) products.Clear();
        return products;
    }

    private static ClassicProduct ReviewMachineEntry(RegistryKey key, RegistryView view, string id, bool ownershipOnly = false)
    {
        string display = TextValue(key, "DisplayName");
        if (MatchProduct(display, TextValue(key, "Publisher"), true) != ProductMatch.Verified)
            throw new IOException("CC product or publisher changed");
        string dir = InstallLocation(key);
        bool msi = key.GetValue("WindowsInstaller", null, Raw) is 1;
        string? packed = null;
        if (msi)
        {
            packed = PackedProductCode(id);
            dir = RequireMachineMsi(packed, display, dir);
        }
        else if (IsValidProductCode(id))
            throw new IOException("GUID registration lacks WindowsInstaller=1; no MSI action taken");

        if (dir.Length != 0)
        {
            if (!LooksLikeCcInstallDir(dir)) throw new IOException("unverified install location: " + dir);
            RequireLocalPath(dir);
        }
        // An authenticated machine registration can establish launch ownership even
        // if its uninstall command is unsupported. Never run an ownership-only record.
        if (ownershipOnly) return new ClassicProduct(view, id, display, dir, packed, "", "");
        var (exe, args) = CleanupRulesNative.BuildUninstallCommand(TextValue(key, "QuietUninstallString"),
            TextValue(key, "UninstallString"), msi ? id : null, msi);
        if (!IsTrustedUninstallerPath(exe)) throw new IOException("uninstaller missing or not trusted");
        if (msi)
        {
            if (exe != "msiexec.exe" || args != $"/x {id} /qn /norestart")
                throw new IOException("MSI command does not match the verified product code");
            exe = AppEnvironment.SystemTool("msiexec.exe");
        }
        else if (dir.Length == 0 || !dir.Equals(Path.GetDirectoryName(exe), StringComparison.OrdinalIgnoreCase))
            throw new IOException("uninstaller is not in the registered CC directory");
        RequireLocalPath(exe);
        if (!File.Exists(exe)) throw new FileNotFoundException("uninstaller not found: " + exe);
        return new ClassicProduct(view, id, display, dir, packed, exe, args);
    }

    private static void UninstallClassicPackages(CleanupResult result, List<ClassicProduct> products)
    {
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in products)
        {
            Attempt(result, $"Uninstall {product.Display} ({product.Id})", () =>
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, product.View);
                using var uninstall = root.OpenSubKey(UninstallRoot) ?? throw new IOException("Uninstall key disappeared");
                using (var key = uninstall.OpenSubKey(product.Id))
                    if (key is null || ReviewMachineEntry(key, product.View, product.Id) != product)
                        throw new IOException("CC registration disappeared or changed since verification");
                if (!attempted.Add(product.Packed ?? product.Exe)) throw new IOException("duplicate uninstall registration");
                UninstallMachineEntry(result, uninstall, product);
            });
            if (result.Errors.Count != 0) return;
        }
        if (ReadClassicProducts(result, forShield: false).Count != 0)
            AddFailure(result, "CC installation still present after uninstall");
    }

    private static void UninstallMachineEntry(CleanupResult result, RegistryKey uninstall, ClassicProduct entry)
    {
        var (_, id, display, dir, packed, exe, args) = entry;
        bool msi = packed is not null;
        var (code, output, error) = RunTool(new ProcessStartInfo(exe, args));
        if (code is not (0 or 3010 or 1641))
        {
            // 1605/1612 are not permission to destroy MSI state; the original installation
            // source may be required to repair/remove this specific product.
            string detail = msi && code is 1605 or 1612 ? "MSI registration retained; repair or uninstall with the original installer" :
                FirstLine(string.IsNullOrWhiteSpace(error) ? output : error);
            throw new IOException($"exit {code}: {detail}");
        }
        result.RestartRecommended = true;
        if (!string.IsNullOrWhiteSpace(error)) AddFailure(result, $"Uninstall {display}: {FirstLine(error)}");
        using var remaining = uninstall.OpenSubKey(id);
        if (remaining is not null) throw new IOException("uninstall registration still present");
        if (packed is not null)
        {
            using var machine = Registry.LocalMachine.OpenSubKey(MachineProducts + packed);
            using var product = Registry.LocalMachine.OpenSubKey(InstallerProducts + packed);
            if (machine is not null || product is not null)
                throw new IOException("machine MSI registration still present; left for Windows Installer");
        }
        if (result.Errors.Count != 0) return;
        result.ConfirmedUninstalls++;
        if (dir.Length != 0) result.RemovedDirectories.Add(dir);
        result.Actions.Add("Uninstalled " + display);
    }

    private static string FirstLine(string value)
    {
        string first = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? "no diagnostic output";
        return first.Length > 300 ? first[..300] : first;
    }

    private static (int ExitCode, string Output, string Error) RunTool(ProcessStartInfo psi)
    {
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        using var proc = Process.Start(psi) ?? throw new IOException("failed to start " + psi.FileName);
        var stdout = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
        var stderr = ProcessOutput.ReadBoundedAsync(proc.StandardError);
        if (!proc.WaitForExit(180_000))
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: false);
            throw new TimeoutException(psi.FileName + " timed out; removal could not be verified");
        }
        if (!Task.WaitAll([stdout, stderr], 3000))
            throw new TimeoutException("incomplete output from " + psi.FileName);
        if (stdout.Result.Length >= ProcessOutput.DefaultMaxChars || stderr.Result.Length >= ProcessOutput.DefaultMaxChars)
            throw new IOException("truncated output from " + psi.FileName);
        return (proc.ExitCode, stdout.Result, stderr.Result);
    }
}
