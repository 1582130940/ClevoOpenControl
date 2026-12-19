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
    if data.enabled && data.start > 0 && data.start >= data.stop {
        return Err(ChargeDecodeError::InvalidEnabledRange);
    }
    Ok(Some(data))
}

/// Mirrors the managed nearest-candidate selection (first minimal absolute difference wins).
pub fn nearest_allowed(allowed: &[i32], target: i32) -> i32 {
    if allowed.is_empty() {
        return target;
    }
    let mut best = allowed[0];
    let mut best_distance = (best - target).abs();
    for &value in &allowed[1..] {
        let distance = (value - target).abs();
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
/// 0 = Maximum, 1 = Recommended, everything else = Custom.
pub fn select_charge_policy(
    mode: i32,
    requested_start: i32,
    requested_stop: i32,
    allowed_starts: &[i32],
    allowed_stops: &[i32],
) -> ChargePolicy {
    let (enabled, start, stop) = match mode {
        0 => {
            let mut s = allowed_starts.last().copied().unwrap_or(100);
            if s == 0 {
                s = 100;
            }
            (0, s, 100)
        }
        1 => (
            1,
            nearest_allowed(allowed_starts, 70),
            nearest_allowed(allowed_stops, 80),
        ),
        _ => {
            let s = requested_start.clamp(1, 99);
            let min_stop = (s + 1).min(100);
            let e = requested_stop.clamp(min_stop, 100);
            (1, s, e)
        }
    };
    if !(1..=100).contains(&start) || !(1..=100).contains(&stop) || start >= stop {
        return ChargePolicy {
            status: POLICY_INVALID_RANGE,
            enabled,
            start,
            stop,
        };
    }
    if enabled == 1 {
        if !allowed_starts.is_empty() && !allowed_starts.contains(&start) {
            return ChargePolicy {
                status: POLICY_START_NOT_ALLOWED,
                enabled,
                start,
                stop,
            };
        }
        if !allowed_stops.is_empty() && !allowed_stops.contains(&stop) {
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
            p[32 + i] = 50 + (*v / 10);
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
        assert_eq!(custom.status, POLICY_OK);
        assert_eq!((custom.start, custom.stop), (65, 85));
        assert_eq!(nearest_allowed(&starts, 64), 60);
        assert_eq!(nearest_allowed(&starts, 65), 60);
        assert_eq!(nearest_allowed(&[], 70), 70);
        assert!(restore_policy(true, 70, 80).is_some());
        assert!(restore_policy(true, 80, 80).is_none());
        assert!(verify_policy(true, 70, 80, true, 70, 80));
        assert!(!verify_policy(true, 70, 80, false, 70, 80));
    }
}
