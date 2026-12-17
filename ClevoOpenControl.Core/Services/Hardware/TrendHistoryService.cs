// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Keeps a rolling local history of safe read-only telemetry so pages can draw trends.
/// History is capped at three hours, persisted to LocalAppData so restarts and in-place
/// updates keep the curve, and never uploaded.
/// </summary>
public sealed class TrendHistoryService
{
    public const int MaxRangeMinutes = 180;
    private const int MaxPoints = 6500;
    private const int FileMagic = 0x54524E44; // "TRND"
    private const int FileVersion = 1;
    private const int SaveEverySamples = 20;

    private readonly object _gate = new();
    private readonly List<TrendPoint> _points = [];
    private TelemetryService? _telemetry;
    private bool _safeModeSeeded;
    private int _samplesSinceSave;

    public event EventHandler? Updated;

    private static string HistoryPath => Path.Combine(AppEnvironment.AppDataDir, "trend-history.bin");

    public void Attach(TelemetryService telemetry)
    {
        if (ReferenceEquals(_telemetry, telemetry)) return;
        if (_telemetry is not null) _telemetry.Updated -= OnTelemetryUpdated;
        _telemetry = telemetry;
        telemetry.Updated += OnTelemetryUpdated;
        if (AppEnvironment.IsSafeMode) SeedSafeModeDemo();
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot) => AddSample(snapshot);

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
            if (_points.Count > 0 && point.Timestamp <= _points[^1].Timestamp)
                point = new TrendPoint
                {
                    Timestamp = _points[^1].Timestamp.AddMilliseconds(1),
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
            _points.Add(point);
            var cutoff = point.Timestamp.AddMinutes(-MaxRangeMinutes - 2);
            int remove = 0;
            while (remove < _points.Count && (_points[remove].Timestamp < cutoff || _points.Count - remove > MaxPoints))
                remove++;
            if (remove > 0) _points.RemoveRange(0, remove);
            _samplesSinceSave++;
        }
        Updated?.Invoke(this, EventArgs.Empty);
        if (_samplesSinceSave >= SaveEverySamples) Save();
    }

    /// <summary>Restores the persisted rolling history after a restart or in-place update.</summary>
    public void Load()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            string path = HistoryPath;
            if (!File.Exists(path)) return;
            var loaded = new List<TrendPoint>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(stream))
            {
                if (reader.ReadInt32() != FileMagic || reader.ReadInt32() != FileVersion) return;
                int count = reader.ReadInt32();
                if (count < 0 || count > MaxPoints * 2) return;
                var cutoff = DateTime.Now.AddMinutes(-MaxRangeMinutes - 2);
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
                    if (timestamp < cutoff) continue;
                    loaded.Add(new TrendPoint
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
            }
            loaded.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
            if (loaded.Count > MaxPoints) loaded.RemoveRange(0, loaded.Count - MaxPoints);
            if (loaded.Count == 0) return;
            lock (_gate)
            {
                _points.Clear();
                _points.AddRange(loaded);
                _samplesSinceSave = 0;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Trend history load failed", ex);
        }
    }

    /// <summary>Writes the rolling history (at most three hours) to LocalAppData.</summary>
    public void Save()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            List<TrendPoint> snapshot;
            lock (_gate)
            {
                _samplesSinceSave = 0;
                snapshot = new List<TrendPoint>(_points);
            }
            if (snapshot.Count == 0) return;
            Directory.CreateDirectory(AppEnvironment.AppDataDir);
            string path = HistoryPath;
            string tmp = path + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(FileMagic);
                writer.Write(FileVersion);
                writer.Write(snapshot.Count);
                foreach (var point in snapshot)
                {
                    writer.Write(point.Timestamp.ToBinary());
                    writer.Write(point.CpuTemperatureC ?? double.NaN);
                    writer.Write(point.GpuTemperatureC ?? double.NaN);
                    writer.Write(point.CpuPowerW ?? double.NaN);
                    writer.Write(point.GpuPowerW ?? double.NaN);
                    writer.Write(point.CpuFanRpm ?? -1);
                    writer.Write(point.GpuFanRpm ?? -1);
                    writer.Write(point.BatteryPercent ?? double.NaN);
                    writer.Write(point.BatteryChargeW ?? double.NaN);
                    writer.Write(point.BatteryDischargeW ?? double.NaN);
                }
            }
            File.Move(tmp, path, true);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Trend history save failed", ex);
        }
    }

    private static double? ReadNullable(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? null : value;

    /// <summary>Returns samples inside the requested trailing time window, oldest first.</summary>
    public IReadOnlyList<TrendPoint> GetPoints(int minutes)
    {
        var range = TimeSpan.FromMinutes(Math.Clamp(minutes, 1, MaxRangeMinutes));
        var cutoff = DateTime.Now - range;
        lock (_gate)
        {
            var result = new List<TrendPoint>();
            for (int i = _points.Count - 1; i >= 0; i--)
            {
                if (_points[i].Timestamp < cutoff) break;
                result.Add(_points[i]);
            }
            result.Reverse();
            return result;
        }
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

    public void Detach()
    {
        if (_telemetry is not null)
        {
            _telemetry.Updated -= OnTelemetryUpdated;
            _telemetry = null;
        }
    }
}
