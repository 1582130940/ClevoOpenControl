// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>One thermal point of a Clevo fan table. 10 points per fan.</summary>
public sealed class FanCurvePoint
{
    public int Temperature { get; set; }
    public int Duty { get; set; } // percent, 0..100
}

/// <summary>Editable fan curve for one fan.</summary>
public sealed class FanCurve
{
    public const int PointCount = 10;

    public List<FanCurvePoint> Points { get; set; } = CreateDefaultPoints();

    public static List<FanCurvePoint> CreateDefaultPoints()
    {
        int[] temps = [35, 40, 45, 50, 60, 65, 70, 80, 90, 100];
        int[] duties = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];
        return Enumerable.Range(0, PointCount)
            .Select(i => new FanCurvePoint { Temperature = temps[i], Duty = duties[i] })
            .ToList();
    }

    public FanCurve Clone() => new()
    {
        Points = Points.Select(p => new FanCurvePoint { Temperature = p.Temperature, Duty = p.Duty }).ToList(),
    };
}

/// <summary>Per-power-mode fan selection saved by the user.</summary>
public sealed class FanSelectionByMode
{
    public string Quiet { get; set; } = nameof(FanMode.Auto);
    public string Entertainment { get; set; } = nameof(FanMode.Auto);
    public string Performance { get; set; } = nameof(FanMode.Auto);

    public FanMode Get(PowerMode mode) => mode switch
    {
        PowerMode.Quiet => parse(Quiet),
        PowerMode.Entertainment => parse(Entertainment),
        PowerMode.Performance => parse(Performance),
        _ => FanMode.Auto,
    };

    public void Set(PowerMode mode, FanMode value)
    {
        switch (mode)
        {
            case PowerMode.Quiet: Quiet = value.ToString(); break;
            case PowerMode.Entertainment: Entertainment = value.ToString(); break;
            case PowerMode.Performance: Performance = value.ToString(); break;
        }
    }

    private static FanMode parse(string? s) => Enum.TryParse<FanMode>(s, true, out var m) ? m : FanMode.Auto;
}
