// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Binary record codec for trend history (format version 1 legacy and version 2 stream).</summary>
internal static class TrendCodec
{
    internal const int FileMagic = 0x54524E44; // "TRND"
    internal const int FileVersionLegacy = 1;
    internal const int FileVersionStream = 2;
    internal const int HistoryHeaderSize = 24;
    private const byte RecordPointTag = 1;
    private const int PointPayloadSize = 72;
    private const int RecordOverhead = 1 + 4 + 4;
    private const int PointRecordSize = RecordOverhead + PointPayloadSize;
    private const int MaxLegacyPoints = 24000;
    internal const int MaxRangeMinutes = 180;

    internal static bool TryLoadLegacyV1(byte[] data, List<TrendPoint> points)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != FileMagic || reader.ReadInt32() != FileVersionLegacy) return false;
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxLegacyPoints) return false;
            points.Clear();
            for (int i = 0; i < count; i++)
            {
                DateTime timestamp = DateTime.FromBinary(reader.ReadInt64());
                double? cpuTemp = ReadNullable(reader.ReadDouble());
                double? gpuTemp = ReadNullable(reader.ReadDouble());
                double? cpuPower = ReadNullable(reader.ReadDouble());
                double? gpuPower = ReadNullable(reader.ReadDouble());
                int cpuFan = reader.ReadInt32();
                int gpuFan = reader.ReadInt32();
                double? batteryPercent = ReadNullable(reader.ReadDouble());
                double? batteryCharge = ReadNullable(reader.ReadDouble());
                double? batteryDischarge = ReadNullable(reader.ReadDouble());
                points.Add(new TrendPoint
                {
                    Timestamp = timestamp,
                    CpuTemperatureC = cpuTemp,
                    GpuTemperatureC = gpuTemp,
                    CpuPowerW = cpuPower,
                    GpuPowerW = gpuPower,
                    CpuFanRpm = cpuFan < 0 ? null : cpuFan,
                    GpuFanRpm = gpuFan < 0 ? null : gpuFan,
                    BatteryPercent = batteryPercent,
                    BatteryChargeW = batteryCharge,
                    BatteryDischargeW = batteryDischarge,
                });
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static void DecodeStream(byte[] data, List<TrendPoint> points, out int records, out bool torn, out int retentionMinutes)
    {
        records = 0;
        torn = false;
        retentionMinutes = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8, 4));
        int offset = HistoryHeaderSize;
        while (offset < data.Length)
        {
            if (data.Length - offset < RecordOverhead)
            {
                torn = true;
                break;
            }
            byte tag = data[offset];
            int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 1, 4));
            if (tag != RecordPointTag || length != PointPayloadSize || data.Length - offset < RecordOverhead + length)
            {
                torn = true;
                break;
            }
            int payloadEnd = offset + 5 + length;
            uint expected = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(payloadEnd, 4));
            uint actual = Crc32(data.AsSpan(offset, 5 + length));
            if (expected != actual)
            {
                torn = true;
                break;
            }
            if (TryReadPoint(data.AsSpan(offset + 5, length), out var point)) points.Add(point);
            records++;
            offset = payloadEnd + 4;
        }
    }

    // -----------------------------------------------------------------
    // Serialization
    // -----------------------------------------------------------------
    internal static byte[] BuildSnapshot(List<TrendPoint> points, int retentionMinutes)
    {
        var buffer = new List<byte>(HistoryHeaderSize + points.Count * PointRecordSize);
        byte[] header = new byte[HistoryHeaderSize];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), FileMagic);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), FileVersionStream);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), Math.Clamp(retentionMinutes, 1, MaxRangeMinutes));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12, 4), points.Count);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16, 8), DateTime.Now.ToBinary());
        buffer.AddRange(header);
        foreach (var point in points) WritePointRecord(buffer, point);
        return buffer.ToArray();
    }

    internal static void WritePointRecord(List<byte> destination, in TrendPoint point)
    {
        Span<byte> record = stackalloc byte[PointRecordSize];
        record[0] = RecordPointTag;
        BinaryPrimitives.WriteInt32LittleEndian(record.Slice(1, 4), PointPayloadSize);
        Span<byte> payload = record.Slice(5, PointPayloadSize);
        BinaryPrimitives.WriteInt64LittleEndian(payload.Slice(0, 8), point.Timestamp.ToBinary());
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(8, 8), point.CpuTemperatureC ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(16, 8), point.GpuTemperatureC ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(24, 8), point.CpuPowerW ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(32, 8), point.GpuPowerW ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(40, 8), point.BatteryPercent ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(48, 8), point.BatteryChargeW ?? double.NaN);
        BinaryPrimitives.WriteDoubleLittleEndian(payload.Slice(56, 8), point.BatteryDischargeW ?? double.NaN);
        BinaryPrimitives.WriteInt32LittleEndian(payload.Slice(64, 4), point.CpuFanRpm ?? -1);
        BinaryPrimitives.WriteInt32LittleEndian(payload.Slice(68, 4), point.GpuFanRpm ?? -1);
        uint crc = Crc32(record.Slice(0, 5 + PointPayloadSize));
        BinaryPrimitives.WriteUInt32LittleEndian(record.Slice(5 + PointPayloadSize, 4), crc);
        for (int i = 0; i < record.Length; i++) destination.Add(record[i]);
    }

    private static bool TryReadPoint(ReadOnlySpan<byte> payload, out TrendPoint point)
    {
        point = null!;
        if (payload.Length != PointPayloadSize) return false;
        DateTime timestamp = DateTime.FromBinary(BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(0, 8)));
        int cpuFan = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(64, 4));
        int gpuFan = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(68, 4));
        point = new TrendPoint
        {
            Timestamp = timestamp,
            CpuTemperatureC = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(8, 8))),
            GpuTemperatureC = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(16, 8))),
            CpuPowerW = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(24, 8))),
            GpuPowerW = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(32, 8))),
            BatteryPercent = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(40, 8))),
            BatteryChargeW = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(48, 8))),
            BatteryDischargeW = ReadNullable(BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(56, 8))),
            CpuFanRpm = cpuFan < 0 ? null : cpuFan,
            GpuFanRpm = gpuFan < 0 ? null : gpuFan,
        };
        return true;
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static double? ReadNullable(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? null : value;
}
