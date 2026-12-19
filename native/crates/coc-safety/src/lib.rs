// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure fan control safety math shared with the managed scheduler.
//!
//! Mirrors the asymmetric temperature filter, hysteresis, slope prediction, thermal guard,
//! target deadband and slew limiting rules. Hardware I/O stays in C#.

pub const TEMP_ATTACK_ALPHA: f64 = 0.45;
pub const TEMP_RELEASE_ALPHA: f64 = 0.15;
pub const MAX_SLOPE_C_PER_SECOND: f64 = 6.0;
pub const PREDICTION_SECONDS: f64 = 0.5;
pub const PREDICTION_MIN_SLOPE_C_PER_SECOND: f64 = 0.5;
pub const HYSTERESIS_BAND_C: f64 = 4.0;
pub const TARGET_DUTY_DEADBAND_PERCENT: f64 = 2.5;

#[derive(Clone, Copy, Debug, Default)]
pub struct FilterState {
    pub has_smoothed: bool,
    pub smoothed: f64,
    pub slope: f64,
}

#[derive(Clone, Copy, Debug, Default)]
pub struct HysteresisState {
    pub has_anchor: bool,
    pub anchor: f64,
}

/// Asymmetric temperature smoothing with slope estimation.
pub fn filter_update(raw_c: f64, dt_seconds: f64, state: &mut FilterState) -> f64 {
    if !state.has_smoothed {
        state.has_smoothed = true;
        state.smoothed = raw_c;
        state.slope = 0.0;
        return raw_c;
    }
    let previous = state.smoothed;
    let alpha = if raw_c > previous {
        TEMP_ATTACK_ALPHA
    } else {
        TEMP_RELEASE_ALPHA
    };
    let next = previous + alpha * (raw_c - previous);
    state.smoothed = next;
    if dt_seconds > 0.05 {
        let instant = ((next - previous) / dt_seconds)
            .clamp(-MAX_SLOPE_C_PER_SECOND, MAX_SLOPE_C_PER_SECOND);
        state.slope = state.slope * 0.6 + instant * 0.4;
        if raw_c <= previous && state.slope > 0.0 {
            state.slope = 0.0;
        }
    }
    next
}

/// Hysteresis anchor: track rising temperature immediately, release after a 4 C drop.
pub fn apply_hysteresis(temperature_c: f64, state: &mut HysteresisState) -> f64 {
    if !state.has_anchor || temperature_c > state.anchor {
        state.has_anchor = true;
        state.anchor = temperature_c;
    } else if temperature_c <= state.anchor - HYSTERESIS_BAND_C {
        state.anchor = temperature_c;
    }
    state.anchor
}

/// Sustained positive slope adds a small prediction offset to the curve evaluation temperature.
pub fn prediction_offset(slope: f64) -> f64 {
    if slope >= PREDICTION_MIN_SLOPE_C_PER_SECOND {
        slope.min(MAX_SLOPE_C_PER_SECOND) * PREDICTION_SECONDS
    } else {
        0.0
    }
}

/// Hard thermal guard applied on top of any user curve.
pub fn thermal_guard(duty: f64, max_temp: f64) -> f64 {
    let mut cur = duty.clamp(0.0, 100.0);
    if max_temp >= 92.0 {
        return 100.0;
    }
    if max_temp >= 86.0 {
        cur = cur.max(80.0);
    }
    cur.clamp(0.0, 100.0)
}

/// Deadband for duty targets; thermal guard steps bypass the deadband.
pub fn target_with_deadband(previous_target: f64, new_target: f64, max_temp: f64) -> f64 {
    if max_temp >= 86.0 || (new_target - previous_target).abs() >= TARGET_DUTY_DEADBAND_PERCENT {
        new_target
    } else {
        previous_target
    }
}

/// Slew-limited duty update (percent per second) for one fan channel.
pub fn slew_duty(
    current: f64,
    target: f64,
    dt_seconds: f64,
    cpu_slope: f64,
    gpu_slope: f64,
    max_temp: f64,
) -> f64 {
    let rising_slope = 0.0_f64.max(cpu_slope.max(gpu_slope));
    let up_rate = 25.0 + 20.0_f64.min(rising_slope * 8.0);
    let down_rate = if max_temp >= 80.0 { 2.5 } else { 4.5 };
    let guard_active = max_temp >= 86.0;
    let diff = target - current;
    let rate = if diff > 0.0 {
        if guard_active {
            60.0_f64.max(up_rate)
        } else {
            up_rate
        }
    } else {
        down_rate
    };
    let max_step = rate * dt_seconds;
    (current + diff.clamp(-max_step, max_step)).clamp(0.0, 100.0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn filter_tracks_rising_faster_and_clamps_slope() {
        let mut state = FilterState::default();
        assert_eq!(filter_update(50.0, 1.0, &mut state), 50.0);
        assert_eq!(state.slope, 0.0);
        let next = filter_update(60.0, 1.0, &mut state);
        assert!((next - 54.5).abs() < 1e-12);
        assert!(state.slope > 0.0);
        // Falling readings drop a positive prediction slope.
        let falling = filter_update(40.0, 1.0, &mut state);
        assert!(falling < 54.5);
        assert_eq!(state.slope, 0.0);
    }

    #[test]
    fn hysteresis_releases_only_after_four_degrees() {
        let mut state = HysteresisState::default();
        assert_eq!(apply_hysteresis(70.0, &mut state), 70.0);
        assert_eq!(apply_hysteresis(66.5, &mut state), 70.0);
        assert_eq!(apply_hysteresis(66.0, &mut state), 66.0);
        assert_eq!(apply_hysteresis(75.0, &mut state), 75.0);
    }

    #[test]
    fn thermal_guard_and_deadband() {
        assert_eq!(thermal_guard(100.0, 70.0), 100.0);
        assert_eq!(thermal_guard(30.0, 86.0), 80.0);
        assert_eq!(thermal_guard(30.0, 92.0), 100.0);
        assert_eq!(target_with_deadband(50.0, 51.5, 60.0), 50.0);
        assert_eq!(target_with_deadband(50.0, 53.0, 60.0), 53.0);
        assert_eq!(target_with_deadband(50.0, 51.0, 86.0), 51.0);
    }

    #[test]
    fn slew_limits_rise_and_fall() {
        // At rest: up rate 25 %/s, down rate 4.5 %/s.
        let up = slew_duty(20.0, 100.0, 1.0, 0.0, 0.0, 60.0);
        assert_eq!(up, 45.0);
        let down = slew_duty(100.0, 20.0, 1.0, 0.0, 0.0, 60.0);
        assert_eq!(down, 95.5);
        // Guard active jumps at least 60 %/s.
        let guard = slew_duty(20.0, 100.0, 1.0, 0.0, 0.0, 90.0);
        assert_eq!(guard, 80.0);
        // Higher sustained slope increases the up rate up to 45 %/s.
        let fast = slew_duty(20.0, 100.0, 1.0, 5.0, 0.0, 60.0);
        assert_eq!(fast, 65.0);
    }
}
