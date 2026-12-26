// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace ClevoOpenControl.Models;

/// <summary>One thermal point of a Clevo fan table. The EC table has exactly 10 levels per fan.</summary>
public sealed class FanCurvePoint : IJsonOnDeserializing
{
    public int Temperature { get; set; }
    public int Duty { get; set; } // percent, 0..100

    // Distinguish an omitted value from a genuine zero in a classic table.
    void IJsonOnDeserializing.OnDeserializing() => Temperature = Duty = -1;
}

/// <summary>
/// Fan curve for one fan. The modern firmware table is fixed at 10 levels
/// (10 up temperatures, 10 down temperatures, 10 up RPMs and 10 down RPMs), so more
/// breakpoints cannot be written to the EC. A compatibility fallback uses the classic
/// 4-point command 13/14 table; only its middle two points (indices 1 and 2) are writable.
/// Evaluation of 10-point curves uses monotone cubic Hermite interpolation (PCHIP), which
/// produces a smooth curve without overshoot between points. The curve math lives in the
/// portable Rust core (native/crates/coc-core).
/// </summary>
public sealed class FanCurve
{
    public const int PointCount = 10;
    /// <summary>Compatibility fallback point count for the classic DCHU command 13/14 table.</summary>
    public const int LegacyPointCount = 4;
    /// <summary>Firmware editing floor (20%): keeps both fans turning at the lowest level.</summary>
    public const int MinDutyPercent = 20;
    public const int MaxTemperatureC = 100;
    /// <summary>At and above this temperature the curve is pinned to 100% duty.</summary>
    public const int ThermalFullDutyC = 90;

    public List<FanCurvePoint> Points { get; set; }

    public FanCurve() : this(CreateDefaultPoints()) { }

    // Do not allocate a ten-point native template just to replace it with legacy/live points.
    [JsonConstructor]
    public FanCurve(List<FanCurvePoint>? points) => Points = points ?? [];

    /// <summary>
    /// Built-in smooth template: 20% minimum keeps both fans spinning quietly and avoids the
    /// 0→30% step of the Control Center default; the middle ramp rises gradually and reaches
    /// 100% at 90°C so sustained loads get full airflow before the EC thermal limit.
    /// Layout derived from the upstream Clevo fan daemon curve (30% idle up to 45°C, 100% at
    /// 90°C) adapted to the firmware's 10 editable breakpoints.
    /// </summary>
    public static List<FanCurvePoint> CreateDefaultPoints() =>
        FanCurveNative.GetDefaultPoints(controlCenter: false).ToList();

    /// <summary>
    /// Compatibility default for the classic 4-point table, matching the CC3 FanSpeedSetting
    /// validation fallback (T1=40,D1=50; T2=60,D2=60; T3=80,D3=70; T4=100,D4=100).
    /// </summary>
    public static List<FanCurvePoint> CreateLegacyDefaultPoints() =>
    [
        new FanCurvePoint { Temperature = 40, Duty = 50 },
        new FanCurvePoint { Temperature = 60, Duty = 60 },
        new FanCurvePoint { Temperature = 80, Duty = 70 },
        new FanCurvePoint { Temperature = 100, Duty = 100 },
    ];

    /// <summary>True when this curve is the built-in smooth 10-point template.</summary>
    public bool IsBuiltInTemplate()
    {
        if (Points is null || Points.Count != PointCount || Points.Any(p => p is null)) return false;
        return FanCurveNative.IsBuiltIn(Points);
    }

    /// <summary>True when this curve is still the untouched legacy Control Center default table.</summary>
    public bool IsControlCenterDefault()
    {
        if (Points is null || Points.Count != PointCount || Points.Any(p => p is null)) return false;
        return FanCurveNative.IsControlCenterDefault(Points);
    }

    public FanCurve Clone()
    {
        var points = Points ?? [];
        return new FanCurve(points.Select(p => p is null
            ? new FanCurvePoint()
            : new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty }).ToList());
    }

    /// <summary>
    /// Returns a sanitized copy following the firmware edit rules: temperatures 0–100°C and
    /// strictly increasing, duty 20–100% and non-decreasing, the final stage at 100%, and every
    /// stage at or above 90°C pinned to 100% so the EC table keeps a full-speed thermal guard.
    /// </summary>
    public FanCurve Normalized()
    {
        var source = Points ?? [];
        var points = source.Any(p => p is null) ? Clone().Points : source;
        return new FanCurve(FanCurveNative.Normalize(points).ToList());
    }

    /// <summary>
    /// One-shot smoothing of interior duty values using a 1-2-1 kernel (endpoints kept).
    /// Runs a fixed number of passes so a single click produces the final curve.
    /// </summary>
    public void SmoothDuties(int passes = 5)
    {
        if (Points is null || Points.Count < 3) return;
        for (int i = 0; i < Points.Count; i++) Points[i] ??= new FanCurvePoint();
        FanCurveNative.SmoothDuties(Points, passes);
    }

    /// <summary>
    /// Evaluates the smooth monotone curve at a temperature in °C. Uses PCHIP tangents so the
    /// result never overshoots the edited points, and applies the 20–100% floor plus a hard
    /// thermal guard (80% at 86°C, 100% at 90°C) regardless of the stored curve values.
    /// </summary>
    public double Evaluate(double temperatureC)
    {
        var source = Points ?? [];
        return FanCurveNative.Evaluate(source.Any(p => p is null) ? source.Where(p => p is not null).ToList() : source,
            temperatureC);
    }

    /// <summary>
    /// Compatibility sanitizer for the classic 4-point table. The EC only stores the middle two
    /// points; the first and last points stay firmware-owned and are preserved as read (they may
    /// be zero on partially populated channels). Returns null when the editable middle points
    /// are not a valid rising pair or the middle duties decrease.
    /// </summary>
    public FanCurve? NormalizeLegacy()
    {
        if (Points is null || Points.Count != LegacyPointCount || Points.Any(p => p is null)) return null;
        var points = Points.Select(p => new FanCurvePoint
        {
            Temperature = SettingRanges.FanCurveTemperature.Clamp(p.Temperature),
            Duty = SettingRanges.FanCurveDuty.Clamp(p.Duty),
        }).ToList();
        if (points[1].Temperature <= 0 ||
            points[2].Temperature <= points[1].Temperature ||
            points[2].Temperature > MaxTemperatureC)
            return null;
        if (points[0].Temperature > 0 && points[1].Temperature <= points[0].Temperature) return null;
        if (points[3].Temperature > 0 && points[2].Temperature >= points[3].Temperature) return null;
        if (points[2].Duty < points[1].Duty) return null;
        return new FanCurve(points);
    }

    /// <summary>Command 14 cannot change endpoints. Validate T2/T3 against this EC, not the saved template.</summary>
    public FanCurve? WithLegacyEndpoints(FanCurve live)
    {
        if (Points is not { Count: LegacyPointCount } || live?.Points is not { Count: LegacyPointCount } ||
            Points[1] is null || Points[2] is null || live.Points[0] is null || live.Points[3] is null) return null;
        return new FanCurve([live.Points[0], Points[1], Points[2], live.Points[3]]).NormalizeLegacy();
    }

    /// <summary>
    /// Compatibility preview evaluator for the legacy 4-point table. The firmware interpolates
    /// its 4 points directly; do not apply the 10-point PCHIP template rules or thermal guard.
    /// </summary>
    public double EvaluateLegacyLinear(double temperatureC)
    {
        // Locate the bracketing pair directly. This is also used while editing invalid or
        // temporarily unsorted points, and does not need an allocation per preview sample.
        FanCurvePoint? below = null, above = null;
        if (Points is null) return 0;
        foreach (var point in Points)
        {
            if (point is null || point.Temperature <= 0) continue; // unpopulated EC endpoint
            if (point.Temperature <= temperatureC && (below is null || point.Temperature > below.Temperature)) below = point;
            if (point.Temperature >= temperatureC && (above is null || point.Temperature < above.Temperature)) above = point;
        }
        if (below is null) return SettingRanges.FanCurveDuty.Clamp(above?.Duty ?? 0);
        if (above is null || above.Temperature == below.Temperature) return SettingRanges.FanCurveDuty.Clamp(below.Duty);
        double t = (temperatureC - below.Temperature) / (above.Temperature - below.Temperature);
        return SettingRanges.FanCurveDuty.Clamp(below.Duty + (above.Duty - below.Duty) * t);
    }
}

/// <summary>Per-power-mode fan selection saved by the user.</summary>
public sealed class FanSelectionByMode
{
    public string Quiet { get; set; } = nameof(FanMode.Auto);
    public string PowerSaving { get; set; } = nameof(FanMode.Auto);
    public string Entertainment { get; set; } = nameof(FanMode.Auto);
    public string Performance { get; set; } = nameof(FanMode.Auto);

    public FanMode Get(PowerMode mode) => mode switch
    {
        PowerMode.Quiet => Parse(Quiet),
        PowerMode.PowerSaving => Parse(PowerSaving),
        PowerMode.Entertainment => Parse(Entertainment),
        PowerMode.Performance => Parse(Performance),
        _ => FanMode.Auto,
    };

    public void Set(PowerMode mode, FanMode value)
    {
        switch (mode)
        {
            case PowerMode.Quiet: Quiet = value.ToString(); break;
            case PowerMode.PowerSaving: PowerSaving = value.ToString(); break;
            case PowerMode.Entertainment: Entertainment = value.ToString(); break;
            case PowerMode.Performance: Performance = value.ToString(); break;
        }
    }

    internal bool Normalize()
    {
        bool changed = false;
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
        {
            var value = Get(mode);
            string canonical = value.ToString();
            string? current = mode switch
            {
                PowerMode.Quiet => Quiet,
                PowerMode.PowerSaving => PowerSaving,
                PowerMode.Entertainment => Entertainment,
                PowerMode.Performance => Performance,
                _ => canonical,
            };
            if (string.Equals(current, canonical, StringComparison.Ordinal)) continue;
            Set(mode, value);
            changed = true;
        }
        return changed;
    }

    private static FanMode Parse(string? s) =>
        Enum.TryParse<FanMode>(s, true, out var m) && Enum.IsDefined(m) ? m : FanMode.Auto;
}
