// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Stable C ABI consumed by ClevoOpenControl.Core through P/Invoke.
//! All buffers are caller-owned; no allocation crosses the boundary.

use coc_core::fan_curve;
use coc_protocol as protocol;
use coc_safety as safety;
use std::slice;

pub const ABI_VERSION: u32 = 3;
const MAX_POINTS: usize = 256;
const MAX_PACKET: usize = 256;

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct CocFanCurvePoint {
    pub temperature: i32,
    pub duty: i32,
}

impl From<CocFanCurvePoint> for fan_curve::FanCurvePoint {
    fn from(p: CocFanCurvePoint) -> Self {
        Self {
            temperature: p.temperature,
            duty: p.duty,
        }
    }
}

impl From<fan_curve::FanCurvePoint> for CocFanCurvePoint {
    fn from(p: fan_curve::FanCurvePoint) -> Self {
        Self {
            temperature: p.temperature,
            duty: p.duty,
        }
    }
}

unsafe fn input_slice<'a>(ptr: *const CocFanCurvePoint, count: i32) -> Option<&'a [CocFanCurvePoint]> {
    if count < 0 || count as usize > MAX_POINTS {
        return None;
    }
    if count == 0 {
        return Some(&[]);
    }
    if ptr.is_null() {
        return None;
    }
    Some(slice::from_raw_parts(ptr, count as usize))
}

unsafe fn output_slice<'a>(ptr: *mut CocFanCurvePoint, capacity: i32) -> Option<&'a mut [CocFanCurvePoint]> {
    if capacity < 0 || capacity as usize > MAX_POINTS {
        return None;
    }
    if capacity == 0 {
        return Some(&mut []);
    }
    if ptr.is_null() {
        return None;
    }
    Some(slice::from_raw_parts_mut(ptr, capacity as usize))
}

fn write_points(
    out: &mut [CocFanCurvePoint],
    points: &[fan_curve::FanCurvePoint],
) -> i32 {
    if out.len() < points.len() {
        return -1;
    }
    for (dst, src) in out.iter_mut().zip(points.iter()) {
        *dst = (*src).into();
    }
    points.len() as i32
}

#[no_mangle]
pub extern "C" fn coc_abi_version() -> u32 {
    ABI_VERSION
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_default(
    control_center: i32,
    out_points: *mut CocFanCurvePoint,
    capacity: i32,
) -> i32 {
    let Some(out) = output_slice(out_points, capacity) else {
        return -1;
    };
    let points = if control_center != 0 {
        fan_curve::control_center_default_points()
    } else {
        fan_curve::default_points()
    };
    write_points(out, &points)
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_normalize(
    points: *const CocFanCurvePoint,
    count: i32,
    out_points: *mut CocFanCurvePoint,
    capacity: i32,
) -> i32 {
    let Some(input) = input_slice(points, count) else {
        return -1;
    };
    let Some(out) = output_slice(out_points, capacity) else {
        return -1;
    };
    let owned: Vec<fan_curve::FanCurvePoint> = input.iter().copied().map(Into::into).collect();
    let normalized = fan_curve::normalized(&owned);
    write_points(out, &normalized)
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_evaluate(
    points: *const CocFanCurvePoint,
    count: i32,
    temperature_c: f64,
) -> f64 {
    let Some(input) = input_slice(points, count) else {
        return f64::NAN;
    };
    let owned: Vec<fan_curve::FanCurvePoint> = input.iter().copied().map(Into::into).collect();
    fan_curve::evaluate(&owned, temperature_c)
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_smooth(
    points: *mut CocFanCurvePoint,
    count: i32,
    passes: i32,
) -> i32 {
    if count < 0 || count as usize > MAX_POINTS {
        return -1;
    }
    if count == 0 {
        return 0;
    }
    if points.is_null() {
        return -1;
    }
    let slice = slice::from_raw_parts_mut(points, count as usize);
    let mut owned: Vec<fan_curve::FanCurvePoint> = slice.iter().copied().map(Into::into).collect();
    fan_curve::smooth_duties(&mut owned, passes);
    for (dst, src) in slice.iter_mut().zip(owned.iter()) {
        *dst = (*src).into();
    }
    0
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_is_builtin(
    points: *const CocFanCurvePoint,
    count: i32,
) -> i32 {
    let Some(input) = input_slice(points, count) else {
        return 0;
    };
    let owned: Vec<fan_curve::FanCurvePoint> = input.iter().copied().map(Into::into).collect();
    if fan_curve::is_built_in_template(&owned) {
        1
    } else {
        0
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_curve_is_cc_default(
    points: *const CocFanCurvePoint,
    count: i32,
) -> i32 {
    let Some(input) = input_slice(points, count) else {
        return 0;
    };
    let owned: Vec<fan_curve::FanCurvePoint> = input.iter().copied().map(Into::into).collect();
    if fan_curve::is_control_center_default(&owned) {
        1
    } else {
        0
    }
}

unsafe fn packet_slice<'a>(ptr: *const u8, len: i32) -> Option<&'a [u8]> {
    if len < 0 || len as usize > MAX_PACKET {
        return None;
    }
    if len == 0 {
        return Some(&[]);
    }
    if ptr.is_null() {
        return None;
    }
    Some(slice::from_raw_parts(ptr, len as usize))
}

unsafe fn optional_packet<'a>(ptr: *const u8, len: i32) -> Option<Option<&'a [u8]>> {
    if ptr.is_null() {
        return Some(None);
    }
    packet_slice(ptr, len).map(Some)
}

#[no_mangle]
pub extern "C" fn coc_dchu_validate_app_range(page: i32, offset: i32, length: i32) -> i32 {
    if protocol::validate_app_range(page, offset, length) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_dchu_validate_linear_range(address: i32, length: i32) -> i32 {
    if protocol::validate_linear_range(address, length) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_dchu_validate_set_data(cmd: i32, payload: *const u8, length: i32) -> i32 {
    let Some(bytes) = packet_slice(payload, length) else {
        return 0;
    };
    if protocol::validate_set_data(cmd, bytes, length) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_dchu_is_allowed_package(sub_command: i32) -> i32 {
    if protocol::is_allowed_package(sub_command) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_dchu_is_mutating_package(sub_command: i32) -> i32 {
    if protocol::is_mutating_package(sub_command) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_dchu_package_duplicate_window(sub_command: i32) -> i32 {
    protocol::package_duplicate_window(sub_command)
}

#[no_mangle]
pub unsafe extern "C" fn coc_dchu_validate_fan_table_pair(data: *const u8, len: i32) -> i32 {
    let Some(bytes) = packet_slice(data, len) else {
        return 0;
    };
    if protocol::validate_fan_table_pair(bytes) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_dchu_validate_package_input(
    sub_command: i32,
    input: *const u8,
    len: i32,
) -> i32 {
    let Some(optional) = optional_packet(input, len) else {
        return 0;
    };
    if protocol::validate_package_input(sub_command, optional) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_dchu_is_ec_version_request(payload: *const u8, len: i32) -> i32 {
    let Some(bytes) = packet_slice(payload, len) else {
        return 0;
    };
    if protocol::is_ec_version_request(bytes) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_dchu_hash_payload(seed: i32, data: *const u8, len: i32) -> u32 {
    let Some(bytes) = packet_slice(data, len) else {
        return 0;
    };
    protocol::hash_payload(seed, bytes, len)
}


#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct CocFanFilterState {
    pub has_smoothed: i32,
    pub smoothed: f64,
    pub slope: f64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct CocFanHysteresisState {
    pub has_anchor: i32,
    pub anchor: f64,
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_filter_update(
    raw_c: f64,
    dt_seconds: f64,
    state: *mut CocFanFilterState,
) -> f64 {
    let Some(state) = state.as_mut() else {
        return f64::NAN;
    };
    let mut rust_state = safety::FilterState {
        has_smoothed: state.has_smoothed != 0,
        smoothed: state.smoothed,
        slope: state.slope,
    };
    let result = safety::filter_update(raw_c, dt_seconds, &mut rust_state);
    state.has_smoothed = if rust_state.has_smoothed { 1 } else { 0 };
    state.smoothed = rust_state.smoothed;
    state.slope = rust_state.slope;
    result
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_hysteresis(
    temperature_c: f64,
    state: *mut CocFanHysteresisState,
) -> f64 {
    let Some(state) = state.as_mut() else {
        return f64::NAN;
    };
    let mut rust_state = safety::HysteresisState {
        has_anchor: state.has_anchor != 0,
        anchor: state.anchor,
    };
    let result = safety::apply_hysteresis(temperature_c, &mut rust_state);
    state.has_anchor = if rust_state.has_anchor { 1 } else { 0 };
    state.anchor = rust_state.anchor;
    result
}

#[no_mangle]
pub extern "C" fn coc_fan_prediction_offset(slope: f64) -> f64 {
    safety::prediction_offset(slope)
}

#[no_mangle]
pub extern "C" fn coc_fan_thermal_guard(duty: f64, max_temp: f64) -> f64 {
    safety::thermal_guard(duty, max_temp)
}

#[no_mangle]
pub extern "C" fn coc_fan_target_with_deadband(
    previous_target: f64,
    new_target: f64,
    max_temp: f64,
) -> f64 {
    safety::target_with_deadband(previous_target, new_target, max_temp)
}

#[no_mangle]
pub extern "C" fn coc_fan_slew_duty(
    current: f64,
    target: f64,
    dt_seconds: f64,
    cpu_slope: f64,
    gpu_slope: f64,
    max_temp: f64,
) -> f64 {
    safety::slew_duty(current, target, dt_seconds, cpu_slope, gpu_slope, max_temp)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn protocol_abi_round_trip() {
        assert_eq!(coc_dchu_validate_app_range(15, 255, 1), 1);
        assert_eq!(coc_dchu_validate_linear_range(4096, 1), 0);
        assert_eq!(coc_dchu_package_duplicate_window(41), 300);
        assert_eq!(coc_dchu_is_allowed_package(41), 1);
        let mut req = [0u8; 256];
        req[0] = 1;
        req[1] = 1;
        req[6] = 222;
        assert_eq!(unsafe { coc_dchu_is_ec_version_request(req.as_ptr(), 256) }, 1);
        let mut cam = [1u8, 0, 0, 0];
        assert_eq!(unsafe { coc_dchu_validate_set_data(34, cam.as_mut_ptr(), 4) }, 1);
        assert_eq!(unsafe { coc_dchu_hash_payload(7, cam.as_ptr(), 4) }, protocol::hash_payload(7, &cam, 4));
    }


    #[test]
    fn safety_abi_round_trip() {
        let mut st = CocFanFilterState::default();
        let v = unsafe { coc_fan_filter_update(50.0, 1.0, &mut st) };
        assert_eq!(v, 50.0);
        let v2 = unsafe { coc_fan_filter_update(60.0, 1.0, &mut st) };
        assert!((v2 - 54.5).abs() < 1e-12);
        let mut h = CocFanHysteresisState::default();
        assert_eq!(unsafe { coc_fan_hysteresis(70.0, &mut h) }, 70.0);
        assert_eq!(unsafe { coc_fan_hysteresis(66.5, &mut h) }, 70.0);
        assert_eq!(coc_fan_thermal_guard(30.0, 92.0), 100.0);
        assert_eq!(coc_fan_prediction_offset(0.4), 0.0);
        assert_eq!(coc_fan_target_with_deadband(50.0, 51.0, 60.0), 50.0);
        assert_eq!(coc_fan_slew_duty(20.0, 100.0, 1.0, 0.0, 0.0, 60.0), 45.0);
    }

    #[test]
    fn abi_round_trip_default_and_evaluate() {
        let mut buf = [CocFanCurvePoint { temperature: 0, duty: 0 }; 10];
        let n = unsafe { coc_fan_curve_default(0, buf.as_mut_ptr(), buf.len() as i32) };
        assert_eq!(n, 10);
        assert_eq!(unsafe { coc_fan_curve_is_builtin(buf.as_ptr(), n) }, 1);
        assert_eq!(unsafe { coc_fan_curve_is_cc_default(buf.as_ptr(), n) }, 0);
        let v = unsafe { coc_fan_curve_evaluate(buf.as_ptr(), n, 90.0) };
        assert_eq!(v, 100.0);
    }

    #[test]
    fn abi_rejects_bad_pointers_and_lengths() {
        assert_eq!(unsafe { coc_fan_curve_evaluate(std::ptr::null(), 10, 50.0) }.is_nan(), true);
        assert_eq!(unsafe { coc_fan_curve_evaluate(std::ptr::null(), -1, 50.0) }.is_nan(), true);
        let mut buf = [CocFanCurvePoint { temperature: 0, duty: 0 }; 2];
        assert_eq!(unsafe { coc_fan_curve_default(0, buf.as_mut_ptr(), 2) }, -1);
    }
}
