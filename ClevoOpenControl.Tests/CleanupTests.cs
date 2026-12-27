// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;
using Cleanup = ClevoOpenControl.Services.CcCleanupService;
using Result = ClevoOpenControl.Services.CcCleanupService.CleanupResult;

namespace ClevoOpenControl.Tests;

internal static class CleanupTests
{
    private const string Pf = @"C:\Program Files";
    private const string X86 = @"C:\Program Files (x86)";
    private const string Classic = X86 + @"\ControlCenter";
    private const string Owned = Classic + @"\CC40.exe";
    private const string Other = @"C:\Users\Clevo\Tools\Notes.exe";
    private const string FullName = "CLEVOCO.ControlCenter_1.2.3.4_x64__6h6z29zh29qx0";
    private const string Package = Pf + @"\WindowsApps\" + FullName;

    internal static void Run()
    {
        if (CleanupRulesNative.IsCcTreePath(Other) ||
            CleanupRulesNative.IsCcTreePath(Pf + @"\OtherVendor\DeviceControl.exe") ||
            CleanupRulesNative.IsCcTreePath(Pf + @"\Hotkey\Hotkey.exe") ||
            CleanupRulesNative.IsControlCenterEntry("Example Control Center", "Example Inc") ||
            CleanupRulesNative.IsControlCenterProductName("Example Control Center") ||
            !CleanupRulesNative.IsCcTreePath(Owned) ||
            !CleanupRulesNative.IsCcTreePath(Classic + @"\PowerBiosServer.exe") ||
            !CleanupRulesNative.IsCcTreePath(Pf + @"\WindowsApps\CLEVOCO.504814C03D814_1.0.44.0_x64__6h6z29zh29qx0\FanSpeedSetting.exe") ||
            !CleanupRulesNative.IsCcTreePath(Pf + @"\WindowsApps\CLEVOCO.EnergySaveUtility_1.0.44.0_x64__6h6z29zh29qx0\EnergySave.exe"))
            throw new Exception("CC candidate checks failed");
        if (Cleanup.CommandExecutable($"\"{Other}\" \"{Owned}\"") != Other)
            throw new Exception("Arguments changed the startup executable");
        CheckTaskPaths();
        CheckProducts();
        CheckOwnership();
        CheckTransactions();
        SeparateActions();
    }

    private static void SeparateActions()
    {
        var service = new CcCompatibilityService();
        var settings = new SettingsService();
        var prior = settings.Current;
        int writes = 0;
        bool Commit(Func<Models.AppSettings, bool> edit) => settings.TryCommit(edit, _ => writes++);
        var snapshot = new CcCompatibilityService.Snapshot();
        if (service.ImportSettings(snapshot, Commit) != CcCompatibilityService.ImportResult.Empty || writes != 0)
            throw new Exception("An empty import changed user settings");
        snapshot.Language = "en";
        snapshot.Warnings.Add("Partial read");
        if (service.ImportSettings(snapshot, Commit) != CcCompatibilityService.ImportResult.ReadFailed || writes != 0)
            throw new Exception("An incomplete import was saved");
        snapshot.Warnings.Clear();
        if (service.ImportSettings(snapshot, edit => settings.TryCommit(edit, _ => throw new System.IO.IOException())) !=
            CcCompatibilityService.ImportResult.SaveFailed || settings.Current != prior || settings.Current.CcConfigImported)
            throw new Exception("An unsaved import replaced the active settings");
        if (service.ImportSettings(snapshot, Commit) != CcCompatibilityService.ImportResult.Imported ||
            writes != 1 || !settings.Current.CcConfigImported || settings.Current.Language != "en" || settings.Current.UnsupportedConfigsCleaned)
            throw new Exception("Import was not independent of cleanup");

        var empty = new Result();
        if (Cleanup.CanCheckOrphanLinks(empty, 0)) throw new Exception("Missing package query accepted");
        Cleanup.RecordAppxRemoval(empty, 0, "CC_QUERY_COMPLETE|0", "", Pf);
        if (!Cleanup.CanCheckOrphanLinks(empty, 0) || Cleanup.CanCheckOrphanLinks(empty, 1) || empty.UninstallConfirmed)
            throw new Exception("An empty inventory granted more than a link review");
        empty.Errors.Add("incomplete query");
        if (Cleanup.CanCheckOrphanLinks(empty, 0)) throw new Exception("Partial inventory permitted cleanup");
        const string target = Package + @"\FnKey.exe";
        bool Staged(string dir) => dir != Package;
        if (!Cleanup.IsOrphanPackageLink(target, Pf, Staged, path => path == target) ||
            Cleanup.IsOrphanPackageLink(target, Pf, _ => true, _ => true) ||
            Cleanup.IsOrphanPackageLink(target, Pf, Staged, _ => false) ||
            Cleanup.IsOrphanPackageLink(Owned, Pf, _ => false, _ => true) ||
            Cleanup.IsOrphanPackageLink(target.Replace("6h6z29zh29qx0", "other"), Pf, _ => false, _ => true) ||
            Cleanup.IsOrphanPackageLink(target.Replace("FnKey.exe", "DCHUService.exe"), Pf, _ => false, _ => true))
            throw new Exception("A live, unrelated or unverified target was treated as an orphan");
    }

    private static void CheckTaskPaths()
    {
        const string path = @"\DCHU\Launch";
        static string? TaskId(string exe, string args, bool enabled) => Cleanup.TaskIdentity(
            $"<Task><Settings><Enabled>{enabled}</Enabled></Settings><Actions><Exec><Command>{exe}</Command>" +
            $"<Arguments>{args}</Arguments></Exec></Actions></Task>",
            target => Cleanup.IsOwnedExecutable(target, Pf, X86, dir => dir == Classic, null));
        var identity = TaskId(Owned, "A", true);
        if (!Cleanup.IsAllowedTaskPath(path, "Launch") || !Cleanup.IsAllowedTaskPath(path) || identity is null ||
            TaskId(Other, "A", true) is not null || identity != TaskId(Owned, "A", false) ||
            identity == TaskId(Owned, "B", false) || Cleanup.IsAllowedTaskPath(path, "Other"))
            throw new Exception("Park and restore must agree on task leaf, full path and verified task identity");
        foreach (string item in new[] { @"\Microsoft\Windows\Launch", @"\DCHU\CCDCHUService", @"\DCHUService\Launch",
                     @"\ClevoOpenControl\Launch", @"\Folder\ClevoOpenControl.Update", @"\DCHU\..\Launch",
                     @"\DCHU\\Launch", @"DCHU\Launch", @"\Launch\", @"\Folder\DCHU" })
            if (Cleanup.IsAllowedTaskPath(item) || Cleanup.IsAllowedTaskPath(item, item.Split('\\')[^1]))
                throw new Exception("Protected or malformed task path: " + item);
    }

    private static void CheckProducts()
    {
        foreach (string publisher in new[] { "CLEVO CO.,LTD.", "Clevo CO., LTD.", "Clevo", "CLEVO CORPORATION" })
            if (Cleanup.MatchProduct("Control Center 3.0 Package v7.102", publisher, true) != Cleanup.ProductMatch.Verified)
                throw new Exception("Rejected exact Clevo publisher: " + publisher);
        foreach (string publisher in new[] { "", "Other", "NotClevo", "CLEVO CO.,LTD. Software" })
            if (Cleanup.MatchProduct("ControlCenter", publisher, true) != Cleanup.ProductMatch.Suspicious)
                throw new Exception("Unverified product treated as absent or owned: " + publisher);
        if (Cleanup.MatchProduct("FnKeyPack", "Clevo", false) != Cleanup.ProductMatch.Suspicious ||
            Cleanup.MatchProduct("Clevo Control Center", "", true) != Cleanup.ProductMatch.Suspicious ||
            Cleanup.MatchProduct("Other Control Center", "Clevo", true) != Cleanup.ProductMatch.Unrelated)
            throw new Exception("Product classification ignored the registration or vendor");
    }

    private static void CheckOwnership()
    {
        const string sameName = Pf + @"\ControlCenter\CC40.exe";
        const string packaged = Package + @"\FnKey.exe";
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Target(string path, IReadOnlySet<string>? removed = null) =>
            Cleanup.IsOwnedExecutable(path, Pf, X86, live.Contains, removed);
        if (Target(Owned) || Target(packaged)) throw new Exception("Names alone cannot prove product ownership");
        live.Add(Classic);
        live.Add(Package);
        if (!Target(Owned) || !Target(packaged) || Target(sameName) || Target(Classic + @"\CCDCHUService.exe") ||
            Target(Classic + @"\..\ControlCenter\CC40.exe") || Target(Classic + @"\ClevoOpenControl\CC40.exe"))
            throw new Exception("Live process/shortcut ownership did not match the reviewed directory");
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Classic };
        live.Clear();
        live.Add(Pf + @"\ControlCenter");
        if (Target(Owned) || !Target(Owned, removed) || Target(sameName, removed) || Target(packaged, removed))
            throw new Exception("Post-uninstall ownership must use only this transaction's removed roots");
    }

    private static void CheckTransactions()
    {
        static Result Appx(string output, int code = 0)
        {
            var result = new Result();
            Cleanup.RecordAppxRemoval(result, code, output, "", Pf);
            return result;
        }
        static string Finish(Result result, bool failCleanup = false, bool failRetire = false)
        {
            string trace = "";
            Cleanup.FinishDeepClean(result,
                () => { trace += "C"; if (failCleanup) result.Errors.Add("cleanup failed"); },
                () => { trace += "R"; if (failRetire) result.Errors.Add("retirement failed"); },
                () => trace += "D");
            return trace;
        }
        const string row = "REMOVED|" + FullName + "|" + Package + "\n";
        const string complete = row + "CC_QUERY_COMPLETE|1";
        var empty = Appx("CC_QUERY_COMPLETE|0");
        var suspect = Appx("SUSPECT|ControlCenter_1.0.0.0_x64__other\n", 1);
        if (empty.Errors.Count != 0 || empty.SuspiciousProducts != 0 || suspect.SuspiciousProducts != 1)
            throw new Exception("Empty and suspicious inventories were conflated");
        foreach (var result in new[] { empty, suspect, Appx(""), Appx(row), Appx(complete, 1),
                     Appx(row + "CC_QUERY_COMPLETE|2"), Appx(row + "REMAINS|" + FullName + "\nCC_QUERY_COMPLETE|1"),
                     Appx("DEPROVISIONED|" + FullName + "\nCC_QUERY_COMPLETE|1"),
                     Appx(complete.Replace("6h6z29zh29qx0", "other")) })
        {
            if (Finish(result) != "" || result.UninstallConfirmed || result.Errors.Count == 0 ||
                result.RemovedDirectories.Count != 0 || result.RemovedAppxFamilies.Count != 0)
                throw new Exception("Unconfirmed removal must preserve hooks, folders and configuration");
        }
        var mixed = Appx(complete);
        mixed.SuspiciousProducts++;
        if (Finish(mixed) != "" || mixed.UninstallConfirmed) throw new Exception("Partial removal authorized cleanup");
        var interrupted = Appx(complete);
        bool deleted = false;
        Cleanup.FinishDeepClean(interrupted, () => { }, () => throw new InvalidOperationException("retirement failed"), () => deleted = true);
        if (deleted || interrupted.Errors.Count == 0) throw new Exception("Thrown retirement error must stop configuration deletion");
        var success = Appx(complete);
        if (Finish(success) != "CRD" || !success.UninstallConfirmed || success.ConfirmedUninstalls != 1 ||
            !success.RemovedDirectories.SetEquals(new[] { Package }) ||
            !success.RemovedAppxFamilies.SetEquals(new[] { "CLEVOCO.ControlCenter_6h6z29zh29qx0" }) ||
            Finish(Appx(complete), failCleanup: true) != "C" || Finish(Appx(complete), failRetire: true) != "CR")
            throw new Exception("Incorrect uninstall/retirement/configuration transaction ordering");
        const string fanPkg = "CLEVOCO.504814C03D814_1.0.44.0_x64__6h6z29zh29qx0";
        const string esPkg = "CLEVOCO.EnergySaveUtility_1.0.44.0_x64__6h6z29zh29qx0";
        var extra = Appx($"REMOVED|{fanPkg}|{Pf}\\WindowsApps\\{fanPkg}\nREMOVED|{esPkg}|{Pf}\\WindowsApps\\{esPkg}\nCC_QUERY_COMPLETE|2");
        if (Finish(extra) != "CRD" || extra.ConfirmedUninstalls != 2 ||
            !extra.RemovedAppxFamilies.SetEquals(new[] { "CLEVOCO.504814C03D814_6h6z29zh29qx0", "CLEVOCO.EnergySaveUtility_6h6z29zh29qx0" }))
            throw new Exception("Real CC 3.0 UWP package IDs were not recognized");
    }
}
