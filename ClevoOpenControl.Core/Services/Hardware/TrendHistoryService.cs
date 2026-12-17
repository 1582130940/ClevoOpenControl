// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Keeps a rolling local history of safe read-only telemetry so pages can draw trends.
/// History is capped by the selected range (up to three hours), persisted to LocalAppData so
/// restarts and in-place updates keep the curve, and never uploaded.
/// The on-disk file is an append-only record stream (small writes are batched in memory and
/// flushed in the background); the whole file is only rewritten for periodic compaction or
/// when the in-memory state no longer matches the stream (migration, gap reset, range shrink).
/// </summary>
public sealed class TrendHistoryService
{
    public const int MaxRangeMinutes = 180;
    // 3 hours at the fastest 1 s sampling interval.
    private const int MaxPoints = 12000;
    private const int FileMagic = 0x54524E44; // "TRND"
    private const int FileVersionLegacy = 1;
    private const int FileVersionStream = 2;
    private const int HistoryHeaderSize = 24;
    private const byte RecordPointTag = 1;
    private const int PointPayloadSize = 72;
    private const int RecordOverhead = 1 + 4 + 4;
    private const int PointRecordSize = RecordOverhead + PointPayloadSize;
    private const int FlushBatchSamples = 15;
    private const int MaxFileBytes = 64 * 1024 * 1024;
    // Gaps longer than this mean sampling was paused (minimized/hidden window, sleep or restart).
    private const int GapSeconds = 35;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly List<TrendPoint> _points = [];
    private readonly List<byte> _pending = [];
    private readonly string _historyPath;
    private TelemetryService? _telemetry;
    private bool _safeModeSeeded;
    private int _retentionMinutes = MaxRangeMinutes;
    private int _pendingRecords;
    private int _fileRecords;
    private int _dirtyCount;
    private DateTime _lastFlushAt = DateTime.MinValue;
    private bool _needCompact;
    private bool _unsaved;
    private bool _writerActive;
    private bool _writeRequested;

    public event EventHandler? Updated;

    public TrendHistoryService(string? historyPath = null)
    {
        _historyPath = string.IsNullOrWhiteSpace(historyPath)
            ? Path.Combine(AppEnvironment.AppDataDir, "trend-history.bin")
            : historyPath;
    }

    public void Attach(TelemetryService telemetry)
    {
        if (ReferenceEquals(_telemetry, telemetry)) return;
        if (_telemetry is not null) _telemetry.Updated -= OnTelemetryUpdated;
        _telemetry = telemetry;
        telemetry.Updated += OnTelemetryUpdated;
        if (AppEnvironment.IsSafeMode) SeedSafeModeDemo();
    }

    /// <summary>Detaches from telemetry; pending history is flushed by <see cref="Save"/>.</summary>
    public void Detach()
    {
        if (_telemetry is not null)
        {
            _telemetry.Updated -= OnTelemetryUpdated;
            _telemetry = null;
        }
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot) => AddSample(snapshot);

    private static TrendPoint CloneWithTimestamp(TrendPoint point, DateTime timestamp) => new()
    {
        Timestamp = timestamp,
        CpuTemperatureC = point.CpuTemperatureC,
        GpuTemperatureC = point.GpuTemperatureC,
        CpuPowerW = point.CpuPowerW,
        GpuPowerW = point.GpuPowerW,
        CpuFanRpm = point.CpuFanRpm,
        GpuFanRpm = point.GpuFanRpm,
        BatteryPercent = point.BatteryPercent,
        BatteryChargeW = point.BatteryChargeW,
        BatteryDischargeW = point.BatteryDischargeW,
    };

    private void AddSample(TelemetrySnapshot s)
    {
        var point = new TrendPoint
        {
            Timestamp = s.Timestamp,
            CpuTemperatureC = s.CpuTemperatureC,
            GpuTemperatureC = s.GpuTemperatureC,
            CpuPowerW = s.CpuPowerW,
            GpuPowerW = s.GpuPowerW,
            CpuFanRpm = s.CpuFanRpm,
            GpuFanRpm = s.GpuFanRpm,
            BatteryPercent = s.BatteryPercent,
            BatteryChargeW = s.BatteryChargeW,
            BatteryDischargeW = s.BatteryDischargeW,
        };
        lock (_gate)
        {
            bool gapReset = false;
            if (_points.Count > 0)
            {
                DateTime last = _points[^1].Timestamp;
                if (point.Timestamp <= last)
                {
                    point = CloneWithTimestamp(point, last.AddMilliseconds(1));
                }
                else if ((point.Timestamp - last).TotalSeconds > GapSeconds)
                {
                    // Sampling was paused (minimized/hidden window, sleep or restart) and resumed
                    // after a hole: discard the stale earlier segment instead of leaving
                    // disconnected chunks on the trend chart.
                    _points.Clear();
                    _pending.Clear();
                    _pendingRecords = 0;
                    _needCompact = true;
                    gapReset = true;
                }
            }
            _points.Add(point);
            PruneLocked(point.Timestamp, _retentionMinutes);
            if (!_needCompact)
            {
                WritePointRecord(_pending, point);
                _pendingRecords++;
            }
            RequestFlushLocked(immediate: gapReset);
        }
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private int PruneLocked(DateTime now, int minutes)
    {
        var cutoff = now.AddMinutes(-Math.Clamp(minutes, 1, MaxRangeMinutes));
        int remove = 0;
        while (remove < _points.Count &&
               (_points[remove].Timestamp < cutoff || _points.Count - remove > MaxPoints))
            remove++;
        if (remove > 0) _points.RemoveRange(0, remove);
        return remove;
    }

    // -----------------------------------------------------------------
    // Background flushing and compaction
    // -----------------------------------------------------------------
    private void RequestFlushLocked(bool immediate = false)
    {
        _unsaved = true;
        _dirtyCount++;
        if (!immediate && _dirtyCount < FlushBatchSamples && DateTime.UtcNow - _lastFlushAt < FlushInterval)
            return;
        StartWriterLocked();
    }

    private void StartWriterLocked()
    {
        if (AppEnvironment.IsSafeMode) return;
        if (_writerActive)
        {
            _writeRequested = true;
            return;
        }
        _writerActive = true;
        _writeRequested = false;
        _ = Task.Run(BackgroundWrite);
    }

    private void BackgroundWrite()
    {
        try
        {
            while (true)
            {
                Persist(forceCompact: false);
                lock (_gate)
                {
                    if (!_writeRequested)
                    {
                        _writerActive = false;
                        return;
                    }
                    _writeRequested = false;
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _writerActive = false;
                _writeRequested = false;
            }
            AppEnvironment.Log("Trend history background write failed", ex);
        }
    }

    private int CompactionLimitLocked()
    {
        // Allow at most about two retention windows of appended records before rewriting the
        // file from the in-memory snapshot (roughly one compaction per retention period).
        return Math.Max(512, _points.Count * 2);
    }

    /// <summary>
    /// Writes all unsaved history synchronously. Called on exit; background flushes may already
    /// have written most data, in which case this returns immediately.
    /// </summary>
    public void Save() => Persist(forceCompact: false);

    private void Persist(bool forceCompact)
    {
        if (AppEnvironment.IsSafeMode) return;
        _flushGate.Wait();
        try
        {
            bool compact;
            byte[]? appendData = null;
            List<TrendPoint>? snapshot = null;
            int pendingRecords = 0;
            int retentionMinutes;
            lock (_gate)
            {
                if (!_unsaved && !forceCompact) return;
                compact = forceCompact || _needCompact || _points.Count == 0 ||
                          _fileRecords + _pendingRecords > CompactionLimitLocked();
                retentionMinutes = _retentionMinutes;
                if (compact)
                {
                    snapshot = new List<TrendPoint>(_points);
                    _pending.Clear();
                    _pendingRecords = 0;
                }
                else
                {
                    appendData = _pending.ToArray();
                    pendingRecords = _pendingRecords;
                    _pending.Clear();
                    _pendingRecords = 0;
                }
                _needCompact = false;
                _unsaved = false;
                _dirtyCount = 0;
                _lastFlushAt = DateTime.UtcNow;
            }

            if (compact)
            {
                WriteSnapshotFile(snapshot!, retentionMinutes);
                return;
            }

            try
            {
                AppendToFile(appendData!);
                lock (_gate) { _fileRecords += pendingRecords; }
            }
            catch (Exception ex)
            {
                // Append failed (missing/truncated file or I/O error): rewrite the whole file once
                // from memory so the on-disk state is consistent again.
                AppEnvironment.Log("Trend history append failed; compacting", ex);
                List<TrendPoint> fallback;
                lock (_gate)
                {
                    _needCompact = true;
                    _unsaved = true;
                    fallback = new List<TrendPoint>(_points);
                }
                WriteSnapshotFile(fallback, retentionMinutes);
            }
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private void WriteSnapshotFile(List<TrendPoint> points, int retentionMinutes)
    {
        try
        {
            if (points.Count == 0)
            {
                DeleteHistoryFile();
                lock (_gate) { _fileRecords = 0; }
                return;
            }
            byte[] data = BuildSnapshot(points, retentionMinutes);
            string? dir = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _historyPath + ".tmp";
            File.WriteAllBytes(tmp, data);
            // File.Move with overwrite replaces the target without leaving a gap where no
            // history file exists if the process crashes mid-update.
            File.Move(tmp, _historyPath, true);
            lock (_gate) { _fileRecords = points.Count; }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _needCompact = true;
                _unsaved = true;
            }
            AppEnvironment.Log("Trend history save failed", ex);
        }
    }

    private void AppendToFile(byte[] data)
    {
        if (data.Length == 0) return;
        if (!File.Exists(_historyPath))
            throw new FileNotFoundException("Trend history file is missing", _historyPath);
        if (new FileInfo(_historyPath).Length < HistoryHeaderSize)
            throw new IOException("Trend history file header is missing");
        using var stream = new FileStream(_historyPath, FileMode.Open, FileAccess.Write, FileShare.Read, 4096, FileOptions.None);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(data, 0, data.Length);
    }

    private void DeleteHistoryFile()
    {
        try
        {
            if (File.Exists(_historyPath)) File.Delete(_historyPath);
            string tmp = _historyPath + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        catch { }
    }

    // -----------------------------------------------------------------
    // Loading
    // -----------------------------------------------------------------
    /// <summary>Restores the persisted rolling history after a restart or in-place update.</summary>
    public void Load()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            if (!File.Exists(_historyPath)) return;
            byte[] data = File.ReadAllBytes(_historyPath);
            if (data.Length < HistoryHeaderSize || data.Length > MaxFileBytes)
            {
                DeleteHistoryFile();
                return;
            }
            if (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4)) != FileMagic)
            {
                DeleteHistoryFile();
                return;
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
            var loaded = new List<TrendPoint>();
            int fileRecords = 0;
            bool needRewrite = false;
            int retentionMinutes = MaxRangeMinutes;
            if (version == FileVersionLegacy)
            {
                if (!TryLoadLegacyV1(data, loaded))
                {
                    DeleteHistoryFile();
                    return;
                }
                fileRecords = loaded.Count;
                needRewrite = true; // migrate the old whole-snapshot file to the stream format
            }
            else if (version == FileVersionStream)
            {
                DecodeStream(data, loaded, out fileRecords, out bool torn, out retentionMinutes);
                if (torn) needRewrite = true;
                if (fileRecords == 0 && loaded.Count == 0)
                {
                    DeleteHistoryFile();
                    return;
                }
            }
            else
            {
                DeleteHistoryFile();
                return;
            }

            loaded.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            // Keep only the newest continuous segment: old sessions separated by a sampling gap
            // must not reappear as disconnected chunks after a restart.
            int keepFrom = 0;
            for (int i = loaded.Count - 1; i > 0; i--)
            {
                if ((loaded[i].Timestamp - loaded[i - 1].Timestamp).TotalSeconds > GapSeconds)
                {
                    keepFrom = i;
                    break;
                }
            }
            if (keepFrom > 0)
            {
                loaded.RemoveRange(0, keepFrom);
                needRewrite = true;
            }
            var cutoff = DateTime.Now.AddMinutes(-MaxRangeMinutes - 2);
            int drop = 0;
            while (drop < loaded.Count && loaded[drop].Timestamp < cutoff) drop++;
            if (drop > 0)
            {
                loaded.RemoveRange(0, drop);
                needRewrite = true;
            }
            if (loaded.Count > MaxPoints)
            {
                loaded.RemoveRange(0, loaded.Count - MaxPoints);
                needRewrite = true;
            }
            if (loaded.Count == 0)
            {
                DeleteHistoryFile();
                return;
            }
            lock (_gate)
            {
                _points.Clear();
                _points.AddRange(loaded);
                _fileRecords = fileRecords;
                _needCompact = needRewrite;
                _unsaved = needRewrite;
                _retentionMinutes = Math.Clamp(retentionMinutes, 1, MaxRangeMinutes);
                if (_unsaved) StartWriterLocked();
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Trend history load failed", ex);
        }
    }

    private static bool TryLoadLegacyV1(byte[] data, List<TrendPoint> points)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(stream);
            if (reader.ReadInt32() != FileMagic || reader.ReadInt32() != FileVersionLegacy) return false;
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxPoints * 2) return false;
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

    private static void DecodeStream(byte[] data, List<TrendPoint> points, out int records, out bool torn, out int retentionMinutes)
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
    private static byte[] BuildSnapshot(List<TrendPoint> points, int retentionMinutes)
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

    private static void WritePointRecord(List<byte> destination, in TrendPoint point)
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

    // -----------------------------------------------------------------
    // Queries
    // -----------------------------------------------------------------
    /// <summary>
    /// Returns samples inside the requested trailing time window, oldest first, and permanently
    /// drops expired samples so storage follows the range selected by the range button.
    /// </summary>
    public IReadOnlyList<TrendPoint> GetPoints(int minutes)
    {
        int range = Math.Clamp(minutes, 1, MaxRangeMinutes);
        DateTime now = DateTime.Now;
        var result = new List<TrendPoint>();
        lock (_gate)
        {
            bool shrank = range < _retentionMinutes;
            _retentionMinutes = range;
            int removed = PruneLocked(now, range);
            if (shrank && removed > 0)
            {
                // The selected range got narrower: rewrite the file so old backup records are
                // physically removed instead of lingering until the next periodic compaction.
                _needCompact = true;
                RequestFlushLocked(immediate: true);
            }
            var cutoff = now.AddMinutes(-range);
            for (int i = _points.Count - 1; i >= 0; i--)
            {
                if (_points[i].Timestamp < cutoff) break;
                result.Add(_points[i]);
            }
            result.Reverse();
        }
        return result;
    }

    /// <summary>Deterministic simulated history used only in safe mode (no hardware access).</summary>
    private void SeedSafeModeDemo()
    {
        if (_safeModeSeeded) return;
        _safeModeSeeded = true;
        var now = DateTime.Now;
        const int count = 720; // one hour at 5 s intervals
        var seeded = new List<TrendPoint>(count);
        for (int i = 0; i < count; i++)
        {
            double t = i;
            double cpuTemp = 54 + 6.5 * Math.Sin(t * 0.052) + 2.0 * Math.Sin(t * 0.21) + 1.2 * Math.Sin(t * 0.47);
            double gpuTemp = 46 + 5.5 * Math.Sin(t * 0.041 + 1.2) + 1.6 * Math.Sin(t * 0.19 + 0.4);
            double cpuPower = 42 + 11 * Math.Sin(t * 0.071) + 4 * Math.Sin(t * 0.33);
            double gpuPower = 28 + 9 * Math.Sin(t * 0.057 + 0.7) + 3 * Math.Sin(t * 0.27 + 1.0);
            double cpuFan = 1850 + 320 * Math.Sin(t * 0.048 + 0.5) + 130 * Math.Sin(t * 0.23);
            double gpuFan = 1720 + 280 * Math.Sin(t * 0.052 + 0.9) + 110 * Math.Sin(t * 0.19 + 0.3);
            double discharge = Math.Max(0, 12.5 + 5.5 * Math.Sin(t * 0.06) + 2.2 * Math.Sin(t * 0.29 + 0.6));
            double charge = Math.Max(0, 18 * Math.Max(0, Math.Sin(t * 0.021)) * Math.Max(0, Math.Sin(t * 0.021)));
            double percent = 69 - (t / count) * 17 + 2.5 * Math.Sin(t * 0.03);
            seeded.Add(new TrendPoint
            {
                Timestamp = now.AddSeconds(-(count - 1 - i) * 5),
                CpuTemperatureC = Math.Round(cpuTemp, 1),
                GpuTemperatureC = Math.Round(gpuTemp, 1),
                CpuPowerW = Math.Round(Math.Max(5, cpuPower), 1),
                GpuPowerW = Math.Round(Math.Max(3, gpuPower), 1),
                CpuFanRpm = (int)Math.Round(Math.Max(0, cpuFan)),
                GpuFanRpm = (int)Math.Round(Math.Max(0, gpuFan)),
                BatteryPercent = Math.Round(Math.Clamp(percent, 0, 100), 1),
                BatteryChargeW = Math.Round(charge, 1),
                BatteryDischargeW = Math.Round(discharge, 1),
            });
        }
        lock (_gate)
        {
            if (_points.Count == 0) _points.AddRange(seeded);
        }
    }
}
