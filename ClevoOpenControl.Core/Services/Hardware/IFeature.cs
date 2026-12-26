// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Uniform contract for one capability-gated hardware feature: whether it is supported,
/// which states the firmware exposes and how to read or change the current state.
/// </summary>
public interface IFeature<TState> where TState : struct
{
    bool IsSupported { get; }
    IReadOnlyList<TState> GetAllStates();
    bool TryGetState(out TState state);
    PowerWriteResult SetState(TState state);
}
