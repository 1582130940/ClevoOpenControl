// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Binary record codec for trend history (format version 1 legacy and version 2/3 streams).</summary>
internal static class TrendCodec
{
    internal const int FileMagic = 0x54524E44; // "TRND"
    internal const int FileVersionLegacy = 1;
    internal const int FileVersionStreamV2 = 2;
    internal const int FileVersionStream = 3;
    internal const int HistoryHeaderSize = 24;
    private const int PointRecordSize = 161;
    internal const int MaxRangeMinutes = 180;

    internal static bool TryLoadLegacyV1(byte[] data, List<TrendPoint> points) =>
        TrendCodecNative.TryLoadLegacyV1(data, points);

    internal static void DecodeStream(byte[] data, List<TrendPoint> points, out int records, out bool torn, out int retentionMinutes) =>
        TrendCodecNative.DecodeStream(data, points, out records, out torn, out retentionMinutes);

    internal static byte[] BuildSnapshot(List<TrendPoint> points, int retentionMinutes) =>
        TrendCodecNative.BuildSnapshot(points, retentionMinutes, DateTime.Now.ToBinary());

    internal static void WritePointRecord(List<byte> destination, in TrendPoint point)
    {
        Span<byte> record = stackalloc byte[PointRecordSize];
        if (!TrendCodecNative.TryEncodeRecord(in point, record))
            throw new InvalidOperationException("coc_native trend record encoding failed.");
        for (int i = 0; i < record.Length; i++) destination.Add(record[i]);
    }
}
