// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the trend history record codec in the Rust core
/// (native/crates/coc-core). File I/O and history retention stay managed.
/// </summary>
internal static class TrendCodecNative
{
    private const int PointRecordSizeV2 = 81;
    private const int PointRecordSize = 161;
    private const int PointLegacySize = 72;
    private const int MaxLegacyPoints = 24000;
    private const string Library = NativeRuntime.Library;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTrendPoint
    {
        public long TimestampBinary;
        public double CpuTemperature;
        public double GpuTemperature;
        public double CpuPower;
        public double GpuPower;
        public double BatteryPercent;
        public double BatteryCharge;
        public double BatteryDischarge;
        public int CpuFan;
        public int GpuFan;
        public double CpuIaPower;
        public double CpuGtPower;
        public double CpuDramPower;
        public double GpuAuxPower;
        public double PchTemperature;
        public double GpuHotspotTemperature;
        public double GpuMemoryTemperature;
        public double MemoryTemperature;
        public double DiskTemperature;
        public int GpuFan2;
        public int SystemFan;
    }

    static TrendCodecNative()
    {
        NativeRuntime.EnsureCompatible();
    }

    [DllImport(Library, EntryPoint = "coc_trend_encode_record", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int EncodeRecordNative(NativeTrendPoint* point, byte* destination, int capacity);

    [DllImport(Library, EntryPoint = "coc_trend_build_snapshot", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int BuildSnapshotNative(NativeTrendPoint* points, int count, int retentionMinutes,
        long nowBinary, byte* destination, int capacity);

    [DllImport(Library, EntryPoint = "coc_trend_decode_stream", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeStreamNative(byte* data, int length, NativeTrendPoint* points, int capacity,
        out int records, out int torn, out int retentionMinutes);

    [DllImport(Library, EntryPoint = "coc_trend_decode_legacy_v1", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeLegacyV1Native(byte* data, int length, NativeTrendPoint* points, int capacity);

    private static NativeTrendPoint ToNative(in TrendPoint point) => new()
    {
        TimestampBinary = point.Timestamp.ToBinary(),
        CpuTemperature = point.CpuTemperatureC ?? double.NaN,
        GpuTemperature = point.GpuTemperatureC ?? double.NaN,
        CpuPower = point.CpuPowerW ?? double.NaN,
        GpuPower = point.GpuPowerW ?? double.NaN,
        BatteryPercent = point.BatteryPercent ?? double.NaN,
        BatteryCharge = point.BatteryChargeW ?? double.NaN,
        BatteryDischarge = point.BatteryDischargeW ?? double.NaN,
        CpuFan = point.CpuFanRpm ?? -1,
        GpuFan = point.GpuFanRpm ?? -1,
        CpuIaPower = point.CpuIaPowerW ?? double.NaN,
        CpuGtPower = point.CpuGtPowerW ?? double.NaN,
        CpuDramPower = point.CpuDramPowerW ?? double.NaN,
        GpuAuxPower = point.GpuAuxPowerW ?? double.NaN,
        PchTemperature = point.PchTemperatureC ?? double.NaN,
        GpuHotspotTemperature = point.GpuHotspotTemperatureC ?? double.NaN,
        GpuMemoryTemperature = point.GpuMemoryTemperatureC ?? double.NaN,
        MemoryTemperature = point.MemoryTemperatureC ?? double.NaN,
        DiskTemperature = point.DiskTemperatureC ?? double.NaN,
        GpuFan2 = point.GpuFan2Rpm ?? -1,
        SystemFan = point.SystemFanRpm ?? -1,
    };

    private static TrendPoint FromNative(in NativeTrendPoint point) => new()
    {
        Timestamp = DateTime.FromBinary(point.TimestampBinary),
        CpuTemperatureC = ReadNullable(point.CpuTemperature),
        GpuTemperatureC = ReadNullable(point.GpuTemperature),
        CpuPowerW = ReadNullable(point.CpuPower),
        GpuPowerW = ReadNullable(point.GpuPower),
        BatteryPercent = ReadNullable(point.BatteryPercent),
        BatteryChargeW = ReadNullable(point.BatteryCharge),
        BatteryDischargeW = ReadNullable(point.BatteryDischarge),
        CpuFanRpm = point.CpuFan < 0 ? null : point.CpuFan,
        GpuFanRpm = point.GpuFan < 0 ? null : point.GpuFan,
        CpuIaPowerW = ReadNullable(point.CpuIaPower),
        CpuGtPowerW = ReadNullable(point.CpuGtPower),
        CpuDramPowerW = ReadNullable(point.CpuDramPower),
        GpuAuxPowerW = ReadNullable(point.GpuAuxPower),
        PchTemperatureC = ReadNullable(point.PchTemperature),
        GpuHotspotTemperatureC = ReadNullable(point.GpuHotspotTemperature),
        GpuMemoryTemperatureC = ReadNullable(point.GpuMemoryTemperature),
        MemoryTemperatureC = ReadNullable(point.MemoryTemperature),
        DiskTemperatureC = ReadNullable(point.DiskTemperature),
        GpuFan2Rpm = point.GpuFan2 < 0 ? null : point.GpuFan2,
        SystemFanRpm = point.SystemFan < 0 ? null : point.SystemFan,
    };

    private static double? ReadNullable(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? null : value;

    internal static unsafe bool TryEncodeRecord(in TrendPoint point, Span<byte> destination)
    {
        if (destination.Length < PointRecordSize) return false;
        var native = ToNative(in point);
        fixed (byte* dst = destination)
            return EncodeRecordNative(&native, dst, destination.Length) == PointRecordSize;
    }

    internal static byte[] BuildSnapshot(List<TrendPoint> points, int retentionMinutes, long nowBinary)
    {
        int count = points.Count;
        var native = count > 0 ? new NativeTrendPoint[count] : Array.Empty<NativeTrendPoint>();
        for (int i = 0; i < count; i++) native[i] = ToNative(points[i]);
        byte[] buffer = new byte[TrendCodec.HistoryHeaderSize + count * PointRecordSize];
        unsafe
        {
            fixed (NativeTrendPoint* src = native)
            fixed (byte* dst = buffer)
            {
                int written = BuildSnapshotNative(src, count, retentionMinutes, nowBinary, dst, buffer.Length);
                if (written != buffer.Length)
                    throw new InvalidOperationException("coc_native trend snapshot encoding failed.");
            }
        }
        return buffer;
    }

    internal static void DecodeStream(byte[] data, List<TrendPoint> points, out int records, out bool torn,
        out int retentionMinutes)
    {
        records = 0;
        torn = false;
        retentionMinutes = 0;
        if (data.Length < 12) return;
        int capacity = data.Length > TrendCodec.HistoryHeaderSize
            ? (data.Length - TrendCodec.HistoryHeaderSize) / PointRecordSizeV2
            : 0;
        var native = capacity > 0 ? new NativeTrendPoint[capacity] : Array.Empty<NativeTrendPoint>();
        int count;
        int nativeRecords;
        int nativeTorn;
        int nativeRetention;
        unsafe
        {
            fixed (byte* src = data)
            fixed (NativeTrendPoint* dst = native)
            {
                count = DecodeStreamNative(src, data.Length, dst, capacity,
                    out nativeRecords, out nativeTorn, out nativeRetention);
            }
        }
        records = nativeRecords;
        torn = nativeTorn != 0;
        retentionMinutes = nativeRetention;
        if (count < 0) return;
        if (points.Capacity < points.Count + count) points.Capacity = points.Count + count;
        for (int i = 0; i < count; i++) points.Add(FromNative(in native[i]));
    }

    internal static bool TryLoadLegacyV1(byte[] data, List<TrendPoint> points)
    {
        if (data.Length < 12) return false;
        int magic = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4));
        int version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8, 4));
        if (magic != TrendCodec.FileMagic || version != TrendCodec.FileVersionLegacy) return false;
        if (count < 0 || count > MaxLegacyPoints) return false;
        if ((long)data.Length < 12L + (long)count * PointLegacySize) return false;
        points.Clear();
        if (count == 0) return true;
        var native = new NativeTrendPoint[count];
        int decoded;
        unsafe
        {
            fixed (byte* src = data)
            fixed (NativeTrendPoint* dst = native)
            {
                decoded = DecodeLegacyV1Native(src, data.Length, dst, count);
            }
        }
        if (decoded < 0) return false;
        if (points.Capacity < points.Count + decoded) points.Capacity = points.Count + decoded;
        for (int i = 0; i < decoded; i++) points.Add(FromNative(in native[i]));
        return true;
    }
}
