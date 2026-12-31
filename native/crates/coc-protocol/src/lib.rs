// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure DCHU packet validation rules shared with the managed hardware layer.
//!
//! The Win32 DLL loading and native calls stay in C#; these deterministic allow-lists,
//! range checks and fan-table validators run here so they can be unit-tested and reused.

pub const APP_SETTINGS_CAPACITY: i32 = 4096;
pub const PACKET_SIZE: i32 = 256;

/// Integer-read allow-list shared by the managed DCHU wrapper and the core service:
/// live camera power state (6), capability flags (16/96/122), white keyboard brightness (61),
/// GetAP/capability warm-up (70), BIOS special feature list (82), legacy integer fan info
/// (99/100), legacy integer fan RPM (112), and legacy packed charge policy (119).
pub fn is_allowed_get_integer(cmd: i32) -> bool {
    matches!(cmd, 6 | 16 | 61 | 70 | 82 | 96 | 99 | 100 | 112 | 119 | 122)
}

/// Buffer-read allow-list: 12 fan telemetry, 13 fan info/keyboard type, 17 charge
/// thresholds, 18 reported power.
pub fn is_allowed_get_buffer(cmd: i32) -> bool {
    matches!(cmd, 12 | 13 | 17 | 18)
}

pub fn validate_app_range(page: i32, offset: i32, length: i32) -> bool {
    let page_count = APP_SETTINGS_CAPACITY / PACKET_SIZE;
    if !(0..page_count).contains(&page) {
        return false;
    }
    if !(0..PACKET_SIZE).contains(&offset) {
        return false;
    }
    if length <= 0 || length > PACKET_SIZE {
        return false;
    }
    offset + length <= PACKET_SIZE
}

pub fn validate_linear_range(address: i32, length: i32) -> bool {
    if !(0..APP_SETTINGS_CAPACITY).contains(&address) {
        return false;
    }
    if length <= 0 || length > PACKET_SIZE {
        return false;
    }
    address % PACKET_SIZE + length <= PACKET_SIZE
}

pub fn validate_set_data(cmd: i32, payload: &[u8], length: i32) -> bool {
    if length <= 0 || length > PACKET_SIZE || length != payload.len() as i32 {
        return false;
    }
    let value: u32 = if length >= 4 {
        (payload[0] as u32) | ((payload[1] as u32) << 8) | ((payload[2] as u32) << 16)
    } else {
        0
    };
    let sub: u8 = if length >= 4 { payload[3] } else { 0 };
    match cmd {
        4 => {
            // PK04(1) manual fan duty packet, EC command 0xC1.
            if length != PACKET_SIZE {
                return false;
            }
            if payload[0] != 1 || !(1..=4).contains(&payload[1]) || payload[6] != 0xC1 {
                return false;
            }
            for i in 3..PACKET_SIZE as usize {
                if i != 6 && payload[i] != 0 {
                    return false;
                }
            }
            true
        }
        // Airplane hotkey/OSD enable flag (Clevo command 19): 0 disables, 1 enables.
        19 => length == 4 && sub == 0 && payload[1] == 0 && payload[2] == 0 && value <= 1,
        34 => length == 4 && sub == 0 && value <= 1,
        103 => {
            length == 4
                && (matches!(
                    sub,
                    0xE0 | 0xF0 | 0xF1 | 0xF2 | 0xF3 | 0xF4 | 0xF6 | 0x70 | 0x10 | 0x33 | 0xB0 | 0x80 | 0xA0
                ) || (sub == 0xF7 && payload[0] <= 1 && payload[1] == 0 && payload[2] == 0))
        }
        121 => {
            if length != 4 {
                return false;
            }
            match sub {
                1 => matches!(value, 0 | 1 | 2 | 5 | 6),
                14 => value <= 255,
                24 => value == 0 || ((value & 0xFF) == 0xFF && (5..=43200).contains(&(value >> 8))),
                25 => value <= 0xFF && (value & !0xC3u32) == 0,
                // Keyboard backlight at power-on: [0/1, 0, 0, 0x1E].
                30 => payload[0] <= 1 && payload[1] == 0 && payload[2] == 0,
                // One-shot fan dust-cleaning routine: 1 starts, 0 stops.
                41 => value <= 1,
                _ => false,
            }
        }
        // Legacy DCHU integer fan duty: [fan1, fan2, fan3, reserved 0] in raw 0..255 units.
        104 => length == 4 && sub == 0,
        118 => {
            // Compatibility fallback: Control Center 3.x charge limit block.
            // sub 5 = enable (0x05000001) / disable (0x05000000), sub 6 = start/stop thresholds.
            if length != 4 {
                return false;
            }
            match sub {
                5 => payload[0] <= 1 && payload[1] == 0 && payload[2] == 0,
                6 => {
                    payload[2] == 0
                        && (1..=99).contains(&payload[0])
                        && (2..=100).contains(&payload[1])
                        && payload[0] < payload[1]
                }
                _ => false,
            }
        }
        14 => {
            // Compatibility fallback: classic 4-point fan curve write (three channels).
            // Read layout uses offsets 0x10..0x27; the write layout is T2/D2/T3/D3 at
            // [2..13] and big-endian slopes at [14..31]. Only R2 is allowed here; R1/R3
            // are owned by the EC because command 14 never carries T1/T4.
            if length != PACKET_SIZE {
                return false;
            }
            if payload[0] != 0 || payload[1] != 0 || payload[32..].iter().any(|&b| b != 0) {
                return false;
            }
            for fan in 0..3usize {
                let base = 2 + fan * 4;
                let t2 = payload[base];
                let d2 = payload[base + 1];
                let t3 = payload[base + 2];
                let d3 = payload[base + 3];
                let absent = t2 == 0 && t3 == 0;
                if absent {
                    if d2 != 0 || d3 != 0 {
                        return false;
                    }
                } else if t2 > 100 || t3 > 100 || t2 >= t3 {
                    return false;
                }
                let slope_base = 14 + fan * 6;
                if payload[slope_base] != 0
                    || payload[slope_base + 1] != 0
                    || payload[slope_base + 4] != 0
                    || payload[slope_base + 5] != 0
                {
                    return false;
                }
                if absent && (payload[slope_base + 2] != 0 || payload[slope_base + 3] != 0) {
                    return false;
                }
            }
            true
        }
        // White-only keyboard brightness (Clevo 0x27): 0..5, no sub-command. Models
        // without the 0x7A maximum-steps bit accept 0..2 (off / half / full).
        39 => length == 4 && sub == 0 && payload[1] == 0 && payload[2] == 0 && value <= 5,
        // Fn key event delivery enable (Clevo 0x46): always zero.
        70 => length == 4 && value == 0 && sub == 0,
        // Energy Star power-mode sync (Clevo 0x4F): 0 Performance, 1 PowerSaving/Quiet+, 2 Quiet/Entertainment.
        79 => length == 4 && sub == 0 && payload[1] == 0 && payload[2] == 0 && value <= 2,
        0x69 => length == 4 && sub == 0 && (1..=0x0F).contains(&value),
        _ => false,
    }
}

pub fn is_allowed_package(sub_command: i32) -> bool {
    matches!(
        sub_command,
        1 | 8 | 21 | 22 | 24 | 25 | 30 | 31 | 40 | 41 | 42 | 43 | 44 | 54 | 55
    )
}

pub fn is_mutating_package(sub_command: i32) -> bool {
    matches!(
        sub_command,
        22 | 25 | 31 | 41 | 43 | 44 | 54 | 55
    )
}

pub fn package_duplicate_window(sub_command: i32) -> i32 {
    match sub_command {
        22 => 500,
        31 => 300,
        41 | 43 => 300,
        25 => 50,
        44 => 30,
        54 | 55 => 100,
        _ => 50,
    }
}

fn is_absent_table(data: &[u8], offset: usize) -> bool {
    if offset + 112 > data.len() {
        return false;
    }
    data[offset..offset + 112].iter().all(|&b| b == 0)
}

pub fn validate_fan_table_block(data: &[u8], offset: i32) -> bool {
    if offset < 0 || offset as usize + 112 > data.len() {
        return false;
    }
    let offset = offset as usize;
    if data[offset] == 0 {
        return is_absent_table(data, offset);
    }
    let max_rpm = ((data[offset + 10] as i32) << 8) | data[offset + 11] as i32;
    if max_rpm <= 0 || max_rpm > 20000 {
        return false;
    }
    let mut previous_temp = -1_i32;
    for j in 0..10 {
        let temp = data[offset + 32 + j] as i32;
        if temp > 100 || temp <= previous_temp {
            return false;
        }
        if data[offset + 22 + j] > 100 {
            return false;
        }
        let falling_rpm =
            ((data[offset + 42 + j * 2] as i32) << 8) | data[offset + 43 + j * 2] as i32;
        let rising_rpm =
            ((data[offset + 62 + j * 2] as i32) << 8) | data[offset + 63 + j * 2] as i32;
        if falling_rpm > max_rpm || rising_rpm > max_rpm {
            return false;
        }
        previous_temp = temp;
    }
    true
}

pub fn validate_fan_table_pair(data: &[u8]) -> bool {
    if data.len() < 240 {
        return false;
    }
    let first_absent = is_absent_table(data, 16);
    let second_absent = is_absent_table(data, 128);
    if first_absent && second_absent {
        return false;
    }
    validate_fan_table_block(data, 16) && validate_fan_table_block(data, 128)
}

pub fn validate_package_input(sub_command: i32, input: Option<&[u8]>) -> bool {
    if !is_allowed_package(sub_command) {
        return false;
    }
    if let Some(bytes) = input {
        if bytes.len() > PACKET_SIZE as usize {
            return false;
        }
    }
    match sub_command {
        // Package 1 is raw EC passthrough; allow only the read-only EC version
        // query ([0|1, 1..=3, 0, 0, 0, 0, 222, 0..]) and turbo duty capability
        // probe ([0|1, 11, 0, 0, 0, 0, 192, 0..]).
        1 => matches!(
            input,
            Some(b) if b.len() == PACKET_SIZE as usize
                && (b[0] == 0 || b[0] == 1)
                && (((1..=3).contains(&b[1]) && b[6] == 222) || (b[1] == 11 && b[6] == 192))
                && b.iter().enumerate().all(|(i, &v)| i == 0 || i == 1 || i == 6 || v == 0)
        ),
        22 => matches!(input, Some(b) if b.len() >= 2 && (1..=4).contains(&b[1])),
        25 => matches!(
            input,
            Some(b) if b.len() >= 6
                && (1..=2).contains(&b[1])
                && (1..=2).contains(&b[2])
                && (1..=2).contains(&b[3])
        ),
        31 => matches!(
            input,
            Some(b) if b.len() >= 4
                && b[1] <= 1
                && (1..=100).contains(&b[2])
                && (1..=100).contains(&b[3])
                && b[2] < b[3]
        ),
        41 | 43 => matches!(input, Some(b) if b.len() == 256 && validate_fan_table_pair(b)),
        44 => matches!(
            input,
            Some(b) if b.len() >= 37
                && (1..=7).contains(&b[1])
                && (1..=3).contains(&b[2])
                && b[16] <= 4
        ),
        55 => matches!(input, Some(b) if b.len() >= 2 && matches!(b[1], 0 | 8)),
        _ => true,
    }
}

pub fn is_ec_version_request(payload: &[u8]) -> bool {
    if payload.len() != PACKET_SIZE as usize {
        return false;
    }
    if payload[0] != 1 || !(1..=3).contains(&payload[1]) || payload[6] != 222 {
        return false;
    }
    for (i, &b) in payload.iter().enumerate() {
        if i != 0 && i != 1 && i != 6 && b != 0 {
            return false;
        }
    }
    true
}

/// FNV-1a style payload hash used by the duplicate-mutation fence.
pub fn hash_payload(seed: i32, data: &[u8], length: i32) -> u32 {
    if length < 0 || length as usize > data.len() {
        return 0;
    }
    let mut hash = (seed as u32).wrapping_mul(2166136261u32);
    for &b in &data[..length as usize] {
        hash ^= b as u32;
        hash = hash.wrapping_mul(16777619u32);
    }
    hash
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn range_validators_match_packet_layout() {
        assert!(validate_app_range(0, 0, 1));
        assert!(validate_app_range(15, 255, 1));
        assert!(!validate_app_range(16, 0, 1));
        assert!(!validate_app_range(0, 255, 2));
        assert!(validate_linear_range(4095, 1));
        assert!(!validate_linear_range(4095, 2));
        assert!(!validate_linear_range(4096, 1));
    }

    #[test]
    fn read_allow_lists_are_exact() {
        assert!(is_allowed_get_integer(6));
        assert!(is_allowed_get_integer(16));
        assert!(is_allowed_get_integer(70));
        assert!(is_allowed_get_integer(99));
        assert!(is_allowed_get_integer(100));
        assert!(is_allowed_get_integer(112));
        assert!(is_allowed_get_integer(119));
        assert!(!is_allowed_get_integer(0));
        assert!(!is_allowed_get_integer(98));
        assert!(is_allowed_get_buffer(12));
        assert!(is_allowed_get_buffer(17));
        assert!(!is_allowed_get_buffer(11));
        assert!(!is_allowed_get_buffer(19));
    }

    #[test]
    fn set_data_allow_lists_are_exact() {
        let mut fan = [0u8; 256];
        fan[0] = 1;
        fan[1] = 2;
        fan[6] = 0xC1;
        assert!(validate_set_data(4, &fan, 256));
        fan[7] = 1;
        assert!(!validate_set_data(4, &fan, 256));

        // Keyboard boot light: DCHU 121/0x1E and legacy 103/0xF7 are 0/1 flags only.
        assert!(validate_set_data(121, &[1, 0, 0, 0x1E], 4));
        assert!(validate_set_data(121, &[0, 0, 0, 0x1E], 4));
        assert!(!validate_set_data(121, &[2, 0, 0, 0x1E], 4));
        assert!(!validate_set_data(121, &[1, 1, 0, 0x1E], 4));
        assert!(validate_set_data(103, &[1, 0, 0, 0xF7], 4));
        assert!(validate_set_data(103, &[0, 0, 0, 0xF7], 4));
        assert!(!validate_set_data(103, &[2, 0, 0, 0xF7], 4));
        assert!(!validate_set_data(103, &[1, 0, 1, 0xF7], 4));
        // Legacy DCHU integer fan duty accepts exactly four bytes with reserved byte 3 == 0.
        assert!(validate_set_data(104, &[10, 20, 20, 0], 4));
        assert!(validate_set_data(104, &[255, 255, 255, 0], 4));
        assert!(!validate_set_data(104, &[10, 20, 20, 1], 4));
        assert!(!validate_set_data(104, &[10, 20, 20], 3));
        assert!(!validate_set_data(104, &[10, 20, 20, 0, 0], 5));
        assert!(validate_set_data(0x69, &[0x03, 0, 0, 0], 4));
        assert!(validate_set_data(0x69, &[0x0F, 0, 0, 0], 4));
        assert!(!validate_set_data(0x69, &[0x03, 0, 0, 1], 4));

        let camera = [1u8, 0, 0, 0];
        assert!(validate_set_data(34, &camera, 4));
        assert!(!validate_set_data(34, &[2, 0, 0, 0], 4));

        // Airplane hotkey/OSD flag accepts only 0 or 1 without a sub-command.
        assert!(validate_set_data(19, &[0, 0, 0, 0], 4));
        assert!(validate_set_data(19, &[1, 0, 0, 0], 4));
        assert!(!validate_set_data(19, &[2, 0, 0, 0], 4));
        assert!(!validate_set_data(19, &[1, 0, 0, 1], 4));

        let mode = [1u8, 0, 0, 25];
        assert!(validate_set_data(121, &mode, 4));
        let bad_mode = [0u8, 1, 0, 25];
        assert!(!validate_set_data(121, &bad_mode, 4));

        // Fan anti-dust start/stop is a single 0/1 flag.
        assert!(validate_set_data(121, &[1, 0, 0, 41], 4));
        assert!(validate_set_data(121, &[0, 0, 0, 41], 4));
        assert!(!validate_set_data(121, &[2, 0, 0, 41], 4));
        assert!(!validate_set_data(121, &[1, 1, 0, 41], 4));

        // Compatibility charge commands (Control Center 3.x EnergySave).
        assert!(validate_set_data(118, &[0, 0, 0, 5], 4));
        assert!(validate_set_data(118, &[1, 0, 0, 5], 4));
        assert!(!validate_set_data(118, &[2, 0, 0, 5], 4));
        assert!(validate_set_data(118, &[70, 80, 0, 6], 4));
        assert!(!validate_set_data(118, &[80, 70, 0, 6], 4));
        assert!(!validate_set_data(118, &[70, 80, 1, 6], 4));
        assert!(!validate_set_data(118, &[70, 0, 0, 6], 4));
        assert!(!validate_set_data(118, &[0, 0, 0, 7], 4));

        // White-only keyboard brightness 0x27 (0..5) and Fn event enable 0x46 (zero only).
        assert!(validate_set_data(39, &[0, 0, 0, 0], 4));
        assert!(validate_set_data(39, &[5, 0, 0, 0], 4));
        assert!(!validate_set_data(39, &[6, 0, 0, 0], 4));
        assert!(!validate_set_data(39, &[2, 1, 0, 0], 4));
        assert!(!validate_set_data(39, &[2, 0, 0, 1], 4));
        assert!(validate_set_data(70, &[0, 0, 0, 0], 4));
        assert!(!validate_set_data(70, &[1, 0, 0, 0], 4));
        assert!(!validate_set_data(70, &[0, 0, 0, 1], 4));
        assert!(validate_set_data(79, &[0, 0, 0, 0], 4));
        assert!(validate_set_data(79, &[1, 0, 0, 0], 4));
        assert!(validate_set_data(79, &[2, 0, 0, 0], 4));
        assert!(!validate_set_data(79, &[3, 0, 0, 0], 4));
        assert!(!validate_set_data(79, &[1, 1, 0, 0], 4));
        assert!(!validate_set_data(79, &[1, 0, 0, 1], 4));
    }

    #[test]
    fn legacy_fan_write_validator_accepts_middle_points_and_r2_only() {
        let mut payload = [0u8; 256];
        payload[2] = 60;
        payload[3] = 153;
        payload[4] = 80;
        payload[5] = 179;
        payload[16] = 0;
        payload[17] = 24;
        assert!(validate_set_data(14, &payload, 256));
        // Missing temperature ordering is rejected.
        let mut bad = payload;
        bad[4] = 60;
        assert!(!validate_set_data(14, &bad, 256));
        // R1/R3 slots must stay zero.
        let mut r1 = payload;
        r1[14] = 1;
        assert!(!validate_set_data(14, &r1, 256));
        let mut r3 = payload;
        r3[18] = 1;
        assert!(!validate_set_data(14, &r3, 256));
        // Absent channels must carry zero duties and slope.
        let mut absent = payload;
        absent[6] = 0;
        absent[7] = 0;
        absent[8] = 0;
        absent[9] = 0;
        absent[22] = 1;
        assert!(!validate_set_data(14, &absent, 256));
        assert!(!validate_set_data(14, &payload[..255], 255));
    }

    #[test]
    fn fan_table_validation_accepts_absent_and_rejects_bad_rpm() {
        let mut data = [0u8; 256];
        assert!(!validate_fan_table_pair(&data));
        data[16] = 1;
        data[128] = 1;
        data[16 + 10] = 0x10;
        data[128 + 10] = 0x10;
        for j in 0..10 {
            data[16 + 32 + j] = 30 + j as u8 * 5;
            data[128 + 32 + j] = 30 + j as u8 * 5;
            data[16 + 22 + j] = j as u8;
            data[128 + 22 + j] = j as u8;
        }
        assert!(validate_fan_table_pair(&data));
        data[16 + 62] = 0xFF;
        assert!(!validate_fan_table_pair(&data));
    }

    #[test]
    fn package_and_ec_requests() {
        assert!(is_allowed_package(41));
        assert!(!is_allowed_package(42 + 100));
        assert!(is_mutating_package(31));
        assert!(!is_mutating_package(8));
        assert_eq!(package_duplicate_window(41), 300);
        assert_eq!(package_duplicate_window(99), 50);

        let mut req = [0u8; 256];
        req[0] = 1;
        req[1] = 2;
        req[6] = 222;
        assert!(is_ec_version_request(&req));
        assert!(validate_package_input(1, Some(&req)));
        req[5] = 1;
        assert!(!is_ec_version_request(&req));
        assert!(!validate_package_input(1, Some(&req)));

        let mut turbo = [0u8; 256];
        turbo[1] = 11;
        turbo[6] = 192;
        assert!(validate_package_input(1, Some(&turbo)));
        turbo[0] = 1;
        assert!(validate_package_input(1, Some(&turbo)));
        // Arbitrary raw EC commands through package 1 must be rejected.
        let mut raw_ec = [0u8; 256];
        raw_ec[0] = 1;
        raw_ec[1] = 2;
        raw_ec[6] = 0xC1;
        assert!(!validate_package_input(1, Some(&raw_ec)));
        assert!(!validate_package_input(1, None));
    }

    #[test]
    fn hash_matches_fnv1a_style_seed() {
        let data = [1u8, 2, 3];
        let expected = {
            let mut h = (7u32).wrapping_mul(2166136261u32);
            for b in data {
                h ^= b as u32;
                h = h.wrapping_mul(16777619u32);
            }
            h
        };
        assert_eq!(hash_payload(7, &data, 3), expected);
    }
}
