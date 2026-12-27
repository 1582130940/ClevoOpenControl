// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Background tray telemetry owned by the COC Core Service.
//!
//! The shell polls this snapshot instead of running the managed TelemetryService. Only
//! read-only samples are taken: DCHU power/fan mode and EC fan package, CPU temperature
//! and RAPL package power, CfgMgr32 discrete-GPU state and optional NVML temperature/power.

use coc_core::fan_rules::decode_fan_mode_bits;
use coc_core::power_rules::power_mode_from_hardware;

use crate::gpu_power::{GPU_D3_SLEEP, GPU_DISABLED, GPU_UNKNOWN};
use crate::State;

pub const TRAY_FLAG_HAS_DISCRETE_GPU: i32 = 1;
pub const TRAY_FLAG_HAS_NVIDIA_GPU: i32 = 2;
pub const TRAY_FLAG_CPU_DIRECT_SUPPORTED: i32 = 4;

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct TrayStatusData {
    pub power_mode: i32,
    pub fan_mode: i32,
    pub cpu_temp_c: Option<f64>,
    pub cpu_power_w: Option<f64>,
    pub gpu_state: i32,
    pub gpu_temp_c: Option<f64>,
    pub gpu_power_w: Option<f64>,
    pub fan1_rpm: i32,
    pub fan2_rpm: i32,
    pub fan3_rpm: i32,
    pub fan4_rpm: i32,
}

impl TrayStatusData {
    pub fn unavailable() -> Self {
        Self {
            power_mode: -1,
            fan_mode: -1,
            cpu_temp_c: None,
            cpu_power_w: None,
            gpu_state: GPU_UNKNOWN,
            gpu_temp_c: None,
            gpu_power_w: None,
            fan1_rpm: -1,
            fan2_rpm: -1,
            fan3_rpm: -1,
            fan4_rpm: -1,
        }
    }
}

pub fn sample(state: &State, cpu_vendor: i32, cpu_name: &str, flags: i32) -> TrayStatusData {
    let mut out = TrayStatusData::unavailable();
    if state.hardware_disabled {
        return out;
    }
    out.power_mode = read_power_mode(state).unwrap_or(-1);
    out.fan_mode = read_fan_mode(state).unwrap_or(-1);
    if cpu_vendor == 1 || cpu_vendor == 2 {
        let direct_supported = flags & TRAY_FLAG_CPU_DIRECT_SUPPORTED != 0;
        if let Some(temp) = state.cpu_temp.sample(&state.pawnio, cpu_vendor, cpu_name, direct_supported) {
            out.cpu_temp_c = Some(temp);
        }
        if let Some(power) = state.cpu_temp.sample_power(&state.pawnio, cpu_vendor, cpu_name, direct_supported) {
            out.cpu_power_w = Some(power);
        }
    }
    if let Some(fan) = state.fan.sample(&state.dchu, false) {
        out.fan1_rpm = fan.fan1_rpm;
        out.fan2_rpm = fan.fan2_rpm;
        out.fan3_rpm = fan.fan3_rpm;
        out.fan4_rpm = fan.fan4_rpm;
    }
    let states = if flags & TRAY_FLAG_HAS_DISCRETE_GPU != 0 {
        state.gpu_power.discrete_states()
    } else {
        Vec::new()
    };
    out.gpu_state = states.first().copied().unwrap_or(GPU_UNKNOWN);
    let sleeping = out.gpu_state == GPU_D3_SLEEP || out.gpu_state == GPU_DISABLED;
    if flags & TRAY_FLAG_HAS_NVIDIA_GPU != 0 && !sleeping {
        if let Some(nvidia) = state.nvml.sample() {
            out.gpu_temp_c = nvidia.temp_c;
            out.gpu_power_w = nvidia.power_w;
        }
    }
    out
}

fn read_power_mode(state: &State) -> Option<i32> {
    let (status, scratch) = state.dchu.read_settings(1, 1, 1).ok()?;
    if status != 4096 || scratch.is_empty() || scratch[0] > 3 {
        return None;
    }
    Some(power_mode_from_hardware(scratch[0] as i32))
}

fn read_fan_mode(state: &State) -> Option<i32> {
    if let Ok((status, scratch)) = state.dchu.get_buffer(13) {
        if status == 13 && scratch.len() >= 257 && scratch[0] == scratch[256] {
            if let Some(mode) = decode_fan_mode_bits(scratch[14]) {
                return Some(mode);
            }
        }
    }
    // A verified software-only schedule is live Custom control even when the D7 bitmap is zero.
    let schedule = state.fan_scheduler.status();
    if schedule.active && schedule.software {
        return Some(6);
    }
    // Never fall back to the saved page-4 slot: the tray must not display a saved mode as verified.
    None
}

/// Formats the IPC response fields. Temperatures and power use milli-units to avoid losing
/// fractional values; unavailable numeric fields are -1.
pub fn format_fields(data: &TrayStatusData) -> Vec<String> {
    fn milli(value: Option<f64>) -> String {
        value.map(|v| ((v * 1000.0).round() as i64).to_string()).unwrap_or_else(|| "-1".to_string())
    }
    vec![
        data.power_mode.to_string(),
        data.fan_mode.to_string(),
        milli(data.cpu_temp_c),
        milli(data.cpu_power_w),
        data.gpu_state.to_string(),
        milli(data.gpu_temp_c),
        milli(data.gpu_power_w),
        data.fan1_rpm.to_string(),
        data.fan2_rpm.to_string(),
        data.fan3_rpm.to_string(),
        data.fan4_rpm.to_string(),
    ]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fields_use_milli_units_and_negative_sentinels() {
        let mut data = TrayStatusData::unavailable();
        data.power_mode = 2;
        data.fan_mode = 6;
        data.cpu_temp_c = Some(61.5);
        data.cpu_power_w = Some(42.25);
        data.gpu_temp_c = Some(55.0);
        data.fan1_rpm = 2400;
        let fields = format_fields(&data);
        assert_eq!(fields.len(), 11);
        assert_eq!(fields[0], "2");
        assert_eq!(fields[1], "6");
        assert_eq!(fields[2], "61500");
        assert_eq!(fields[3], "42250");
        assert_eq!(fields[4], "0");
        assert_eq!(fields[5], "55000");
        assert_eq!(fields[6], "-1");
        assert_eq!(fields[7], "2400");
        assert_eq!(fields[8], "-1");
    }
}
