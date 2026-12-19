// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Locates nvidia-smi without trusting arbitrary PATH entries. Standard install locations are
/// tried first; a PATH fallback is accepted only for an executable whose Authenticode signature
/// verifies and whose version metadata identifies NVIDIA Corporation.
/// </summary>
internal static class NvidiaSmiLocator
{
    private const string ExecutableName = "nvidia-smi.exe";
    private static readonly Lazy<string?> Resolved = new(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string? Find() => Resolved.Value;

    private static string? Resolve()
    {
        foreach (string candidate in StandardCandidates())
        {
            if (IsExistingFile(candidate)) return candidate;
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = raw.Trim().Trim('"');
            if (dir.Length == 0) continue;
            try { dir = Environment.ExpandEnvironmentVariables(dir); } catch { continue; }
            // Skip relative/current-directory entries; a hijackable PATH entry must never decide
            // which vendor binary the app runs.
            if (!Path.IsPathFullyQualified(dir)) continue;
            if (!seen.Add(dir)) continue;
            string candidate = Path.Combine(dir, ExecutableName);
            if (!IsExistingFile(candidate)) continue;
            // Even a signed nvidia-smi must not load a planted nvml.dll from a writable
            // directory, so PATH fallback is limited to protected Windows/vendor roots.
            try
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                bool trustedRoot = AppEnvironment.IsSameOrUnder(candidate, Environment.SystemDirectory) ||
                                   AppEnvironment.IsSameOrUnder(candidate, programFiles) ||
                                   AppEnvironment.IsSameOrUnder(candidate, programFilesX86) ||
                                   AppEnvironment.IsSameOrUnder(candidate, windows);
                if (!trustedRoot) continue;
            }
            catch { continue; }
            if (IsTrustedNvidiaBinary(candidate)) return candidate;
        }
        return null;
    }

    private static IEnumerable<string> StandardCandidates()
    {
        yield return Path.Combine(Environment.SystemDirectory, ExecutableName);
        // Use only the Windows-known Program Files folder; ProgramW6432/ProgramFiles(x86)
        // environment variables can be influenced by the unprivileged parent process.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
            yield return Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", ExecutableName);
    }

    private static bool IsExistingFile(string path)
    {
        try { return File.Exists(path); }
        catch { return false; }
    }

    private static bool IsTrustedNvidiaBinary(string path)
    {
        try
        {
            if (!AuthenticodeVerifier.IsValid(path)) return false;
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            string identity = $"{version.CompanyName} {version.ProductName} {version.FileDescription}";
            return identity.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}

internal static class AuthenticodeVerifier
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static bool IsValid(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        IntPtr fileInfoPtr = IntPtr.Zero;
        try
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath,
            };
            fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                dwProvFlags = WtdCacheOnlyUrlRetrieval,
            };
            Guid action = GenericVerifyV2;
            int status = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = WtdStateActionClose;
            _ = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            // The file signature can be a Microsoft WHQL signature (as for nvidia-smi), so
            // callers additionally verify the NVIDIA version metadata after this check.
            return status == 0;
        }
        catch { return false; }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeHGlobal(fileInfoPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
}
