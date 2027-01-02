// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure power limit and GPU mode rules decoded from DCHU buffers.
//! DCHU/MSR/PawnIO transport stays managed.

pub const POWER_LIMIT_MIN_WATTS: i32 = 1;
pub const POWER_LIMIT_MAX_WATTS: i32 = 4095;
pub const LIVE_POWER_LIMIT_MAX_WATTS: f64 = 4096.0;
pub const POWER_MODE_QUIET: i32 = 0;
pub const POWER_MODE_ENTERTAINMENT: i32 = 1;
pub const POWER_MODE_PERFORMANCE: i32 = 2;
pub const POWER_MODE_POWER_SAVING: i32 = 3;

const POWER_MODE_ORDER: [i32; 4] = [
    POWER_MODE_QUIET,
    POWER_MODE_PERFORMANCE,
    POWER_MODE_ENTERTAINMENT,
    POWER_MODE_POWER_SAVING,
];

pub const PL_TIME_MIN: f32 = 1.0;
pub const PL_TIME_MAX: f32 = 128.0;
// Control Center PL1 time choices. Reads can still report other values; never
// round such a value to a different setting on behalf of the user.
const PL_TIME_OPTIONS: [u8; 24] = [
    1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128,
];
pub const GPU_POWER_LIMIT_TOLERANCE_W: f64 = 0.5;

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct PlState {
    pub pl1: i32,
    pub pl2: i32,
    pub pl1_time: f32,
    pub pl2_time: f32,
    pub pl1_set: i32,
    pub pl2_set: i32,
    pub pl1_time_set: i32,
    pub pl2_time_set: i32,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct GpuSwitch {
    pub valid: i32,
    pub current_mode: i32,
    pub supports_integrated: i32,
    pub supports_discrete: i32,
    pub supports_hybrid: i32,
    pub supports_dynamic: i32,
}

fn read_i32_le(bytes: &[u8], offset: usize) -> Option<i32> {
    let slice: [u8; 4] = bytes.get(offset..offset + 4)?.try_into().ok()?;
    Some(i32::from_le_bytes(slice))
}

fn read_u32_le(bytes: &[u8], offset: usize) -> Option<u32> {
    let slice: [u8; 4] = bytes.get(offset..offset + 4)?.try_into().ok()?;
    Some(u32::from_le_bytes(slice))
}

fn read_u16_le(bytes: &[u8], offset: usize) -> Option<u16> {
    let slice: [u8; 2] = bytes.get(offset..offset + 2)?.try_into().ok()?;
    Some(u16::from_le_bytes(slice))
}

fn read_f32_le(bytes: &[u8], offset: usize) -> Option<f32> {
    let slice: [u8; 4] = bytes.get(offset..offset + 4)?.try_into().ok()?;
    Some(f32::from_le_bytes(slice))
}

fn valid_watts(value: i32) -> bool {
    (POWER_LIMIT_MIN_WATTS..=POWER_LIMIT_MAX_WATTS).contains(&value)
}

fn valid_time(value: f32) -> bool {
    value.is_finite() && value >= PL_TIME_MIN && value <= PL_TIME_MAX
}

/// Decodes DCHU AppSettings page 6 saved values: i32 PL1, i32 PL2, f32 PL time.
pub fn decode_app_state(pl1_bytes: &[u8], pl2_bytes: &[u8], time_bytes: &[u8]) -> Option<PlState> {
    let a = read_i32_le(pl1_bytes, 0)?;
    let b = read_i32_le(pl2_bytes, 0)?;
    let t = read_f32_le(time_bytes, 0)?;
    let mut state = PlState::default();
    if valid_watts(a) {
        state.pl1 = a;
        state.pl1_set = 1;
    }
    if valid_watts(b) {
        state.pl2 = b;
        state.pl2_set = 1;
    }
    if valid_time(t) {
        state.pl1_time = t;
        state.pl1_time_set = 1;
    }
    Some(state)
}

fn scale_power_raw(raw: u32) -> f64 {
    if raw >= 1_000_000 {
        raw as f64 / 1_000_000.0
    } else if raw >= 1_000 {
        raw as f64 / 1_000.0
    } else {
        raw as f64
    }
}

/// Decodes DCHU package 18 reported PL values: u32 LE at [8..12] and [12..16] auto-scaled
/// to watts, and the PL1 time window u16 LE at [219..221]. These fields track the current
/// platform state (observed matching live MSR/MMIO writes), so they are not a static BIOS
/// default. Returns None when nothing valid was reported (matching the managed
/// `pl1 > 0 || pl2 > 0 || pl1TimeSet` check).
pub fn decode_package_reported(pkg: &[u8]) -> Option<PlState> {
    if pkg.len() < 221 {
        return None;
    }
    let raw1 = read_u32_le(pkg, 8)?;
    let raw2 = read_u32_le(pkg, 12)?;
    let mut state = PlState::default();
    let d1 = scale_power_raw(raw1).round_ties_even() as i32;
    let d2 = scale_power_raw(raw2).round_ties_even() as i32;
    if valid_watts(d1) {
        state.pl1 = d1;
        state.pl1_set = 1;
    }
    if valid_watts(d2) {
        state.pl2 = d2;
        state.pl2_set = 1;
    }
    if let Some(t) = read_u16_le(pkg, 219) {
        if (1..=128).contains(&t) {
            state.pl1_time = t as f32;
            state.pl1_time_set = 1;
        }
    }
    if state.pl1 > 0 || state.pl2 > 0 || state.pl1_time_set != 0 {
        Some(state)
    } else {
        None
    }
}

/// Validates a requested PL1/PL2/time tuple. Returns 1 when accepted, 0 otherwise.
pub fn validate_pl_set(pl1: i32, pl2: i32, has_time: i32, time: f32) -> i32 {
    if !valid_watts(pl1) || !valid_watts(pl2) || pl1 > pl2 {
        return 0;
    }
    match has_time {
        0 => 1,
        1 if PL_TIME_OPTIONS.iter().any(|&t| f32::from(t) == time) => 1,
        _ => 0,
    }
}

/// Verifies the 13-byte page 6 read-back block written by SetPl1Pl2:
/// [0] saved flag = 1, [1..5] i32 PL1, [5..9] i32 PL2, [9..13] f32 PL time.
pub fn verify_pl_readback(block: &[u8], pl1: i32, pl2: i32, has_time: i32, time: f32) -> i32 {
    if block.len() != 13 || validate_pl_set(pl1, pl2, has_time, time) == 0 {
        return 0;
    }
    let flag_ok = block[0] == 1;
    let pl1_ok = read_i32_le(block, 1) == Some(pl1);
    let pl2_ok = read_i32_le(block, 5) == Some(pl2);
    // This is a saved IEEE-754 value, not a sampled measurement.
    let time_ok = has_time == 0 || read_f32_le(block, 9) == Some(time);
    if flag_ok && pl1_ok && pl2_ok && time_ok { 1 } else { 0 }
}

/// Checks the live MSR 0x610 values accepted by TryReadLivePl1Pl2.
pub fn plausible_live_pl(pl1: f64, pl2: f64) -> i32 {
    let ok = |v: f64| v >= POWER_LIMIT_MIN_WATTS as f64 && v <= LIVE_POWER_LIMIT_MAX_WATTS && v.is_finite();
    if ok(pl1) && ok(pl2) { 1 } else { 0 }
}

/// Decodes the package 21 GPU switch block; returns `valid = 0` when either byte is zero.
pub fn decode_gpu_switch(current: u8, mask: u8) -> GpuSwitch {
    if current == 0 || mask == 0 {
        return GpuSwitch::default();
    }
    let current_mode = match current {
        1 => 1,
        2 => 2,
        3 => 3,
        4 => 4,
        _ => 3,
    };
    GpuSwitch {
        valid: 1,
        current_mode,
        supports_integrated: if mask & 0x01 != 0 { 1 } else { 0 },
        supports_discrete: if mask & 0x02 != 0 { 1 } else { 0 },
        supports_hybrid: if mask & 0x04 != 0 { 1 } else { 0 },
        supports_dynamic: if mask & 0x08 != 0 { 1 } else { 0 },
    }
}

/// Maps a GPU mode enum value to the package 22 hardware byte (0 when invalid).
pub fn gpu_mode_hardware(mode: i32) -> i32 {
    if (1..=4).contains(&mode) { mode } else { 0 }
}

/// Whether a GPU mode is declared by the package 21 capability mask.
pub fn gpu_mode_supported(mode: i32, mask: i32) -> bool {
    let bit = match mode {
        1 => 0x01,
        2 => 0x02,
        3 => 0x04,
        4 => 0x08,
        _ => return false,
    };
    mask & bit != 0
}

/// Validates a requested NVIDIA board limit against the reported min/max range.
pub fn validate_gpu_power_limit(watts: f64, min_w: f64, max_w: f64) -> bool {
    if !watts.is_finite() || watts <= 0.0 || !min_w.is_finite() || !max_w.is_finite() {
        return false;
    }
    // A tolerance for detecting locked ranges must not extend the write range.
    min_w >= 0.0 && max_w - min_w >= GPU_POWER_LIMIT_TOLERANCE_W
        && watts >= min_w && watts <= max_w && watts <= 1000.0
}

/// Maps the UI power-mode enum to the hardware/EC mode byte (same order as Control Center).
pub fn power_mode_to_hardware(mode: i32) -> i32 {
    match mode {
        POWER_MODE_QUIET => 0,
        POWER_MODE_POWER_SAVING => 1,
        POWER_MODE_PERFORMANCE => 2,
        POWER_MODE_ENTERTAINMENT => 3,
        _ => 3,
    }
}

/// Maps the EC/DCHU hardware power-mode byte back to the UI power-mode enum.
pub fn power_mode_from_hardware(value: i32) -> i32 {
    match value {
        1 => POWER_MODE_POWER_SAVING,
        2 => POWER_MODE_PERFORMANCE,
        3 => POWER_MODE_ENTERTAINMENT,
        _ => POWER_MODE_QUIET,
    }
}

/// Returns the power modes exposed by the firmware capability mask in FnKey cycle order:
/// Quiet -> Performance -> Entertainment -> Power Saving. Quiet is always offered; mask 0
/// (unavailable capability packet) falls back to all four modes.
pub fn available_power_modes(mask: i32) -> Vec<i32> {
    if mask == 0 {
        return POWER_MODE_ORDER.to_vec();
    }
    let mut available = Vec::with_capacity(4);
    for candidate in POWER_MODE_ORDER {
        let hardware = power_mode_to_hardware(candidate);
        if candidate == POWER_MODE_QUIET || (mask & (1 << hardware)) != 0 {
            available.push(candidate);
        }
    }
    available
}

/// Returns the next power mode in the FnKey cycle for the given mask.
pub fn cycle_power_mode(current: i32, mask: i32) -> i32 {
    let available = available_power_modes(mask);
    if available.is_empty() {
        return current;
    }
    let index = match available.iter().position(|&m| m == current) {
        Some(i) => i,
        None => available.len().wrapping_sub(1),
    };
    available[(index + 1) % available.len()]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn app_state_decodes_valid_values() {
        let mut a = 55i32.to_le_bytes().to_vec();
        let mut b = 90i32.to_le_bytes().to_vec();
        let mut t = 28.0f32.to_le_bytes().to_vec();
        let state = decode_app_state(&a, &b, &t).unwrap();
        assert_eq!(state.pl1, 55);
        assert_eq!(state.pl2, 90);
        assert_eq!(state.pl1_time, 28.0);
        assert_eq!(state.pl1_set, 1);
        assert_eq!(state.pl1_time_set, 1);
        assert_eq!(state.pl2_time_set, 0);

        a[0] = 0;
        b = 5000i32.to_le_bytes().to_vec();
        t = f32::NAN.to_le_bytes().to_vec();
        let state = decode_app_state(&a, &b, &t).unwrap();
        assert_eq!(state.pl1_set, 0);
        assert_eq!(state.pl2_set, 0);
        assert_eq!(state.pl1_time_set, 0);
        assert!(decode_app_state(&a[..3], &b, &t).is_none());
    }

    #[test]
    fn package_reported_scales_units() {
        let mut pkg = vec![0u8; 256];
        pkg[8..12].copy_from_slice(&55_000_000u32.to_le_bytes()); // uW -> 55 W
        pkg[12..16].copy_from_slice(&90_000u32.to_le_bytes()); // mW -> 90 W
        pkg[219..221].copy_from_slice(&28u16.to_le_bytes());
        let state = decode_package_reported(&pkg).unwrap();
        assert_eq!(state.pl1, 55);
        assert_eq!(state.pl2, 90);
        assert_eq!(state.pl1_time, 28.0);
        assert_eq!(state.pl1_time_set, 1);

        pkg[8..12].copy_from_slice(&1_000_000u32.to_le_bytes());
        pkg[12..16].copy_from_slice(&1_000u32.to_le_bytes());
        pkg[219..221].copy_from_slice(&9u16.to_le_bytes());
        let low = decode_package_reported(&pkg[..221]).unwrap();
        assert_eq!((low.pl1, low.pl2, low.pl1_time), (1, 1, 9.0));
        assert_eq!(low.pl2_time_set, 0);
        // A reported window can be displayed even if it is not a writable option.
        assert_eq!(validate_pl_set(1, 1, 1, low.pl1_time), 0);

        pkg[8..12].copy_from_slice(&0u32.to_le_bytes());
        pkg[12..16].copy_from_slice(&0u32.to_le_bytes());
        pkg[219..221].copy_from_slice(&0u16.to_le_bytes());
        assert!(decode_package_reported(&pkg).is_none());
        assert!(decode_package_reported(&pkg[..220]).is_none());
    }

    #[test]
    fn validation_and_readback() {
        assert_eq!(validate_pl_set(55, 90, 0, 0.0), 1);
        assert_eq!(validate_pl_set(0, 90, 0, 0.0), 0);
        assert_eq!(validate_pl_set(100, 90, 0, 0.0), 0);
        assert_eq!(validate_pl_set(55, 90, 1, f32::NAN), 0);
        assert_eq!(validate_pl_set(55, 90, 1, 128.0), 1);
        assert_eq!(validate_pl_set(55, 90, 1, 129.0), 0);
        assert_eq!(validate_pl_set(1, 4095, 1, 1.0), 1);
        assert_eq!(validate_pl_set(1, 4096, 1, 1.0), 0);
        assert_eq!(validate_pl_set(1, 4095, 1, 9.0), 0);
        assert_eq!(validate_pl_set(1, 4095, 1, 28.5), 0);
        assert_eq!(validate_pl_set(1, 4095, 2, 28.0), 0);
        for t in PL_TIME_OPTIONS {
            assert_eq!(validate_pl_set(1, 4095, 1, f32::from(t)), 1);
        }

        let mut block = [0u8; 13];
        block[0] = 1;
        block[1..5].copy_from_slice(&55i32.to_le_bytes());
        block[5..9].copy_from_slice(&90i32.to_le_bytes());
        block[9..13].copy_from_slice(&28.0f32.to_le_bytes());
        assert_eq!(verify_pl_readback(&block, 55, 90, 0, 0.0), 1);
        assert_eq!(verify_pl_readback(&block, 55, 91, 0, 0.0), 0);
        assert_eq!(verify_pl_readback(&block, 55, 90, 1, 28.0), 1);
        assert_eq!(verify_pl_readback(&block[..12], 55, 90, 1, 28.0), 0);
        block[9..13].copy_from_slice(&28.005f32.to_le_bytes());
        assert_eq!(verify_pl_readback(&block, 55, 90, 1, 28.0), 0);
        block[0] = 0;
        assert_eq!(verify_pl_readback(&block, 55, 90, 0, 0.0), 0);
        assert_eq!(plausible_live_pl(55.0, 90.0), 1);
        assert_eq!(plausible_live_pl(0.0, 90.0), 0);
        assert_eq!(plausible_live_pl(55.0, 4095.875), 1);
        assert_eq!(plausible_live_pl(55.0, 4097.0), 0);
    }

    #[test]
    fn power_mode_order_and_cycle() {
        assert_eq!(power_mode_to_hardware(POWER_MODE_QUIET), 0);
        assert_eq!(power_mode_to_hardware(POWER_MODE_POWER_SAVING), 1);
        assert_eq!(power_mode_to_hardware(POWER_MODE_PERFORMANCE), 2);
        assert_eq!(power_mode_to_hardware(POWER_MODE_ENTERTAINMENT), 3);
        assert_eq!(power_mode_to_hardware(99), 3);
        assert_eq!(power_mode_from_hardware(0), POWER_MODE_QUIET);
        assert_eq!(power_mode_from_hardware(1), POWER_MODE_POWER_SAVING);
        assert_eq!(power_mode_from_hardware(2), POWER_MODE_PERFORMANCE);
        assert_eq!(power_mode_from_hardware(3), POWER_MODE_ENTERTAINMENT);
        assert_eq!(power_mode_from_hardware(99), POWER_MODE_QUIET);
        assert_eq!(available_power_modes(0), vec![0, 2, 1, 3]);
        assert_eq!(available_power_modes(0x0C), vec![0, 2, 1]);
        assert_eq!(available_power_modes(0x01), vec![0]);
        assert_eq!(available_power_modes(0x0F), vec![0, 2, 1, 3]);
        assert_eq!(cycle_power_mode(0, 0x0C), 2);
        assert_eq!(cycle_power_mode(2, 0x0C), 1);
        assert_eq!(cycle_power_mode(1, 0x0C), 0);
        assert_eq!(cycle_power_mode(3, 0x0F), 0);
        assert_eq!(cycle_power_mode(9, 0x0C), 0);
    }

    #[test]
    fn gpu_switch_and_power_limit() {
        let sw = decode_gpu_switch(3, 0x0F);
        assert_eq!(sw.valid, 1);
        assert_eq!(sw.current_mode, 3);
        assert_eq!(sw.supports_integrated, 1);
        assert_eq!(sw.supports_dynamic, 1);
        assert_eq!(decode_gpu_switch(0, 0x0F).valid, 0);
        assert_eq!(decode_gpu_switch(1, 0).valid, 0);
        assert_eq!(decode_gpu_switch(9, 0x01).current_mode, 3);
        assert_eq!(gpu_mode_hardware(2), 2);
        assert_eq!(gpu_mode_hardware(0), 0);
        assert!(gpu_mode_supported(4, 0x08));
        assert!(!gpu_mode_supported(4, 0x07));
        assert!(!gpu_mode_supported(5, 0xFF));
        assert!(validate_gpu_power_limit(150.0, 5.0, 175.0));
        assert!(!validate_gpu_power_limit(176.0, 5.0, 175.0));
        assert!(validate_gpu_power_limit(175.0, 5.0, 175.0));
        assert!(!validate_gpu_power_limit(175.4, 5.0, 175.0));
        assert!(!validate_gpu_power_limit(4.9, 5.0, 175.0));
        assert!(!validate_gpu_power_limit(150.0, 150.0, 150.2));
        assert!(!validate_gpu_power_limit(f64::NAN, 5.0, 175.0));
    }
}
