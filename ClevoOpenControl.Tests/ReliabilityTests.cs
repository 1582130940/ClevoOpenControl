// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class ReliabilityTests
{
    internal static void Run()
    {
        LhmSupervisionRulesAreBounded();
        TrendHistoryRulesArePure();
        TrendHistoryKeepsBackgroundAndTimeline();
        TrendChartSplitsGapsBeforeDecimation();
        SettingsRevisionAndMutate();
        ProtocolReadAllowLists();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void LhmSupervisionRulesAreBounded()
    {
        Check(LhmSupervisionRules.RetryDelayMs(0) == 0 &&
              LhmSupervisionRules.RetryDelayMs(1) == 15_000 &&
              LhmSupervisionRules.RetryDelayMs(2) == 30_000 &&
              LhmSupervisionRules.RetryDelayMs(3) == 60_000 &&
              LhmSupervisionRules.RetryDelayMs(4) == 120_000 &&
              LhmSupervisionRules.RetryDelayMs(9) == 120_000,
            "LHM failure backoff must grow exponentially from 15 s to 120 s");
        Check(LhmSupervisionRules.IsHung(15_000, 0, 15_000) == false &&
              LhmSupervisionRules.IsHung(16_000, 1_000, 15_000) &&
              !LhmSupervisionRules.IsHung(15_999, 1_000, 15_000) &&
              LhmSupervisionRules.CanServeStale(100, 100, 20) &&
              !LhmSupervisionRules.CanServeStale(120, 100, 20) &&
              LhmSupervisionRules.CanStartSample(1) && !LhmSupervisionRules.CanStartSample(2),
            "LHM hung detection, stale grace and in-flight bound changed");
    }

    private static void TrendHistoryRulesArePure()
    {
        var t = new DateTime(2026, 1, 1, 12, 0, 0);
        Check(TrendHistoryRules.IsGap(t, t.AddSeconds(36)) && !TrendHistoryRules.IsGap(t, t.AddSeconds(35)) &&
              TrendHistoryRules.BackgroundSampleDue(default, t) &&
              !TrendHistoryRules.BackgroundSampleDue(t, t.AddSeconds(14)) &&
              TrendHistoryRules.BackgroundSampleDue(t, t.AddSeconds(15)) &&
              !TrendHistoryRules.TryNormalizeEvent("", "", t, out _, out _) &&
              !TrendHistoryRules.TryNormalizeEvent("bad\nkind", "", t, out _, out _) &&
              !TrendHistoryRules.TryNormalizeEvent("bad", new string('x', 49), t, out _, out _) &&
              TrendHistoryRules.TryNormalizeEvent(" mode ", " Custom ", t, out string kind, out string detail) &&
              kind == "mode" && detail == "Custom" &&
              TrendHistoryRules.CoversGap(
                  [new TrendEvent { Timestamp = t.AddSeconds(20), Kind = TrendEventKinds.Suspend }],
                  t, t.AddSeconds(30)) &&
              !TrendHistoryRules.CoversGap(
                  [new TrendEvent { Timestamp = t.AddSeconds(20), Kind = TrendEventKinds.Mode, Detail = "x" }],
                  t, t.AddSeconds(30)) &&
              !TrendHistoryRules.CoversGap(Array.Empty<TrendEvent>(), t, t.AddSeconds(30)),
            "Trend history gap, background cadence or event validation changed");
        var raw = new List<TrendEvent>();
        for (int i = 0; i < 300; i++)
            raw.Add(new TrendEvent { Timestamp = t.AddSeconds(60 + i * 3), Kind = "mode", Detail = "x" });
        raw.Add(new TrendEvent { Timestamp = t.AddSeconds(60), Kind = "suspend", Detail = "" });
        raw.Add(new TrendEvent { Timestamp = t.AddSeconds(60.5), Kind = "suspend", Detail = "" });
        raw.Add(new TrendEvent { Timestamp = t.AddMinutes(-500), Kind = "gap", Detail = "" });
        var normalized = TrendHistoryRules.NormalizeEvents(raw, t.AddSeconds(1000), 180);
        Check(normalized.Count == TrendHistoryRules.MaxEvents &&
              normalized[0].Kind == "mode" &&
              normalized[^1].Timestamp == t.AddSeconds(60 + 299 * 3) &&
              normalized.Zip(normalized.Skip(1), (a, b) => b.Timestamp >= a.Timestamp).All(ok => ok),
            "Timeline events must be ordered, deduplicated, retention-filtered and count-bounded");
    }

    private static void TrendHistoryKeepsBackgroundAndTimeline()
    {
        string path = Path.Combine(Path.GetTempPath(), "coc-trend-rel-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            var history = new TrendHistoryService(path);
            DateTime now = DateTime.Now;
            DateTime t0 = now.AddSeconds(-90);
            TelemetrySnapshot Snapshot(int seconds, bool background = false) => new()
            {
                Timestamp = t0.AddSeconds(seconds),
                CpuTemperatureC = 50 + seconds / 10.0,
                IsBackground = background,
            };
            history.AddSnapshot(Snapshot(5, background: true));
            history.AddSnapshot(Snapshot(10, background: true)); // throttled (< 15 s background interval)
            history.AddSnapshot(Snapshot(12));
            history.AddSnapshot(Snapshot(30, background: true));
            history.AddSnapshot(Snapshot(35, background: true)); // throttled
            history.AddSnapshot(Snapshot(80));                    // > 35 s gap: keep history and mark gap
            var points = history.GetPoints(10);
            var events = history.GetEvents(10);
            Check(points.Count == 4 && points[0].CpuTemperatureC == 50.5 &&
                  points[^1].Timestamp == t0.AddSeconds(80),
                "Hidden-window background samples must continue the trend across a pause without clearing history");
            Check(events.Count == 1 && events[0].Kind == TrendEventKinds.Gap &&
                  events[0].Timestamp == t0.AddSeconds(80),
                "A sampling gap without an explicit event must add one gap marker");
            Check(history.RecordEvent(TrendEventKinds.Suspend) &&
                  !history.RecordEvent(TrendEventKinds.Suspend) &&
                  history.RecordEvent(TrendEventKinds.Resume, "wake"),
                "Timeline event deduplication or insertion changed");
            var updated = history.GetEvents(10);
            Check(updated.Any(e => e.Kind == TrendEventKinds.Suspend) &&
                  updated.Any(e => e is { Kind: TrendEventKinds.Resume, Detail: "wake" }),
                "Explicit timeline events were not exposed by GetEvents");
        }
        finally
        {
            try { File.Delete(path); } catch { }
            try { File.Delete(path + ".events.json"); } catch { }
        }
    }

    private static void TrendChartSplitsGapsBeforeDecimation()
    {
        // A continuous 3-hour (10,800 s) 1-Hz flat series on a narrow plot must remain one run.
        const double totalSeconds = 10_800.0;
        var continuous = new List<(double X, double V)>(3601);
        for (int s = 0; s <= 10_800; s += 3)
            continuous.Add((s / totalSeconds, 50.0));
        var continuousRuns = TrendHistoryRules.PartitionAndDecimate(continuous, totalSeconds, sampleLimit: 200);
        Check(continuousRuns.Count == 1 && continuousRuns[0].Count >= 2,
            "Decimation must not split a continuous long-range trend into false gaps");

        // A true 60-second gap in the middle must split into two runs.
        var gapped = new List<(double X, double V)>();
        for (int s = 0; s <= 1_000; s += 5) gapped.Add((s / totalSeconds, 45.0));
        for (int s = 1_060; s <= 2_000; s += 5) gapped.Add((s / totalSeconds, 55.0));
        var gappedRuns = TrendHistoryRules.PartitionAndDecimate(gapped, totalSeconds, sampleLimit: 200);
        Check(gappedRuns.Count == 2 && gappedRuns[0].Count >= 2 && gappedRuns[1].Count >= 2,
            "A real >35 s sampling gap must split into separate chart runs");

        // Mixed 1 Hz foreground and 15 s background cadences must not duplicate points across empty buckets.
        var mixed = new List<(double X, double V)>();
        for (int s = 0; s <= 120; s += 1) mixed.Add((s / 600.0, 40.0 + (s % 5)));
        for (int s = 135; s <= 600; s += 15) mixed.Add((s / 600.0, 50.0));
        var mixedRuns = TrendHistoryRules.PartitionAndDecimate(mixed, 600.0, sampleLimit: 100);
        Check(mixedRuns.Count == 1 &&
              mixedRuns[0].Zip(mixedRuns[0].Skip(1), (a, b) => b.X > a.X).All(ok => ok),
            "Empty decimation buckets must not duplicate subsequent samples");
    }

    private static void SettingsRevisionAndMutate()
    {
        var settings = new SettingsService();
        long revision = settings.Revision;
        bool wrote = false;
        Check(settings.TryCommit(s => { s.Brightness = 33; return true; }, _ => wrote = true) && wrote &&
              settings.Revision == revision + 1 && settings.Current.Brightness == 33,
            "Settings commit must advance the snapshot revision");
        revision = settings.Revision;
        Check(settings.Mutate(s => { s.Volume = 22; return true; }) &&
              settings.Revision == revision + 1 && settings.Current.Volume == 22,
            "Atomic in-memory settings mutation did not publish a new revision");
        revision = settings.Revision;
        Check(!settings.Mutate(_ => false) && settings.Revision == revision && settings.Current.Volume == 22,
            "A no-op settings mutation must leave snapshot and revision untouched");
    }

    private static void ProtocolReadAllowLists()
    {
        Check(DchuProtocolRulesNative.IsAllowedGetInteger(16) &&
              DchuProtocolRulesNative.IsAllowedGetInteger(70) &&
              DchuProtocolRulesNative.IsAllowedGetInteger(119) &&
              !DchuProtocolRulesNative.IsAllowedGetInteger(0) &&
              !DchuProtocolRulesNative.IsAllowedGetInteger(12345) &&
              DchuProtocolRulesNative.IsAllowedGetBuffer(12) &&
              DchuProtocolRulesNative.IsAllowedGetBuffer(17) &&
              !DchuProtocolRulesNative.IsAllowedGetBuffer(11) &&
              !DchuProtocolRulesNative.IsAllowedGetBuffer(19),
            "DCHU read allow-lists must come from the shared Rust protocol rules");
    }
}
