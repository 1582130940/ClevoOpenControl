// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure decoding of the EC fan telemetry buffer (package 12 / WMI fallback) and
//! plausibility filtering for raw temperature bytes. DCHU/WMI reads stay managed.

use crate::fan_rules::rpm_from_counter;

pub const FAN_STATUS_MIN_LEN: usize = 41;
pub const PLAUSIBLE_TEMP_MIN: i32 = 6;
pub const PLAUSIBLE_TEMP_MAX: i32 = 114;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FanStatusData {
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

/// Returns the temperature when it is in the plausible 6..114 C range; otherwise -1.
pub fn plausible_temp(value: u8) -> i32 {
    let v = value as i32;
    if v >= PLAUSIBLE_TEMP_MIN && v <= PLAUSIBLE_TEMP_MAX {
        v
    } else {
        -1
    }
}

/// Decodes the 41+ byte EC telemetry buffer:
/// fan RPM counters at [2..8] and [36..38], duties at 16/19/22/38 (0..255 raw,
/// converted to 0..100 percent like the WMI fallback), temperatures at 18/21/24/40.
pub fn decode_fan_status(buf: &[u8]) -> Option<FanStatusData> {
    if buf.len() < FAN_STATUS_MIN_LEN {
        return None;
    }
    let counter = |hi: usize, lo: usize| -> i32 {
        ((buf[hi] as i32) << 8) | buf[lo] as i32
    };
    let to_percent = |raw: u8| -> i32 { (raw as i32 * 100 + 127) / 255 };
    Some(FanStatusData {
        fan1_rpm: rpm_from_counter(counter(2, 3)),
        fan2_rpm: rpm_from_counter(counter(4, 5)),
        fan3_rpm: rpm_from_counter(counter(6, 7)),
        fan4_rpm: rpm_from_counter(counter(36, 37)),
        fan1_duty: to_percent(buf[16]),
        fan2_duty: to_percent(buf[19]),
        fan3_duty: to_percent(buf[22]),
        fan4_duty: to_percent(buf[38]),
        cpu_temp_c: plausible_temp(buf[18]),
        gpu_temp_c: plausible_temp(buf[21]),
        gpu2_temp_c: plausible_temp(buf[24]),
        sys_temp_c: plausible_temp(buf[40]),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plausible_temp_filters_sensor_rail_values() {
        assert_eq!(plausible_temp(0), -1);
        assert_eq!(plausible_temp(5), -1);
        assert_eq!(plausible_temp(6), 6);
        assert_eq!(plausible_temp(54), 54);
        assert_eq!(plausible_temp(114), 114);
        assert_eq!(plausible_temp(115), -1);
        assert_eq!(plausible_temp(255), -1);
    }

    #[test]
    fn decodes_fan_status_buffer() {
        let mut buf = [0u8; 256];
        buf[2] = 0x01;
        buf[3] = 0x2C; // 300 -> 7187 RPM
        buf[4] = 0x00;
        buf[5] = 0x00; // 0 -> 0 RPM
        buf[6] = 0x00;
        buf[7] = 0xC8;
        buf[16] = 48;
        buf[18] = 54;
        buf[19] = 45;
        buf[21] = 46;
        buf[22] = 0;
        buf[24] = 120; // implausible
        buf[36] = 0x00;
        buf[37] = 0x64;
        buf[38] = 7;
        buf[40] = 45;
        let data = decode_fan_status(&buf).unwrap();
        assert_eq!(data.fan1_rpm, 7187);
        assert_eq!(data.fan2_rpm, 0);
        assert!(data.fan3_rpm > 0);
        assert_eq!(data.fan4_rpm, 0);
        assert_eq!(data.fan1_duty, 19);
        assert_eq!(data.fan2_duty, 18);
        assert_eq!(data.cpu_temp_c, 54);
        assert_eq!(data.gpu_temp_c, 46);
        assert_eq!(data.gpu2_temp_c, -1);
        assert_eq!(data.sys_temp_c, 45);
        assert_eq!(data.fan4_duty, 3);
        assert!(decode_fan_status(&buf[..40]).is_none());
    }
}
