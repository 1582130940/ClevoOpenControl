// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Fan telemetry sampling owned by the COC Core Service.
//!
//! The service reads DCHU package 12, validates the scratch mirror and decodes the
//! existing Rust fan-status layout. A short cache deduplicates concurrent readers while
//! callers that need a verification sample pass `fresh`.

use std::sync::Mutex;
use std::time::{Duration, Instant};

use coc_core::fan_rules::rpm_from_counter;
use coc_core::fan_telemetry::{decode_fan_status, FanStatusData};

use crate::dchu::Dchu;

const CACHE_LIFETIME: Duration = Duration::from_millis(350);

struct CachedSample {
    at: Instant,
    data: FanStatusData,
}

pub struct FanSampler {
    cached: Mutex<Option<CachedSample>>,
}

impl FanSampler {
    pub fn new() -> Self {
        Self { cached: Mutex::new(None) }
    }

    /// Returns the latest decoded EC fan telemetry sample. `fresh` bypasses the
    /// deduplication cache used by routine telemetry/fan-scheduler ticks.
    pub fn sample(&self, dchu: &Dchu, fresh: bool) -> Option<FanStatusData> {
        let mut cached = self.cached.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if !fresh {
            if let Some(sample) = cached.as_ref() {
                if sample.at.elapsed() < CACHE_LIFETIME {
                    return Some(sample.data);
                }
            }
        }
        let data = sample_buffer(dchu).or_else(|| sample_integer_fan(dchu))?;
        *cached = Some(CachedSample { at: Instant::now(), data });
        Some(data)
    }

    pub fn clear(&self) {
        *self.cached.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = None;
    }
}

fn sample_buffer(dchu: &Dchu) -> Option<FanStatusData> {
    let (status, scratch) = dchu.get_buffer(12).ok()?;
    // Match DchuProtocol.TryGetBuffer: the DLL echoes the command and the scratch
    // container must mirror byte 0 at offset 256 or the output is incomplete.
    if status != 12 || scratch.len() < 257 || scratch[0] != scratch[256] {
        return None;
    }
    let data = decode_fan_status(&scratch)?;
    let has_temp = data.cpu_temp_c >= 0 || data.gpu_temp_c >= 0 || data.gpu2_temp_c >= 0 || data.sys_temp_c >= 0;
    let has_motion = data.fan1_duty > 0 || data.fan2_duty > 0 || data.fan3_duty > 0 || data.fan4_duty > 0 ||
        data.fan1_rpm > 0 || data.fan2_rpm > 0 || data.fan3_rpm > 0 || data.fan4_rpm > 0;
    if !has_temp && !has_motion {
        return None;
    }
    Some(data)
}

/// Legacy DCHU/NH5xAx integer fan info: byte0 = duty 0..255, byte2 = temperature °C.
fn decode_integer_fan(value: i32) -> Option<(i32, i32)> {
    let duty = value & 0xFF;
    let temp = (value >> 16) & 0xFF;
    if !(10..=110).contains(&temp) {
        return None;
    }
    Some(((duty * 100 + 127) / 255, temp))
}

/// Decodes the packed `0x70` (`GetFan12RPM`) tachometer periods into `(fan1_rpm, fan2_rpm)`.
/// Rejects `0xFFFF` error/stalled sentinels so they report 0 instead of bogus ~33 RPM.
fn decode_integer_fan_rpm(packed: i32) -> (i32, i32) {
    if packed == -1 {
        return (0, 0);
    }
    let raw1 = (packed as u32) & 0xFFFF;
    let raw2 = ((packed as u32) >> 16) & 0xFFFF;
    let rpm1 = if raw1 == 0 || raw1 >= 0xFFFF { 0 } else { rpm_from_counter(raw1 as i32) };
    let rpm2 = if raw2 == 0 || raw2 >= 0xFFFF { 0 } else { rpm_from_counter(raw2 as i32) };
    (rpm1, rpm2)
}

fn sample_integer_fan(dchu: &Dchu) -> Option<FanStatusData> {
    let (_, cpu) = dchu.get_integer(0x63, 0).ok()?;
    let (_, gpu) = dchu.get_integer(0x64, 0).ok()?;
    let (cpu_duty, cpu_temp) = decode_integer_fan(cpu)?;
    let (gpu_duty, gpu_temp) = decode_integer_fan(gpu)?;
    let (fan1_rpm, fan2_rpm) = dchu
        .get_integer(0x70, 0)
        .ok()
        .filter(|&(status, val)| (status != 0 || val != 0) && val != -1)
        .map(|(_, packed)| decode_integer_fan_rpm(packed))
        .unwrap_or((0, 0));
    Some(FanStatusData {
        fan1_rpm,
        fan2_rpm,
        fan3_rpm: 0,
        fan4_rpm: 0,
        fan1_duty: cpu_duty,
        fan2_duty: gpu_duty,
        fan3_duty: 0,
        fan4_duty: 0,
        cpu_temp_c: cpu_temp,
        gpu_temp_c: gpu_temp,
        gpu2_temp_c: -1,
        sys_temp_c: -1,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cache_lifetime_is_short() {
        assert!(CACHE_LIFETIME <= Duration::from_millis(400));
    }

    #[test]
    fn integer_fan_info_requires_plausible_temperature() {
        assert_eq!(decode_integer_fan(0x0032_00FF), Some((100, 50)));
        assert_eq!(decode_integer_fan((50 << 16) | 51), Some((20, 50)));
        assert_eq!(decode_integer_fan(50_000), None); // byte2 = 0
        assert_eq!(decode_integer_fan((200 << 16) | 128), None);
    }

    #[test]
    fn integer_fan_rpm_decodes_both_16bit_periods() {
        let packed = (600i32 << 16) | 500i32;
        let (rpm1, rpm2) = decode_integer_fan_rpm(packed);
        assert!(rpm1 > 4000 && rpm1 < 4600);
        assert!(rpm2 > 3400 && rpm2 < 3800);
        assert_eq!(decode_integer_fan_rpm(0), (0, 0));
        assert_eq!(decode_integer_fan_rpm(-1), (0, 0));
        assert_eq!(decode_integer_fan_rpm(0xFFFF), (0, 0));
    }
}
