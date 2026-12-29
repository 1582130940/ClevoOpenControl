// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Pure sampling and timeline-event rules for TrendHistoryService. No file or clock I/O
/// lives here so retention, gap marking and event deduplication stay deterministic.
/// </summary>
public static class TrendHistoryRules
{
    internal const int GapSeconds = 35;
    internal const int BackgroundSampleSeconds = 15;
    internal const int EventDedupeSeconds = 2;
    internal const int MaxEvents = 240;
    internal const int MaxEventKindLength = 24;
    internal const int MaxEventDetailLength = 48;

    internal static bool BackgroundSampleDue(DateTime lastBackground, DateTime timestamp) =>
        lastBackground == default || timestamp < lastBackground ||
        (timestamp - lastBackground).TotalSeconds >= BackgroundSampleSeconds;

    internal static bool IsGap(DateTime previous, DateTime current) =>
        previous != default && current > previous && (current - previous).TotalSeconds > GapSeconds;

    internal static bool IsDuplicateEvent(TrendEvent? last, DateTime timestamp, string kind, string detail) =>
        last is not null && last.Kind == kind && last.Detail == detail &&
        timestamp >= last.Timestamp && (timestamp - last.Timestamp).TotalSeconds < EventDedupeSeconds;

    /// <summary>Only explicit suspend/resume markers make an automatic gap marker redundant.</summary>
    internal static bool CoversGap(IEnumerable<TrendEvent>? events, DateTime from, DateTime to) =>
        events is not null && events.Any(e => e.Timestamp >= from && e.Timestamp <= to &&
            (e.Kind == TrendEventKinds.Suspend || e.Kind == TrendEventKinds.Resume));

    internal static bool TryNormalizeEvent(string? kind, string? detail, DateTime timestamp,
        out string normalizedKind, out string normalizedDetail)
    {
        normalizedKind = (kind ?? string.Empty).Trim();
        normalizedDetail = (detail ?? string.Empty).Trim();
        return timestamp != default &&
               normalizedKind.Length is > 0 and <= MaxEventKindLength &&
               normalizedDetail.Length <= MaxEventDetailLength &&
               !normalizedKind.Any(char.IsControl) && !normalizedDetail.Any(char.IsControl);
    }

    /// <summary>Sorts, deduplicates close repeats, drops invalid entries and trims by retention/count.</summary>
    internal static List<TrendEvent> NormalizeEvents(IEnumerable<TrendEvent>? events, DateTime newest, int retentionMinutes)
    {
        var result = new List<TrendEvent>();
        if (events is null) return result;
        DateTime cutoff = newest.AddMinutes(-Math.Clamp(retentionMinutes, 1, TrendHistoryService.MaxRangeMinutes));
        foreach (var item in events.Where(e => e is not null).OrderBy(e => e.Timestamp))
        {
            if (!TryNormalizeEvent(item.Kind, item.Detail, item.Timestamp, out string kind, out string detail)) continue;
            if (item.Timestamp < cutoff) continue;
            if (IsDuplicateEvent(result.Count > 0 ? result[^1] : null, item.Timestamp, kind, detail)) continue;
            result.Add(new TrendEvent { Timestamp = item.Timestamp, Kind = kind, Detail = detail });
        }
        if (result.Count > MaxEvents)
            result.RemoveRange(0, result.Count - MaxEvents);
        return result;
    }

    /// <summary>
    /// Partitions normalized (x, value) samples into continuous runs on the gap threshold
    /// before decimating each run, so wide buckets on long ranges never split continuous data.
    /// </summary>
    public static List<List<(double X, double V)>> PartitionAndDecimate(
        IReadOnlyList<(double X, double V)> values, double totalSeconds, int sampleLimit, double gapSeconds = GapSeconds)
    {
        var result = new List<List<(double X, double V)>>();
        if (values.Count == 0) return result;
        var rawRuns = new List<List<(double X, double V)>>();
        var current = new List<(double X, double V)> { values[0] };
        double previousTime = values[0].X * totalSeconds;
        for (int i = 1; i < values.Count; i++)
        {
            double timeSeconds = values[i].X * totalSeconds;
            if (timeSeconds - previousTime > gapSeconds)
            {
                rawRuns.Add(current);
                current = new List<(double X, double V)>();
            }
            current.Add(values[i]);
            previousTime = timeSeconds;
        }
        rawRuns.Add(current);

        foreach (var run in rawRuns)
        {
            int runLimit = Math.Max(4, (int)Math.Round(sampleLimit * (double)run.Count / values.Count));
            result.Add(Decimate(run, runLimit));
        }
        return result;
    }

    internal static List<(double X, double V)> Decimate(List<(double X, double V)> values, int limit)
    {
        if (values.Count <= limit) return values;
        int buckets = Math.Max(1, limit / 2);
        var result = new List<(double X, double V)>(limit + 2);
        double first = values[0].X, last = values[^1].X;
        double span = Math.Max(1e-9, last - first);
        int index = 0;
        for (int bucket = 0; bucket < buckets && index < values.Count; bucket++)
        {
            double edge = bucket == buckets - 1 ? double.PositiveInfinity : first + span * (bucket + 1) / buckets;
            int start = index, minIndex = index, maxIndex = index;
            while (index < values.Count && values[index].X <= edge)
            {
                if (values[index].V < values[minIndex].V) minIndex = index;
                if (values[index].V > values[maxIndex].V) maxIndex = index;
                index++;
            }
            if (index == start) continue;
            if (minIndex < maxIndex)
            {
                result.Add(values[minIndex]);
                result.Add(values[maxIndex]);
            }
            else
            {
                result.Add(values[maxIndex]);
                if (minIndex != maxIndex) result.Add(values[minIndex]);
            }
        }
        if (result.Count == 0 || !result[^1].Equals(values[^1])) result.Add(values[^1]);
        return result;
    }
}
