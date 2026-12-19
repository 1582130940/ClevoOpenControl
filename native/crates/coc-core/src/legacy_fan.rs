// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Compatibility fallback for the classic 4-point Clevo fan curve table (DCHU 13/14).
//!
//! Command 13 returns three curves at offsets 0x10..0x27 (CPU, GPU1, GPU2). Each
//! curve has four `(temperature, raw duty)` pairs where duty is stored as 0..255.
//! Command 14 only carries the middle two points (T2/D2, T3/D3) at offsets [2..13]
//! and big-endian slopes at [14..31]; T1/T4 stay owned by the EC. Only the R2
//! slope (the T2->T3 segment the write fully specifies) is emitted, matching the
//! hardware-verified reference encoder.

pub const LEGACY_FAN_POINTS: usize = 4;
pub const LEGACY_FAN_CHANNELS: usize = 3;
pub const LEGACY_FAN_READ_MIN_LEN: usize = 0x28;
pub const LEGACY_FAN_PAYLOAD_LEN: usize = 256;
pub const LEGACY_FAN_READ_OFFSET: usize = 0x10;

pub const ENCODE_INVALID_DUTY: i32 = -1;
pub const ENCODE_INVALID_TEMPERATURE: i32 = -2;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub struct LegacyFanDecoded {
    /// Temperatures in fan-major order: `fan * 4 + point`.
    pub temperatures: [u8; 12],
    /// Raw EC duty bytes in fan-major order.
    pub duties_raw: [u8; 12],
    /// Present channels (middle points are not both zero).
    pub present: [bool; 3],
}

pub fn raw_duty_to_percent(raw: u8) -> u8 {
    ((u32::from(raw) * 100 + 127) / 255) as u8
}

pub fn percent_to_raw_duty(pct: u8) -> u8 {
    ((u32::from(pct) * 255 + 50) / 100).min(255) as u8
}

/// Parses a command 13 response. Returns `None` when the buffer is shorter than 0x28.
pub fn decode_legacy_fan_curves(payload: &[u8]) -> Option<LegacyFanDecoded> {
    if payload.len() < LEGACY_FAN_READ_MIN_LEN {
        return None;
    }
    let mut decoded = LegacyFanDecoded::default();
    for fan in 0..LEGACY_FAN_CHANNELS {
        let base = LEGACY_FAN_READ_OFFSET + fan * (LEGACY_FAN_POINTS * 2);
        for point in 0..LEGACY_FAN_POINTS {
            let index = fan * LEGACY_FAN_POINTS + point;
            decoded.temperatures[index] = payload[base + point * 2];
            decoded.duties_raw[index] = payload[base + point * 2 + 1];
        }
        let middle = fan * LEGACY_FAN_POINTS + 1;
        decoded.present[fan] = !(decoded.temperatures[middle] == 0
            && decoded.temperatures[middle + 1] == 0);
    }
    Some(decoded)
}

/// Computes R2 for the T2->T3 segment using the Control Center formula:
/// `round((D3 - D2) / (T3 - T2) / 100 * 255 * 16)` with duty in percent.
pub fn compute_slope(t2: u8, d2_pct: u8, t3: u8, d3_pct: u8) -> Option<u16> {
    let dt = i32::from(t3) - i32::from(t2);
    if dt <= 0 {
        return None;
    }
    let dd = i32::from(d3_pct) - i32::from(d2_pct);
    let value = (dd as f64 / dt as f64) / 100.0 * 255.0 * 16.0;
    Some(value.round().clamp(0.0, f64::from(u16::MAX)) as u16)
}

/// Encodes a command 14 payload from fan-major temperatures and percentage duties.
/// Channels marked absent are left zero so the EC keeps its existing curve.
pub fn encode_legacy_fan_curves(
    temperatures: &[u8; 12],
    duties_pct: &[u8; 12],
    present: &[bool; 3],
) -> Result<[u8; LEGACY_FAN_PAYLOAD_LEN], i32> {
    let mut payload = [0u8; LEGACY_FAN_PAYLOAD_LEN];
    for fan in 0..LEGACY_FAN_CHANNELS {
        let base = fan * LEGACY_FAN_POINTS;
        for point in 0..LEGACY_FAN_POINTS {
            if duties_pct[base + point] > 100 {
                return Err(ENCODE_INVALID_DUTY);
            }
            if temperatures[base + point] > 100 {
                return Err(ENCODE_INVALID_TEMPERATURE);
            }
        }
        if !present[fan] {
            continue;
        }
        let t2 = temperatures[base + 1];
        let t3 = temperatures[base + 2];
        if t2 == 0 && t3 == 0 {
            return Err(ENCODE_INVALID_TEMPERATURE);
        }
        if t2 >= t3 {
            return Err(ENCODE_INVALID_TEMPERATURE);
        }
        let d2 = duties_pct[base + 1];
        let d3 = duties_pct[base + 2];
        let write_base = 2 + fan * 4;
        payload[write_base] = t2;
        payload[write_base + 1] = percent_to_raw_duty(d2);
        payload[write_base + 2] = t3;
        payload[write_base + 3] = percent_to_raw_duty(d3);
        let slope = compute_slope(t2, d2, t3, d3).ok_or(ENCODE_INVALID_TEMPERATURE)?;
        let slope_base = 16 + fan * 6;
        payload[slope_base..slope_base + 2].copy_from_slice(&slope.to_be_bytes());
    }
    Ok(payload)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn live_reply() -> [u8; 0x28] {
        let mut p = [0u8; 0x28];
        p[0x0c] = 2;
        p[0x0e] = 2;
        p[0x0f] = 6;
        // CPU: (40,63) (60,91) (80,135) (100,255)
        let cpu = [40u8, 63, 60, 91, 80, 135, 100, 255];
        let gpu1 = [40u8, 63, 60, 91, 80, 135, 99, 255];
        p[0x10..0x18].copy_from_slice(&cpu);
        p[0x18..0x20].copy_from_slice(&gpu1);
        p
    }

    #[test]
    fn decodes_three_channels_and_absent_gpu2() {
        let decoded = decode_legacy_fan_curves(&live_reply()).unwrap();
        assert_eq!(decoded.temperatures[0..4], [40, 60, 80, 100]);
        assert_eq!(raw_duty_to_percent(decoded.duties_raw[1]), 36);
        assert_eq!(decoded.present, [true, true, false]);
        assert!(decode_legacy_fan_curves(&[0u8; 0x27]).is_none());
    }

    #[test]
    fn encodes_middle_points_and_only_r2() {
        let mut temps = [0u8; 12];
        let mut duties = [0u8; 12];
        for fan in 0..3 {
            let base = fan * 4;
            temps[base..base + 4].copy_from_slice(&[40, 60, 80, 100]);
            duties[base..base + 4].copy_from_slice(&[25, 36, 53, 100]);
        }
        let payload = encode_legacy_fan_curves(&temps, &duties, &[true, true, false]).unwrap();
        assert_eq!(&payload[2..6], &[60, 92, 80, 135]);
        assert_eq!(&payload[14..20], &[0, 0, 0, 35, 0, 0]);
        let expected = compute_slope(60, 36, 80, 53).unwrap();
        assert_eq!(&payload[16..18], &expected.to_be_bytes());
        assert_eq!(&payload[22..24], &expected.to_be_bytes());
        assert_eq!(&payload[6..10], &[60, 92, 80, 135]);
        assert_eq!(&payload[28..32], &[0, 0, 0, 0]);
    }

    #[test]
    fn slope_matches_reference_in_raw_duty_space() {
        for (d2, d3, t2, t3) in [(25u8, 36u8, 40u8, 60u8), (36, 53, 60, 80), (50, 100, 40, 90), (0, 1, 30, 31)] {
            let got = compute_slope(t2, d2, t3, d3).unwrap();
            let raw = |p: u8| f64::from(p) / 100.0 * 255.0;
            let expected = ((raw(d3) - raw(d2)) / f64::from(t3 - t2) * 16.0).round() as u16;
            assert_eq!(got, expected);
        }
    }

    #[test]
    fn rejects_bad_middle_points_and_duty() {
        let mut temps = [0u8; 12];
        let mut duties = [0u8; 12];
        temps[1] = 70;
        temps[2] = 70;
        duties[1] = 50;
        duties[2] = 60;
        assert_eq!(
            encode_legacy_fan_curves(&temps, &duties, &[true, false, false]),
            Err(ENCODE_INVALID_TEMPERATURE)
        );
        temps[2] = 80;
        duties[2] = 101;
        assert_eq!(
            encode_legacy_fan_curves(&temps, &duties, &[true, false, false]),
            Err(ENCODE_INVALID_DUTY)
        );
    }
}
