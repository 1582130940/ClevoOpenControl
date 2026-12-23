// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClevoOpenControl.Controls;

/// <summary>
/// One labeled maximum-frequency slider row. The maximum value comes from the processor
/// class detected at probe time; 0 means unlimited.
/// </summary>
public partial class FrequencyLimitRow : UserControl
{
    private bool _loading;
    private int _maxMhz = 100;

    public event EventHandler? ApplyRequested;

    public FrequencyLimitRow()
    {
        InitializeComponent();
    }

    public int MaxMhz => _maxMhz;

    public int ValueMhz => (int)Math.Round(ValueSlider.Value);

    public void Configure(string title, string applyText, int maxMhz)
    {
        RowTitle.Text = title;
        ApplyButton.Content = applyText;
        _maxMhz = Math.Clamp(maxMhz, 100, 64000);
        ValueSlider.Maximum = _maxMhz;
        ValueSlider.StepFrequency = 100;
        ValueSlider.SmallChange = 100;
        ValueSlider.LargeChange = Math.Max(500, (_maxMhz / 10 / 100) * 100);
        ValueBox.MaxLength = Math.Max(4, _maxMhz.ToString(CultureInfo.InvariantCulture).Length);
    }

    public void SetValue(int mhz)
    {
        mhz = Normalize(mhz);
        _loading = true;
        try
        {
            ValueSlider.Value = mhz;
            ValueBox.Text = mhz.ToString(CultureInfo.InvariantCulture);
        }
        finally { _loading = false; }
    }

    private int Normalize(int mhz)
    {
        if (mhz <= 0) return 0;
        return Math.Clamp(mhz, 100, _maxMhz);
    }

    private void ValueSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading || ValueBox is null) return;
        ValueBox.Text = $"{Math.Round(e.NewValue):0}";
    }

    private void ValueBox_LostFocus(object sender, RoutedEventArgs e) => CommitBox();

    private void ValueBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        CommitBox();
        e.Handled = true;
    }

    private void CommitBox()
    {
        if (ValueBox is null) return;
        if (int.TryParse(ValueBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            SetValue(Normalize(value));
        }
        else
        {
            ValueBox.Text = $"{Math.Round(ValueSlider.Value):0}";
        }
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        CommitBox();
        ApplyRequested?.Invoke(this, EventArgs.Empty);
    }
}
