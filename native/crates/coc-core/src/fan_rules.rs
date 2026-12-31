// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure fan mode and fan command rules (mode allow-lists, EC bitmap decoding, slot
//! selection, duty packet layout and tachometer conversion). EC/DCHU transport stays managed.

pub const FAN_MODE_AUTO: i32 = 0;
pub const FAN_MODE_MAX: i32 = 1;
pub const FAN_MODE_SILENT: i32 = 2;
pub const FAN_MODE_MAXQ: i32 = 5;
pub const FAN_MODE_CUSTOM: i32 = 6;

pub const POWER_MODE_QUIET: i32 = 0;
pub const POWER_MODE_ENTERTAINMENT: i32 = 1;
pub const POWER_MODE_PERFORMANCE: i32 = 2;
pub const POWER_MODE_POWER_SAVING: i32 = 3;

pub const MIN_DUTY_PERCENT: i32 = 20;
pub const MAX_DUTY_PERCENT: i32 = 100;

pub fn is_fan_mode_allowed(power_mode: i32, fan_mode: i32) -> bool {
    match power_mode {
        POWER_MODE_PERFORMANCE => matches!(
            fan_mode,
            FAN_MODE_AUTO | FAN_MODE_MAX | FAN_MODE_CUSTOM | FAN_MODE_MAXQ
        ),
        POWER_MODE_ENTERTAINMENT | POWER_MODE_POWER_SAVING => matches!(
            fan_mode,
            FAN_MODE_AUTO | FAN_MODE_SILENT | FAN_MODE_MAX | FAN_MODE_CUSTOM
        ),
        _ => matches!(
            fan_mode,
            FAN_MODE_AUTO | FAN_MODE_MAX | FAN_MODE_CUSTOM
        ),
    }
}

/// Decodes the cmd13[14] fan-mode bitmap: Auto 0x02, Max 0x10, Silent 0x08, MaxQ 0x01,
/// Custom 0x04, and AUX_BOOST 0x40 (reported by CC 4.0 firmware alone or combined with a
/// mode bit). Unknown values return None.
pub fn decode_fan_mode_bits(bits: u8) -> Option<i32> {
    if bits == 0x40 {
        return Some(FAN_MODE_AUTO);
    }
    match bits & !0x40 {
        0x02 => Some(FAN_MODE_AUTO),
        0x10 => Some(FAN_MODE_MAX),
        0x08 => Some(FAN_MODE_SILENT),
        0x01 => Some(FAN_MODE_MAXQ),
        0x04 => Some(FAN_MODE_CUSTOM),
        _ => None,
    }
}

/// Whether the live EC mode satisfies the requested mode. Auto may be reported as Silent.
pub fn is_fan_mode_accepted(wanted: i32, live: i32) -> bool {
    live == wanted || (wanted == FAN_MODE_AUTO && live == FAN_MODE_SILENT)
}

/// Decodes the per-power-mode firmware fan slot value. Full speed (1) and uninitialised
/// (0xFF) values are ignored; unknown values return None.
pub fn fan_mode_from_slot(value: i32) -> Option<i32> {
    if value == 0xFF || value == FAN_MODE_MAX {
        return None;
    }
    match value {
        FAN_MODE_AUTO | FAN_MODE_SILENT | FAN_MODE_MAXQ | FAN_MODE_CUSTOM => Some(value),
        _ => None,
    }
}

/// Stored slot value for a fan mode; full speed is stored as automatic.
pub fn fan_mode_slot_value(fan_mode: i32) -> i32 {
    if fan_mode == FAN_MODE_MAX {
        FAN_MODE_AUTO
    } else {
        fan_mode
    }
}

/// AppSettings slot offset (0..3) for a power mode; Quiet is the default slot.
pub fn fan_slot_index(power_mode: i32) -> i32 {
    match power_mode {
        POWER_MODE_POWER_SAVING => 1,
        POWER_MODE_PERFORMANCE => 2,
        POWER_MODE_ENTERTAINMENT => 3,
        _ => 0,
    }
}

/// Resolves the present fan-channel bitmask. Mask 0 falls back to slots 1..FanCount.
pub fn fan_slot_selection_mask(channel_mask: i32, fan_count: i32) -> i32 {
    let mask = channel_mask & 0x0F;
    if mask == 0 {
        let count = fan_count.clamp(1, 4);
        (1 << count) - 1
    } else {
        mask
    }
}

/// Maps a percentage 0..100 to the EC's 0..255 raw scale.
pub fn percent_to_raw(percent: i32) -> i32 {
    let percent = percent.clamp(0, 100);
    (255.0 * percent as f64 / 100.0).round_ties_even() as i32
}

/// Builds the 7-byte PK04(1)/0xC1 manual fan duty packet prefix:
/// `[1, fanIndex + 1, rawDuty, 0, 0, 0, 0xC1]`.
pub fn manual_duty_packet(slot: i32, percent: i32, out: &mut [u8]) -> i32 {
    if out.len() < 7 {
        return -1;
    }
    let percent = percent.clamp(MIN_DUTY_PERCENT, MAX_DUTY_PERCENT);
    let raw = (255.0 * percent as f64 / 100.0).round_ties_even() as i32;
    out[0] = 1;
    out[1] = slot.wrapping_add(1) as u8;
    out[2] = raw as u8;
    out[3] = 0;
    out[4] = 0;
    out[5] = 0;
    out[6] = 0xC1;
    0
}

/// Converts the EC fan counter to RPM; invalid or implausible values return 0.
pub fn rpm_from_counter(counter: i32) -> i32 {
    if counter <= 0 {
        return 0;
    }
    let rpm = 60.0 / (5.565217391304348E-05 * counter as f64) * 2.0;
    if !rpm.is_finite() || rpm < 0.0 || rpm > 20000.0 {
        return 0;
    }
    rpm.round_ties_even() as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fan_mode_allow_lists_match_power_modes() {
        assert!(is_fan_mode_allowed(POWER_MODE_PERFORMANCE, FAN_MODE_MAXQ));
        assert!(!is_fan_mode_allowed(POWER_MODE_PERFORMANCE, FAN_MODE_SILENT));
        assert!(is_fan_mode_allowed(POWER_MODE_ENTERTAINMENT, FAN_MODE_SILENT));
        assert!(!is_fan_mode_allowed(POWER_MODE_QUIET, FAN_MODE_SILENT));
        assert!(is_fan_mode_allowed(POWER_MODE_QUIET, FAN_MODE_CUSTOM));
    }

    #[test]
    fn mode_decoding_and_slot_values() {
        assert_eq!(decode_fan_mode_bits(0x02), Some(FAN_MODE_AUTO));
        assert_eq!(decode_fan_mode_bits(0x40), Some(FAN_MODE_AUTO));
        assert_eq!(decode_fan_mode_bits(0x44), Some(FAN_MODE_CUSTOM));
        assert_eq!(decode_fan_mode_bits(0x10), Some(FAN_MODE_MAX));
        assert_eq!(decode_fan_mode_bits(0x08), Some(FAN_MODE_SILENT));
        assert_eq!(decode_fan_mode_bits(0x01), Some(FAN_MODE_MAXQ));
        assert_eq!(decode_fan_mode_bits(0x04), Some(FAN_MODE_CUSTOM));
        assert_eq!(decode_fan_mode_bits(0x00), None);
        assert!(is_fan_mode_accepted(FAN_MODE_AUTO, FAN_MODE_SILENT));
        assert!(!is_fan_mode_accepted(FAN_MODE_SILENT, FAN_MODE_AUTO));
        assert_eq!(fan_mode_slot_value(FAN_MODE_MAX), FAN_MODE_AUTO);
        assert_eq!(fan_mode_slot_value(FAN_MODE_CUSTOM), FAN_MODE_CUSTOM);
        assert_eq!(fan_mode_from_slot(FAN_MODE_SILENT), Some(FAN_MODE_SILENT));
        assert_eq!(fan_mode_from_slot(FAN_MODE_MAX), None);
        assert_eq!(fan_mode_from_slot(0xFF), None);
    }

    #[test]
    fn slots_percent_and_packet() {
        assert_eq!(fan_slot_index(POWER_MODE_POWER_SAVING), 1);
        assert_eq!(fan_slot_index(POWER_MODE_PERFORMANCE), 2);
        assert_eq!(fan_slot_index(POWER_MODE_ENTERTAINMENT), 3);
        assert_eq!(fan_slot_index(POWER_MODE_QUIET), 0);
        assert_eq!(fan_slot_selection_mask(0, 2), 0x03);
        assert_eq!(fan_slot_selection_mask(0x05, 2), 0x05);
        assert_eq!(fan_slot_selection_mask(0, 9), 0x0F);
        assert_eq!(percent_to_raw(100), 255);
        assert_eq!(percent_to_raw(50), 128);
        assert_eq!(percent_to_raw(20), 51);
        let mut packet = [0u8; 7];
        assert_eq!(manual_duty_packet(2, 50, &mut packet), 0);
        assert_eq!(packet, [1, 3, 128, 0, 0, 0, 0xC1]);
    }

    #[test]
    fn rpm_conversion_guards_range() {
        assert_eq!(rpm_from_counter(0), 0);
        assert_eq!(rpm_from_counter(-5), 0);
        assert!(rpm_from_counter(100) > 20000 || rpm_from_counter(100) == 0);
        assert!(rpm_from_counter(300) > 0);
        assert_eq!(rpm_from_counter(i32::MAX), 0);
    }
}
