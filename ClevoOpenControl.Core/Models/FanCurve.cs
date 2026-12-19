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
/// Editable 10-point fan curve for one fan. The firmware table is fixed at 10 levels
/// (10 up temperatures, 10 down temperatures, 10 up RPMs and 10 down RPMs), so more
/// breakpoints cannot be written to the EC. Evaluation uses monotone cubic Hermite
/// interpolation (PCHIP), which produces a smooth curve without overshoot between points.
/// The curve math lives in the portable Rust core (native/crates/coc-core).
/// </summary>
public sealed class FanCurve
{
    public const int PointCount = 10;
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
