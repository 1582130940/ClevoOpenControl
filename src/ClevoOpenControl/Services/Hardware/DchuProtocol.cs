// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Safe wrapper around InsydeDCHU.dll. The DLL is resolved from the app folder first and
/// then from the locally installed Clevo AcpiBridge package. Every call is serialized and
/// guarded so a missing bridge or unsupported command never crashes the application.
/// </summary>
public static class DchuProtocol
{
    private static readonly object Gate = new();
    private static readonly string[] FallbackPaths =
    [
        @"C:\Program Files (x86)\ControlCenter\InsydeDCHU.dll",
        @"C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll",
        @"C:\Program Files\Clevo\InsydeDCHU.dll",
    ];

    private static bool _resolverInstalled;

    static DchuProtocol()
    {
        InstallResolver();
    }

    private static void InstallResolver()
    {
        if (_resolverInstalled) return;
        _resolverInstalled = true;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(DchuProtocol).Assembly, Resolve);
        }
        catch
        {
            // Resolver can only be set once per assembly; ignore duplicate attempts.
        }
    }

    private static IntPtr Resolve(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals("InsydeDCHU.dll", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;

        foreach (var candidate in EnumerateCandidates())
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
            {
                AppEnvironment.Log($"Loaded InsydeDCHU from {candidate}");
                return handle;
            }
        }
        return IntPtr.Zero;
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        var list = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "InsydeDCHU.dll"),
            Path.Combine(AppContext.BaseDirectory, "Native", "InsydeDCHU.dll"),
            Path.Combine(Environment.SystemDirectory, "DCHU", "InsydeDCHU.dll"),
        };
        list.AddRange(FallbackPaths);
        try
        {
            var driverStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DriverStore", "FileRepository");
            if (Directory.Exists(driverStore))
            {
                foreach (var dir in Directory.EnumerateDirectories(driverStore, "acpibridge*.inf_*"))
                {
                    var path = Path.Combine(dir, "InsydeDCHU.dll");
                    if (File.Exists(path)) list.Add(path);
                }
            }
        }
        catch { }
        return list;
    }

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "GetDCHU_Data_Integer")]
    private static extern int NativeGetInteger(int cmd, ref int value);

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "SetDCHU_Data")]
    private static extern int NativeSetData(int cmd, byte[] buffer, int length);

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "GetDCHU_Data_Buffer")]
    private static extern int NativeGetBuffer(int cmd, ref byte buffer);

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "ReadAppSettings")]
    private static extern int NativeReadApp(int package, int subCommand, int length, ref byte buffer);

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "WriteAppSettings")]
    private static extern int NativeWriteApp(int package, int subCommand, int length, ref byte buffer);

    [DllImport("InsydeDCHU.dll", CallingConvention = CallingConvention.Winapi, EntryPoint = "SetDCHU_DataEx")]
    private static extern int NativeSetDataEx(int cmd, byte[] input, int length, ref byte output);

    public static bool TryGetBuffer(int cmd, out byte[] buffer)
    {
        buffer = new byte[256];
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            lock (Gate)
            {
                int status = NativeGetBuffer(cmd, ref buffer[0]);
                return status >= 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Buffer({cmd}) unavailable", ex);
            return false;
        }
    }

    public static bool TryGetInteger(int cmd, out int value)
    {
        value = 0;
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            lock (Gate)
            {
                int status = NativeGetInteger(cmd, ref value);
                return status >= 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Integer({cmd}) unavailable", ex);
            return false;
        }
    }

    public static bool TryReadApp(int package, int subCommand, int length, out byte[] data)
    {
        data = new byte[Math.Max(1, length)];
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            lock (Gate)
            {
                int status = NativeReadApp(package, subCommand, length, ref data[0]);
                if (status < 0)
                {
                    data = new byte[Math.Max(1, length)];
                    return false;
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"ReadAppSettings({package},{subCommand}) unavailable", ex);
            return false;
        }
    }

    public static bool TryWriteApp(int package, int subCommand, byte[] payload)
    {
        if (AppEnvironment.IsSafeMode || payload.Length == 0) return false;
        try
        {
            lock (Gate)
            {
                int status = NativeWriteApp(package, subCommand, payload.Length, ref payload[0]);
                return status >= 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"WriteAppSettings({package},{subCommand}) failed", ex);
            return false;
        }
    }

    public static bool TrySetData(int cmd, byte[] payload)
    {
        if (AppEnvironment.IsSafeMode || payload.Length == 0) return false;
        try
        {
            lock (Gate)
            {
                int status = NativeSetData(cmd, payload, payload.Length);
                return status >= 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_Data({cmd}) failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Clevo package command channel (SetDCHU_DataEx command 4). Used by CC for Fan tables,
    /// GPU switch, lightbar and battery charge presets. Only invoked from explicit user actions.
    /// </summary>
    public static bool TryPackage(int subCommand, byte[]? input, out byte[] output)
    {
        var outputBuffer = new byte[256];
        output = outputBuffer;
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            var inBuf = new byte[256];
            if (input is not null)
                Array.Copy(input, inBuf, Math.Min(input.Length, inBuf.Length));
            inBuf[0] = (byte)subCommand;
            lock (Gate)
            {
                int status = NativeSetDataEx(4, inBuf, 256, ref outputBuffer[0]);
                if (status < 0) return false;
                output = outputBuffer;
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_DataEx(4,{subCommand}) failed", ex);
            return false;
        }
    }

    // Helpers for fixed-size writes.
    public static bool WriteAppByte(int package, int subCommand, byte value)
    {
        byte[] data = [value];
        return TryWriteApp(package, subCommand, data);
    }

    public static bool WriteAppBytes(int package, int subCommand, params byte[] value) =>
        TryWriteApp(package, subCommand, value);

    // CC 4.0 refers to many Application Settings by a 16-bit linear address (package = addr / 256, sub = addr % 256).
    public static bool TryReadAppLinear(int address, int length, out byte[] data) =>
        TryReadApp(address / 256, address % 256, length, out data);

    public static bool TryWriteAppLinear(int address, byte[] payload) =>
        TryWriteApp(address / 256, address % 256, payload);

    public static bool WriteAppLinearByte(int address, byte value)
    {
        byte[] data = [value];
        return TryWriteAppLinear(address, data);
    }

    public static bool WriteAppLinearBytes(int address, params byte[] value) =>
        TryWriteAppLinear(address, value);

    public static bool SetSubCommand(int cmd, int subCommand, uint value)
    {
        var data = new byte[4];
        data[0] = (byte)(value & 0xFF);
        data[1] = (byte)((value >> 8) & 0xFF);
        data[2] = (byte)((value >> 16) & 0xFF);
        data[3] = (byte)subCommand;
        return TrySetData(cmd, data);
    }
}
