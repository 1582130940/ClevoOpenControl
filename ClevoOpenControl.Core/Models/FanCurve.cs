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
    public static List<FanCurvePoint> CreateDefaultPoints()
    {
        int[] temps = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];
        int[] duties = [20, 22, 26, 32, 40, 50, 62, 75, 92, 100];
        return Enumerable.Range(0, PointCount)
            .Select(i => new FanCurvePoint { Temperature = temps[i], Duty = duties[i] })
            .ToList();
    }

    /// <summary>The legacy Control Center default 10-point table (used only as a firmware fallback).</summary>
    public static List<FanCurvePoint> CreateControlCenterDefaultPoints()
    {
        int[] temps = [35, 40, 45, 50, 60, 65, 70, 80, 90, 100];
        int[] duties = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];
        return Enumerable.Range(0, PointCount)
            .Select(i => new FanCurvePoint { Temperature = temps[i], Duty = duties[i] })
            .ToList();
    }

    /// <summary>True when this curve is the built-in smooth 10-point template.</summary>
    public bool IsBuiltInTemplate()
    {
        if (Points is null || Points.Count != PointCount || Points.Any(p => p is null)) return false;
        var template = CreateDefaultPoints();
        for (int i = 0; i < PointCount; i++)
        {
            if (Points[i] is null || Points[i].Temperature != template[i].Temperature || Points[i].Duty != template[i].Duty)
                return false;
        }
        return true;
    }

    /// <summary>True when this curve is still the untouched legacy Control Center default table.</summary>
    public bool IsControlCenterDefault()
    {
        if (Points is null || Points.Count != PointCount || Points.Any(p => p is null)) return false;
        var cc = CreateControlCenterDefaultPoints();
        for (int i = 0; i < PointCount; i++)
        {
            if (Points[i] is null || Points[i].Temperature != cc[i].Temperature || Points[i].Duty != cc[i].Duty)
                return false;
        }
        return true;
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
        var copy = Clone();
        int count = copy.Points.Count;
        int prevTemp = -1;
        int prevDuty = MinDutyPercent;
        for (int i = 0; i < count; i++)
        {
            var p = copy.Points[i];
            // Keep room for all remaining stages so ten strictly increasing values fit in 0–100°C.
            int maxAllowed = MaxTemperatureC - (count - 1 - i);
            int minAllowed = i == 0 ? 0 : prevTemp + 1;
            p.Temperature = Math.Clamp(p.Temperature, minAllowed, Math.Max(minAllowed, maxAllowed));
            prevTemp = p.Temperature;
            int duty = Math.Clamp(p.Duty, MinDutyPercent, 100);
            if (duty < prevDuty) duty = prevDuty;
            if (p.Temperature >= ThermalFullDutyC || i == count - 1) duty = 100;
            p.Duty = duty;
            prevDuty = duty;
        }
        return copy;
    }

    /// <summary>
    /// One-shot smoothing of interior duty values using a 1-2-1 kernel (endpoints kept).
    /// Runs a fixed number of passes so a single click produces the final curve.
    /// </summary>
    public void SmoothDuties(int passes = 5)
    {
        if (Points is null || Points.Count < 3) return;
        for (int i = 0; i < Points.Count; i++) Points[i] ??= new FanCurvePoint();
        passes = Math.Clamp(passes, 1, 8);
        for (int pass = 0; pass < passes; pass++)
        {
            var original = Points.Select(p => (double)p.Duty).ToArray();
            for (int i = 1; i < Points.Count - 1; i++)
            {
                double smoothed = original[i - 1] * 0.25 + original[i] * 0.5 + original[i + 1] * 0.25;
                Points[i].Duty = (int)Math.Round(smoothed);
                Points[i].Duty = Math.Clamp(Points[i].Duty, MinDutyPercent, 100);
            }
        }
    }

    /// <summary>
    /// Evaluates the smooth monotone curve at a temperature in °C. Uses PCHIP tangents so the
    /// result never overshoots the edited points, and applies the 20–100% floor plus a hard
    /// thermal guard (80% at 86°C, 100% at 90°C) regardless of the stored curve values.
    /// </summary>
    public double Evaluate(double temperatureC)
    {
        var source = Points ?? [];
        var ordered = source
            .Where(p => p is not null)
            .Select(p => new FanCurvePoint { Temperature = p.Temperature, Duty = Math.Clamp(p.Duty, MinDutyPercent, 100) })
            .OrderBy(p => p.Temperature)
            .ToList();

        // Merge duplicate temperatures.
        var unique = new List<FanCurvePoint>();
        foreach (var p in ordered)
        {
            if (unique.Count > 0 && unique[^1].Temperature == p.Temperature)
                unique[^1].Duty = (int)Math.Round((unique[^1].Duty + p.Duty) / 2.0);
            else
                unique.Add(p);
        }
        if (unique.Count == 0) return ApplyThermalGuard(temperatureC, MinDutyPercent);
        if (unique.Count == 1) return ApplyThermalGuard(temperatureC, unique[0].Duty);
        if (temperatureC <= unique[0].Temperature) return ApplyThermalGuard(temperatureC, unique[0].Duty);
        if (temperatureC >= unique[^1].Temperature) return ApplyThermalGuard(temperatureC, unique[^1].Duty);

        int n = unique.Count;
        double[] x = new double[n];
        double[] y = new double[n];
        for (int i = 0; i < n; i++) { x[i] = unique[i].Temperature; y[i] = unique[i].Duty; }

        double[] h = new double[n - 1];
        double[] delta = new double[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            h[i] = x[i + 1] - x[i];
            delta[i] = (y[i + 1] - y[i]) / h[i];
        }

        double[] m = new double[n];
        if (n == 2)
        {
            m[0] = m[1] = delta[0];
        }
        else
        {
            m[0] = EndpointSlope(h[0], h[1], delta[0], delta[1]);
            m[n - 1] = EndpointSlope(h[n - 2], h[n - 3], delta[n - 2], delta[n - 3]);
            for (int i = 1; i < n - 1; i++)
            {
                if (delta[i - 1] * delta[i] <= 0)
                {
                    m[i] = 0;
                }
                else
                {
                    double w1 = 2 * h[i] + h[i - 1];
                    double w2 = h[i] + 2 * h[i - 1];
                    m[i] = (w1 + w2) / (w1 / delta[i - 1] + w2 / delta[i]);
                }
            }
        }

        int k = 0;
        while (k < n - 2 && temperatureC > x[k + 1]) k++;
        double t = (temperatureC - x[k]) / h[k];
        double t2 = t * t;
        double t3 = t2 * t;
        double h00 = 2 * t3 - 3 * t2 + 1;
        double h10 = t3 - 2 * t2 + t;
        double h01 = -2 * t3 + 3 * t2;
        double h11 = t3 - t2;
        double value = h00 * y[k] + h10 * h[k] * m[k] + h01 * y[k + 1] + h11 * h[k] * m[k + 1];
        return ApplyThermalGuard(temperatureC, value);
    }

    private static double ApplyThermalGuard(double temperatureC, double duty)
    {
        duty = Math.Clamp(duty, MinDutyPercent, 100);
        if (temperatureC >= ThermalFullDutyC) return 100;
        if (temperatureC >= 86) duty = Math.Max(duty, 80);
        return Math.Clamp(duty, MinDutyPercent, 100);
    }

    private static double EndpointSlope(double h0, double h1, double d0, double d1)
    {
        double m = ((2 * h0 + h1) * d0 - h0 * d1) / (h0 + h1);
        if (Math.Sign(m) != Math.Sign(d0)) return 0;
        if (Math.Sign(d0) != Math.Sign(d1) && Math.Abs(m) > 3 * Math.Abs(d0)) return 3 * d0;
        return m;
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
