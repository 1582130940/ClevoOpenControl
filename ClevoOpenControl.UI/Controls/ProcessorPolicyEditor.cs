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
    public string RangeTip { get; }
    public bool HasBattery { get; }
    public string AcLabel { get; }
    public string DcLabel { get; }
    public string Ac { get => _ac; set => SetText(ref _ac, value, nameof(Ac), nameof(AcPosition)); }
    public string Dc { get => _dc; set => SetText(ref _dc, value, nameof(Dc), nameof(DcPosition)); }
    public int LastPosition => Reading.Range?.LastPosition ?? 0;
    public double AcPosition { get => Position(Ac, Reading.Ac); set => MoveSlider(true, value); }
    public double DcPosition { get => Position(Dc, Reading.Dc); set => MoveSlider(false, value); }
    public event PropertyChangedEventHandler? PropertyChanged;

    public ProcessorPolicyEditor(ProcessorPolicyReading row, ProcessorCoreClassInfo? cls,
        ILocalizationService loc, ProcessorPolicyEditor? draft = null, bool singleClass = false,
        bool hasBattery = true)
    {
        Reading = row;
        if (draft?.Reading != row) draft = null;
        _ac = draft?.Ac ?? row.Ac?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
        _dc = draft?.Dc ?? row.Dc?.ToString(CultureInfo.InvariantCulture) ?? loc["Common.NotAvailable"];
        AcLabel = loc["PowerModeWindows.Ac"];
        DcLabel = loc["PowerModeWindows.Dc"];
        HasBattery = hasBattery;
        string cores = ClassLabel(loc, cls, singleClass);
        Caption = cls is { CoreCount: > 0, MaxMhz: > 0 } ? loc.Format("Power.Policy.Ceiling", cores, cls.MaxMhz) : cores;
        if (!row.Editable || row.Range is not { } range)
        {
            RangeTip = loc["Common.NotAvailable"];
            return;
        }
        string unit = row.Kind == ProcessorPolicyKind.MaxFrequency ? " MHz" : string.Empty;
        string unlimited = range.AllowUnlimited ? "0 / " : string.Empty;
        RangeTip = $"{unlimited}{range.Min}–{range.Max}{unit} · {loc.Format("Power.Policy.Step", range.Step)}";
    }

    public static string ClassLabel(ILocalizationService loc, ProcessorCoreClassInfo? cls, bool singleClass)
    {
        if (cls is null) return loc["Power.Policy.Processor"];
        if (cls.CoreCount <= 0) return singleClass ? loc["Power.Policy.Processor"] : loc.Format("Power.Policy.Class", cls.EfficiencyClass);
        return singleClass ? loc.Format("Power.Policy.Cores", cls.CoreCount)
            : cls.IsPerformanceClass ? loc.Format("Power.MaxFreq.Performance", cls.CoreCount)
            : cls.IsEfficiencyClass ? loc.Format("Power.MaxFreq.Efficiency", cls.CoreCount)
            : loc.Format("Power.MaxFreq.Class", cls.EfficiencyClass, cls.CoreCount);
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
            int dc = row.Dc!.Value;
            if (!Parse(editor.Ac, out int ac) || (editor.HasBattery && !Parse(editor.Dc, out dc)) || !row.Accepts(ac, dc)) return [];
            if (ac != row.Ac || dc != row.Dc) changes.Add(new(row, ac, dc));
        }
        return changes.ToArray();
    }
}
