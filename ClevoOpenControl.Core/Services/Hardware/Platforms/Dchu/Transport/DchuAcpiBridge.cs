// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Direct <c>AcpiBridge.sys</c> IOCTL transport for <c>ACPI\CLV0001</c> when the managed
/// process owns DCHU directly (core service inactive). Uses IOCTL <c>0x322400</c> (<c>_DSM</c>)
/// and <c>0x32240C</c> (4 KiB AppSettings cache) without loading <c>InsydeDCHU.dll</c>.
/// </summary>
internal sealed class DchuAcpiBridge
{
    private const uint IoControlAcpiDsm = 0x00322400;
    private const uint IoControlAppSettings = 0x0032240C;
    private const int DsmInputSize = 0x420;
    private const int DsmOutputSize = 0x40C;
    private const int PacketSize = 256;
    private const int AppSettingsSize = 4096;
    private const uint CmGetDeviceInterfaceListPresent = 0;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80;

    private static readonly Guid InterfaceClassGuid = new("86994c74-ad43-4812-b7e7-0c420b5c5fd7");
    private static readonly byte[] DsmGuidBytes = new Guid("93f224e4-fbdc-4bbf-add6-db71bdc0afad").ToByteArray();

    private string _devicePath;

    private DchuAcpiBridge(string devicePath) => _devicePath = devicePath;

    internal static DchuAcpiBridge? TryDiscover()
    {
        try
        {
            foreach (var path in EnumerateClv0001Paths())
            {
                var candidate = new DchuAcpiBridge(path);
                // Verify an actual read-only IOCTL succeeds before latching direct mode so
                // older/incompatible drivers fall back cleanly to InsydeDCHU.dll.
                var probe = new byte[1];
                if (candidate.TryReadSettingsBuffer(0, 0, 1, probe))
                    return candidate;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Direct AcpiBridge discovery unavailable", ex);
        }
        return null;
    }

    internal int GetInteger(int cmd, ref int value)
    {
        var input = BuildDsmInput(cmd, ReadOnlySpan<byte>.Empty);
        if (!TryEvalDsm(input, out var output, out int returned)) return 0;
        if (!TryParseAcpiInteger(output, returned, out uint result)) return 0;
        value = unchecked((int)result);
        return cmd is DchuConstants.Commands.CameraState or DchuConstants.Commands.WhiteKeyboardBrightness or
            DchuConstants.Commands.LegacyFanRpm ? cmd : value;
    }

    internal int GetBuffer(int cmd, IntPtr scratch)
    {
        var input = BuildDsmInput(cmd, ReadOnlySpan<byte>.Empty);
        if (!TryEvalDsm(input, out var output, out int returned)) return 0;
        if (!TryParseAcpiBuffer(output, returned, out var payload)) return 0;
        WriteScratchPacket(payload, scratch);
        return cmd;
    }

    internal int SetData(int cmd, byte[] payload, int length)
    {
        int len = Math.Clamp(length, 0, Math.Min(payload.Length, PacketSize));
        var input = BuildDsmInput(cmd, payload.AsSpan(0, len));
        if (!TryEvalDsm(input, out var output, out int returned)) return 0;
        if (TryParseAcpiInteger(output, returned, out uint result))
        {
            if (result == uint.MaxValue) return -1;
            return result == 0 ? cmd : unchecked((int)result);
        }
        if (TryParseAcpiBuffer(output, returned, out var data) && data.Length > 0) return cmd;
        return 0;
    }

    internal int SetDataEx(int cmd, byte[] payload, int length, IntPtr scratch)
    {
        int len = Math.Clamp(length, 0, Math.Min(payload.Length, PacketSize));
        var input = BuildDsmInput(cmd, payload.AsSpan(0, len));
        if (!TryEvalDsm(input, out var output, out int returned)) return 0;
        if (!TryParseAcpiBuffer(output, returned, out var data)) return 0;
        WriteScratchPacket(data, scratch);
        return cmd;
    }

    internal int ReadSettings(int page, int offset, int length, IntPtr scratch)
    {
        if (page is < 0 or >= AppSettingsSize / PacketSize || offset is < 0 or >= PacketSize ||
            length <= 0 || offset + length > PacketSize)
            return 0;
        var slice = new byte[length];
        if (!TryReadSettingsBuffer(page, offset, length, slice)) return 0;
        Marshal.Copy(slice, 0, scratch, length);
        return AppSettingsSize;
    }

    private bool TryReadSettingsBuffer(int page, int offset, int length, byte[] target)
    {
        int start = page * PacketSize + offset;
        using var handle = OpenOrRefresh();
        if (handle.IsInvalid) return false;
        var input = BuildReadSettingsInput();
        var output = new byte[AppSettingsSize];
        if (!DeviceIoControl(handle, IoControlAppSettings, input, (uint)input.Length,
                output, (uint)output.Length, out uint returned, IntPtr.Zero) ||
            returned < (uint)(start + length))
        {
            return false;
        }
        Array.Copy(output, start, target, 0, length);
        return true;
    }

    internal int WriteSettings(int page, int offset, int length, byte[] payload)
    {
        if (length <= 0 || length > payload.Length) return 0;
        var input = BuildWriteSettingsInput(page, offset, payload.AsSpan(0, length));
        if (input is null) return 0;
        using var handle = OpenOrRefresh();
        if (handle.IsInvalid) return 0;
        return DeviceIoControl(handle, IoControlAppSettings, input, (uint)input.Length,
            null, 0, out _, IntPtr.Zero) ? 1 : 0;
    }

    private SafeFileHandle OpenOrRefresh()
    {
        var handle = OpenDevice(_devicePath);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        foreach (var path in EnumerateClv0001Paths())
        {
            var retry = OpenDevice(path);
            if (!retry.IsInvalid)
            {
                _devicePath = path;
                return retry;
            }
            retry.Dispose();
        }
        return new SafeFileHandle(IntPtr.Zero, ownsHandle: true);
    }

    private bool TryEvalDsm(byte[] input, out byte[] output, out int bytesReturned)
    {
        output = new byte[DsmOutputSize];
        bytesReturned = 0;
        using var handle = OpenOrRefresh();
        if (handle.IsInvalid) return false;
        if (!DeviceIoControl(handle, IoControlAcpiDsm, input, (uint)input.Length,
                output, (uint)output.Length, out uint returned, IntPtr.Zero))
            return false;
        bytesReturned = (int)Math.Min(returned, (uint)output.Length);
        return true;
    }

    private static void WriteScratchPacket(ReadOnlySpan<byte> payload, IntPtr scratch)
    {
        var packet = new byte[PacketSize + 1];
        int copyLen = Math.Min(payload.Length, PacketSize);
        payload.Slice(0, copyLen).CopyTo(packet);
        packet[PacketSize] = packet[0];
        Marshal.Copy(packet, 0, scratch, packet.Length);
    }

    internal static byte[] BuildDsmInput(int cmd, ReadOnlySpan<byte> payload)
    {
        var buf = new byte[DsmInputSize];
        DsmGuidBytes.CopyTo(buf, 0x00);
        buf[0x14] = (byte)'_';
        buf[0x15] = (byte)'D';
        buf[0x16] = (byte)'S';
        buf[0x17] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0x18, 4), unchecked((uint)cmd));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x1C, 2), 0x0104);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x1E, 2), 0x0002);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0x20, 2), 0x0100);
        int copyLen = Math.Min(payload.Length, PacketSize);
        payload.Slice(0, copyLen).CopyTo(buf.AsSpan(0x22, copyLen));
        return buf;
    }

    internal static byte[] BuildReadSettingsInput()
    {
        var buf = new byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), AppSettingsSize);
        return buf;
    }

    internal static byte[]? BuildWriteSettingsInput(int page, int offset, ReadOnlySpan<byte> payload)
    {
        if (page is < 0 or >= AppSettingsSize / PacketSize || offset is < 0 or >= PacketSize ||
            payload.IsEmpty || offset + payload.Length > PacketSize)
            return null;
        int addr = page * PacketSize + offset;
        var buf = new byte[8 + AppSettingsSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), (ushort)addr);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), (ushort)payload.Length);
        payload.CopyTo(buf.AsSpan(8, payload.Length));
        return buf;
    }

    private static int ValidOutputLength(ReadOnlySpan<byte> output, int bytesReturned)
    {
        int len = Math.Min(bytesReturned, output.Length);
        if (len < 0x0C) return 0;
        uint declaredLen = BinaryPrimitives.ReadUInt32LittleEndian(output.Slice(0x04, 4));
        if (declaredLen > 0)
        {
            if (declaredLen < 0x0C) return 0;
            len = (int)Math.Min((uint)len, declaredLen);
        }
        return len;
    }

    internal static bool TryParseAcpiInteger(ReadOnlySpan<byte> output, int bytesReturned, out uint value)
    {
        value = 0;
        int len = ValidOutputLength(output, bytesReturned);
        if (len < 0x0C) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(output.Slice(0x08, 4));
        int offset = 0x0C;
        for (uint i = 0; i < count; i++)
        {
            if (offset + 4 > len) return false;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(output.Slice(offset, 2));
            ushort dataLen = BinaryPrimitives.ReadUInt16LittleEndian(output.Slice(offset + 2, 2));
            int dataStart = offset + 4;
            if (dataStart + dataLen > len) return false;
            if (type == 0 && dataLen >= 4)
            {
                value = BinaryPrimitives.ReadUInt32LittleEndian(output.Slice(dataStart, 4));
                return true;
            }
            offset += 4 + Math.Max((int)dataLen, 4);
        }
        return false;
    }

    internal static bool TryParseAcpiBuffer(ReadOnlySpan<byte> output, int bytesReturned, out byte[] payload)
    {
        payload = [];
        int len = ValidOutputLength(output, bytesReturned);
        if (len < 0x0C) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(output.Slice(0x08, 4));
        int offset = 0x0C;
        for (uint i = 0; i < count; i++)
        {
            if (offset + 4 > len) return false;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(output.Slice(offset, 2));
            ushort dataLen = BinaryPrimitives.ReadUInt16LittleEndian(output.Slice(offset + 2, 2));
            int dataStart = offset + 4;
            if (dataStart + dataLen > len) return false;
            if (type == 2 && dataLen > 0)
            {
                payload = output.Slice(dataStart, dataLen).ToArray();
                return true;
            }
            offset += 4 + Math.Max((int)dataLen, 4);
        }
        return false;
    }

    private static string[] EnumerateClv0001Paths()
    {
        var guid = InterfaceClassGuid;
        if (CM_Get_Device_Interface_List_SizeW(out uint requiredChars, ref guid, null, CmGetDeviceInterfaceListPresent) != 0 ||
            requiredChars <= 1 || requiredChars > 32768)
            return [];

        var buffer = new char[(int)requiredChars];
        guid = InterfaceClassGuid;
        if (CM_Get_Device_Interface_ListW(ref guid, null, buffer, requiredChars, CmGetDeviceInterfaceListPresent) != 0)
            return [];

        return new string(buffer)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(path => path.Contains("ACPI#CLV0001#", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static SafeFileHandle OpenDevice(string path) =>
        CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(
        out uint length, ref Guid interfaceClassGuid, string? deviceInstanceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(
        ref Guid interfaceClassGuid, string? deviceInstanceId,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2, SizeParamIndex = 3)] char[] buffer,
        uint bufferLength, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint controlCode, byte[] inputBuffer, uint inputBufferSize,
        byte[]? outputBuffer, uint outputBufferSize, out uint bytesReturned, IntPtr overlapped);
}
