// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Read-only SMART health summary for an NVMe or SATA/ATA physical drive.</summary>
public sealed record DiskSmartInfo(
    int? RemainingLifePercent,
    ulong? PowerOnHours,
    ulong? PowerCycles,
    double? TotalReadTb,
    double? TotalWrittenTb,
    double? TemperatureC,
    string HealthStatus);

/// <summary>
/// Reads NVMe SMART/Health Information Log (Log Page 0x02) via <c>IOCTL_STORAGE_QUERY_PROPERTY</c>
/// and falls back to SATA/ATA SMART attributes (<c>SMART_RCV_DRIVE_DATA</c>) when applicable.
/// </summary>
public static class DiskSmartReader
{
    private const uint GenericRead = 0x8000_0000;
    private const uint GenericWrite = 0x4000_0000;
    private const uint FileShareRead = 0x0000_0001;
    private const uint FileShareWrite = 0x0000_0002;
    private const uint OpenExisting = 3;
    private const uint IoctlStorageQueryProperty = 0x002D_1400;
    private const uint SmartRcvDriveData = 0x0007_C088;

    public static DiskSmartInfo? TryRead(int physicalDriveIndex)
    {
        if (AppEnvironment.IsSafeMode || physicalDriveIndex < 0) return null;
        string devicePath = $@"\\.\PhysicalDrive{physicalDriveIndex}";

        // NVMe health log works with read-only access on Windows 10/11.
        if (TryReadNvme(devicePath, out var nvme)) return nvme;
        // SATA/ATA SMART fallback (requires admin privileges on Windows).
        if (TryReadAtaSmart(devicePath, out var ata)) return ata;
        return null;
    }

    private static bool TryReadNvme(string devicePath, out DiskSmartInfo? result)
    {
        result = null;
        using var handle = CreateFileW(devicePath, GenericRead, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return false;

        // STORAGE_PROPERTY_QUERY (PropertyId=49 StorageAdapterProtocolSpecificProperty, QueryType=0)
        // + STORAGE_PROTOCOL_SPECIFIC_DATA (ProtocolType=3 NVMe, DataType=2 LogPage, RequestValue=2 Health)
        const int queryHeaderSize = 8;
        const int protocolDataSize = 40;
        const int logSize = 512;
        int totalSize = queryHeaderSize + protocolDataSize + logSize;
        byte[] buffer = new byte[totalSize];

        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), 49); // StorageAdapterProtocolSpecificProperty
        BitConverter.TryWriteBytes(buffer.AsSpan(4, 4), 0);  // PropertyStandardQuery
        BitConverter.TryWriteBytes(buffer.AsSpan(8, 4), 3);  // ProtocolTypeNvme
        BitConverter.TryWriteBytes(buffer.AsSpan(12, 4), 2); // NVMeDataTypeLogPage
        BitConverter.TryWriteBytes(buffer.AsSpan(16, 4), 2); // NVME_LOG_PAGE_HEALTH_INFO
        BitConverter.TryWriteBytes(buffer.AsSpan(20, 4), 0); // SubValue
        BitConverter.TryWriteBytes(buffer.AsSpan(24, 4), protocolDataSize); // ProtocolDataOffset
        BitConverter.TryWriteBytes(buffer.AsSpan(28, 4), logSize);          // ProtocolDataLength

        if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, totalSize, buffer, totalSize,
                out uint returned, IntPtr.Zero) || returned < queryHeaderSize + protocolDataSize + 144)
            return false;

        int payloadOffset = queryHeaderSize + protocolDataSize;
        var log = buffer.AsSpan(payloadOffset, logSize);

        byte criticalWarning = log[0];
        ushort tempK = BitConverter.ToUInt16(log.Slice(1, 2));
        double? tempC = tempK is >= 273 and <= 423 ? tempK - 273.15 : null;
        byte percentageUsed = log[5];
        int? remainingLife = percentageUsed <= 100 ? Math.Clamp(100 - percentageUsed, 0, 100) : 0;

        // Data Units Read (bytes 32..47) and Written (bytes 48..63), 128-bit LE, unit = 1000 * 512 bytes
        ulong readLo = BitConverter.ToUInt64(log.Slice(32, 8));
        double? readTb = readLo > 0 ? readLo * 512_000.0 / 1_000_000_000_000.0 : null;
        ulong writtenLo = BitConverter.ToUInt64(log.Slice(48, 8));
        double? writtenTb = writtenLo > 0 ? writtenLo * 512_000.0 / 1_000_000_000_000.0 : null;

        // Power Cycles (bytes 112..127, 128-bit LE) and Power On Hours (bytes 128..143, 128-bit LE)
        ulong powerCycles = BitConverter.ToUInt64(log.Slice(112, 8));
        ulong powerOnHours = BitConverter.ToUInt64(log.Slice(128, 8));

        string health = criticalWarning != 0
            ? "Warning"
            : remainingLife is <= 10 ? "Warning" : "OK";

        result = new DiskSmartInfo(remainingLife, powerOnHours, powerCycles > 0 ? powerCycles : null, readTb, writtenTb, tempC, health);
        return true;
    }

    /// <summary>
    /// Resolves a descriptive bus/protocol string (e.g. "SCSI · NVMe 1.4", "SCSI · SD", "USB · SD")
    /// by querying <c>StorageDeviceProperty</c> and NVMe <c>IdentifyController</c> spec version.
    /// </summary>
    public static string DescribeInterface(int physicalDriveIndex, string wmiInterface, string model)
    {
        if (AppEnvironment.IsSafeMode || physicalDriveIndex < 0) return wmiInterface;
        string devicePath = $@"\\.\PhysicalDrive{physicalDriveIndex}";
        string busTag = string.Empty;
        try
        {
            using var handle = CreateFileW(devicePath, 0, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (!handle.IsInvalid)
            {
                byte[] query = new byte[12]; // PropertyId=0 (StorageDeviceProperty), QueryType=0
                byte[] desc = new byte[1024];
                if (DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length, desc, desc.Length,
                        out uint ret, IntPtr.Zero) && ret >= 32)
                {
                    int busType = desc[28];
                    busTag = busType switch
                    {
                        1 => "SCSI",
                        3 => "ATA",
                        7 => "USB",
                        8 => "RAID",
                        10 => "SAS",
                        11 => "SATA",
                        12 => "SD",
                        13 => "MMC",
                        17 => TryReadNvmeVersion(devicePath) ?? "NVMe",
                        _ => string.Empty,
                    };
                }
            }
        }
        catch { }

        if (busTag.Equals("USB", StringComparison.OrdinalIgnoreCase) &&
            (model.Contains("Card Reader", StringComparison.OrdinalIgnoreCase) ||
             model.Contains("SDXC", StringComparison.OrdinalIgnoreCase) ||
             model.Contains("SDHC", StringComparison.OrdinalIgnoreCase)))
        {
            return "USB · SD";
        }
        if (string.IsNullOrWhiteSpace(busTag)) return wmiInterface;
        if (string.IsNullOrWhiteSpace(wmiInterface) ||
            wmiInterface.Equals(busTag, StringComparison.OrdinalIgnoreCase) ||
            busTag.StartsWith(wmiInterface, StringComparison.OrdinalIgnoreCase))
            return busTag;
        return $"{wmiInterface} · {busTag}";
    }

    private static string? TryReadNvmeVersion(string devicePath)
    {
        try
        {
            using var handle = CreateFileW(devicePath, GenericRead, FileShareRead | FileShareWrite,
                IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            const int queryHeaderSize = 8;
            const int protocolDataSize = 40;
            const int identifySize = 4096;
            int totalSize = queryHeaderSize + protocolDataSize + identifySize;
            byte[] buffer = new byte[totalSize];
            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), 49); // StorageAdapterProtocolSpecificProperty
            BitConverter.TryWriteBytes(buffer.AsSpan(4, 4), 0);  // PropertyStandardQuery
            BitConverter.TryWriteBytes(buffer.AsSpan(8, 4), 3);  // ProtocolTypeNvme
            BitConverter.TryWriteBytes(buffer.AsSpan(12, 4), 1); // NVMeDataTypeIdentify
            BitConverter.TryWriteBytes(buffer.AsSpan(16, 4), 1); // NVME_IDENTIFY_CNS_CONTROLLER
            BitConverter.TryWriteBytes(buffer.AsSpan(24, 4), protocolDataSize);
            BitConverter.TryWriteBytes(buffer.AsSpan(28, 4), identifySize);

            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, totalSize, buffer, totalSize,
                    out uint ret, IntPtr.Zero) || ret < queryHeaderSize + protocolDataSize + 84)
                return null;

            uint ver = BitConverter.ToUInt32(buffer, queryHeaderSize + protocolDataSize + 80);
            if (ver == 0) return null;
            uint maj = (ver >> 16) & 0xFFFF;
            uint min = (ver >> 8) & 0xFF;
            uint ter = ver & 0xFF;
            if (maj is 0 or > 9) return null;
            return ter > 0 ? $"NVMe {maj}.{min}.{ter}" : $"NVMe {maj}.{min}";
        }
        catch { return null; }
    }

    private static bool TryReadAtaSmart(string devicePath, out DiskSmartInfo? result)
    {
        result = null;
        using var handle = CreateFileW(devicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return false;

        // SENDCMDINPARAMS (32 bytes)
        byte[] inBuf = new byte[33];
        BitConverter.TryWriteBytes(inBuf.AsSpan(0, 4), 512u); // cBufferSize
        inBuf[4] = 0xD0; // bFeaturesReg = READ_ATTRIBUTES
        inBuf[5] = 1;    // bSectorCountReg
        inBuf[6] = 1;    // bSectorNumberReg
        inBuf[7] = 0x4F; // bCylLowReg = SMART_CYL_LOW
        inBuf[8] = 0xC2; // bCylHighReg = SMART_CYL_HI
        inBuf[9] = 0xA0; // bDriveHeadReg
        inBuf[10] = 0xB0; // bCommandReg = SMART_CMD

        byte[] outBuf = new byte[16 + 512];
        if (!DeviceIoControl(handle, SmartRcvDriveData, inBuf, inBuf.Length, outBuf, outBuf.Length,
                out uint returned, IntPtr.Zero) || returned < 16 + 362)
            return false;

        // Attribute table starts at offset 16 + 2 (skipping 2-byte version header), 30 entries x 12 bytes
        var table = outBuf.AsSpan(18, 360);
        int? remainingLife = null;
        ulong? powerOnHours = null;
        ulong? powerCycles = null;
        double? readTb = null;
        double? writtenTb = null;
        double? tempC = null;

        for (int i = 0; i < 30; i++)
        {
            var entry = table.Slice(i * 12, 12);
            byte id = entry[0];
            if (id == 0) continue;
            byte currentVal = entry[3];
            ulong raw = entry[5] | ((ulong)entry[6] << 8) | ((ulong)entry[7] << 16) |
                        ((ulong)entry[8] << 24) | ((ulong)entry[9] << 32) | ((ulong)entry[10] << 40);
            switch (id)
            {
                case 0x09: // Power-On Hours
                    powerOnHours = raw & 0xFFFF_FFFF;
                    break;
                case 0x0C: // Power Cycle Count
                    powerCycles = raw & 0xFFFF_FFFF;
                    break;
                case 0xC2: // Temperature
                case 0xBE:
                    int t = (int)(raw & 0xFF);
                    if (t is >= 10 and <= 100) tempC = t;
                    break;
                case 0xE7: // SSD Life Left
                case 0xE9: // Media Wearout Indicator
                case 0xB1: // Wear Leveling Count
                    if (currentVal is >= 1 and <= 100 && remainingLife is null)
                        remainingLife = currentVal;
                    break;
                case 0xCA: // Percent Lifetime Used
                    if (currentVal is <= 100 && remainingLife is null)
                        remainingLife = Math.Clamp(100 - (int)(raw & 0xFF), 0, 100);
                    break;
                case 0xF1: // Total LBAs Written
                    if (raw > 1_000_000) writtenTb = raw * 512.0 / 1_000_000_000_000.0;
                    break;
                case 0xF2: // Total LBAs Read
                    if (raw > 1_000_000) readTb = raw * 512.0 / 1_000_000_000_000.0;
                    break;
            }
        }

        if (remainingLife is null && powerOnHours is null && tempC is null) return false;
        string health = remainingLife is <= 10 ? "Warning" : "OK";
        result = new DiskSmartInfo(remainingLife, powerOnHours, powerCycles, readTb, writtenTb, tempC, health);
        return true;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, int nInBufferSize,
        byte[] lpOutBuffer, int nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);
}
