// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Minimal PawnIO client: opens the device, loads one signed module and executes named IOCTLs.
/// The module context is bound to the handle, so each provider owns its own session.
/// </summary>
internal sealed class PawnIoDevice : IDisposable
{
    private const uint IoctlLoadBinary = (41394u << 16) | (0x821u << 2);
    private const uint IoctlExecuteFn = (41394u << 16) | (0x841u << 2);
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;
    private const int InvalidHandleValue = -1;

    private static readonly IntPtr InvalidHandle = new(InvalidHandleValue);
    private readonly object _remoteGate = new();
    private IntPtr _handle = InvalidHandle;
    private string? _remoteModule;
    private int _remoteSession = -1;
    private int _remoteGeneration;
    private bool _disposed;

    private PawnIoDevice(IntPtr handle) => _handle = handle;

    private PawnIoDevice(string moduleFileName, int remoteSession, int generation)
    {
        _remoteModule = moduleFileName;
        _remoteSession = remoteSession;
        _remoteGeneration = generation;
    }

    /// <summary>Opens PawnIO, loads the named signed module from the app's PawnIO folder.</summary>
    public static PawnIoDevice? TryLoadModule(string moduleFileName, out string error)
    {
        error = string.Empty;
        string? modulePath = FindModulePath(moduleFileName);
        if (modulePath is null)
        {
            error = $"{moduleFileName} not found";
            return null;
        }
        if (CoreServiceClient.IsActive)
        {
            if (!CoreServiceClient.TryPawnIoLoad(moduleFileName, out int session, out int generation, out error)) return null;
            return new PawnIoDevice(moduleFileName, session, generation);
        }
        if (CoreServiceClient.EverActive)
        {
            error = "core service is temporarily unavailable";
            return null;
        }

        IntPtr handle = InvalidHandle;
        int openError = 0;
        foreach (var devicePath in ClevoHardware.PawnIoDevicePaths)
        {
            handle = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle != IntPtr.Zero && handle != InvalidHandle) break;
            openError = Marshal.GetLastWin32Error();
        }
        if (handle == IntPtr.Zero || handle == InvalidHandle)
        {
            error = $"open {ClevoHardware.PawnIoDevicePath} failed (Win32={openError})";
            return null;
        }

        var blobPtr = IntPtr.Zero;
        try
        {
            var moduleInfo = new FileInfo(modulePath);
            if (!moduleInfo.Exists || moduleInfo.Length <= 0 || moduleInfo.Length > 16 * 1024 * 1024)
            {
                error = $"{moduleFileName} has an invalid size";
                CloseHandle(handle);
                return null;
            }
            var blob = File.ReadAllBytes(modulePath);
            blobPtr = Marshal.AllocHGlobal(blob.Length);
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            if (!DeviceIoControl(handle, IoctlLoadBinary, blobPtr, (uint)blob.Length,
                    IntPtr.Zero, 0, out _, IntPtr.Zero))
            {
                error = $"{moduleFileName} rejected (Win32={Marshal.GetLastWin32Error()})";
                CloseHandle(handle);
                return null;
            }
            return new PawnIoDevice(handle);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            CloseHandle(handle);
            return null;
        }
        finally
        {
            if (blobPtr != IntPtr.Zero) Marshal.FreeHGlobal(blobPtr);
        }
    }

    /// <summary>Read-only check that the PawnIO device can be opened (no module is loaded).</summary>
    public static bool IsPresent()
    {
        if (CoreServiceClient.IsActive)
            return CoreServiceClient.TryPawnIoPresent(out bool present) && present;
        if (CoreServiceClient.EverActive) return false;
        foreach (var devicePath in ClevoHardware.PawnIoDevicePaths)
        {
            IntPtr handle = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle != IntPtr.Zero && handle != InvalidHandle)
            {
                CloseHandle(handle);
                return true;
            }
        }
        return false;
    }

    private static string? FindModulePath(string fileName)
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "PawnIO", fileName),
            Path.Combine(AppContext.BaseDirectory, fileName),
            Path.Combine(AppContext.BaseDirectory, "Assets", "PawnIO", fileName),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Executes a module function. Input and output cells are 64-bit little-endian values.</summary>
    public bool TryExecute(string name, ulong[]? input, int outputLength, out ulong[] output)
    {
        output = new ulong[Math.Max(0, outputLength)];
        if (_remoteModule is null && (_handle == IntPtr.Zero || _handle == InvalidHandle)) return false;
        // Bound the marshalled payload so an accidental or corrupted call cannot overflow the IOCTL buffer.
        if (string.IsNullOrEmpty(name) || name.Length > 31) return false;
        if (input is not null && input.Length > 32) return false;
        if (outputLength is < 0 or > 64) return false;
        if (!name.All(c => c is >= (char)0x20 and <= (char)0x7E)) return false;
        if (_remoteModule is not null)
        {
            int session;
            lock (_remoteGate)
            {
                if (_disposed) return false;
                // Reload the module only when the client attached to a new core service
                // instance; same-process pipe reconnects keep the existing session valid.
                int currentGeneration = CoreServiceClient.ConnectionGeneration;
                if (_remoteSession < 0 || _remoteGeneration != currentGeneration)
                {
                    if (!CoreServiceClient.IsActive ||
                        !CoreServiceClient.TryPawnIoLoad(_remoteModule, out int reloaded, out int loadedGeneration, out _))
                        return false;
                    _remoteSession = reloaded;
                    _remoteGeneration = loadedGeneration;
                }
                session = _remoteSession;
            }
            if (CoreServiceClient.TryPawnIoExecute(session, name, input, outputLength, out var remoteOutput))
            {
                output = remoteOutput;
                return true;
            }
            return false;
        }

        var nameBytes = new byte[32];
        Encoding.ASCII.GetBytes(name, 0, name.Length, nameBytes, 0);
        int inputBytes = 32 + (input?.Length ?? 0) * 8;
        var inBuf = new byte[inputBytes];
        Array.Copy(nameBytes, inBuf, 32);
        if (input is not null)
            for (int i = 0; i < input.Length; i++)
                BitConverter.GetBytes(input[i]).CopyTo(inBuf, 32 + i * 8);

        var outBuf = new byte[Math.Max(1, outputLength) * 8];
        var inPtr = Marshal.AllocHGlobal(inBuf.Length);
        var outPtr = outputLength == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(outBuf.Length);
        try
        {
            Marshal.Copy(inBuf, 0, inPtr, inBuf.Length);
            uint outSize = outputLength == 0 ? 0u : (uint)outBuf.Length;
            bool ok = DeviceIoControl(_handle, IoctlExecuteFn, inPtr, (uint)inBuf.Length,
                outPtr, outSize, out uint returned, IntPtr.Zero);
            if (!ok) return false;
            if (outputLength == 0) return returned == 0;
            if (returned != outBuf.Length) return false;
            Marshal.Copy(outPtr, outBuf, 0, outBuf.Length);
            for (int i = 0; i < outputLength; i++)
                output[i] = BitConverter.ToUInt64(outBuf, i * 8);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            if (outPtr != IntPtr.Zero) Marshal.FreeHGlobal(outPtr);
        }
    }

    public void Dispose()
    {
        if (_remoteModule is not null)
        {
            int session = -1;
            bool sameGeneration = false;
            lock (_remoteGate)
            {
                _disposed = true;
                session = _remoteSession;
                sameGeneration = _remoteGeneration == CoreServiceClient.ConnectionGeneration;
                _remoteSession = -1;
            }
            // Only close the session if the same core service instance is still attached;
            // a restarted service reuses session numbers from 1 for unrelated modules.
            if (session >= 0 && sameGeneration)
                try { CoreServiceClient.PawnIoClose(session); } catch { }
            return;
        }
        if (_handle != IntPtr.Zero && _handle != InvalidHandle)
        {
            try { CloseHandle(_handle); } catch { }
        }
        _handle = InvalidHandle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer,
        uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
