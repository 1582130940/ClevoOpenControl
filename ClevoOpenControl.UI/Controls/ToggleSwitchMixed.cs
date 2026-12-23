// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Adds the WPF mixed/custom presentation to WinUI's sealed, bool-only ToggleSwitch.
/// The shared template's MixedStates group hides the knob/track and shows a centered dash.
/// </summary>
public sealed class ToggleSwitchMixed : DependencyObject
{
    public static readonly DependencyProperty IsMixedProperty = DependencyProperty.RegisterAttached(
        "IsMixed", typeof(bool), typeof(ToggleSwitchMixed),
        new PropertyMetadata(false, OnIsMixedChanged));

    public static bool GetIsMixed(DependencyObject element) => (bool)element.GetValue(IsMixedProperty);

    public static void SetIsMixed(DependencyObject element, bool value) => element.SetValue(IsMixedProperty, value);

    private static void OnIsMixedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleSwitch toggle) return;
        toggle.Loaded -= OnLoaded;
        toggle.Loaded += OnLoaded;
        if (toggle.IsLoaded) Apply(toggle);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Apply((ToggleSwitch)sender);

    private static void Apply(ToggleSwitch toggle) =>
        VisualStateManager.GoToState(toggle, GetIsMixed(toggle) ? "Mixed" : "NotMixed", false);
}
