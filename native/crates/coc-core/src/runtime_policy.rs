// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Portable runtime policy decisions shared with the managed UI.
//!
//! The COC Core Service evaluates these rules for the background process and for UI
//! activity reports; the managed `RuntimePolicy` stays the offline fallback when
//! the core service is unavailable (for example in diagnostics or tests).

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RuntimePolicyInput {
    pub window_visible: bool,
    pub efficiency_enabled: bool,
    pub fan_work_active: bool,
    pub telemetry_idle: bool,
    pub app_foreground: bool,
    pub safe_mode: bool,
    pub startup_complete: bool,
    pub idle_time_ms: u64,
    pub since_last_trim_ms: u64,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RuntimePolicyPlan {
    pub background_throttle: bool,
    pub pause_telemetry: bool,
    pub trim_after_background: bool,
    pub trim_idle: bool,
}

pub const IDLE_TRIM_DELAY_MS: u64 = 60_000;
pub const IDLE_TRIM_INTERVAL_MS: u64 = 5 * 60_000;

pub fn should_throttle(
    window_visible: bool,
    efficiency_enabled: bool,
    fan_work_active: bool,
    safe_mode: bool,
) -> bool {
    efficiency_enabled && !safe_mode && !window_visible && !fan_work_active
}

/// Active cooling keeps normal scheduling (no EcoQoS throttle), but a hidden window still
/// releases its working set: fan pages fault back in as the scheduler touches them while the
/// destroyed UI pages stay out of memory.
pub fn should_trim_after_background(
    window_visible: bool,
    efficiency_enabled: bool,
    _fan_work_active: bool,
    telemetry_idle: bool,
    safe_mode: bool,
) -> bool {
    efficiency_enabled && !safe_mode && !window_visible && telemetry_idle
}

pub fn should_trim_idle(input: &RuntimePolicyInput) -> bool {
    let app_inactive = !input.window_visible || !input.app_foreground;
    input.efficiency_enabled
        && !input.safe_mode
        && input.startup_complete
        && input.telemetry_idle
        && app_inactive
        && input.idle_time_ms >= IDLE_TRIM_DELAY_MS
        && input.since_last_trim_ms >= IDLE_TRIM_INTERVAL_MS
}

pub fn evaluate(input: &RuntimePolicyInput) -> RuntimePolicyPlan {
    let background = should_throttle(
        input.window_visible,
        input.efficiency_enabled,
        input.fan_work_active,
        input.safe_mode,
    );
    RuntimePolicyPlan {
        background_throttle: background,
        pause_telemetry: !input.window_visible,
        trim_after_background: should_trim_after_background(
            input.window_visible,
            input.efficiency_enabled,
            input.fan_work_active,
            input.telemetry_idle,
            input.safe_mode,
        ),
        trim_idle: should_trim_idle(input),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn input(visible: bool, efficiency: bool, fan: bool, idle: bool, foreground: bool) -> RuntimePolicyInput {
        RuntimePolicyInput {
            window_visible: visible,
            efficiency_enabled: efficiency,
            fan_work_active: fan,
            telemetry_idle: idle,
            app_foreground: foreground,
            safe_mode: false,
            startup_complete: true,
            idle_time_ms: 120_000,
            since_last_trim_ms: 600_000,
        }
    }

    #[test]
    fn hidden_idle_app_throttles_and_pauses_telemetry() {
        let plan = evaluate(&input(false, true, false, true, false));
        assert!(plan.background_throttle);
        assert!(plan.pause_telemetry);
        assert!(plan.trim_after_background);
        assert!(plan.trim_idle);
    }

    #[test]
    fn active_fan_keeps_normal_scheduling_but_hidden_window_still_trims() {
        let fan = evaluate(&input(false, true, true, true, false));
        assert!(!fan.background_throttle);
        assert!(fan.pause_telemetry);
        assert!(fan.trim_after_background);
        assert!(fan.trim_idle);
        let visible = evaluate(&input(true, true, false, true, true));
        assert!(!visible.background_throttle);
        assert!(!visible.pause_telemetry);
        assert!(!visible.trim_after_background);
        let busy = evaluate(&input(false, true, true, false, false));
        assert!(!busy.background_throttle);
        assert!(!busy.trim_after_background);
        assert!(!busy.trim_idle);
    }

    #[test]
    fn telemetry_busy_or_recent_trim_defers_trimming() {
        let busy = evaluate(&input(false, true, false, false, false));
        assert!(busy.background_throttle);
        assert!(!busy.trim_after_background);
        assert!(!busy.trim_idle);
        let mut recent = input(false, true, false, true, false);
        recent.since_last_trim_ms = 1_000;
        assert!(!evaluate(&recent).trim_idle);
    }
}
