// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure battery charge-protection rules: decoding the package 30 capability packet and
//! selecting/validating charge policies for the package 31 write. EC/DCHU I/O stays managed.

pub const CHARGE_PACKET_MIN_LEN: usize = 48;
pub const MAX_ALLOWED_VALUES: usize = 16;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ChargeModeData {
    pub enabled: bool,
    pub start: i32,
    pub stop: i32,
    pub allowed_starts: [i32; MAX_ALLOWED_VALUES],
    pub allowed_starts_count: i32,
    pub allowed_stops: [i32; MAX_ALLOWED_VALUES],
    pub allowed_stops_count: i32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ChargeDecodeError {
    TooShort = -1,
    InvalidField = -2,
    MissingCandidates = -3,
    InvalidEnabledRange = -4,
    /* All zero is handled as None by the caller. */
}

impl ChargeModeData {
    fn empty() -> Self {
        Self {
            enabled: false,
            start: 0,
            stop: 0,
            allowed_starts: [0; MAX_ALLOWED_VALUES],
            allowed_starts_count: 0,
            allowed_stops: [0; MAX_ALLOWED_VALUES],
            allowed_stops_count: 0,
        }
    }
}

/// Decodes the package 30 response. Returns Ok(None) for an all-zero packet (feature absent),
/// Ok(Some(data)) for a valid packet, and Err(reason) for malformed values.
pub fn decode_charge_mode(packet: &[u8]) -> Result<Option<ChargeModeData>, ChargeDecodeError> {
    if packet.len() < CHARGE_PACKET_MIN_LEN {
        return Err(ChargeDecodeError::TooShort);
    }
    let head = &packet[..CHARGE_PACKET_MIN_LEN];
    if head.iter().all(|&b| b == 0) {
        return Ok(None);
    }
    if packet[0] > 1 || packet[1] > 100 || packet[2] > 100 {
        return Err(ChargeDecodeError::InvalidField);
    }
    let mut data = ChargeModeData::empty();
    data.enabled = packet[0] == 1;
    data.start = packet[1] as i32;
    data.stop = packet[2] as i32;
    for i in 16..32 {
        let value = packet[i] as i32;
        if value > 0 {
            if value > 100 {
                return Err(ChargeDecodeError::InvalidField);
            }
            let count = data.allowed_starts_count as usize;
            if !data.allowed_starts[..count].contains(&value) {
                data.allowed_starts[count] = value;
                data.allowed_starts_count += 1;
            }
        }
    }
    for i in 32..48 {
        let value = packet[i] as i32;
        if value > 0 {
            if value > 100 {
                return Err(ChargeDecodeError::InvalidField);
            }
            let count = data.allowed_stops_count as usize;
            if !data.allowed_stops[..count].contains(&value) {
                data.allowed_stops[count] = value;
                data.allowed_stops_count += 1;
            }
        }
    }
    if data.allowed_starts_count == 0 || data.allowed_stops_count == 0 {
        return Err(ChargeDecodeError::MissingCandidates);
    }
    let starts = &data.allowed_starts[..data.allowed_starts_count as usize];
    let stops = &data.allowed_stops[..data.allowed_stops_count as usize];
    if !starts.iter().any(|s| stops.iter().any(|e| s < e)) {
        return Err(ChargeDecodeError::MissingCandidates);
    }
    // Some firmware clears both thresholds when disabled. A partial/invalid pair is never
    // a usable snapshot, nor is an enabled policy outside the advertised candidates.
    if data.enabled || data.start != 0 || data.stop != 0 {
        if data.start < 1 || data.start >= data.stop {
            return Err(ChargeDecodeError::InvalidEnabledRange);
        }
        if data.enabled && (!starts.contains(&data.start) || !stops.contains(&data.stop)) {
            return Err(ChargeDecodeError::InvalidField);
        }
    }
    Ok(Some(data))
}

/// Mirrors the managed nearest-candidate selection (first minimal absolute difference wins).
pub fn nearest_allowed(allowed: &[i32], target: i32) -> i32 {
    if allowed.is_empty() {
        return target;
    }
    let target = target as i64;
    let mut best = allowed[0];
    let mut best_distance = (best as i64 - target).abs();
    for &value in &allowed[1..] {
        let distance = (value as i64 - target).abs();
        if distance < best_distance {
            best = value;
            best_distance = distance;
        }
    }
    best
}

pub const POLICY_OK: i32 = 0;
pub const POLICY_INVALID_RANGE: i32 = -1;
pub const POLICY_START_NOT_ALLOWED: i32 = -2;
pub const POLICY_STOP_NOT_ALLOWED: i32 = -3;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ChargePolicy {
    pub status: i32,
    pub enabled: i32,
    pub start: i32,
    pub stop: i32,
}

/// Computes the firmware packet values for the selected charge mode and validates them against
/// the firmware candidate lists. Mode values match the managed BatteryChargeMode enum:
/// 0 = Maximum, 1 = Recommended (exactly 70/80), 2 = Custom.
/// Unlike migration, applying a policy never snaps a request to a different threshold.
pub fn select_charge_policy(
    mode: i32,
    requested_start: i32,
    requested_stop: i32,
    allowed_starts: &[i32],
    allowed_stops: &[i32],
) -> ChargePolicy {
    let (enabled, start, stop) = match mode {
        0 => (0, allowed_starts.iter().copied().filter(|&s| s < 100).max().unwrap_or(0), 100),
        1 => (1, 70, 80),
        2 => (1, requested_start, requested_stop),
        _ => (0, 0, 0),
    };
    if !(1..=99).contains(&start) || !(2..=100).contains(&stop) || start >= stop
        || allowed_starts.is_empty() || allowed_stops.is_empty()
    {
        return ChargePolicy {
            status: POLICY_INVALID_RANGE,
            enabled,
            start,
            stop,
        };
    }
    if enabled == 1 {
        if !allowed_starts.contains(&start) {
            return ChargePolicy {
                status: POLICY_START_NOT_ALLOWED,
                enabled,
                start,
                stop,
            };
        }
        if !allowed_stops.contains(&stop) {
            return ChargePolicy {
                status: POLICY_STOP_NOT_ALLOWED,
                enabled,
                start,
                stop,
            };
        }
    }
    ChargePolicy {
        status: POLICY_OK,
        enabled,
        start,
        stop,
    }
}

/// Returns the previous policy when it is safe to write back as a rollback.
pub fn restore_policy(enabled: bool, start: i32, stop: i32) -> Option<(bool, i32, i32)> {
    if (1..=100).contains(&start) && (1..=100).contains(&stop) && start < stop {
        Some((enabled, start, stop))
    } else {
        None
    }
}

pub fn verify_policy(
    expected_enabled: bool,
    expected_start: i32,
    expected_stop: i32,
    actual_enabled: bool,
    actual_start: i32,
    actual_stop: i32,
) -> bool {
    actual_enabled == expected_enabled && actual_start == expected_start && actual_stop == expected_stop
}

pub const BATTERY_STATUS_CHARGING: i32 = 1;
pub const BATTERY_STATUS_DISCHARGING: i32 = 2;
pub const BATTERY_STATUS_ON_AC: i32 = 3;
pub const BATTERY_STATUS_FULLY_CHARGED: i32 = 4;
pub const BATTERY_STATUS_UNKNOWN: i32 = 5;

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct BatteryDerived {
    pub design_wh: f64,
    pub has_design_wh: bool,
    pub full_wh: f64,
    pub has_full_wh: bool,
    pub current_wh: f64,
    pub has_current_wh: bool,
    pub design_mah: i64,
    pub has_design_mah: bool,
    pub full_mah: i64,
    pub has_full_mah: bool,
    pub current_mah: i64,
    pub has_current_mah: bool,
    pub health_percent: f64,
    pub has_health: bool,
    pub voltage_v: f64,
    pub has_voltage: bool,
    pub status_code: i32,
}

/// Derives battery capacities, health, voltage and status from the raw WMI values.
/// Nullable WMI values are represented by their has_* flags.
pub fn derive_battery(
    has_design_mwh: bool,
    design_mwh: f64,
    has_full_mwh: bool,
    full_mwh: f64,
    has_remaining_mwh: bool,
    remaining_mwh: f64,
    has_voltage_v: bool,
    voltage_v: f64,
    design_voltage_mv: i32,
    percent: i32,
    charging: bool,
    discharging: bool,
    online: bool,
    battery_status: i32,
) -> BatteryDerived {
    let mut derived = BatteryDerived::default();
    let has_design_mwh = has_design_mwh && design_mwh.is_finite() && design_mwh > 0.0;
    let has_full_mwh = has_full_mwh && full_mwh.is_finite() && full_mwh > 0.0;
    let has_remaining_mwh = has_remaining_mwh && remaining_mwh.is_finite() && remaining_mwh >= 0.0;
    if has_design_mwh {
        derived.design_wh = design_mwh / 1000.0;
        derived.has_design_wh = true;
    }
    if has_full_mwh {
        derived.full_wh = full_mwh / 1000.0;
        derived.has_full_wh = true;
    }
    if has_remaining_mwh {
        derived.current_wh = remaining_mwh / 1000.0;
        derived.has_current_wh = true;
    }
    let usable_voltage = has_voltage_v && voltage_v.is_finite() && voltage_v > 0.0;
    if design_voltage_mv > 0 {
        let nominal_v = f64::from(design_voltage_mv) / 1000.0;
        if has_design_mwh {
            derived.design_mah = (design_mwh / nominal_v).round_ties_even() as i64;
            derived.has_design_mah = true;
        }
        if has_full_mwh {
            derived.full_mah = (full_mwh / nominal_v).round_ties_even() as i64;
            derived.has_full_mah = true;
        }
    }
    if usable_voltage && has_remaining_mwh {
        derived.current_mah = (remaining_mwh / voltage_v).round_ties_even() as i64;
        derived.has_current_mah = true;
    }
    if has_design_mwh && design_mwh > 0.0 && has_full_mwh && full_mwh > 0.0 {
        // Some Clevo battery packs report a full-charge capacity above the design value.
        derived.health_percent = (full_mwh / design_mwh * 100.0).max(0.0);
        derived.has_health = true;
    }
    if usable_voltage {
        derived.voltage_v = voltage_v;
        derived.has_voltage = true;
    }
    derived.status_code = if charging {
        BATTERY_STATUS_CHARGING
    } else if discharging {
        BATTERY_STATUS_DISCHARGING
    } else if online {
        if percent >= 99 {
            BATTERY_STATUS_FULLY_CHARGED
        } else {
            BATTERY_STATUS_ON_AC
        }
    } else if battery_status == 2 || battery_status == 3 {
        if percent >= 99 {
            BATTERY_STATUS_FULLY_CHARGED
        } else {
            BATTERY_STATUS_ON_AC
        }
    } else {
        BATTERY_STATUS_UNKNOWN
    };
    derived
}

pub const HEALTH_UNKNOWN: i32 = 0;
pub const HEALTH_HEALTHY: i32 = 1;
pub const HEALTH_DETERIORATED: i32 = 2;
pub const HEALTH_REPLACE: i32 = 3;

/// Read-only battery condition classification absorbed from Control Center 3.x
/// BatteryUtility (battery.ini defaults). Only the classification is reproduced;
/// the vendor diagnostic/refresh worker is intentionally not implemented.
///
/// Thresholds:
/// - Replace: capacity <= 65%, cycles >= 700, age >= 7 years, or
///   (65% < capacity <= 70% and 600 <= cycles < 700).
/// - Deteriorated: 6 <= age < 7 years (the active Warning=F criterion used by
///   Control Center 3.x), or data is present but does not satisfy Healthy.
/// - Healthy: (capacity > 85% and cycles < 560) or
///   (80% < capacity <= 85% and cycles < 500).
pub fn classify_battery_health(
    has_health: bool,
    health_percent: f64,
    has_cycles: bool,
    cycle_count: i32,
    has_age: bool,
    age_years: f64,
) -> i32 {
    if !has_health && !has_cycles && !has_age {
        return HEALTH_UNKNOWN;
    }
    let capacity = if has_health && health_percent.is_finite() {
        Some(health_percent.round() as i32)
    } else {
        None
    };
    let cycles = if has_cycles {
        Some(cycle_count.max(0))
    } else {
        None
    };
    let age = if has_age && age_years.is_finite() {
        Some(age_years)
    } else {
        None
    };

    let replace = capacity.map_or(false, |c| c <= 65)
        || cycles.map_or(false, |c| c >= 700)
        || age.map_or(false, |a| a >= 7.0)
        || (capacity.map_or(false, |c| c > 65 && c <= 70)
            && cycles.map_or(false, |c| (600..700).contains(&c)));
    if replace {
        return HEALTH_REPLACE;
    }
    if age.map_or(false, |a| (6.0..7.0).contains(&a)) {
        return HEALTH_DETERIORATED;
    }
    let (Some(cap), Some(cyc)) = (capacity, cycles) else {
        return HEALTH_UNKNOWN;
    };
    let healthy = (cap > 85 && cyc < 560) || (cap > 80 && cap <= 85 && cyc < 500);
    if healthy {
        HEALTH_HEALTHY
    } else {
        HEALTH_DETERIORATED
    }
}

fn days_in_month(year: i32, month: i32) -> i32 {
    match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 => {
            if (year % 4 == 0 && year % 100 != 0) || year % 400 == 0 {
                29
            } else {
                28
            }
        }
        _ => 0,
    }
}

fn civil_from_days(days_since_epoch: i64) -> (i32, i32, i32) {
    let z = days_since_epoch + 719_468;
    let era = if z >= 0 { z } else { z - 146_096 } / 146_097;
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1_460 + doe / 36_524 - doe / 146_096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    let year = if month <= 2 { y + 1 } else { y };
    (year as i32, month as i32, day as i32)
}

/// Decodes packed YYYYMMDD values or days since 1980-01-01 into calendar parts.
/// Returns false for invalid dates and out-of-range numbers.
pub fn decode_battery_date_number(
    value: i64,
    out_year: &mut i32,
    out_month: &mut i32,
    out_day: &mut i32,
) -> bool {
    if (19_800_101..=21_001_231).contains(&value) {
        let year = (value / 10_000) as i32;
        let month = ((value / 100) % 100) as i32;
        let day = (value % 100) as i32;
        if (1..=12).contains(&month)
            && (1..=31).contains(&day)
            && day <= days_in_month(year, month)
        {
            *out_year = year;
            *out_month = month;
            *out_day = day;
            return true;
        }
    }
    if value > 0 && value < 30_000 {
        // 1980-01-01 is 3652 days after the 1970-01-01 civil epoch.
        let (year, month, day) = civil_from_days(3652 + value);
        *out_year = year;
        *out_month = month;
        *out_day = day;
        return true;
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    fn packet() -> [u8; 256] {
        let mut p = [0u8; 256];
        p[0] = 1;
        p[1] = 70;
        p[2] = 80;
        for (i, v) in [40u8, 50, 60, 70, 80, 90].iter().enumerate() {
            p[16 + i] = *v;
            p[32 + i] = *v + 10;
        }
        p
    }

    #[test]
    fn decodes_packet_and_candidates() {
        let p = packet();
        let data = decode_charge_mode(&p).unwrap().unwrap();
        assert!(data.enabled);
        assert_eq!(data.start, 70);
        assert_eq!(data.stop, 80);
        assert_eq!(&data.allowed_starts[..6], &[40, 50, 60, 70, 80, 90]);
        assert_eq!(data.allowed_stops_count, 6);
        assert!(decode_charge_mode(&[0u8; 256]).unwrap().is_none());
        let mut bad = packet();
        bad[1] = 101;
        assert_eq!(decode_charge_mode(&bad), Err(ChargeDecodeError::InvalidField));
        let mut bad = packet();
        bad[1] = 80;
        bad[2] = 80;
        assert_eq!(
            decode_charge_mode(&bad),
            Err(ChargeDecodeError::InvalidEnabledRange)
        );
    }

    #[test]
    fn policy_selection_and_validation() {
        let starts = [40, 50, 60, 70, 80, 90];
        let stops = [50, 60, 70, 80, 90, 100];
        let max = select_charge_policy(0, 0, 0, &starts, &stops);
        assert_eq!(max.status, POLICY_OK);
        assert_eq!((max.enabled, max.start, max.stop), (0, 90, 100));
        let rec = select_charge_policy(1, 0, 0, &starts, &stops);
        assert_eq!((rec.enabled, rec.start, rec.stop), (1, 70, 80));
        let custom = select_charge_policy(2, 65, 85, &starts, &stops);
        assert_eq!(custom.status, POLICY_START_NOT_ALLOWED);
        let custom = select_charge_policy(2, 65, 85, &[], &[]);
        assert_eq!(custom.status, POLICY_INVALID_RANGE);
        assert_eq!((custom.start, custom.stop), (65, 85));
        assert_eq!(nearest_allowed(&starts, 64), 60);
        assert_eq!(nearest_allowed(&starts, 65), 60);
        assert_eq!(nearest_allowed(&[], 70), 70);
        assert!(restore_policy(true, 70, 80).is_some());
        assert!(restore_policy(true, 80, 80).is_none());
        assert!(verify_policy(true, 70, 80, true, 70, 80));
        assert!(!verify_policy(true, 70, 80, false, 70, 80));
        assert_eq!(nearest_allowed(&[i32::MAX], i32::MIN), i32::MAX);
        assert_eq!(nearest_allowed(&[i32::MIN], i32::MAX), i32::MIN);
    }

    #[test]
    fn battery_derivation() {
        let d = derive_battery(
            true, 80_000.0,
            true, 78_000.0,
            true, 39_000.0,
            true, 15.2,
            15_200,
            50,
            true, false, true,
            6,
        );
        assert!(d.has_design_wh && d.has_full_wh && d.has_current_wh);
        assert_eq!(d.design_wh, 80.0);
        assert_eq!(d.full_wh, 78.0);
        assert_eq!(d.current_wh, 39.0);
        assert!(d.has_design_mah && d.has_full_mah && d.has_current_mah);
        assert_eq!(d.design_mah, 5263);
        assert_eq!(d.full_mah, 5132);
        assert_eq!(d.current_mah, 2566);
        assert!(d.has_health);
        assert_eq!(d.health_percent, 97.5);
        assert!(d.has_voltage);
        assert_eq!(d.voltage_v, 15.2);
        assert_eq!(d.status_code, BATTERY_STATUS_CHARGING);

        let fallback = derive_battery(
            false, 0.0,
            true, 60_000.0,
            false, 0.0,
            false, 0.0,
            15_200,
            100,
            false, false, true,
            2,
        );
        assert!(!fallback.has_design_wh);
        assert!(!fallback.has_design_mah);
        assert!(fallback.has_full_mah);
        assert!(!fallback.has_health);
        assert!(!fallback.has_voltage);
        assert_eq!(fallback.status_code, BATTERY_STATUS_FULLY_CHARGED);

        let above_design = derive_battery(
            true, 50_000.0,
            true, 52_000.0,
            true, 10_000.0,
            true, 12.0,
            12_000,
            80,
            false, true, false,
            1,
        );
        assert_eq!(above_design.health_percent, 104.0);
        assert_eq!(above_design.status_code, BATTERY_STATUS_DISCHARGING);
        let on_ac = derive_battery(
            false, 0.0, false, 0.0, false, 0.0, false, 0.0, 0,
            70, false, false, true, 0,
        );
        assert_eq!(on_ac.status_code, BATTERY_STATUS_ON_AC);
        let unknown = derive_battery(
            false, 0.0, false, 0.0, false, 0.0, false, 0.0, 0,
            50, false, false, false, 4,
        );
        assert_eq!(unknown.status_code, BATTERY_STATUS_UNKNOWN);
    }

    #[test]
    fn battery_health_classification_matches_cc3_rules() {
        assert_eq!(classify_battery_health(false, 0.0, false, 0, false, 0.0), HEALTH_UNKNOWN);
        assert_eq!(classify_battery_health(true, 99.1, true, 128, true, 2.0), HEALTH_HEALTHY);
        assert_eq!(classify_battery_health(true, 84.0, true, 450, true, 3.0), HEALTH_HEALTHY);
        assert_eq!(classify_battery_health(true, 84.0, true, 520, true, 3.0), HEALTH_DETERIORATED);
        assert_eq!(classify_battery_health(true, 80.0, true, 100, true, 3.0), HEALTH_DETERIORATED);
        assert_eq!(classify_battery_health(true, 75.0, true, 100, true, 3.0), HEALTH_DETERIORATED);
        assert_eq!(classify_battery_health(true, 68.0, true, 620, true, 3.0), HEALTH_REPLACE);
        assert_eq!(classify_battery_health(true, 68.0, true, 580, true, 3.0), HEALTH_DETERIORATED);
        assert_eq!(classify_battery_health(true, 60.0, true, 10, true, 1.0), HEALTH_REPLACE);
        assert_eq!(classify_battery_health(true, 95.0, true, 700, true, 1.0), HEALTH_REPLACE);
        assert_eq!(classify_battery_health(true, 95.0, true, 10, true, 7.0), HEALTH_REPLACE);
        assert_eq!(classify_battery_health(true, 95.0, true, 10, true, 6.0), HEALTH_DETERIORATED);
        assert_eq!(classify_battery_health(true, 95.0, false, 0, true, 2.0), HEALTH_UNKNOWN);
        assert_eq!(classify_battery_health(false, 0.0, true, 700, false, 0.0), HEALTH_REPLACE);
        // A missing age must not fabricate a healthy/deteriorated result.
        assert_eq!(classify_battery_health(true, 50.0, false, 0, false, 0.0), HEALTH_REPLACE);
    }

    #[test]
    fn battery_date_decoding() {
        let mut y = 0;
        let mut m = 0;
        let mut d = 0;
        assert!(decode_battery_date_number(20_240_517, &mut y, &mut m, &mut d));
        assert_eq!((y, m, d), (2024, 5, 17));
        assert!(decode_battery_date_number(20_240_229, &mut y, &mut m, &mut d));
        assert_eq!((y, m, d), (2024, 2, 29));
        assert!(!decode_battery_date_number(20_230_229, &mut y, &mut m, &mut d));
        assert!(!decode_battery_date_number(20_241_301, &mut y, &mut m, &mut d));
        assert!(!decode_battery_date_number(0, &mut y, &mut m, &mut d));
        assert!(!decode_battery_date_number(-5, &mut y, &mut m, &mut d));
        assert!(!decode_battery_date_number(30_000, &mut y, &mut m, &mut d));
        assert!(decode_battery_date_number(1, &mut y, &mut m, &mut d));
        assert_eq!((y, m, d), (1980, 1, 2));
        assert!(decode_battery_date_number(365, &mut y, &mut m, &mut d));
        assert_eq!((y, m, d), (1980, 12, 31));
        assert!(decode_battery_date_number(366, &mut y, &mut m, &mut d));
        assert_eq!((y, m, d), (1981, 1, 1));
    }
}
