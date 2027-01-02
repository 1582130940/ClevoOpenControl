// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Keeps a rolling local history of safe read-only telemetry so pages can draw trends.
/// History is capped by the selected range (up to three hours), persisted to LocalAppData so
/// restarts and in-place updates keep the curve, and never uploaded.
/// The on-disk file is an append-only record stream (small writes are batched in memory and
/// flushed in the background); the whole file is only rewritten for periodic compaction or
/// when the in-memory state no longer matches the stream (migration, range shrink).
/// Hidden-window background samples are also recorded at a slower cadence so closing the
/// window to the tray does not leave holes in the trend, and pause/resume/gap markers are
/// stored beside the samples for the timeline.
/// </summary>
public sealed class TrendHistoryService
{
    public const int MaxRangeMinutes = 180;
    // 3 hours at the fastest 1 s sampling interval.
    private const int MaxPoints = 12000;
    private const int FlushBatchSamples = 15;
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private const int MaxEventsFileBytes = 256 * 1024;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly List<TrendPoint> _points = [];
    private readonly List<byte> _pending = [];
    private readonly List<TrendEvent> _events = [];
    private readonly string _historyPath;
    private readonly string _eventsPath;
    private TelemetryService? _telemetry;
    private bool _safeModeSeeded;
    private int _retentionMinutes = MaxRangeMinutes;
    private int _pendingRecords;
    private int _fileRecords;
    private int _dirtyCount;
    private DateTime _lastFlushAt = DateTime.MinValue;
    private DateTime _lastBackgroundSample;
    private bool _needCompact;
    private bool _unsaved;
    private bool _eventsUnsaved;
    private bool _writerActive;
    private bool _writeRequested;

    public event EventHandler? Updated;

    public TrendHistoryService(string? historyPath = null)
    {
        _historyPath = string.IsNullOrWhiteSpace(historyPath)
            ? Path.Combine(AppEnvironment.AppDataDir, "trend-history.bin")
            : historyPath;
        _eventsPath = _historyPath + ".events.json";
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

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot) => AddSnapshot(snapshot);

    internal void AddSnapshot(TelemetrySnapshot snapshot)
    {
        if (snapshot is null) return;
        AddSample(snapshot);
    }

    private static TrendPoint CloneWithTimestamp(TrendPoint point, DateTime timestamp) => new()
    {
        Timestamp = timestamp,
        CpuTemperatureC = point.CpuTemperatureC,
        GpuTemperatureC = point.GpuTemperatureC,
        PchTemperatureC = point.PchTemperatureC,
        GpuHotspotTemperatureC = point.GpuHotspotTemperatureC,
        GpuMemoryTemperatureC = point.GpuMemoryTemperatureC,
        MemoryTemperatureC = point.MemoryTemperatureC,
        DiskTemperatureC = point.DiskTemperatureC,
        CpuPowerW = point.CpuPowerW,
        CpuIaPowerW = point.CpuIaPowerW,
        CpuGtPowerW = point.CpuGtPowerW,
        CpuDramPowerW = point.CpuDramPowerW,
        GpuPowerW = point.GpuPowerW,
        GpuAuxPowerW = point.GpuAuxPowerW,
        CpuFanRpm = point.CpuFanRpm,
        GpuFanRpm = point.GpuFanRpm,
        GpuFan2Rpm = point.GpuFan2Rpm,
        SystemFanRpm = point.SystemFanRpm,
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
            PchTemperatureC = s.PchTemperatureC,
            GpuHotspotTemperatureC = s.GpuHotspotTemperatureC,
            GpuMemoryTemperatureC = s.GpuMemoryTemperatureC,
            MemoryTemperatureC = s.MemoryTemperatureC,
            DiskTemperatureC = s.DiskTemperatureC,
            CpuPowerW = s.CpuPowerW,
            CpuIaPowerW = s.CpuIAPowerW,
            CpuGtPowerW = s.CpuGtPowerW,
            CpuDramPowerW = s.CpuDramPowerW,
            GpuPowerW = s.GpuPowerW,
            GpuAuxPowerW = s.GpuAuxPowerW,
            CpuFanRpm = s.CpuFanRpm,
            GpuFanRpm = s.GpuFanRpm,
            GpuFan2Rpm = s.GpuFan2Rpm,
            SystemFanRpm = s.SystemFanRpm,
            BatteryPercent = s.BatteryPercent,
            BatteryChargeW = s.BatteryChargeW,
            BatteryDischargeW = s.BatteryDischargeW,
        };
        bool gap = false;
        lock (_gate)
        {
            if (s.IsBackground)
            {
                if (!TrendHistoryRules.BackgroundSampleDue(_lastBackgroundSample, point.Timestamp)) return;
                _lastBackgroundSample = point.Timestamp;
            }
            if (_points.Count > 0)
            {
                DateTime last = _points[^1].Timestamp;
                if (point.Timestamp <= last)
                {
                    point = CloneWithTimestamp(point, last.AddMilliseconds(1));
                }
                else if (TrendHistoryRules.IsGap(last, point.Timestamp))
                {
                    // Keep older segments instead of clearing the chart after sleep/tray pause;
                    // mark the discontinuity unless an explicit suspend/resume event already covers it.
                    gap = true;
                    AddEventLocked(TrendEventKinds.Gap, string.Empty, point.Timestamp, coveredAfter: last);
                }
            }
            _points.Add(point);
            PruneLocked(point.Timestamp, _retentionMinutes);
            if (!_needCompact)
            {
                TrendCodec.WritePointRecord(_pending, point);
                _pendingRecords++;
            }
            RequestFlushLocked(immediate: gap);
        }
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Records a timeline marker next to the rolling history; close repeats are folded.</summary>
    public bool RecordEvent(string kind, string? detail = null)
    {
        DateTime now = DateTime.Now;
        if (!TrendHistoryRules.TryNormalizeEvent(kind, detail, now, out string normalizedKind,
                out string normalizedDetail)) return false;
        bool added;
        lock (_gate)
        {
            added = AddEventLocked(normalizedKind, normalizedDetail, now);
            if (added) StartWriterLocked();
        }
        if (added) Updated?.Invoke(this, EventArgs.Empty);
        return added;
    }

    private bool AddEventLocked(string kind, string detail, DateTime timestamp, DateTime? coveredAfter = null)
    {
        if (!TrendHistoryRules.TryNormalizeEvent(kind, detail, timestamp, out string normalizedKind,
                out string normalizedDetail)) return false;
        if (coveredAfter is DateTime from && TrendHistoryRules.CoversGap(_events, from, timestamp))
            return false;
        var last = _events.Count > 0 ? _events[^1] : null;
        if (TrendHistoryRules.IsDuplicateEvent(last, timestamp, normalizedKind, normalizedDetail)) return false;
        _events.Add(new TrendEvent { Timestamp = timestamp, Kind = normalizedKind, Detail = normalizedDetail });
        var pruned = TrendHistoryRules.NormalizeEvents(_events, timestamp, _retentionMinutes);
        _events.Clear();
        _events.AddRange(pruned);
        _eventsUnsaved = true;
        return true;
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
            bool pointsDirty;
            bool eventsDirty;
            lock (_gate)
            {
                pointsDirty = _unsaved || forceCompact;
                eventsDirty = _eventsUnsaved || forceCompact;
                if (!pointsDirty && !eventsDirty) return;
            }

            if (pointsDirty)
            {
                bool compact;
                byte[]? appendData = null;
                List<TrendPoint>? snapshot = null;
                int pendingRecords = 0;
                int retentionMinutes;
                lock (_gate)
                {
                    compact = forceCompact || _needCompact || _points.Count == 0 || _fileRecords == 0 ||
                              !CanAppendHistoryFile(_historyPath) ||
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
                }
                else
                {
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
                            _needCompact = false;
                            _unsaved = false;
                            _pending.Clear();
                            _pendingRecords = 0;
                            _dirtyCount = 0;
                            fallback = new List<TrendPoint>(_points);
                        }
                        WriteSnapshotFile(fallback, retentionMinutes);
                    }
                }
            }

            List<TrendEvent>? events = null;
            lock (_gate)
            {
                if (_eventsUnsaved || forceCompact)
                {
                    events = new List<TrendEvent>(_events);
                    _eventsUnsaved = false;
                }
            }
            if (events is not null) WriteEventsFile(events);
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private void WriteEventsFile(List<TrendEvent> events)
    {
        try
        {
            if (events.Count == 0)
            {
                DeleteEventsFile();
                return;
            }
            string json = JsonSerializer.Serialize(events, AppJson.Options);
            AppEnvironment.WriteAllTextAtomic(_eventsPath, json);
        }
        catch (Exception ex)
        {
            lock (_gate) { _eventsUnsaved = true; }
            AppEnvironment.Log("Trend timeline save failed", ex);
        }
    }

    private void DeleteEventsFile()
    {
        try
        {
            if (File.Exists(_eventsPath) && !AppEnvironment.IsReparsePoint(_eventsPath)) File.Delete(_eventsPath);
        }
        catch { }
    }

    private void WriteSnapshotFile(List<TrendPoint> points, int retentionMinutes)
    {
        try
        {
            if (points.Count == 0)
            {
                DeleteHistoryFile(includeEvents: false);
                lock (_gate) { _fileRecords = 0; }
                return;
            }
            byte[] data = TrendCodec.BuildSnapshot(points, retentionMinutes);
            // Atomic replace writes a fresh unique temporary file then moves it over the target.
            AppEnvironment.WriteAllBytesAtomic(_historyPath, data);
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

    /// <summary>True when the existing file can safely receive appended records.</summary>
    internal static bool CanAppendHistoryFile(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || AppEnvironment.IsReparsePointOrParent(path)) return false;
            var info = new FileInfo(path);
            return info.Exists && info.Length >= TrendCodec.HistoryHeaderSize;
        }
        catch { return false; }
    }

    private void AppendToFile(byte[] data)
    {
        if (data.Length == 0) return;
        if (AppEnvironment.IsReparsePointOrParent(_historyPath))
            throw new IOException("Trend history file is a reparse point");
        if (!File.Exists(_historyPath))
            throw new FileNotFoundException("Trend history file is missing", _historyPath);
        if (new FileInfo(_historyPath).Length < TrendCodec.HistoryHeaderSize)
            throw new IOException("Trend history file header is missing");
        using var stream = new FileStream(_historyPath, FileMode.Open, FileAccess.Write, FileShare.Read, 4096, FileOptions.None);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(data, 0, data.Length);
    }

    private void DeleteHistoryFile(bool includeEvents = true)
    {
        try
        {
            if (AppEnvironment.IsReparsePointOrParent(_historyPath)) return;
            if (File.Exists(_historyPath) && !AppEnvironment.IsReparsePoint(_historyPath)) File.Delete(_historyPath);
            string tmp = _historyPath + ".tmp";
            if (File.Exists(tmp) && !AppEnvironment.IsReparsePoint(tmp)) File.Delete(tmp);
            if (includeEvents) DeleteEventsFile();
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
            if (!File.Exists(_historyPath) || AppEnvironment.IsReparsePointOrParent(_historyPath))
            {
                DeleteEventsFile();
                return;
            }
            var info = new FileInfo(_historyPath);
            if (!info.Exists || info.Length < TrendCodec.HistoryHeaderSize || info.Length > MaxFileBytes)
            {
                DeleteHistoryFile();
                return;
            }
            byte[] data = File.ReadAllBytes(_historyPath);
            if (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4)) != TrendCodec.FileMagic)
            {
                DeleteHistoryFile();
                return;
            }
            int version = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
            var loaded = new List<TrendPoint>();
            int fileRecords = 0;
            bool needRewrite = false;
            int retentionMinutes = MaxRangeMinutes;
            if (version == TrendCodec.FileVersionLegacy)
            {
                if (!TrendCodec.TryLoadLegacyV1(data, loaded))
                {
                    DeleteHistoryFile();
                    return;
                }
                fileRecords = loaded.Count;
                needRewrite = true; // migrate the old whole-snapshot file to the stream format
            }
            else if (version is TrendCodec.FileVersionStreamV2 or TrendCodec.FileVersionStream)
            {
                TrendCodec.DecodeStream(data, loaded, out fileRecords, out bool torn, out retentionMinutes);
                if (torn || version != TrendCodec.FileVersionStream) needRewrite = true;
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
            int retention = Math.Clamp(retentionMinutes, 1, MaxRangeMinutes);
            var loadedEvents = LoadEventsFromDisk(retention);
            lock (_gate)
            {
                _points.Clear();
                _points.AddRange(loaded);
                _fileRecords = fileRecords;
                _needCompact = needRewrite;
                _unsaved = needRewrite;
                _retentionMinutes = retention;
                if (loadedEvents is not null)
                {
                    _events.Clear();
                    _events.AddRange(loadedEvents);
                }
                if (_unsaved) StartWriterLocked();
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Trend history load failed", ex);
        }
    }

    private List<TrendEvent>? LoadEventsFromDisk(int retentionMinutes)
    {
        try
        {
            if (!File.Exists(_eventsPath) || AppEnvironment.IsReparsePointOrParent(_eventsPath)) return null;
            var info = new FileInfo(_eventsPath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxEventsFileBytes)
            {
                DeleteEventsFile();
                return null;
            }
            string json = File.ReadAllText(_eventsPath, Encoding.UTF8);
            var raw = JsonSerializer.Deserialize<List<TrendEvent>>(json, AppJson.Options);
            return TrendHistoryRules.NormalizeEvents(raw, DateTime.Now, retentionMinutes);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Trend timeline load failed", ex);
            DeleteEventsFile();
            return null;
        }
    }

    /// <summary>Returns timeline markers inside the requested trailing window, oldest first.</summary>
    public IReadOnlyList<TrendEvent> GetEvents(int minutes)
    {
        int range = Math.Clamp(minutes, 1, MaxRangeMinutes);
        DateTime now = DateTime.Now;
        DateTime cutoff = now.AddMinutes(-range);
        DateTime upper = now.AddSeconds(1);
        var result = new List<TrendEvent>();
        lock (_gate)
        {
            foreach (var item in _events)
                if (item.Timestamp >= cutoff && item.Timestamp <= upper) result.Add(item);
        }
        return result;
    }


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
                BatteryPercent = Math.Round(SettingRanges.Percent.Clamp(percent), 1),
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
