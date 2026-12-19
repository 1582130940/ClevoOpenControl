// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Clevo fan table layout rules (112-byte EC table per fan).
//!
//! Layout: table[0] marker byte, [10..12] max RPM (u16 big-endian), [22..32] falling-stage
//! temperatures, [32..42] rising-stage temperatures, [42..62] falling-stage RPMs,
//! [62..82] rising-stage RPMs and [82..112] edit markers. EC/DCHU transport stays managed.

pub const TABLE_SIZE: usize = 112;
pub const POINT_COUNT: usize = 10;
pub const MAX_TEMPERATURE_C: i32 = 100;
pub const MAX_RPM_LIMIT: i32 = 20000;
pub const MIN_DUTY_PERCENT: i32 = 20;

fn read_max_rpm(table: &[u8]) -> i32 {
    ((table[10] as i32) << 8) | table[11] as i32
}

pub fn is_valid_table(table: &[u8]) -> bool {
    if table.len() < TABLE_SIZE || table[0] == 0 {
        return false;
    }
    let max_rpm = read_max_rpm(table);
    if max_rpm <= 0 || max_rpm > MAX_RPM_LIMIT {
        return false;
    }
    let mut previous_temp = -1_i32;
    for j in 0..POINT_COUNT {
        let temp = table[32 + j] as i32;
        if temp > MAX_TEMPERATURE_C || temp <= previous_temp {
            return false;
        }
        if table[22 + j] as i32 > MAX_TEMPERATURE_C {
            return false;
        }
        previous_temp = temp;
    }
    true
}

/// Decodes the rising-stage temperatures and duty percentages from a raw fan table.
pub fn decode_curve(table: &[u8]) -> Option<([i32; POINT_COUNT], [i32; POINT_COUNT])> {
    if table.len() < TABLE_SIZE {
        return None;
    }
    let max_rpm = read_max_rpm(table);
    if max_rpm <= 0 {
        return None;
    }
    let mut temperatures = [0_i32; POINT_COUNT];
    let mut duties = [0_i32; POINT_COUNT];
    for j in 0..POINT_COUNT {
        let temp = table[32 + j] as i32;
        let rpm = ((table[62 + j * 2] as i32) << 8) | table[63 + j * 2] as i32;
        temperatures[j] = temp.clamp(0, MAX_TEMPERATURE_C);
        let duty = (rpm as f64 * 100.0 / max_rpm as f64).round_ties_even() as i32;
        duties[j] = duty.clamp(0, 100);
    }
    Some((temperatures, duties))
}

/// Validates the normalized curve points and writes them into `table` (a copy of the existing
/// raw table). Returns 0 on success, -1 for invalid arguments, -2 for invalid temperatures and
/// -3 when the table has no valid max RPM.
pub fn apply_curve(
    table: &mut [u8],
    fan_index: i32,
    power_mode_id: i32,
    temperatures: &[i32; POINT_COUNT],
    duties: &[i32; POINT_COUNT],
) -> i32 {
    if table.len() < TABLE_SIZE {
        return -1;
    }
    let mut previous_temp = -1_i32;
    for &temp in temperatures {
        if temp <= previous_temp || temp > MAX_TEMPERATURE_C {
            return -2;
        }
        previous_temp = temp;
    }
    let max_rpm = read_max_rpm(table);
    if max_rpm <= 0 {
        return -3;
    }
    table[0] = 128_i32
        .wrapping_add(fan_index.wrapping_mul(16))
        .wrapping_add(power_mode_id) as u8;
    for j in 0..POINT_COUNT {
        let duty = duties[j].clamp(MIN_DUTY_PERCENT, 100);
        let rpm = ((max_rpm * duty) as f64 / 100.0).round_ties_even() as i32;
        table[22 + j] = if j == 0 {
            0
        } else {
            (temperatures[j - 1] + 1) as u8
        };
        table[32 + j] = temperatures[j] as u8;
        let hi = ((rpm >> 8) & 0xFF) as u8;
        let lo = (rpm & 0xFF) as u8;
        table[42 + j * 2] = hi;
        table[43 + j * 2] = lo;
        table[62 + j * 2] = hi;
        table[63 + j * 2] = lo;
        table[82 + j] = 26;
        table[92 + j] = 10;
        table[102 + j] = 0x61;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;

    fn valid_table() -> Vec<u8> {
        let mut table = vec![0u8; TABLE_SIZE];
        table[0] = 128;
        table[10] = 0x1F;
        table[11] = 0x40; // 8000 RPM
        for j in 0..POINT_COUNT {
            table[22 + j] = (j as u8).saturating_mul(8);
            table[32 + j] = 30 + (j as u8) * 6;
        }
        table
    }

    #[test]
    fn validates_table_layout() {
        let table = valid_table();
        assert!(is_valid_table(&table));
        let mut bad = table.clone();
        bad[0] = 0;
        assert!(!is_valid_table(&bad));
        let mut bad = table.clone();
        bad[10] = 0;
        bad[11] = 0;
        assert!(!is_valid_table(&bad));
        let mut bad = table.clone();
        bad[32 + 3] = bad[32 + 2];
        assert!(!is_valid_table(&bad));
    }

    #[test]
    fn decodes_and_encodes_curve() {
        let table = valid_table();
        let (temps, duties) = decode_curve(&table).unwrap();
        assert_eq!(temps[0], 30);
        assert_eq!(temps[9], 84);
        assert_eq!(duties, [0; POINT_COUNT]);

        let mut target = valid_table();
        let temps = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];
        let duties = [20, 22, 26, 32, 40, 50, 62, 75, 92, 100];
        assert_eq!(apply_curve(&mut target, 1, 2, &temps, &duties), 0);
        assert_eq!(target[0], 128 + 16 + 2);
        assert_eq!(target[32], 35);
        assert_eq!(target[32 + 9], 90);
        assert_eq!(target[22 + 1], 36);
        let rpm = ((target[62] as i32) << 8) | target[63] as i32;
        assert_eq!(rpm, 1600);
        assert_eq!(target[82], 26);
        assert_eq!(target[92], 10);
        assert_eq!(target[102], 0x61);
    }

    #[test]
    fn rejects_invalid_temperatures() {
        let mut target = valid_table();
        let temps = [35, 35, 45, 50, 55, 60, 65, 70, 80, 90];
        let duties = [20; POINT_COUNT];
        assert_eq!(apply_curve(&mut target, 0, 0, &temps, &duties), -2);
        let temps = [35, 40, 45, 50, 55, 60, 65, 70, 80, 101];
        assert_eq!(apply_curve(&mut target, 0, 0, &temps, &duties), -2);
    }
}
