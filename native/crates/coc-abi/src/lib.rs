// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Stable C ABI consumed by ClevoOpenControl.Core through P/Invoke.
//! All buffers are caller-owned; no allocation crosses the boundary.

use coc_core::battery_rules;
use coc_core::cleanup_rules;
use coc_core::display_rules;
use coc_core::fan_curve;
use coc_core::gpu_rules;
use coc_core::hardware_rules;
use coc_core::fan_rules;
use coc_core::fan_telemetry;
use coc_core::fan_table;
use coc_core::legacy_fan;
use coc_core::lighting_rules;
use coc_core::nvidia_rules;
use coc_core::power_rules;
use coc_core::trend_codec;
use coc_core::update_rules;
use coc_protocol as protocol;
use coc_safety as safety;
use coc_win32 as win32;
use std::mem::align_of;
use std::slice;

pub const ABI_VERSION: u32 = 22;
const MAX_POINTS: usize = 256;
const MAX_PACKET: usize = 256;
const MAX_DISPLAY_MODES: usize = 4096;
const MAX_TREND_POINTS: usize = 1_000_000;
const MAX_TREND_BYTES: usize = 64 * 1024 * 1024;
const MAX_TEXT_BYTES: usize = 4 * 1024 * 1024;

fn aligned<T>(ptr: *const T) -> bool {
    (ptr as usize) % align_of::<T>() == 0
}

fn aligned_i32(ptr: *const i32) -> bool {
    !ptr.is_null() && aligned(ptr)
}

unsafe fn aligned_mut<'a, T>(ptr: *mut T) -> Option<&'a mut T> {
    if ptr.is_null() || !aligned(ptr as *const T) {
        return None;
    }
    Some(&mut *ptr)
}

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
    if ptr.is_null() || !aligned(ptr) {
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
    if ptr.is_null() || !aligned(ptr as *const CocFanCurvePoint) {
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
pub extern "C" fn coc_process_set_background(background: i32) -> i32 {
    if win32::set_background(background != 0) {
        0
    } else {
        -1
    }
}

#[no_mangle]
pub extern "C" fn coc_process_trim_working_set() -> i32 {
    if win32::trim_working_set() {
        0
    } else {
        -1
    }
}

#[no_mangle]
pub extern "C" fn coc_system_idle_time_ms() -> u64 {
    win32::idle_time_ms()
}

#[no_mangle]
pub extern "C" fn coc_system_on_ac_power() -> i32 {
    match win32::is_on_ac_power() {
        Some(true) => 1,
        Some(false) => 0,
        None => -1,
    }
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
    if points.is_null() || !aligned(points as *const CocFanCurvePoint) {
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
pub extern "C" fn coc_dchu_is_allowed_get_integer(cmd: i32) -> i32 {
    if protocol::is_allowed_get_integer(cmd) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_dchu_is_allowed_get_buffer(cmd: i32) -> i32 {
    if protocol::is_allowed_get_buffer(cmd) { 1 } else { 0 }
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
    let Some(state) = aligned_mut(state) else {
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
    let Some(state) = aligned_mut(state) else {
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


#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct CocTrendPoint {
    pub timestamp_binary: i64,
    pub cpu_temperature: f64,
    pub gpu_temperature: f64,
    pub cpu_power: f64,
    pub gpu_power: f64,
    pub battery_percent: f64,
    pub battery_charge: f64,
    pub battery_discharge: f64,
    pub cpu_fan: i32,
    pub gpu_fan: i32,
    pub cpu_ia_power: f64,
    pub cpu_gt_power: f64,
    pub cpu_dram_power: f64,
    pub gpu_aux_power: f64,
    pub pch_temperature: f64,
    pub gpu_hotspot_temperature: f64,
    pub gpu_memory_temperature: f64,
    pub memory_temperature: f64,
    pub disk_temperature: f64,
    pub gpu_fan2: i32,
    pub system_fan: i32,
}

impl From<CocTrendPoint> for trend_codec::TrendPoint {
    fn from(p: CocTrendPoint) -> Self {
        Self {
            timestamp_binary: p.timestamp_binary,
            cpu_temperature: p.cpu_temperature,
            gpu_temperature: p.gpu_temperature,
            cpu_power: p.cpu_power,
            gpu_power: p.gpu_power,
            battery_percent: p.battery_percent,
            battery_charge: p.battery_charge,
            battery_discharge: p.battery_discharge,
            cpu_fan: p.cpu_fan,
            gpu_fan: p.gpu_fan,
            cpu_ia_power: p.cpu_ia_power,
            cpu_gt_power: p.cpu_gt_power,
            cpu_dram_power: p.cpu_dram_power,
            gpu_aux_power: p.gpu_aux_power,
            pch_temperature: p.pch_temperature,
            gpu_hotspot_temperature: p.gpu_hotspot_temperature,
            gpu_memory_temperature: p.gpu_memory_temperature,
            memory_temperature: p.memory_temperature,
            disk_temperature: p.disk_temperature,
            gpu_fan2: p.gpu_fan2,
            system_fan: p.system_fan,
        }
    }
}

impl From<trend_codec::TrendPoint> for CocTrendPoint {
    fn from(p: trend_codec::TrendPoint) -> Self {
        Self {
            timestamp_binary: p.timestamp_binary,
            cpu_temperature: p.cpu_temperature,
            gpu_temperature: p.gpu_temperature,
            cpu_power: p.cpu_power,
            gpu_power: p.gpu_power,
            battery_percent: p.battery_percent,
            battery_charge: p.battery_charge,
            battery_discharge: p.battery_discharge,
            cpu_fan: p.cpu_fan,
            gpu_fan: p.gpu_fan,
            cpu_ia_power: p.cpu_ia_power,
            cpu_gt_power: p.cpu_gt_power,
            cpu_dram_power: p.cpu_dram_power,
            gpu_aux_power: p.gpu_aux_power,
            pch_temperature: p.pch_temperature,
            gpu_hotspot_temperature: p.gpu_hotspot_temperature,
            gpu_memory_temperature: p.gpu_memory_temperature,
            memory_temperature: p.memory_temperature,
            disk_temperature: p.disk_temperature,
            gpu_fan2: p.gpu_fan2,
            system_fan: p.system_fan,
        }
    }
}

unsafe fn trend_point_slice<'a>(
    ptr: *const CocTrendPoint,
    count: i32,
) -> Option<&'a [CocTrendPoint]> {
    if count < 0 || count as usize > MAX_TREND_POINTS {
        return None;
    }
    if count == 0 {
        return Some(&[]);
    }
    if ptr.is_null() || !aligned(ptr) {
        return None;
    }
    Some(slice::from_raw_parts(ptr, count as usize))
}

unsafe fn trend_out_slice<'a>(
    ptr: *mut CocTrendPoint,
    capacity: i32,
) -> Option<&'a mut [CocTrendPoint]> {
    if capacity < 0 || capacity as usize > MAX_TREND_POINTS {
        return None;
    }
    if capacity == 0 {
        return Some(&mut []);
    }
    if ptr.is_null() || !aligned(ptr as *const CocTrendPoint) {
        return None;
    }
    Some(slice::from_raw_parts_mut(ptr, capacity as usize))
}

unsafe fn trend_bytes<'a>(ptr: *const u8, len: i32) -> Option<&'a [u8]> {
    if len < 0 || len as usize > MAX_TREND_BYTES {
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

#[no_mangle]
pub unsafe extern "C" fn coc_fan_table_is_valid(data: *const u8, len: i32) -> i32 {
    if len <= 0 || len as usize > MAX_TREND_BYTES || data.is_null() {
        return 0;
    }
    let bytes = slice::from_raw_parts(data, len as usize);
    if fan_table::is_valid_table(bytes) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_table_decode(
    table: *const u8,
    len: i32,
    out_temperatures: *mut i32,
    out_duties: *mut i32,
) -> i32 {
    if table.is_null()
        || !aligned_i32(out_temperatures)
        || !aligned_i32(out_duties)
        || len < 0
    {
        return -1;
    }
    if len as usize > MAX_TREND_BYTES {
        return -1;
    }
    let bytes = slice::from_raw_parts(table, len as usize);
    let Some((temperatures, duties)) = fan_table::decode_curve(bytes) else {
        return -1;
    };
    let out_temps = slice::from_raw_parts_mut(out_temperatures, fan_table::POINT_COUNT);
    let out_duties = slice::from_raw_parts_mut(out_duties, fan_table::POINT_COUNT);
    out_temps.copy_from_slice(&temperatures);
    out_duties.copy_from_slice(&duties);
    0
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_table_apply_curve(
    table: *mut u8,
    len: i32,
    fan_index: i32,
    power_mode_id: i32,
    temperatures: *const i32,
    duties: *const i32,
) -> i32 {
    if table.is_null()
        || !aligned_i32(temperatures)
        || !aligned_i32(duties)
        || len < 0
    {
        return -1;
    }
    if len as usize > MAX_TREND_BYTES {
        return -1;
    }
    let table_bytes = slice::from_raw_parts_mut(table, len as usize);
    let temp_slice = slice::from_raw_parts(temperatures, fan_table::POINT_COUNT);
    let duty_slice = slice::from_raw_parts(duties, fan_table::POINT_COUNT);
    let mut temps = [0_i32; fan_table::POINT_COUNT];
    let mut duty_values = [0_i32; fan_table::POINT_COUNT];
    temps.copy_from_slice(temp_slice);
    duty_values.copy_from_slice(duty_slice);
    fan_table::apply_curve(table_bytes, fan_index, power_mode_id, &temps, &duty_values)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_mode_allowed(power_mode: i32, fan_mode: i32) -> i32 {
    if fan_rules::is_fan_mode_allowed(power_mode, fan_mode) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_decode_mode_bits(bits: u8) -> i32 {
    fan_rules::decode_fan_mode_bits(bits).unwrap_or(-1)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_mode_accepted(wanted: i32, live: i32) -> i32 {
    if fan_rules::is_fan_mode_accepted(wanted, live) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_mode_from_slot(value: i32) -> i32 {
    fan_rules::fan_mode_from_slot(value).unwrap_or(-1)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_mode_slot_value(fan_mode: i32) -> i32 {
    fan_rules::fan_mode_slot_value(fan_mode)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_slot_index(power_mode: i32) -> i32 {
    fan_rules::fan_slot_index(power_mode)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_slot_mask(channel_mask: i32, fan_count: i32) -> i32 {
    fan_rules::fan_slot_selection_mask(channel_mask, fan_count)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_percent_raw(percent: i32) -> i32 {
    fan_rules::percent_to_raw(percent)
}

#[no_mangle]
pub unsafe extern "C" fn coc_fan_rule_duty_packet(
    slot: i32,
    percent: i32,
    out: *mut u8,
    len: i32,
) -> i32 {
    if out.is_null() || len < 0 || len > 256 {
        return -1;
    }
    let out_slice = slice::from_raw_parts_mut(out, len as usize);
    fan_rules::manual_duty_packet(slot, percent, out_slice)
}

#[no_mangle]
pub extern "C" fn coc_fan_rule_rpm_from_counter(counter: i32) -> i32 {
    fan_rules::rpm_from_counter(counter)
}

#[no_mangle]
pub extern "C" fn coc_lighting_per_key_matrix_offset(led_index: i32) -> i32 {
    lighting_rules::per_key_matrix_offset(led_index)
}

#[no_mangle]
pub extern "C" fn coc_lighting_per_key_brightness_raw(brightness: i32) -> i32 {
    lighting_rules::per_key_brightness_raw(brightness)
}

#[no_mangle]
pub unsafe extern "C" fn coc_lighting_per_key_matrix(
    colors: *const i32,
    count: i32,
    out: *mut u8,
    len: i32,
) -> i32 {
    if count < 0 || count as usize > 1024 || out.is_null() || len < 0 {
        return -1;
    }
    if len as usize > MAX_TREND_BYTES {
        return -1;
    }
    let color_slice = if count == 0 {
        &[][..]
    } else if colors.is_null() || !aligned(colors) {
        return -1;
    } else {
        slice::from_raw_parts(colors, count as usize)
    };
    let out_slice = slice::from_raw_parts_mut(out, len as usize);
    lighting_rules::build_per_key_matrix(color_slice, out_slice)
}

#[no_mangle]
pub extern "C" fn coc_lighting_legacy_effect_from_byte(value: u8) -> i32 {
    lighting_rules::legacy_effect_from_byte(value)
}

#[no_mangle]
pub extern "C" fn coc_lighting_legacy_effect_to_byte(effect: i32) -> i32 {
    lighting_rules::legacy_effect_to_byte(effect)
}

#[no_mangle]
pub extern "C" fn coc_lighting_legacy_brightness(brightness: i32, type38: i32) -> i32 {
    lighting_rules::legacy_brightness_level(brightness, type38 != 0)
}

#[no_mangle]
pub extern "C" fn coc_lighting_legacy_effect_packet(effect: i32, speed: i32) -> u32 {
    lighting_rules::legacy_effect_packet(effect, speed)
}

#[no_mangle]
pub extern "C" fn coc_lighting_legacy_zone_packet(
    sub_command: u8,
    rgb: i32,
    full_blue_range: i32,
) -> u32 {
    lighting_rules::legacy_zone_packet(sub_command, rgb, full_blue_range != 0)
}

#[no_mangle]
pub extern "C" fn coc_lighting_multizone_effect(effect: i32) -> i32 {
    lighting_rules::multizone_effect(effect)
}

#[no_mangle]
pub unsafe extern "C" fn coc_lighting_multizone_payload(
    effect: i32,
    speed: i32,
    brightness: i32,
    enabled: i32,
    zone_count: i32,
    colors: *const i32,
    out: *mut u8,
    len: i32,
) -> i32 {
    if colors.is_null() || !aligned(colors) || out.is_null() || len < 0 || len as usize > 256 {
        return -1;
    }
    let color_slice = slice::from_raw_parts(colors, 6);
    let mut zone_colors = [0_i32; 6];
    zone_colors.copy_from_slice(color_slice);
    let out_slice = slice::from_raw_parts_mut(out, len as usize);
    lighting_rules::build_multizone_payload(
        effect,
        speed,
        brightness,
        enabled != 0,
        zone_count,
        &zone_colors,
        out_slice,
    )
}

#[no_mangle]
pub extern "C" fn coc_lighting_lightbar_palette(rgb: i32) -> i32 {
    lighting_rules::lightbar_palette_id(rgb)
}

#[no_mangle]
pub extern "C" fn coc_lighting_lightbar_effect_mode(effect: i32) -> i32 {
    lighting_rules::lightbar_effect_mode(effect)
}

#[no_mangle]
pub unsafe extern "C" fn coc_lighting_lightbar_valid(state: *const u8, len: i32) -> i32 {
    if state.is_null() || len < 0 || len as usize > 256 {
        return 0;
    }
    let bytes = slice::from_raw_parts(state, len as usize);
    if lighting_rules::lightbar_validate_persisted(bytes) { 1 } else { 0 }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct CocPlState {
    pub pl1: i32,
    pub pl2: i32,
    pub pl1_time: f32,
    pub pl2_time: f32,
    pub pl1_set: i32,
    pub pl2_set: i32,
    pub pl1_time_set: i32,
    pub pl2_time_set: i32,
}

impl From<power_rules::PlState> for CocPlState {
    fn from(s: power_rules::PlState) -> Self {
        Self {
            pl1: s.pl1,
            pl2: s.pl2,
            pl1_time: s.pl1_time,
            pl2_time: s.pl2_time,
            pl1_set: s.pl1_set,
            pl2_set: s.pl2_set,
            pl1_time_set: s.pl1_time_set,
            pl2_time_set: s.pl2_time_set,
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CocGpuSwitch {
    pub valid: i32,
    pub current_mode: i32,
    pub supports_integrated: i32,
    pub supports_discrete: i32,
    pub supports_hybrid: i32,
    pub supports_dynamic: i32,
}

impl From<power_rules::GpuSwitch> for CocGpuSwitch {
    fn from(s: power_rules::GpuSwitch) -> Self {
        Self {
            valid: s.valid,
            current_mode: s.current_mode,
            supports_integrated: s.supports_integrated,
            supports_discrete: s.supports_discrete,
            supports_hybrid: s.supports_hybrid,
            supports_dynamic: s.supports_dynamic,
        }
    }
}

unsafe fn fixed_bytes<'a>(ptr: *const u8, len: usize) -> Option<&'a [u8]> {
    if ptr.is_null() {
        return None;
    }
    Some(slice::from_raw_parts(ptr, len))
}

#[no_mangle]
pub unsafe extern "C" fn coc_power_decode_app_state(
    pl1: *const u8,
    pl2: *const u8,
    time: *const u8,
    out_state: *mut CocPlState,
) -> i32 {
    let Some(out_state) = aligned_mut(out_state) else {
        return 0;
    };
    let (Some(a), Some(b), Some(t)) = (fixed_bytes(pl1, 4), fixed_bytes(pl2, 4), fixed_bytes(time, 4)) else {
        return 0;
    };
    match power_rules::decode_app_state(a, b, t) {
        Some(state) => {
            *out_state = state.into();
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_power_decode_package_reported(
    package: *const u8,
    len: i32,
    out_state: *mut CocPlState,
) -> i32 {
    let Some(out_state) = aligned_mut(out_state) else {
        return 0;
    };
    if package.is_null() || len < 0 || len as usize > MAX_TREND_BYTES {
        return 0;
    }
    let bytes = slice::from_raw_parts(package, len as usize);
    match power_rules::decode_package_reported(bytes) {
        Some(state) => {
            *out_state = state.into();
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub extern "C" fn coc_power_validate_pl_set(pl1: i32, pl2: i32, has_time: i32, time: f32) -> i32 {
    power_rules::validate_pl_set(pl1, pl2, has_time, time)
}

#[no_mangle]
pub unsafe extern "C" fn coc_power_verify_pl_readback(
    block: *const u8,
    len: i32,
    pl1: i32,
    pl2: i32,
    has_time: i32,
    time: f32,
) -> i32 {
    if block.is_null() || len < 0 || len as usize > MAX_TREND_BYTES {
        return 0;
    }
    let bytes = slice::from_raw_parts(block, len as usize);
    power_rules::verify_pl_readback(bytes, pl1, pl2, has_time, time)
}

#[no_mangle]
pub extern "C" fn coc_power_plausible_live_pl(pl1: f64, pl2: f64) -> i32 {
    power_rules::plausible_live_pl(pl1, pl2)
}

#[no_mangle]
pub unsafe extern "C" fn coc_power_decode_gpu_switch(
    current: u8,
    mask: u8,
    out_switch: *mut CocGpuSwitch,
) -> i32 {
    let Some(out_switch) = aligned_mut(out_switch) else {
        return 0;
    };
    *out_switch = power_rules::decode_gpu_switch(current, mask).into();
    1
}

#[no_mangle]
pub extern "C" fn coc_power_gpu_mode_hardware(mode: i32) -> i32 {
    power_rules::gpu_mode_hardware(mode)
}

#[no_mangle]
pub extern "C" fn coc_power_gpu_mode_supported(mode: i32, mask: i32) -> i32 {
    if power_rules::gpu_mode_supported(mode, mask) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_power_validate_gpu_limit(watts: f64, min_w: f64, max_w: f64) -> i32 {
    if power_rules::validate_gpu_power_limit(watts, min_w, max_w) { 1 } else { 0 }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CocFanTelemetry {
    pub fan1_rpm: i32,
    pub fan2_rpm: i32,
    pub fan3_rpm: i32,
    pub fan4_rpm: i32,
    pub fan1_duty: i32,
    pub fan2_duty: i32,
    pub fan3_duty: i32,
    pub fan4_duty: i32,
    pub cpu_temp_c: i32,
    pub gpu_temp_c: i32,
    pub gpu2_temp_c: i32,
    pub sys_temp_c: i32,
}

impl From<fan_telemetry::FanStatusData> for CocFanTelemetry {
    fn from(d: fan_telemetry::FanStatusData) -> Self {
        Self {
            fan1_rpm: d.fan1_rpm,
            fan2_rpm: d.fan2_rpm,
            fan3_rpm: d.fan3_rpm,
            fan4_rpm: d.fan4_rpm,
            fan1_duty: d.fan1_duty,
            fan2_duty: d.fan2_duty,
            fan3_duty: d.fan3_duty,
            fan4_duty: d.fan4_duty,
            cpu_temp_c: d.cpu_temp_c,
            gpu_temp_c: d.gpu_temp_c,
            gpu2_temp_c: d.gpu2_temp_c,
            sys_temp_c: d.sys_temp_c,
        }
    }
}

#[no_mangle]
pub extern "C" fn coc_telemetry_plausible_temp(value: u8) -> i32 {
    fan_telemetry::plausible_temp(value)
}

#[no_mangle]
pub unsafe extern "C" fn coc_telemetry_decode_fan_status(
    buf: *const u8,
    len: i32,
    out: *mut CocFanTelemetry,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    if buf.is_null() || len < 0 || len as usize > MAX_TREND_BYTES {
        return 0;
    }
    let bytes = slice::from_raw_parts(buf, len as usize);
    match fan_telemetry::decode_fan_status(bytes) {
        Some(data) => {
            *out = data.into();
            1
        }
        None => 0,
    }
}

unsafe fn utf8_arg<'a>(ptr: *const u8, len: i32) -> Option<&'a str> {
    if len < 0 || len as usize > MAX_TEXT_BYTES {
        return None;
    }
    if len == 0 {
        return Some("");
    }
    if ptr.is_null() {
        return None;
    }
    std::str::from_utf8(slice::from_raw_parts(ptr, len as usize)).ok()
}

unsafe fn write_utf8(
    text: &str,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let bytes = text.as_bytes();
    if capacity < 0 || capacity as usize > MAX_TEXT_BYTES {
        return -1;
    }
    if bytes.len() > capacity as usize {
        return -1;
    }
    if !bytes.is_empty() {
        if out.is_null() {
            return -1;
        }
        slice::from_raw_parts_mut(out, bytes.len()).copy_from_slice(bytes);
    }
    bytes.len() as i32
}

#[no_mangle]
pub unsafe extern "C" fn coc_update_compare_versions(
    a: *const u8,
    a_len: i32,
    b: *const u8,
    b_len: i32,
) -> i32 {
    let (Some(left), Some(right)) = (utf8_arg(a, a_len), utf8_arg(b, b_len)) else {
        return 0;
    };
    update_rules::compare_versions(left, right)
}

#[no_mangle]
pub unsafe extern "C" fn coc_update_normalize_version(
    text: *const u8,
    len: i32,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return -1;
    };
    match update_rules::normalize_version(value) {
        // Length + 1 distinguishes a valid empty result (1) from a null result (0).
        Some(normalized) => match write_utf8(&normalized, out, capacity) {
            length if length >= 0 => length + 1,
            _ => -1,
        },
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_update_extract_tag(
    url: *const u8,
    len: i32,
    out: *mut u8,
    capacity: i32,
    out_found: *mut i32,
) -> i32 {
    if !aligned_i32(out_found) {
        return -1;
    }
    let Some(value) = utf8_arg(url, len) else {
        *out_found = 0;
        return -1;
    };
    match update_rules::extract_tag(value) {
        Some(tag) => {
            *out_found = 1;
            write_utf8(&tag, out, capacity)
        }
        None => {
            *out_found = 0;
            0
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct CocNvidiaTelemetry {
    pub valid: i32,
    pub has_usage: i32,
    pub usage: f64,
    pub has_clock: i32,
    pub clock_mhz: f64,
    pub has_mem_clock: i32,
    pub mem_clock_mhz: f64,
    pub has_temp: i32,
    pub temp_c: f64,
    pub has_mem_temp: i32,
    pub mem_temp_c: f64,
    pub has_power: i32,
    pub power_w: f64,
    pub has_mem_used: i32,
    pub mem_used_mb: f64,
    pub has_mem_total: i32,
    pub mem_total_mb: f64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct CocGpuPowerLimit {
    pub valid: i32,
    pub has_requested: i32,
    pub has_enforced: i32,
    pub current_w: f64,
    pub min_w: f64,
    pub max_w: f64,
    pub default_w: f64,
    pub requested_w: f64,
    pub enforced_w: f64,
}

fn pack_optional(value: Option<f64>) -> (i32, f64) {
    match value {
        Some(v) => (1, v),
        None => (0, 0.0),
    }
}

fn pack_power_limit(limit: Option<nvidia_rules::GpuPowerLimit>) -> CocGpuPowerLimit {
    match limit {
        Some(v) => {
            let (has_requested, requested_w) = pack_optional(v.requested_w);
            let (has_enforced, enforced_w) = pack_optional(v.enforced_w);
            CocGpuPowerLimit {
                valid: 1,
                has_requested,
                has_enforced,
                current_w: v.current_w,
                min_w: v.min_w,
                max_w: v.max_w,
                default_w: v.default_w,
                requested_w,
                enforced_w,
            }
        }
        None => CocGpuPowerLimit::default(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_nvidia_parse_telemetry_csv(
    output: *const u8,
    len: i32,
    fields: i32,
    out: *mut CocNvidiaTelemetry,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    let Some(text) = utf8_arg(output, len) else {
        *out = CocNvidiaTelemetry::default();
        return 0;
    };
    match nvidia_rules::parse_telemetry_csv(text, fields) {
        Some(t) => {
            let (has_usage, usage) = pack_optional(t.usage);
            let (has_clock, clock_mhz) = pack_optional(t.clock_mhz);
            let (has_mem_clock, mem_clock_mhz) = pack_optional(t.mem_clock_mhz);
            let (has_temp, temp_c) = pack_optional(t.temp_c);
            let (has_mem_temp, mem_temp_c) = pack_optional(t.mem_temp_c);
            let (has_power, power_w) = pack_optional(t.power_w);
            let (has_mem_used, mem_used_mb) = pack_optional(t.mem_used_mb);
            let (has_mem_total, mem_total_mb) = pack_optional(t.mem_total_mb);
            *out = CocNvidiaTelemetry {
                valid: 1,
                has_usage,
                usage,
                has_clock,
                clock_mhz,
                has_mem_clock,
                mem_clock_mhz,
                has_temp,
                temp_c,
                has_mem_temp,
                mem_temp_c,
                has_power,
                power_w,
                has_mem_used,
                mem_used_mb,
                has_mem_total,
                mem_total_mb,
            };
            1
        }
        None => {
            *out = CocNvidiaTelemetry::default();
            0
        }
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_nvidia_parse_power_csv(
    output: *const u8,
    len: i32,
    modern: i32,
    out: *mut CocGpuPowerLimit,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    let Some(text) = utf8_arg(output, len) else {
        *out = CocGpuPowerLimit::default();
        return 0;
    };
    let parsed = nvidia_rules::parse_power_csv(text, modern != 0);
    *out = pack_power_limit(parsed);
    if parsed.is_some() { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_nvidia_parse_power_details(
    output: *const u8,
    len: i32,
    out: *mut CocGpuPowerLimit,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    let Some(text) = utf8_arg(output, len) else {
        *out = CocGpuPowerLimit::default();
        return 0;
    };
    let parsed = nvidia_rules::parse_power_details(text);
    *out = pack_power_limit(parsed);
    if parsed.is_some() { 1 } else { 0 }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CocHardwareEnvironment {
    pub acpi_complete: i32,
    pub missing_mask: i32,
    pub current_mask: i32,
    pub previous_mask: i32,
    pub previously_complete: i32,
    pub had_snapshot: i32,
    pub model_changed: i32,
    pub board_changed: i32,
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_core_id_index(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return -1;
    };
    hardware_rules::core_id_index(value)
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_core_mask_from_signature(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    hardware_rules::core_mask_from_signature(value)
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_build_core_signature(
    mask: i32,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let signature = hardware_rules::build_core_signature(mask);
    write_utf8(&signature, out, capacity)
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_evaluate_environment(
    current_mask: i32,
    previous_mask: i32,
    had_previous_model: i32,
    had_previous_board: i32,
    model_changed: i32,
    board_changed: i32,
    out: *mut CocHardwareEnvironment,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    let report = hardware_rules::evaluate_environment(
        current_mask,
        previous_mask,
        had_previous_model != 0,
        had_previous_board != 0,
        model_changed != 0,
        board_changed != 0,
    );
    *out = CocHardwareEnvironment {
        acpi_complete: if report.acpi_complete { 1 } else { 0 },
        missing_mask: report.missing_mask,
        current_mask: report.current_mask,
        previous_mask: report.previous_mask,
        previously_complete: if report.previously_complete { 1 } else { 0 },
        had_snapshot: if report.had_snapshot { 1 } else { 0 },
        model_changed: if report.model_changed { 1 } else { 0 },
        board_changed: if report.board_changed { 1 } else { 0 },
    };
    1
}

#[no_mangle]
pub extern "C" fn coc_hw_missing_components(
    acpi_missing: i32,
    acpi_bad: i32,
    has_ccdchu_service: i32,
    needs_pawnio: i32,
    has_pawnio: i32,
    has_dchu: i32,
) -> i32 {
    hardware_rules::missing_components(
        acpi_missing != 0,
        acpi_bad != 0,
        has_ccdchu_service != 0,
        needs_pawnio != 0,
        has_pawnio != 0,
        has_dchu != 0,
    )
}

const MAX_CHARGE_CANDIDATES: i32 = battery_rules::MAX_ALLOWED_VALUES as i32;

unsafe fn int_slice<'a>(ptr: *const i32, count: i32) -> Option<&'a [i32]> {
    if count < 0 || count > MAX_CHARGE_CANDIDATES {
        return None;
    }
    if count == 0 {
        return Some(&[]);
    }
    if ptr.is_null() || !aligned(ptr) {
        return None;
    }
    Some(slice::from_raw_parts(ptr, count as usize))
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_decode_charge_mode(
    packet: *const u8,
    len: i32,
    out_enabled: *mut i32,
    out_start: *mut i32,
    out_stop: *mut i32,
    out_starts: *mut i32,
    starts_capacity: i32,
    out_starts_count: *mut i32,
    out_stops: *mut i32,
    stops_capacity: i32,
    out_stops_count: *mut i32,
) -> i32 {
    if !aligned_i32(out_enabled)
        || !aligned_i32(out_start)
        || !aligned_i32(out_stop)
        || !aligned_i32(out_starts_count)
        || !aligned_i32(out_stops_count)
        || starts_capacity < 0
        || stops_capacity < 0
    {
        return 0;
    }
    *out_enabled = 0;
    *out_start = 0;
    *out_stop = 0;
    *out_starts_count = 0;
    *out_stops_count = 0;
    let Some(bytes) = trend_bytes(packet, len) else {
        return 0;
    };
    let Ok(Some(data)) = battery_rules::decode_charge_mode(bytes) else {
        return 0;
    };
    let starts_count = data.allowed_starts_count as usize;
    let stops_count = data.allowed_stops_count as usize;
    if starts_count > starts_capacity as usize || stops_count > stops_capacity as usize {
        return 0;
    }
    if starts_count > 0 && !aligned_i32(out_starts) {
        return 0;
    }
    if stops_count > 0 && !aligned_i32(out_stops) {
        return 0;
    }
    if starts_count > 0 {
        let dst = slice::from_raw_parts_mut(out_starts, starts_count);
        dst.copy_from_slice(&data.allowed_starts[..starts_count]);
    }
    if stops_count > 0 {
        let dst = slice::from_raw_parts_mut(out_stops, stops_count);
        dst.copy_from_slice(&data.allowed_stops[..stops_count]);
    }
    *out_enabled = if data.enabled { 1 } else { 0 };
    *out_start = data.start;
    *out_stop = data.stop;
    *out_starts_count = data.allowed_starts_count;
    *out_stops_count = data.allowed_stops_count;
    1
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_select_charge_policy(
    mode: i32,
    requested_start: i32,
    requested_stop: i32,
    allowed_starts: *const i32,
    starts_count: i32,
    allowed_stops: *const i32,
    stops_count: i32,
    out_enabled: *mut i32,
    out_start: *mut i32,
    out_stop: *mut i32,
) -> i32 {
    if !aligned_i32(out_enabled) || !aligned_i32(out_start) || !aligned_i32(out_stop) {
        return -4;
    }
    let (Some(starts), Some(stops)) = (
        int_slice(allowed_starts, starts_count),
        int_slice(allowed_stops, stops_count),
    ) else {
        return -4;
    };
    let policy =
        battery_rules::select_charge_policy(mode, requested_start, requested_stop, starts, stops);
    *out_enabled = policy.enabled;
    *out_start = policy.start;
    *out_stop = policy.stop;
    policy.status
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_nearest_allowed(
    target: i32,
    allowed: *const i32,
    count: i32,
) -> i32 {
    match int_slice(allowed, count) {
        Some(values) => battery_rules::nearest_allowed(values, target),
        None => target,
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_restore_valid(
    enabled: i32,
    start: i32,
    stop: i32,
    out_enabled: *mut i32,
    out_start: *mut i32,
    out_stop: *mut i32,
) -> i32 {
    if !aligned_i32(out_enabled) || !aligned_i32(out_start) || !aligned_i32(out_stop) {
        return 0;
    }
    *out_enabled = 0;
    *out_start = 0;
    *out_stop = 0;
    match battery_rules::restore_policy(enabled != 0, start, stop) {
        Some((e, s, p)) => {
            *out_enabled = if e { 1 } else { 0 };
            *out_start = s;
            *out_stop = p;
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub extern "C" fn coc_battery_verify_policy(
    expected_enabled: i32,
    expected_start: i32,
    expected_stop: i32,
    actual_enabled: i32,
    actual_start: i32,
    actual_stop: i32,
) -> i32 {
    if battery_rules::verify_policy(
        expected_enabled != 0,
        expected_start,
        expected_stop,
        actual_enabled != 0,
        actual_start,
        actual_stop,
    ) {
        1
    } else {
        0
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct CocBatteryDerived {
    pub has_design_wh: i32,
    pub design_wh: f64,
    pub has_full_wh: i32,
    pub full_wh: f64,
    pub has_current_wh: i32,
    pub current_wh: f64,
    pub has_design_mah: i32,
    pub design_mah: i64,
    pub has_full_mah: i32,
    pub full_mah: i64,
    pub has_current_mah: i32,
    pub current_mah: i64,
    pub has_health: i32,
    pub health_percent: f64,
    pub has_voltage: i32,
    pub voltage_v: f64,
    pub status_code: i32,
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_derive(
    has_design_mwh: i32,
    design_mwh: f64,
    has_full_mwh: i32,
    full_mwh: f64,
    has_remaining_mwh: i32,
    remaining_mwh: f64,
    has_voltage_v: i32,
    voltage_v: f64,
    design_voltage_mv: i32,
    percent: i32,
    charging: i32,
    discharging: i32,
    online: i32,
    battery_status: i32,
    out: *mut CocBatteryDerived,
) -> i32 {
    let Some(out) = aligned_mut(out) else {
        return 0;
    };
    let derived = battery_rules::derive_battery(
        has_design_mwh != 0,
        design_mwh,
        has_full_mwh != 0,
        full_mwh,
        has_remaining_mwh != 0,
        remaining_mwh,
        has_voltage_v != 0,
        voltage_v,
        design_voltage_mv,
        percent,
        charging != 0,
        discharging != 0,
        online != 0,
        battery_status,
    );
    *out = CocBatteryDerived {
        has_design_wh: if derived.has_design_wh { 1 } else { 0 },
        design_wh: derived.design_wh,
        has_full_wh: if derived.has_full_wh { 1 } else { 0 },
        full_wh: derived.full_wh,
        has_current_wh: if derived.has_current_wh { 1 } else { 0 },
        current_wh: derived.current_wh,
        has_design_mah: if derived.has_design_mah { 1 } else { 0 },
        design_mah: derived.design_mah,
        has_full_mah: if derived.has_full_mah { 1 } else { 0 },
        full_mah: derived.full_mah,
        has_current_mah: if derived.has_current_mah { 1 } else { 0 },
        current_mah: derived.current_mah,
        has_health: if derived.has_health { 1 } else { 0 },
        health_percent: derived.health_percent,
        has_voltage: if derived.has_voltage { 1 } else { 0 },
        voltage_v: derived.voltage_v,
        status_code: derived.status_code,
    };
    1
}

#[no_mangle]
pub unsafe extern "C" fn coc_battery_decode_date_number(
    value: i64,
    out_year: *mut i32,
    out_month: *mut i32,
    out_day: *mut i32,
) -> i32 {
    if !aligned_i32(out_year) || !aligned_i32(out_month) || !aligned_i32(out_day) {
        return 0;
    }
    *out_year = 0;
    *out_month = 0;
    *out_day = 0;
    if battery_rules::decode_battery_date_number(
        value,
        &mut *out_year,
        &mut *out_month,
        &mut *out_day,
    ) {
        1
    } else {
        0
    }
}

#[no_mangle]
pub extern "C" fn coc_battery_classify_health(
    has_health: i32,
    health_percent: f64,
    has_cycles: i32,
    cycle_count: i32,
    has_age: i32,
    age_years: f64,
) -> i32 {
    battery_rules::classify_battery_health(
        has_health != 0,
        health_percent,
        has_cycles != 0,
        cycle_count,
        has_age != 0,
        age_years,
    )
}

#[no_mangle]
pub unsafe extern "C" fn coc_legacy_fan_decode(
    payload: *const u8,
    length: i32,
    out_temps: *mut u8,
    out_duty_raw: *mut u8,
    out_present: *mut u8,
) -> i32 {
    if payload.is_null()
        || out_temps.is_null()
        || out_duty_raw.is_null()
        || out_present.is_null()
        || length < 0
    {
        return 0;
    }
    let Some(bytes) = packet_slice(payload, length) else {
        return 0;
    };
    let Some(decoded) = legacy_fan::decode_legacy_fan_curves(bytes) else {
        return 0;
    };
    slice::from_raw_parts_mut(out_temps, 12).copy_from_slice(&decoded.temperatures);
    slice::from_raw_parts_mut(out_duty_raw, 12).copy_from_slice(&decoded.duties_raw);
    let present = slice::from_raw_parts_mut(out_present, 3);
    for i in 0..3 {
        present[i] = if decoded.present[i] { 1 } else { 0 };
    }
    1
}

#[no_mangle]
pub unsafe extern "C" fn coc_legacy_fan_encode(
    temps: *const u8,
    duties_pct: *const u8,
    present: *const u8,
    out_payload: *mut u8,
) -> i32 {
    if temps.is_null() || duties_pct.is_null() || present.is_null() || out_payload.is_null() {
        return -1;
    }
    let mut temperatures = [0u8; 12];
    let mut duties = [0u8; 12];
    let mut present_flags = [false; 3];
    temperatures.copy_from_slice(slice::from_raw_parts(temps, 12));
    duties.copy_from_slice(slice::from_raw_parts(duties_pct, 12));
    for i in 0..3 {
        present_flags[i] = *present.add(i) != 0;
    }
    match legacy_fan::encode_legacy_fan_curves(&temperatures, &duties, &present_flags) {
        Ok(payload) => {
            slice::from_raw_parts_mut(out_payload, legacy_fan::LEGACY_FAN_PAYLOAD_LEN)
                .copy_from_slice(&payload);
            0
        }
        Err(code) => code,
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_power_available_modes(
    mask: i32,
    out_modes: *mut i32,
    capacity: i32,
) -> i32 {
    if capacity < 0 || capacity as usize > 16 {
        return -1;
    }
    let modes = power_rules::available_power_modes(mask);
    if modes.len() > capacity as usize {
        return -1;
    }
    if !modes.is_empty() {
        if !aligned_i32(out_modes) {
            return -1;
        }
        slice::from_raw_parts_mut(out_modes, modes.len()).copy_from_slice(&modes);
    }
    modes.len() as i32
}

#[no_mangle]
pub extern "C" fn coc_power_cycle_mode(current: i32, mask: i32) -> i32 {
    power_rules::cycle_power_mode(current, mask)
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_is_cc_process_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if cleanup_rules::is_cc_process_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_is_keep_process_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if cleanup_rules::is_keep_process_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_is_cc_tree_path(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if cleanup_rules::is_cc_tree_path(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_is_product_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if cleanup_rules::is_control_center_product_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_is_uninstall_entry(
    display: *const u8,
    display_len: i32,
    publisher: *const u8,
    publisher_len: i32,
) -> i32 {
    let (Some(display), Some(publisher)) = (
        utf8_arg(display, display_len),
        utf8_arg(publisher, publisher_len),
    ) else {
        return 0;
    };
    if cleanup_rules::is_control_center_entry(display, publisher) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_looks_like_install_dir(
    full_path: *const u8,
    full_len: i32,
    program_files: *const u8,
    program_files_len: i32,
    program_files_x86: *const u8,
    program_files_x86_len: i32,
) -> i32 {
    let (Some(full), Some(pf), Some(pfx)) = (
        utf8_arg(full_path, full_len),
        utf8_arg(program_files, program_files_len),
        utf8_arg(program_files_x86, program_files_x86_len),
    ) else {
        return 0;
    };
    if cleanup_rules::looks_like_cc_install_dir(full, pf, pfx) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_decode_keyboard_settings(
    packet: *const u8,
    len: i32,
    out_fn_lock: *mut i32,
    out_win_lock: *mut i32,
    out_swap_win_fn: *mut i32,
) -> i32 {
    if !aligned_i32(out_fn_lock) || !aligned_i32(out_win_lock) || !aligned_i32(out_swap_win_fn) {
        return 0;
    }
    *out_fn_lock = 0;
    *out_win_lock = 0;
    *out_swap_win_fn = 0;
    let Some(bytes) = trend_bytes(packet, len) else {
        return 0;
    };
    match hardware_rules::decode_keyboard_settings(bytes) {
        Some(settings) => {
            *out_fn_lock = if settings.fn_lock { 1 } else { 0 };
            *out_win_lock = if settings.win_lock { 1 } else { 0 };
            *out_swap_win_fn = if settings.swap_win_fn { 1 } else { 0 };
            1
        }
        None => 0,
    }
}

#[no_mangle]
pub unsafe extern "C" fn coc_hw_build_keyboard_request(
    win_lock: i32,
    swap_win_fn: i32,
    fn_lock: i32,
    live3: i32,
    live4: i32,
    out_target: *mut u8,
    target_capacity: i32,
    out_request: *mut u8,
    request_capacity: i32,
) -> i32 {
    if out_target.is_null()
        || out_request.is_null()
        || target_capacity < 3
        || request_capacity < 6
    {
        return 0;
    }
    let (target, request) = hardware_rules::build_keyboard_request(
        win_lock != 0,
        swap_win_fn != 0,
        fn_lock != 0,
        (live3 & 0xFF) as u8,
        (live4 & 0xFF) as u8,
    );
    slice::from_raw_parts_mut(out_target, 3).copy_from_slice(&target);
    slice::from_raw_parts_mut(out_request, 6).copy_from_slice(&request);
    1
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_is_virtual_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if gpu_rules::is_virtual_gpu_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_normalize_name(
    text: *const u8,
    len: i32,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return -1;
    };
    let normalized = gpu_rules::normalize_gpu_name(value);
    write_utf8(&normalized, out, capacity)
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_names_match(
    a: *const u8,
    a_len: i32,
    b: *const u8,
    b_len: i32,
) -> i32 {
    let (Some(left), Some(right)) = (utf8_arg(a, a_len), utf8_arg(b, b_len)) else {
        return 0;
    };
    if gpu_rules::gpu_names_match(left, right) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_is_nvidia_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if gpu_rules::is_nvidia_gpu_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_is_amd_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if gpu_rules::is_amd_gpu_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_is_intel_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if gpu_rules::is_intel_gpu_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_is_discrete_name(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    if gpu_rules::is_discrete_gpu_name(value) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_trend_encode_record(
    point: *const CocTrendPoint,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    if point.is_null() || !aligned(point) || capacity < 0 || capacity as usize > MAX_TREND_BYTES {
        return -1;
    }
    if capacity == 0 || out.is_null() {
        return -1;
    }
    let point: trend_codec::TrendPoint = (*point).into();
    let out_slice = slice::from_raw_parts_mut(out, capacity as usize);
    trend_codec::encode_point_record(&point, out_slice)
}

#[no_mangle]
pub unsafe extern "C" fn coc_trend_build_snapshot(
    points: *const CocTrendPoint,
    count: i32,
    retention_minutes: i32,
    now_binary: i64,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let Some(input) = trend_point_slice(points, count) else {
        return -1;
    };
    if capacity < 0 || capacity as usize > MAX_TREND_BYTES {
        return -1;
    }
    let out_slice: &mut [u8] = if capacity == 0 {
        &mut []
    } else if out.is_null() {
        return -1;
    } else {
        slice::from_raw_parts_mut(out, capacity as usize)
    };
    let owned: Vec<trend_codec::TrendPoint> = input.iter().copied().map(Into::into).collect();
    trend_codec::build_snapshot(&owned, retention_minutes, now_binary, out_slice)
}

#[no_mangle]
pub unsafe extern "C" fn coc_trend_decode_stream(
    data: *const u8,
    len: i32,
    out_points: *mut CocTrendPoint,
    capacity: i32,
    out_records: *mut i32,
    out_torn: *mut i32,
    out_retention: *mut i32,
) -> i32 {
    if !aligned_i32(out_records) || !aligned_i32(out_torn) || !aligned_i32(out_retention) {
        return -1;
    }
    let Some(bytes) = trend_bytes(data, len) else {
        return -1;
    };
    // CocTrendPoint and trend_codec::TrendPoint are both repr(C) with identical field order
    // and types, so decoding can write directly into the caller-owned buffer without a
    // temporary allocation or copy.
    let Some(_) = trend_out_slice(out_points, capacity) else {
        return -1;
    };
    let direct: &mut [trend_codec::TrendPoint] = if capacity == 0 {
        &mut []
    } else {
        unsafe {
            slice::from_raw_parts_mut(
                out_points as *mut trend_codec::TrendPoint,
                capacity as usize,
            )
        }
    };
    let result = trend_codec::decode_stream(bytes, direct);
    *out_records = result.records;
    *out_torn = if result.torn { 1 } else { 0 };
    *out_retention = result.retention_minutes;
    if result.error != 0 {
        return result.error;
    }
    result.point_count
}

#[no_mangle]
pub unsafe extern "C" fn coc_trend_decode_legacy_v1(
    data: *const u8,
    len: i32,
    out_points: *mut CocTrendPoint,
    capacity: i32,
) -> i32 {
    let Some(bytes) = trend_bytes(data, len) else {
        return -1;
    };
    let Some(_) = trend_out_slice(out_points, capacity) else {
        return -1;
    };
    let direct: &mut [trend_codec::TrendPoint] = if capacity == 0 {
        &mut []
    } else {
        unsafe {
            slice::from_raw_parts_mut(
                out_points as *mut trend_codec::TrendPoint,
                capacity as usize,
            )
        }
    };
    trend_codec::decode_legacy_v1(bytes, direct)
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CocDisplayModeCandidate {
    pub width: i32,
    pub height: i32,
    pub refresh_rate: i32,
    pub bits_per_pel: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CocDisplayMode {
    pub width: i32,
    pub height: i32,
    pub refresh_rate: i32,
}

#[no_mangle]
pub extern "C" fn coc_display_mode_allowed(
    width: i32,
    height: i32,
    refresh_rate: i32,
    bits_per_pel: u32,
) -> i32 {
    if display_rules::mode_allowed(width, height, refresh_rate, bits_per_pel) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_display_is_internal_target(output_technology: u32, flags: u32) -> i32 {
    if display_rules::is_internal_target(output_technology, flags) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_display_select_modes(
    input: *const CocDisplayModeCandidate,
    count: i32,
    out: *mut CocDisplayMode,
    capacity: i32,
) -> i32 {
    if count < 0 || count as usize > MAX_DISPLAY_MODES || capacity < 0 || capacity as usize > MAX_DISPLAY_MODES {
        return -1;
    }
    if count > 0 && (input.is_null() || !aligned(input)) {
        return -1;
    }
    if capacity > 0 && (out.is_null() || !aligned(out)) {
        return -1;
    }
    let input_slice: &[CocDisplayModeCandidate] = if count == 0 {
        &[]
    } else {
        slice::from_raw_parts(input, count as usize)
    };
    let mut candidates = Vec::with_capacity(input_slice.len());
    for item in input_slice {
        candidates.push(display_rules::DisplayModeCandidate {
            width: item.width,
            height: item.height,
            refresh_rate: item.refresh_rate,
            bits_per_pel: item.bits_per_pel,
        });
    }
    let mut selected = Vec::with_capacity(capacity as usize);
    selected.resize(capacity as usize, display_rules::DisplayMode::default());
    let n = display_rules::select_modes(&candidates, &mut selected);
    if n < 0 {
        return n;
    }
    for (index, mode) in selected.iter().take(n as usize).enumerate() {
        *out.add(index) = CocDisplayMode {
            width: mode.width,
            height: mode.height,
            refresh_rate: mode.refresh_rate,
        };
    }
    n
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_parse_pid(text: *const u8, len: i32) -> i32 {
    let Some(value) = utf8_arg(text, len) else {
        return 0;
    };
    gpu_rules::parse_perf_counter_pid(value)
}

#[no_mangle]
pub extern "C" fn coc_gpu_clamp_percent(value: f64) -> f64 {
    gpu_rules::clamp_percent(value)
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_luid_token(
    luid: u64,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    let token = gpu_rules::luid_token(luid);
    write_utf8(&token, out, capacity)
}

#[no_mangle]
pub extern "C" fn coc_gpu_matches_luid(luid: u64, low_part: u32, high_part: i32) -> i32 {
    if gpu_rules::matches_luid(luid, low_part, high_part) { 1 } else { 0 }
}

#[no_mangle]
pub unsafe extern "C" fn coc_gpu_matches_perf_instance(
    has_luid: i32,
    luid: u64,
    has_phys: i32,
    phys: u32,
    text: *const u8,
    len: i32,
) -> i32 {
    let Some(instance) = utf8_arg(text, len) else {
        return 0;
    };
    let luid = if has_luid != 0 { Some(luid) } else { None };
    let phys = if has_phys != 0 { Some(phys) } else { None };
    if gpu_rules::matches_perf_counter_instance(luid, phys, instance) { 1 } else { 0 }
}

#[no_mangle]
pub extern "C" fn coc_lighting_decode_scan(raw_scan: u32, vk_code: u32, flags: u32) -> i32 {
    lighting_rules::decode_keyboard_scan(raw_scan, vk_code, flags)
}

#[no_mangle]
pub extern "C" fn coc_lighting_map_scan(scan: i32) -> i32 {
    lighting_rules::map_scan_key(scan)
}

#[no_mangle]
pub extern "C" fn coc_lighting_lightbar_palette_rgb(id: i32) -> i32 {
    lighting_rules::lightbar_palette_rgb(id)
}

#[no_mangle]
pub extern "C" fn coc_lighting_hsv_hue_color(hue: f64) -> i32 {
    lighting_rules::hsv_hue_color(hue)
}

#[no_mangle]
pub unsafe extern "C" fn coc_lighting_lightbar_plan(
    firmware_mode: i32,
    brightness: i32,
    speed: i32,
    color_id: i32,
    existing: *const u8,
    existing_len: i32,
    out_mode: *mut i32,
    out_brightness: *mut i32,
    out_speed: *mut i32,
    out_color: *mut i32,
    out_state: *mut u8,
    state_capacity: i32,
    out_commands: *mut u8,
    commands_capacity: i32,
) -> i32 {
    if !aligned_i32(out_mode)
        || !aligned_i32(out_brightness)
        || !aligned_i32(out_speed)
        || !aligned_i32(out_color)
        || out_state.is_null()
        || out_commands.is_null()
    {
        return -1;
    }
    let required_commands =
        1 + lighting_rules::LIGHTBAR_MAX_PACKETS as i32 * 3;
    if state_capacity < lighting_rules::LIGHTBAR_STATE_SIZE as i32
        || commands_capacity < required_commands
    {
        return -1;
    }
    if existing_len < 0
        || existing_len as usize > 256
        || (existing_len > 0 && existing.is_null())
    {
        return -1;
    }
    let existing_slice = if existing_len > 0 {
        Some(slice::from_raw_parts(existing, existing_len as usize))
    } else {
        None
    };
    let plan = lighting_rules::build_lightbar_plan(
        firmware_mode,
        brightness,
        speed,
        color_id,
        existing_slice,
    );
    *out_mode = plan.firmware_mode;
    *out_brightness = plan.brightness;
    *out_speed = plan.speed;
    *out_color = plan.color_id;
    let state = slice::from_raw_parts_mut(out_state, lighting_rules::LIGHTBAR_STATE_SIZE);
    state.copy_from_slice(&plan.state);
    let commands =
        slice::from_raw_parts_mut(out_commands, 1 + plan.command_count * 3);
    commands[0] = plan.command_count as u8;
    for (index, command) in plan.commands.iter().take(plan.command_count).enumerate() {
        let offset = 1 + index * 3;
        commands[offset] = command.len as u8;
        commands[offset + 1] = command.data[0];
        commands[offset + 2] = command.data[1];
    }
    plan.command_count as i32
}

#[no_mangle]
pub extern "C" fn coc_power_mode_to_hardware(mode: i32) -> i32 {
    power_rules::power_mode_to_hardware(mode)
}

#[no_mangle]
pub extern "C" fn coc_power_mode_from_hardware(value: i32) -> i32 {
    power_rules::power_mode_from_hardware(value)
}

#[no_mangle]
pub unsafe extern "C" fn coc_cleanup_build_uninstall(
    quiet: *const u8,
    quiet_len: i32,
    uninstall: *const u8,
    uninstall_len: i32,
    product_code: *const u8,
    product_len: i32,
    is_msi: i32,
    out_exe: *mut u8,
    exe_capacity: i32,
    out_exe_len: *mut i32,
    out_args: *mut u8,
    args_capacity: i32,
    out_args_len: *mut i32,
) -> i32 {
    if !aligned_i32(out_exe_len)
        || !aligned_i32(out_args_len)
        || exe_capacity < 0
        || args_capacity < 0
    {
        return -1;
    }
    *out_exe_len = 0;
    *out_args_len = 0;
    let (Some(quiet), Some(uninstall), Some(product)) = (
        utf8_arg(quiet, quiet_len),
        utf8_arg(uninstall, uninstall_len),
        utf8_arg(product_code, product_len),
    ) else {
        return -1;
    };
    let (exe, args) =
        cleanup_rules::build_uninstall_command(quiet, uninstall, product, is_msi != 0);
    *out_exe_len = exe.len() as i32;
    *out_args_len = args.len() as i32;
    if exe.len() > exe_capacity as usize || args.len() > args_capacity as usize {
        return -1;
    }
    if write_utf8(&exe, out_exe, exe_capacity) < 0
        || write_utf8(&args, out_args, args_capacity) < 0
    {
        return -1;
    }
    0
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
        assert_eq!(coc_dchu_is_allowed_get_integer(70), 1);
        assert_eq!(coc_dchu_is_allowed_get_integer(99), 1);
        assert_eq!(coc_dchu_is_allowed_get_integer(100), 1);
        assert_eq!(coc_dchu_is_allowed_get_buffer(12), 1);
        assert_eq!(coc_dchu_is_allowed_get_buffer(19), 0);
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
    fn trend_point_layout_matches_ffi() {
        use std::mem::{align_of, offset_of, size_of};
        assert_eq!(size_of::<CocTrendPoint>(), size_of::<trend_codec::TrendPoint>());
        assert_eq!(align_of::<CocTrendPoint>(), align_of::<trend_codec::TrendPoint>());
        assert_eq!(
            offset_of!(CocTrendPoint, timestamp_binary),
            offset_of!(trend_codec::TrendPoint, timestamp_binary)
        );
        assert_eq!(
            offset_of!(CocTrendPoint, cpu_temperature),
            offset_of!(trend_codec::TrendPoint, cpu_temperature)
        );
        assert_eq!(
            offset_of!(CocTrendPoint, gpu_power),
            offset_of!(trend_codec::TrendPoint, gpu_power)
        );
        assert_eq!(
            offset_of!(CocTrendPoint, cpu_fan),
            offset_of!(trend_codec::TrendPoint, cpu_fan)
        );
        assert_eq!(
            offset_of!(CocTrendPoint, gpu_fan),
            offset_of!(trend_codec::TrendPoint, gpu_fan)
        );
    }

    #[test]
    fn gpu_rules_abi_round_trip() {
        let name = b"NVIDIA GeForce RTX(TM) 4090";
        let mut normalized = [0u8; 128];
        let n = unsafe { coc_gpu_normalize_name(name.as_ptr(), name.len() as i32, normalized.as_mut_ptr(), 128) };
        assert_eq!(&normalized[..n as usize], b"NVIDIA GeForce RTX 4090");
        assert_eq!(unsafe { coc_gpu_is_nvidia_name(name.as_ptr(), name.len() as i32) }, 1);
        assert_eq!(unsafe { coc_gpu_is_discrete_name(name.as_ptr(), name.len() as i32) }, 1);
        let radeon = b"AMD Radeon(TM) Graphics";
        assert_eq!(unsafe { coc_gpu_is_amd_name(radeon.as_ptr(), radeon.len() as i32) }, 1);
        assert_eq!(unsafe { coc_gpu_is_discrete_name(radeon.as_ptr(), radeon.len() as i32) }, 0);
        let arc = b"Intel(R) Arc(TM) A770 Graphics";
        assert_eq!(unsafe { coc_gpu_is_intel_name(arc.as_ptr(), arc.len() as i32) }, 1);
        assert_eq!(unsafe { coc_gpu_is_discrete_name(arc.as_ptr(), arc.len() as i32) }, 1);
        let virt = b"Parsec Virtual Display Adapter";
        assert_eq!(unsafe { coc_gpu_is_virtual_name(virt.as_ptr(), virt.len() as i32) }, 1);
        assert_eq!(
            unsafe {
                coc_gpu_names_match(
                    b"NVIDIA GeForce RTX 4090".as_ptr(),
                    22,
                    b"NVIDIA GeForce RTX(TM) 4090".as_ptr(),
                    26,
                )
            },
            1
        );
    }

    #[test]
    fn keyboard_settings_abi_round_trip() {
        let packet = [1u8, 2, 1, 9, 8];
        let mut fn_lock = 0;
        let mut win_lock = 0;
        let mut swap = 0;
        assert_eq!(
            unsafe {
                coc_hw_decode_keyboard_settings(
                    packet.as_ptr(),
                    5,
                    &mut fn_lock,
                    &mut win_lock,
                    &mut swap,
                )
            },
            1
        );
        assert_eq!((fn_lock, win_lock, swap), (1, 1, 1));
        let mut target = [0u8; 3];
        let mut request = [0u8; 6];
        assert_eq!(
            unsafe {
                coc_hw_build_keyboard_request(
                    1,
                    0,
                    1,
                    7,
                    9,
                    target.as_mut_ptr(),
                    3,
                    request.as_mut_ptr(),
                    6,
                )
            },
            1
        );
        assert_eq!(target, [1, 2, 2]);
        assert_eq!(request, [0, 1, 2, 2, 7, 9]);
    }

    #[test]
    fn cleanup_rules_abi_round_trip() {
        let cc = b"ControlCenter";
        assert_eq!(unsafe { coc_cleanup_is_cc_process_name(cc.as_ptr(), cc.len() as i32) }, 1);
        let keep = b"CCDCHUService";
        assert_eq!(unsafe { coc_cleanup_is_keep_process_name(keep.as_ptr(), keep.len() as i32) }, 1);
        let path = b"C:\\Program Files (x86)\\ControlCenter\\CC40.exe";
        assert_eq!(unsafe { coc_cleanup_is_cc_tree_path(path.as_ptr(), path.len() as i32) }, 1);
        let product = b"Clevo Control Center";
        assert_eq!(
            unsafe { coc_cleanup_is_product_name(product.as_ptr(), product.len() as i32) },
            1
        );
        let display = b"Control Center 3.0";
        let publisher = b"Clevo";
        assert_eq!(
            unsafe {
                coc_cleanup_is_uninstall_entry(
                    display.as_ptr(),
                    display.len() as i32,
                    publisher.as_ptr(),
                    publisher.len() as i32,
                )
            },
            1
        );
        let full = b"C:\\Program Files (x86)\\ControlCenter";
        let pf = b"C:\\Program Files";
        let pfx = b"C:\\Program Files (x86)";
        assert_eq!(
            unsafe {
                coc_cleanup_looks_like_install_dir(
                    full.as_ptr(),
                    full.len() as i32,
                    pf.as_ptr(),
                    pf.len() as i32,
                    pfx.as_ptr(),
                    pfx.len() as i32,
                )
            },
            1
        );
    }

    #[test]
    fn power_mode_abi_round_trip() {
        let mut modes = [0i32; 4];
        let count = unsafe { coc_power_available_modes(0x0C, modes.as_mut_ptr(), 4) };
        assert_eq!(count, 3);
        assert_eq!(&modes[..3], &[0, 2, 1]);
        let count = unsafe { coc_power_available_modes(0, modes.as_mut_ptr(), 4) };
        assert_eq!(count, 4);
        assert_eq!(&modes[..4], &[0, 2, 1, 3]);
        assert_eq!(coc_power_cycle_mode(0, 0x0C), 2);
        assert_eq!(coc_power_cycle_mode(1, 0x0C), 0);
    }

    #[test]
    fn battery_rules_abi_round_trip() {
        let mut packet = [0u8; 256];
        packet[0] = 1;
        packet[1] = 70;
        packet[2] = 80;
        for (i, v) in [40u8, 50, 60, 70, 80, 90].iter().enumerate() {
            packet[16 + i] = *v;
            packet[32 + i] = *v + 10;
        }
        let mut enabled = 0;
        let mut start = 0;
        let mut stop = 0;
        let mut starts = [0i32; 16];
        let mut stops = [0i32; 16];
        let mut starts_count = 0;
        let mut stops_count = 0;
        assert_eq!(
            unsafe {
                coc_battery_decode_charge_mode(
                    packet.as_ptr(),
                    256,
                    &mut enabled,
                    &mut start,
                    &mut stop,
                    starts.as_mut_ptr(),
                    16,
                    &mut starts_count,
                    stops.as_mut_ptr(),
                    16,
                    &mut stops_count,
                )
            },
            1
        );
        assert_eq!(enabled, 1);
        assert_eq!(start, 70);
        assert_eq!(stop, 80);
        assert_eq!(starts_count, 6);
        assert_eq!(&starts[..6], &[40, 50, 60, 70, 80, 90]);
        assert_eq!(stops_count, 6);

        let mut p_enabled = 0;
        let mut p_start = 0;
        let mut p_stop = 0;
        let status = unsafe {
            coc_battery_select_charge_policy(
                2,
                65,
                85,
                starts.as_ptr(),
                starts_count,
                stops.as_ptr(),
                stops_count,
                &mut p_enabled,
                &mut p_start,
                &mut p_stop,
            )
        };
        assert_eq!(status, battery_rules::POLICY_START_NOT_ALLOWED);
        assert_eq!(unsafe { coc_battery_nearest_allowed(64, starts.as_ptr(), starts_count) }, 60);
        let mut r_enabled = 0;
        let mut r_start = 0;
        let mut r_stop = 0;
        assert_eq!(
            unsafe {
                coc_battery_restore_valid(1, 70, 80, &mut r_enabled, &mut r_start, &mut r_stop)
            },
            1
        );
        assert_eq!((r_enabled, r_start, r_stop), (1, 70, 80));
        assert_eq!(coc_battery_verify_policy(1, 70, 80, 1, 70, 80), 1);
        assert_eq!(coc_battery_verify_policy(1, 70, 80, 0, 70, 80), 0);
    }

    #[test]
    fn hardware_rules_abi_round_trip() {
        let id = b"ACPI\\CLV0002";
        assert_eq!(
            unsafe { coc_hw_core_id_index(id.as_ptr(), id.len() as i32) },
            1
        );
        let sig = b"ACPI\\CLV0002;ACPI\\CLV0001";
        assert_eq!(
            unsafe { coc_hw_core_mask_from_signature(sig.as_ptr(), sig.len() as i32) },
            3
        );
        let mut out = [0u8; 64];
        let n = unsafe { coc_hw_build_core_signature(1, out.as_mut_ptr(), 64) };
        assert_eq!(&out[..n as usize], b"ACPI\\CLV0001");
        let mut report = CocHardwareEnvironment::default();
        assert_eq!(
            unsafe {
                coc_hw_evaluate_environment(1, 3, 1, 0, 0, 0, &mut report)
            },
            1
        );
        assert_eq!(report.acpi_complete, 0);
        assert_eq!(report.missing_mask, 2);
        assert_eq!(report.previously_complete, 1);
        assert_eq!(report.had_snapshot, 1);
        assert_eq!(
            coc_hw_missing_components(0, 0, 1, 1, 0, 1),
            hardware_rules::COMPONENT_PAWNIO
        );
    }

    #[test]
    fn nvidia_rules_abi_round_trip() {
        let line = b"10, 1200, 9001, 45, N/A, 23.4, 5000, 24463";
        let mut telemetry = CocNvidiaTelemetry::default();
        assert_eq!(
            unsafe {
                coc_nvidia_parse_telemetry_csv(
                    line.as_ptr(),
                    line.len() as i32,
                    8,
                    &mut telemetry,
                )
            },
            1
        );
        assert_eq!(telemetry.valid, 1);
        assert_eq!(telemetry.has_power, 1);
        assert_eq!(telemetry.power_w, 23.4);
        assert_eq!(telemetry.has_mem_temp, 0);

        let csv = b"150.00, 175.00, 150.00, 5.00, 175.00";
        let mut limit = CocGpuPowerLimit::default();
        assert_eq!(
            unsafe {
                coc_nvidia_parse_power_csv(
                    csv.as_ptr(),
                    csv.len() as i32,
                    1,
                    &mut limit,
                )
            },
            1
        );
        assert_eq!(limit.valid, 1);
        assert_eq!(limit.current_w, 175.0);
        assert_eq!(limit.has_requested, 1);
        assert_eq!(limit.requested_w, 150.0);
        assert_eq!(limit.has_enforced, 1);
        assert_eq!(limit.enforced_w, 175.0);
        let bad = b"garbage";
        assert_eq!(
            unsafe {
                coc_nvidia_parse_power_details(bad.as_ptr(), bad.len() as i32, &mut limit)
            },
            0
        );
        assert_eq!(limit.valid, 0);
    }

    #[test]
    fn update_rules_abi_round_trip() {
        let a = b"0.0.3.24";
        let b = b"0.0.3.25";
        assert_eq!(
            unsafe { coc_update_compare_versions(a.as_ptr(), a.len() as i32, b.as_ptr(), b.len() as i32) },
            -1
        );
        let text = b"Release v1.2.3";
        let mut normalized = [0u8; 32];
        let n = unsafe {
            coc_update_normalize_version(
                text.as_ptr(),
                text.len() as i32,
                normalized.as_mut_ptr(),
                normalized.len() as i32,
            )
        };
        assert_eq!(n, 6);
        assert_eq!(&normalized[..(n - 1) as usize], b"1.2.3");
        let v = b"v";
        let mut empty = [0u8; 4];
        assert_eq!(
            unsafe {
                coc_update_normalize_version(v.as_ptr(), v.len() as i32, empty.as_mut_ptr(), 4)
            },
            1
        );
        let url = b"https://github.com/o/r/releases/tag/v2.0.1?x=1";
        let mut tag = [0u8; 32];
        let mut found = 0;
        let n = unsafe {
            coc_update_extract_tag(
                url.as_ptr(),
                url.len() as i32,
                tag.as_mut_ptr(),
                tag.len() as i32,
                &mut found,
            )
        };
        assert_eq!(found, 1);
        assert_eq!(&tag[..n as usize], b"v2.0.1");
        let mut tiny = [0u8; 2];
        assert_eq!(
            unsafe {
                coc_update_extract_tag(
                    url.as_ptr(),
                    url.len() as i32,
                    tiny.as_mut_ptr(),
                    tiny.len() as i32,
                    &mut found,
                )
            },
            -1
        );
    }

    #[test]
    fn fan_telemetry_abi_round_trip() {
        let mut buf = [0u8; 256];
        buf[2] = 0x01;
        buf[3] = 0x2C;
        buf[16] = 48;
        buf[18] = 54;
        buf[21] = 46;
        buf[40] = 45;
        let mut out = CocFanTelemetry::default();
        assert_eq!(
            unsafe { coc_telemetry_decode_fan_status(buf.as_ptr(), buf.len() as i32, &mut out) },
            1
        );
        assert_eq!(out.fan1_rpm, 7187);
        assert_eq!(out.fan1_duty, 19);
        assert_eq!(out.cpu_temp_c, 54);
        assert_eq!(out.gpu_temp_c, 46);
        assert_eq!(out.sys_temp_c, 45);
        assert_eq!(out.gpu2_temp_c, -1);
        assert_eq!(coc_telemetry_plausible_temp(5), -1);
        assert_eq!(coc_telemetry_plausible_temp(6), 6);
    }

    #[test]
    fn power_rules_abi_round_trip() {
        let a = 55i32.to_le_bytes();
        let b = 90i32.to_le_bytes();
        let t = 28.0f32.to_le_bytes();
        let mut state = CocPlState::default();
        assert_eq!(
            unsafe {
                coc_power_decode_app_state(a.as_ptr(), b.as_ptr(), t.as_ptr(), &mut state)
            },
            1
        );
        assert_eq!(state.pl1, 55);
        assert_eq!(state.pl2, 90);
        assert_eq!(state.pl1_time, 28.0);
        let mut pkg = [0u8; 256];
        pkg[8..12].copy_from_slice(&55_000_000u32.to_le_bytes());
        pkg[12..16].copy_from_slice(&90_000u32.to_le_bytes());
        pkg[219..221].copy_from_slice(&28u16.to_le_bytes());
        let mut reported = CocPlState::default();
        assert_eq!(
            unsafe { coc_power_decode_package_reported(pkg.as_ptr(), pkg.len() as i32, &mut reported) },
            1
        );
        assert_eq!(reported.pl1, 55);
        assert_eq!(reported.pl2, 90);
        assert_eq!(coc_power_validate_pl_set(55, 90, 0, 0.0), 1);
        assert_eq!(coc_power_validate_pl_set(90, 55, 0, 0.0), 0);
        let mut block = [0u8; 13];
        block[0] = 1;
        block[1..5].copy_from_slice(&55i32.to_le_bytes());
        block[5..9].copy_from_slice(&90i32.to_le_bytes());
        block[9..13].copy_from_slice(&28.0f32.to_le_bytes());
        assert_eq!(
            unsafe { coc_power_verify_pl_readback(block.as_ptr(), 13, 55, 90, 1, 28.0) },
            1
        );
        assert_eq!(coc_power_plausible_live_pl(55.0, 90.0), 1);
        let mut sw = CocGpuSwitch::default();
        assert_eq!(unsafe { coc_power_decode_gpu_switch(3, 0x0F, &mut sw) }, 1);
        assert_eq!(sw.current_mode, 3);
        assert_eq!(sw.supports_dynamic, 1);
        assert_eq!(coc_power_gpu_mode_hardware(2), 2);
        assert_eq!(coc_power_gpu_mode_supported(4, 0x08), 1);
        assert_eq!(coc_power_validate_gpu_limit(150.0, 5.0, 175.0), 1);
        assert_eq!(coc_power_validate_gpu_limit(180.0, 5.0, 175.0), 0);
    }

    #[test]
    fn lighting_rules_abi_round_trip() {
        assert_eq!(coc_lighting_per_key_matrix_offset(5), 16);
        assert_eq!(coc_lighting_per_key_brightness_raw(2), 4);
        let colors = [0x11_2233i32; 120];
        let mut matrix = [0u8; lighting_rules::PER_KEY_MATRIX_SIZE];
        assert_eq!(
            unsafe {
                coc_lighting_per_key_matrix(colors.as_ptr(), 120, matrix.as_mut_ptr(), matrix.len() as i32)
            },
            0
        );
        assert_eq!(&matrix[0..3], &[0x11, 0x22, 0x33]);
        assert_eq!(coc_lighting_legacy_effect_to_byte(3), 1);
        assert_eq!(coc_lighting_legacy_effect_from_byte(3), 13);
        assert_eq!(coc_lighting_legacy_brightness(2, 1), 102);
        assert_eq!(coc_lighting_legacy_effect_packet(13, 2), 0x3301_0002);
        assert_eq!(coc_lighting_legacy_zone_packet(0xF1, 0x0000FF, 0), 0xF1C8_0000);
        assert_eq!(coc_lighting_multizone_effect(0), 1);
        let zone_colors = [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFFFF, 0x123456, 0xABCDEF];
        let mut payload = [0u8; lighting_rules::MULTIZONE_PAYLOAD_SIZE];
        assert_eq!(
            unsafe {
                coc_lighting_multizone_payload(
                    0,
                    2,
                    3,
                    1,
                    6,
                    zone_colors.as_ptr(),
                    payload.as_mut_ptr(),
                    payload.len() as i32,
                )
            },
            0
        );
        assert_eq!(payload[1], 1);
        assert_eq!(payload[29], 0x12);
        assert_eq!(coc_lighting_lightbar_palette(0x0000FF), 6);
        assert_eq!(coc_lighting_lightbar_effect_mode(12), 5);
        let mut state = [0u8; 19];
        state[0] = 0;
        state[1] = 2;
        state[2] = 2;
        state[3] = 1;
        state[4] = 1;
        assert_eq!(unsafe { coc_lighting_lightbar_valid(state.as_ptr(), 19) }, 1);
        state[3] = 0;
        assert_eq!(unsafe { coc_lighting_lightbar_valid(state.as_ptr(), 19) }, 0);
    }

    #[test]
    fn fan_rules_abi_round_trip() {
        assert_eq!(coc_fan_rule_mode_allowed(2, 5), 1);
        assert_eq!(coc_fan_rule_mode_allowed(2, 2), 0);
        assert_eq!(coc_fan_rule_decode_mode_bits(0x10), 1);
        assert_eq!(coc_fan_rule_decode_mode_bits(0x00), -1);
        assert_eq!(coc_fan_rule_mode_accepted(0, 2), 1);
        assert_eq!(coc_fan_rule_mode_from_slot(0xFF), -1);
        assert_eq!(coc_fan_rule_mode_slot_value(1), 0);
        assert_eq!(coc_fan_rule_slot_index(3), 1);
        assert_eq!(coc_fan_rule_slot_mask(0, 2), 0x03);
        assert_eq!(coc_fan_rule_percent_raw(50), 128);
        assert_eq!(coc_fan_rule_rpm_from_counter(300), 7187);
        let mut packet = [0u8; 7];
        assert_eq!(
            unsafe { coc_fan_rule_duty_packet(2, 50, packet.as_mut_ptr(), packet.len() as i32) },
            0
        );
        assert_eq!(packet, [1, 3, 128, 0, 0, 0, 0xC1]);
    }

    #[test]
    fn fan_table_abi_round_trip() {
        let mut table = [0u8; fan_table::TABLE_SIZE];
        table[0] = 128;
        table[10] = 0x1F;
        table[11] = 0x40;
        for j in 0..fan_table::POINT_COUNT {
            table[32 + j] = (30 + j * 6) as u8;
        }
        assert_eq!(unsafe { coc_fan_table_is_valid(table.as_ptr(), table.len() as i32) }, 1);
        let temps = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];
        let duties = [20, 22, 26, 32, 40, 50, 62, 75, 92, 100];
        assert_eq!(
            unsafe {
                coc_fan_table_apply_curve(
                    table.as_mut_ptr(),
                    table.len() as i32,
                    0,
                    3,
                    temps.as_ptr(),
                    duties.as_ptr(),
                )
            },
            0
        );
        let mut decoded_temps = [0i32; fan_table::POINT_COUNT];
        let mut decoded_duties = [0i32; fan_table::POINT_COUNT];
        assert_eq!(
            unsafe {
                coc_fan_table_decode(
                    table.as_ptr(),
                    table.len() as i32,
                    decoded_temps.as_mut_ptr(),
                    decoded_duties.as_mut_ptr(),
                )
            },
            0
        );
        assert_eq!(decoded_temps, temps);
        assert_eq!(decoded_duties, duties);
        assert_eq!(unsafe { coc_fan_table_is_valid(table.as_ptr(), table.len() as i32) }, 1);
        assert_eq!(unsafe { coc_fan_table_is_valid(std::ptr::null(), 112) }, 0);
    }

    #[test]
    fn trend_abi_round_trip() {
        let point = CocTrendPoint {
            timestamp_binary: 638_000_000_000_000_123,
            cpu_temperature: 60.5,
            gpu_temperature: f64::NAN,
            cpu_power: 35.0,
            gpu_power: 20.0,
            battery_percent: 80.0,
            battery_charge: f64::NAN,
            battery_discharge: 10.0,
            cpu_fan: 1800,
            gpu_fan: -1,
            ..CocTrendPoint::default()
        };
        let mut record = [0u8; 161];
        assert_eq!(
            unsafe { coc_trend_encode_record(&point, record.as_mut_ptr(), record.len() as i32) },
            161
        );
        let header = [0x44u8, 0x4E, 0x52, 0x54, 3, 0, 0, 0, 60, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        let mut snapshot = Vec::new();
        snapshot.extend_from_slice(&header);
        snapshot.extend_from_slice(&record);
        let mut decoded = [CocTrendPoint::default(); 2];
        let mut records = 0;
        let mut torn = 0;
        let mut retention = 0;
        let n = unsafe {
            coc_trend_decode_stream(
                snapshot.as_ptr(),
                snapshot.len() as i32,
                decoded.as_mut_ptr(),
                decoded.len() as i32,
                &mut records,
                &mut torn,
                &mut retention,
            )
        };
        assert_eq!(n, 1);
        assert_eq!(records, 1);
        assert_eq!(torn, 0);
        assert_eq!(retention, 60);
        assert_eq!(decoded[0].timestamp_binary, point.timestamp_binary);
        assert_eq!(decoded[0].cpu_fan, 1800);
        assert!(decoded[0].gpu_temperature.is_nan());

        let mut built = vec![0u8; 24 + 161];
        let written = unsafe {
            coc_trend_build_snapshot(&point, 1, 90, 7, built.as_mut_ptr(), built.len() as i32)
        };
        assert_eq!(written as usize, built.len());
        let mut decoded_legacy = [CocTrendPoint::default(); 1];
        let mut legacy = Vec::new();
        legacy.extend_from_slice(&0x54524E44i32.to_le_bytes());
        legacy.extend_from_slice(&1i32.to_le_bytes());
        legacy.extend_from_slice(&1i32.to_le_bytes());
        legacy.extend_from_slice(&638_000_000_000_000_123i64.to_le_bytes());
        for _ in 0..4 {
            legacy.extend_from_slice(&1.5f64.to_le_bytes());
        }
        legacy.extend_from_slice(&1000i32.to_le_bytes());
        legacy.extend_from_slice(&(-1i32).to_le_bytes());
        for _ in 0..3 {
            legacy.extend_from_slice(&2.5f64.to_le_bytes());
        }
        assert_eq!(
            unsafe {
                coc_trend_decode_legacy_v1(
                    legacy.as_ptr(),
                    legacy.len() as i32,
                    decoded_legacy.as_mut_ptr(),
                    1,
                )
            },
            1
        );
        assert_eq!(decoded_legacy[0].cpu_fan, 1000);
        assert_eq!(decoded_legacy[0].battery_discharge, 2.5);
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

    #[test]
    fn display_gpu_scan_abi_round_trip() {
        assert_eq!(coc_display_mode_allowed(1920, 1080, 60, 32), 1);
        assert_eq!(coc_display_mode_allowed(1920, 1080, 60, 16), 0);
        assert_eq!(coc_display_is_internal_target(6, 0), 1);
        let candidates = [
            CocDisplayModeCandidate { width: 1920, height: 1080, refresh_rate: 60, bits_per_pel: 32 },
            CocDisplayModeCandidate { width: 2560, height: 1600, refresh_rate: 165, bits_per_pel: 32 },
            CocDisplayModeCandidate { width: 1920, height: 1080, refresh_rate: 60, bits_per_pel: 32 },
            CocDisplayModeCandidate { width: 100, height: 100, refresh_rate: 60, bits_per_pel: 32 },
        ];
        let mut modes = [CocDisplayMode::default(); 4];
        let n = unsafe {
            coc_display_select_modes(
                candidates.as_ptr(),
                candidates.len() as i32,
                modes.as_mut_ptr(),
                modes.len() as i32,
            )
        };
        assert_eq!(n, 2);
        assert_eq!(modes[0], CocDisplayMode { width: 2560, height: 1600, refresh_rate: 165 });
        assert_eq!(modes[1], CocDisplayMode { width: 1920, height: 1080, refresh_rate: 60 });

        let name = b"pid_4321_luid_0x00000001_0x0000ABCD_phys_7";
        assert_eq!(unsafe { coc_gpu_parse_pid(name.as_ptr(), name.len() as i32) }, 4321);
        assert_eq!(coc_gpu_clamp_percent(140.0), 100.0);
        let mut token = [0u8; 32];
        let len =
            unsafe { coc_gpu_luid_token(0x00000001_0000ABCDu64, token.as_mut_ptr(), token.len() as i32) };
        assert_eq!(&token[..len as usize], b"luid_0x00000001_0x0000ABCD");
        assert_eq!(coc_gpu_matches_luid(0x00000001_0000ABCD, 0x0000ABCD, 1), 1);
        assert_eq!(
            unsafe {
                coc_gpu_matches_perf_instance(
                    1,
                    0x00000001_0000ABCD,
                    1,
                    7,
                    name.as_ptr(),
                    name.len() as i32,
                )
            },
            1
        );
        assert_eq!(coc_lighting_decode_scan(0x1C, 13, 1), 0xE01C);
        assert_eq!(coc_lighting_map_scan(0xE036), 0x36);
    }

    #[test]
    fn lightbar_cleanup_power_abi_round_trip() {
        let mut state = [0u8; 19];
        let mut commands = [0u8; 13];
        let mut mode = 0;
        let mut brightness = 0;
        let mut speed = 0;
        let mut color = 0;
        let existing = [4u8; 19];
        let count = unsafe {
            coc_lighting_lightbar_plan(
                0,
                2,
                2,
                3,
                existing.as_ptr(),
                existing.len() as i32,
                &mut mode,
                &mut brightness,
                &mut speed,
                &mut color,
                state.as_mut_ptr(),
                state.len() as i32,
                commands.as_mut_ptr(),
                commands.len() as i32,
            )
        };
        assert_eq!(count, 4);
        assert_eq!((mode, brightness, speed, color), (0, 2, 2, 3));
        assert_eq!(commands[0], 4);
        assert_eq!(&commands[1..4], &[2, 1, 2]);
        assert_eq!(&commands[4..7], &[1, 5, 0]);
        assert_eq!(&commands[7..10], &[2, 3, 3]);
        assert_eq!(&commands[10..13], &[2, 2, 3]);
        assert_eq!(state[0], 0);
        assert_eq!(state[1], 2);
        assert_eq!(state[2], 2);
        assert_eq!(state[3], 3);
        assert_eq!(state[4], 4);
        assert_eq!(coc_lighting_lightbar_palette_rgb(6), 0x0000FF);
        assert_eq!(coc_lighting_hsv_hue_color(240.0), 0x2828FF);
        assert_eq!(coc_power_mode_to_hardware(3), 1);
        assert_eq!(coc_power_mode_from_hardware(1), 3);

        let quiet = b"";
        let uninstall = b"C:\\CC\\unins000.exe /LOG";
        let product = b"{P}";
        let mut exe = [0u8; 256];
        let mut args = [0u8; 256];
        let mut exe_len = 0;
        let mut args_len = 0;
        let result = unsafe {
            coc_cleanup_build_uninstall(
                quiet.as_ptr(),
                quiet.len() as i32,
                uninstall.as_ptr(),
                uninstall.len() as i32,
                product.as_ptr(),
                product.len() as i32,
                0,
                exe.as_mut_ptr(),
                exe.len() as i32,
                &mut exe_len,
                args.as_mut_ptr(),
                args.len() as i32,
                &mut args_len,
            )
        };
        assert_eq!(result, 0);
        assert_eq!(&exe[..exe_len as usize], b"C:\\CC\\unins000.exe");
        assert_eq!(
            &args[..args_len as usize],
            b"/LOG /VERYSILENT /NORESTART /SUPPRESSMSGBOXES"
        );
    }

    #[test]
    fn battery_derive_abi_round_trip() {
        let mut derived = CocBatteryDerived::default();
        let ok = unsafe {
            coc_battery_derive(
                1,
                80_000.0,
                1,
                78_000.0,
                1,
                39_000.0,
                1,
                15.2,
                15_200,
                50,
                1,
                0,
                1,
                6,
                &mut derived,
            )
        };
        assert_eq!(ok, 1);
        assert_eq!(derived.has_design_wh, 1);
        assert_eq!(derived.design_wh, 80.0);
        assert_eq!(derived.full_mah, 5132);
        assert_eq!(derived.health_percent, 97.5);
        assert_eq!(derived.voltage_v, 15.2);
        assert_eq!(derived.status_code, battery_rules::BATTERY_STATUS_CHARGING);
        let mut year = 0;
        let mut month = 0;
        let mut day = 0;
        assert_eq!(
            unsafe { coc_battery_decode_date_number(20_240_517, &mut year, &mut month, &mut day) },
            1
        );
        assert_eq!((year, month, day), (2024, 5, 17));
        assert_eq!(
            unsafe { coc_battery_decode_date_number(20_230_229, &mut year, &mut month, &mut day) },
            0
        );
        assert_eq!(
            coc_battery_classify_health(1, 99.1, 1, 128, 1, 2.0),
            battery_rules::HEALTH_HEALTHY
        );
        assert_eq!(
            coc_battery_classify_health(1, 60.0, 1, 10, 1, 1.0),
            battery_rules::HEALTH_REPLACE
        );
    }

    #[test]
    fn legacy_fan_abi_decode_and_encode() {
        let mut reply = [0u8; 0x28];
        reply[0x10..0x18].copy_from_slice(&[40, 63, 60, 91, 80, 135, 100, 255]);
        let mut temps = [0u8; 12];
        let mut raw = [0u8; 12];
        let mut present = [0u8; 3];
        assert_eq!(
            unsafe {
                coc_legacy_fan_decode(
                    reply.as_ptr(),
                    reply.len() as i32,
                    temps.as_mut_ptr(),
                    raw.as_mut_ptr(),
                    present.as_mut_ptr(),
                )
            },
            1
        );
        assert_eq!(present, [1, 0, 0]);
        assert_eq!(temps[0..4], [40, 60, 80, 100]);
        assert_eq!(
            unsafe {
                coc_legacy_fan_decode(
                    reply.as_ptr(),
                    1_000_000,
                    temps.as_mut_ptr(),
                    raw.as_mut_ptr(),
                    present.as_mut_ptr(),
                )
            },
            0,
            "oversized caller lengths must be rejected before building a slice"
        );

        let mut duties = [0u8; 12];
        let base = [50u8, 60, 70, 100];
        for fan in 0..3 {
            duties[fan * 4..fan * 4 + 4].copy_from_slice(&base);
        }
        let flags = [1u8, 0, 0];
        let mut payload = [0u8; 256];
        assert_eq!(
            unsafe {
                coc_legacy_fan_encode(
                    temps.as_ptr(),
                    duties.as_ptr(),
                    flags.as_ptr(),
                    payload.as_mut_ptr(),
                )
            },
            0
        );
        assert_eq!(&payload[2..6], &[60, 153, 80, 179]);
        assert_eq!(&payload[6..14], &[0, 0, 0, 0, 0, 0, 0, 0]);
        assert_eq!(&payload[28..32], &[0, 0, 0, 0]);
        assert_eq!(unsafe { coc_legacy_fan_encode(temps.as_ptr(), duties.as_ptr(), flags.as_ptr(), std::ptr::null_mut()) }, -1);
    }

    #[test]
    fn rejects_null_and_misaligned_pointers() {
        let bytes = [0u32; 8];
        let misaligned_i32 = unsafe { (bytes.as_ptr() as *const u8).add(1) as *const i32 };
        assert_eq!(
            unsafe { coc_battery_nearest_allowed(50, misaligned_i32, 1) },
            50
        );
        let curve_bytes = [0u8; 64];
        let misaligned_curve =
            unsafe { (curve_bytes.as_ptr() as *const u8).add(1) as *const CocFanCurvePoint };
        assert!(unsafe { coc_fan_curve_evaluate(misaligned_curve, 1, 50.0) }.is_nan());

        let candidates = [CocDisplayModeCandidate {
            width: 1920,
            height: 1080,
            refresh_rate: 60,
            bits_per_pel: 32,
        }];
        let misaligned_candidates =
            unsafe { (candidates.as_ptr() as *const u8).add(1) as *const CocDisplayModeCandidate };
        let mut modes = [CocDisplayMode::default(); 2];
        assert_eq!(
            unsafe {
                coc_display_select_modes(misaligned_candidates, 1, modes.as_mut_ptr(), 2)
            },
            -1
        );

        let point = CocTrendPoint::default();
        let misaligned_point =
            unsafe { (std::ptr::addr_of!(point) as *const u8).add(1) as *const CocTrendPoint };
        let mut record = [0u8; 161];
        assert_eq!(
            unsafe { coc_trend_encode_record(misaligned_point, record.as_mut_ptr(), 161) },
            -1
        );

        let quiet = b"";
        let uninstall = b"C:\\CC\\unins000.exe";
        let product = b"";
        let mut exe_len = 0;
        let mut args_len = 0;
        let mut args = [0u8; 64];
        let rc = unsafe {
            coc_cleanup_build_uninstall(
                quiet.as_ptr(),
                0,
                uninstall.as_ptr(),
                uninstall.len() as i32,
                product.as_ptr(),
                0,
                0,
                std::ptr::null_mut(),
                64,
                &mut exe_len,
                args.as_mut_ptr(),
                args.len() as i32,
                &mut args_len,
            )
        };
        assert_eq!(rc, -1);

        let mut telemetry = CocNvidiaTelemetry::default();
        let text = b"10, 1200, 9001, 45, 50, 23.4, 5000, 24463";
        assert_eq!(
            unsafe {
                coc_nvidia_parse_telemetry_csv(
                    text.as_ptr(),
                    text.len() as i32,
                    -1,
                    &mut telemetry,
                )
            },
            0
        );
        assert_eq!(telemetry.valid, 0);
        let details = "GPU Power Readings\n    Current Power Limit : \u{00E9}\u{00E9}\n";
        let mut limit = CocGpuPowerLimit::default();
        assert_eq!(
            unsafe {
                coc_nvidia_parse_power_details(
                    details.as_ptr(),
                    details.len() as i32,
                    &mut limit,
                )
            },
            0
        );
    }

    #[test]
    fn trend_decode_accepts_null_output_when_capacity_is_zero() {
        let mut header = [0u8; 24];
        let encoded = unsafe {
            coc_trend_build_snapshot(
                std::ptr::null(),
                0,
                60,
                0,
                header.as_mut_ptr(),
                header.len() as i32,
            )
        };
        assert_eq!(encoded, 24);
        let mut records = -1;
        let mut torn = -1;
        let mut retention = -1;
        let count = unsafe {
            coc_trend_decode_stream(
                header.as_ptr(),
                header.len() as i32,
                std::ptr::null_mut(),
                0,
                &mut records,
                &mut torn,
                &mut retention,
            )
        };
        assert_eq!(count, 0);
        assert_eq!(records, 0);
        assert_eq!(torn, 0);
        assert_eq!(retention, 60);

        let mut legacy = [0u8; 12];
        legacy[0..4].copy_from_slice(&trend_codec::FILE_MAGIC.to_le_bytes());
        legacy[4..8].copy_from_slice(&trend_codec::FILE_VERSION_LEGACY.to_le_bytes());
        legacy[8..12].copy_from_slice(&0i32.to_le_bytes());
        let legacy_count = unsafe {
            coc_trend_decode_legacy_v1(
                legacy.as_ptr(),
                legacy.len() as i32,
                std::ptr::null_mut(),
                0,
            )
        };
        assert_eq!(legacy_count, 0);
    }

    #[test]
    fn win32_abi_read_only_queries() {
        assert!(coc_system_idle_time_ms() <= u64::from(u32::MAX));
        let ac = coc_system_on_ac_power();
        assert!((-1..=1).contains(&ac));
    }
}
