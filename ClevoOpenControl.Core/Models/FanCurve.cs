// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>One thermal point of a Clevo fan table. The EC table has exactly 10 levels per fan.</summary>
public sealed class FanCurvePoint
{
    public int Temperature { get; set; }
    public int Duty { get; set; } // percent, 0..100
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

    public List<FanCurvePoint> Points { get; set; } = CreateDefaultPoints();

    /// <summary>
    /// Built-in smooth template: 20% minimum keeps both fans spinning quietly and avoids the
    /// 0→30% step of the Control Center default; the middle ramp rises gradually and reaches
    /// 100% at 90°C so sustained loads get full airflow before the EC thermal limit.
    /// Layout derived from the upstream Clevo fan daemon curve (30% idle up to 45°C, 100% at
    /// 90°C) adapted to the firmware's 10 editable breakpoints.
    /// </summary>
    public static List<FanCurvePoint> CreateDefaultPoints() =>
        FanCurveNative.GetDefaultPoints(controlCenter: false).ToList();

    /// <summary>The legacy Control Center default 10-point table (used only as a firmware fallback).</summary>
    public static List<FanCurvePoint> CreateControlCenterDefaultPoints() =>
        FanCurveNative.GetDefaultPoints(controlCenter: true).ToList();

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
        return new FanCurve
        {
            Points = points.Select(p => p is null
                ? new FanCurvePoint()
                : new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty }).ToList(),
        };
    }

    /// <summary>
    /// Returns a sanitized copy following the firmware edit rules: temperatures 0–100°C and
    /// strictly increasing, duty 20–100% and non-decreasing, the final stage at 100%, and every
    /// stage at or above 90°C pinned to 100% so the EC table keeps a full-speed thermal guard.
    /// </summary>
    public FanCurve Normalized()
    {
        var source = Points ?? [];
        var points = new List<FanCurvePoint>(source.Count);
        foreach (var p in source)
        {
            points.Add(p is null
                ? new FanCurvePoint()
                : new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty });
        }
        return new FanCurve { Points = FanCurveNative.Normalize(points).ToList() };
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
        var points = new List<FanCurvePoint>(source.Count);
        foreach (var p in source)
        {
            if (p is not null)
                points.Add(new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty });
        }
        return FanCurveNative.Evaluate(points, temperatureC);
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
            Temperature = Math.Clamp(p.Temperature, 0, MaxTemperatureC),
            Duty = Math.Clamp(p.Duty, 0, 100),
        }).ToList();
        if (points[1].Temperature <= 0 ||
            points[2].Temperature <= points[1].Temperature ||
            points[2].Temperature > MaxTemperatureC)
            return null;
        if (points[0].Temperature > 0 && points[1].Temperature <= points[0].Temperature) return null;
        if (points[3].Temperature > 0 && points[2].Temperature >= points[3].Temperature) return null;
        if (points[2].Duty < points[1].Duty) return null;
        return new FanCurve { Points = points };
    }

    /// <summary>
    /// Compatibility preview evaluator for the legacy 4-point table. The firmware interpolates
    /// its 4 points directly; do not apply the 10-point PCHIP template rules or thermal guard.
    /// </summary>
    public double EvaluateLegacyLinear(double temperatureC)
    {
        var points = (Points ?? [])
            .Where(p => p is not null)
            .Select(p => new FanCurvePoint { Temperature = Math.Clamp(p.Temperature, 0, MaxTemperatureC), Duty = Math.Clamp(p.Duty, 0, 100) })
            .ToList();
        // A zero temperature on an endpoint is the EC's "not populated" marker; ignore it
        // when real curve points exist.
        var populated = points.Where(p => p.Temperature > 0).OrderBy(p => p.Temperature).ToList();
        if (populated.Count > 0) points = populated;
        else points = points.OrderBy(p => p.Temperature).ToList();
        if (points.Count == 0) return 0;
        if (temperatureC <= points[0].Temperature) return points[0].Duty;
        if (temperatureC >= points[^1].Temperature) return points[^1].Duty;
        for (int i = 1; i < points.Count; i++)
        {
            if (temperatureC > points[i].Temperature) continue;
            var a = points[i - 1];
            var b = points[i];
            int span = b.Temperature - a.Temperature;
            if (span <= 0) return b.Duty;
            double t = (temperatureC - a.Temperature) / span;
            return Math.Clamp(a.Duty + (b.Duty - a.Duty) * t, 0, 100);
        }
        return points[^1].Duty;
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
        PowerMode.Quiet => parse(Quiet),
        PowerMode.PowerSaving => parse(PowerSaving),
        PowerMode.Entertainment => parse(Entertainment),
        PowerMode.Performance => parse(Performance),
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

    private static FanMode parse(string? s) => Enum.TryParse<FanMode>(s, true, out var m) ? m : FanMode.Auto;
}
