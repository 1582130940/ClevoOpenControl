// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Globalization;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>One core class, with independent drafts for each power source.</summary>
public sealed class ProcessorPolicyEditor : INotifyPropertyChanged
{
    private string _ac, _dc;
    public ProcessorPolicyReading Reading { get; }
    public string Caption { get; }
    public string RangeLabel { get; }
    public string RangeTip { get; }
    public string AcLabel { get; }
    public string DcLabel { get; }
    public string Ac { get => _ac; set => SetText(ref _ac, value, nameof(Ac), nameof(AcPosition)); }
    public string Dc { get => _dc; set => SetText(ref _dc, value, nameof(Dc), nameof(DcPosition)); }
    public int LastPosition => Reading.Range?.LastPosition ?? 0;
    public double AcPosition { get => Position(Ac, Reading.Ac); set => MoveSlider(true, value); }
    public double DcPosition { get => Position(Dc, Reading.Dc); set => MoveSlider(false, value); }
    public event PropertyChangedEventHandler? PropertyChanged;

    public ProcessorPolicyEditor(ProcessorPolicyReading row, ProcessorCoreClassInfo? cls,
        ILocalizationService loc, ProcessorPolicyEditor? draft = null)
    {
        Reading = row;
        if (draft?.Reading != row) draft = null;
        _ac = draft?.Ac ?? row.Ac?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
        _dc = draft?.Dc ?? row.Dc?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
        AcLabel = loc["PowerModeWindows.Ac"];
        DcLabel = loc["PowerModeWindows.Dc"];
        Caption = loc.Format("Power.Policy.Class", row.EfficiencyClass);
        if (cls is { CoreCount: > 0 })
        {
            string maximum = cls.MaxMhz > 0 ? cls.MaxMhz.ToString(CultureInfo.InvariantCulture) : loc["Common.Dash"];
            if (cls.IsPerformanceClass || cls.IsEfficiencyClass)
                Caption = loc.Format(cls.IsPerformanceClass ? "Power.MaxFreq.Performance" : "Power.MaxFreq.Efficiency",
                    cls.CoreCount, maximum);
            else if (cls.MaxMhz > 0)
                Caption = loc.Format("Power.MaxFreq.Class", cls.EfficiencyClass, cls.CoreCount, maximum);
            else Caption += $" × {cls.CoreCount}";
        }
        if (!row.Editable || row.Range is not { } range)
        {
            RangeTip = RangeLabel = loc["Common.NotAvailable"];
            return;
        }
        string unit = row.Kind == ProcessorPolicyKind.MaxFrequency ? " MHz" : string.Empty;
        RangeLabel = $"{range.Min}–{range.Max}{unit}";
        if (range.AllowUnlimited) RangeLabel = $"0 / {RangeLabel}";
        RangeTip = $"{RangeLabel} · {loc.Format("Power.Policy.Step", range.Step)}";
        if (range.Step > 1) RangeLabel = RangeTip;
    }

    private static bool Parse(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private int Position(string text, int? original)
    {
        if (Reading.Range is not { } range) return 0;
        if (Parse(text, out int value) && range.PositionOf(value) is int position) return position;
        // A thumb position must never round or validate an invalid draft.
        return original is int before ? range.PositionOf(before) ?? 0 : 0;
    }

    private void MoveSlider(bool ac, double position)
    {
        if (!Reading.Editable || Reading.Range is not { } range || position < 0 ||
            position > range.LastPosition || position != Math.Truncate(position)) return;
        string text = range.ValueAt((int)position).ToString(CultureInfo.InvariantCulture);
        if (ac) Ac = text;
        else Dc = text;
    }

    private void SetText(ref string field, string value, string textProperty, string positionProperty)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new(textProperty));
        PropertyChanged?.Invoke(this, new(positionProperty));
    }

    // Apply a section as one transaction. Never broadcast a P-core draft to E-cores.
    public static ProcessorPolicyChange[] Changes(IEnumerable<ProcessorPolicyEditor> editors, ProcessorPolicyKind kind)
    {
        var changes = new List<ProcessorPolicyChange>();
        foreach (var editor in editors)
        {
            var row = editor.Reading;
            if (row.Kind != kind || !row.Editable) continue;
            if (!Parse(editor.Ac, out int ac) || !Parse(editor.Dc, out int dc) || !row.Accepts(ac, dc)) return [];
            if (ac != row.Ac || dc != row.Dc) changes.Add(new(row, ac, dc));
        }
        return changes.ToArray();
    }
}
