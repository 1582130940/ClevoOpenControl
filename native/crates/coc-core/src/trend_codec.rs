// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Binary codec for trend history (format version 1 legacy snapshot and version 2 stream).
//!
//! Timestamps stay as opaque `i64` DateTime binary values provided by the caller; this module
//! only handles the deterministic record layout, CRC32 checks and stream framing.

pub const FILE_MAGIC: i32 = 0x54524E44; // "TRND"
pub const FILE_VERSION_LEGACY: i32 = 1;
pub const FILE_VERSION_STREAM_V2: i32 = 2;
pub const FILE_VERSION_STREAM: i32 = 3;
pub const HISTORY_HEADER_SIZE: usize = 24;
pub const POINT_PAYLOAD_SIZE_V2: usize = 72;
pub const POINT_PAYLOAD_SIZE: usize = 152;
pub const RECORD_OVERHEAD: usize = 1 + 4 + 4;
pub const POINT_RECORD_SIZE_V2: usize = RECORD_OVERHEAD + POINT_PAYLOAD_SIZE_V2;
pub const POINT_RECORD_SIZE: usize = RECORD_OVERHEAD + POINT_PAYLOAD_SIZE;
pub const MAX_LEGACY_POINTS: i32 = 24000;
pub const MAX_RANGE_MINUTES: i32 = 180;

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct TrendPoint {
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

impl Default for TrendPoint {
    fn default() -> Self {
        Self {
            timestamp_binary: 0,
            cpu_temperature: f64::NAN,
            gpu_temperature: f64::NAN,
            cpu_power: f64::NAN,
            gpu_power: f64::NAN,
            battery_percent: f64::NAN,
            battery_charge: f64::NAN,
            battery_discharge: f64::NAN,
            cpu_fan: -1,
            gpu_fan: -1,
            cpu_ia_power: f64::NAN,
            cpu_gt_power: f64::NAN,
            cpu_dram_power: f64::NAN,
            gpu_aux_power: f64::NAN,
            pch_temperature: f64::NAN,
            gpu_hotspot_temperature: f64::NAN,
            gpu_memory_temperature: f64::NAN,
            memory_temperature: f64::NAN,
            disk_temperature: f64::NAN,
            gpu_fan2: -1,
            system_fan: -1,
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub struct DecodeResult {
    pub records: i32,
    pub torn: bool,
    pub retention_minutes: i32,
    pub point_count: i32,
    pub error: i32,
}

const fn build_crc32_table() -> [u32; 256] {
    let mut table = [0u32; 256];
    let mut i = 0usize;
    while i < 256 {
        let mut value = i as u32;
        let mut bit = 0;
        while bit < 8 {
            value = if value & 1 != 0 {
                (value >> 1) ^ 0xEDB8_8320
            } else {
                value >> 1
            };
            bit += 1;
        }
        table[i] = value;
        i += 1;
    }
    table
}

static CRC32_TABLE: [u32; 256] = build_crc32_table();

/// CRC-32 (IEEE 802.3, reflected polynomial 0xEDB88320).
pub fn crc32(data: &[u8]) -> u32 {
    let mut crc = 0xFFFF_FFFFu32;
    for &byte in data {
        crc = CRC32_TABLE[((crc ^ byte as u32) & 0xFF) as usize] ^ (crc >> 8);
    }
    crc ^ 0xFFFF_FFFF
}

fn read_i32(data: &[u8], offset: usize) -> Option<i32> {
    let bytes: [u8; 4] = data.get(offset..offset + 4)?.try_into().ok()?;
    Some(i32::from_le_bytes(bytes))
}

fn read_i64(data: &[u8], offset: usize) -> Option<i64> {
    let bytes: [u8; 8] = data.get(offset..offset + 8)?.try_into().ok()?;
    Some(i64::from_le_bytes(bytes))
}

fn read_f64(data: &[u8], offset: usize) -> Option<f64> {
    let bytes: [u8; 8] = data.get(offset..offset + 8)?.try_into().ok()?;
    Some(f64::from_le_bytes(bytes))
}

fn write_i32(dst: &mut [u8], offset: usize, value: i32) {
    dst[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
}

fn write_i64(dst: &mut [u8], offset: usize, value: i64) {
    dst[offset..offset + 8].copy_from_slice(&value.to_le_bytes());
}

fn write_f64(dst: &mut [u8], offset: usize, value: f64) {
    dst[offset..offset + 8].copy_from_slice(&value.to_le_bytes());
}

fn read_point_payload_v2(payload: &[u8]) -> Option<TrendPoint> {
    if payload.len() != POINT_PAYLOAD_SIZE_V2 {
        return None;
    }
    Some(TrendPoint {
        timestamp_binary: read_i64(payload, 0)?,
        cpu_temperature: read_f64(payload, 8)?,
        gpu_temperature: read_f64(payload, 16)?,
        cpu_power: read_f64(payload, 24)?,
        gpu_power: read_f64(payload, 32)?,
        battery_percent: read_f64(payload, 40)?,
        battery_charge: read_f64(payload, 48)?,
        battery_discharge: read_f64(payload, 56)?,
        cpu_fan: read_i32(payload, 64)?,
        gpu_fan: read_i32(payload, 68)?,
        ..TrendPoint::default()
    })
}

fn read_point_payload_v3(payload: &[u8]) -> Option<TrendPoint> {
    if payload.len() != POINT_PAYLOAD_SIZE {
        return None;
    }
    Some(TrendPoint {
        timestamp_binary: read_i64(payload, 0)?,
        cpu_temperature: read_f64(payload, 8)?,
        gpu_temperature: read_f64(payload, 16)?,
        cpu_power: read_f64(payload, 24)?,
        gpu_power: read_f64(payload, 32)?,
        battery_percent: read_f64(payload, 40)?,
        battery_charge: read_f64(payload, 48)?,
        battery_discharge: read_f64(payload, 56)?,
        cpu_fan: read_i32(payload, 64)?,
        gpu_fan: read_i32(payload, 68)?,
        cpu_ia_power: read_f64(payload, 72)?,
        cpu_gt_power: read_f64(payload, 80)?,
        cpu_dram_power: read_f64(payload, 88)?,
        gpu_aux_power: read_f64(payload, 96)?,
        pch_temperature: read_f64(payload, 104)?,
        gpu_hotspot_temperature: read_f64(payload, 112)?,
        gpu_memory_temperature: read_f64(payload, 120)?,
        memory_temperature: read_f64(payload, 128)?,
        disk_temperature: read_f64(payload, 136)?,
        gpu_fan2: read_i32(payload, 144)?,
        system_fan: read_i32(payload, 148)?,
    })
}

/// Encodes one 161-byte v3 stream record into `out`; returns the encoded length or an error code.
pub fn encode_point_record(point: &TrendPoint, out: &mut [u8]) -> i32 {
    if out.len() < POINT_RECORD_SIZE {
        return -1;
    }
    let record = &mut out[..POINT_RECORD_SIZE];
    record.fill(0);
    record[0] = 2;
    write_i32(record, 1, POINT_PAYLOAD_SIZE as i32);
    let payload = &mut record[5..5 + POINT_PAYLOAD_SIZE];
    write_i64(payload, 0, point.timestamp_binary);
    write_f64(payload, 8, point.cpu_temperature);
    write_f64(payload, 16, point.gpu_temperature);
    write_f64(payload, 24, point.cpu_power);
    write_f64(payload, 32, point.gpu_power);
    write_f64(payload, 40, point.battery_percent);
    write_f64(payload, 48, point.battery_charge);
    write_f64(payload, 56, point.battery_discharge);
    write_i32(payload, 64, point.cpu_fan);
    write_i32(payload, 68, point.gpu_fan);
    write_f64(payload, 72, point.cpu_ia_power);
    write_f64(payload, 80, point.cpu_gt_power);
    write_f64(payload, 88, point.cpu_dram_power);
    write_f64(payload, 96, point.gpu_aux_power);
    write_f64(payload, 104, point.pch_temperature);
    write_f64(payload, 112, point.gpu_hotspot_temperature);
    write_f64(payload, 120, point.gpu_memory_temperature);
    write_f64(payload, 128, point.memory_temperature);
    write_f64(payload, 136, point.disk_temperature);
    write_i32(payload, 144, point.gpu_fan2);
    write_i32(payload, 148, point.system_fan);
    let crc = crc32(&record[..5 + POINT_PAYLOAD_SIZE]);
    record[5 + POINT_PAYLOAD_SIZE..POINT_RECORD_SIZE].copy_from_slice(&crc.to_le_bytes());
    POINT_RECORD_SIZE as i32
}

/// Decodes a version-2 or version-3 stream into caller-provided storage.
pub fn decode_stream(data: &[u8], out: &mut [TrendPoint]) -> DecodeResult {
    if data.len() < HISTORY_HEADER_SIZE {
        return DecodeResult {
            records: 0,
            torn: false,
            retention_minutes: 0,
            point_count: 0,
            error: -1,
        };
    }
    let retention_minutes = i32::from_le_bytes(data[8..12].try_into().unwrap());
    let mut records = 0_i32;
    let mut torn = false;
    let mut point_count = 0_i32;
    let mut offset = HISTORY_HEADER_SIZE;
    while offset < data.len() {
        if data.len() - offset < RECORD_OVERHEAD {
            torn = true;
            break;
        }
        let tag = data[offset];
        let length = match read_i32(data, offset + 1) {
            Some(v) => v,
            None => {
                torn = true;
                break;
            }
        };
        let payload_len = match (tag, length as usize) {
            (1, POINT_PAYLOAD_SIZE_V2) => POINT_PAYLOAD_SIZE_V2,
            (2, POINT_PAYLOAD_SIZE) => POINT_PAYLOAD_SIZE,
            _ => {
                torn = true;
                break;
            }
        };
        if data.len() - offset < RECORD_OVERHEAD + payload_len {
            torn = true;
            break;
        }
        let payload_end = offset + 5 + payload_len;
        let expected = match read_i32(data, payload_end) {
            Some(v) => v as u32,
            None => {
                torn = true;
                break;
            }
        };
        let actual = crc32(&data[offset..payload_end]);
        if expected != actual {
            torn = true;
            break;
        }
        if (point_count as usize) >= out.len() {
            return DecodeResult {
                records,
                torn,
                retention_minutes,
                point_count,
                error: -2,
            };
        }
        let parsed = if tag == 1 {
            read_point_payload_v2(&data[offset + 5..payload_end])
        } else {
            read_point_payload_v3(&data[offset + 5..payload_end])
        };
        if let Some(point) = parsed {
            out[point_count as usize] = point;
            point_count += 1;
        }
        records += 1;
        offset = payload_end + 4;
    }
    DecodeResult {
        records,
        torn,
        retention_minutes,
        point_count,
        error: 0,
    }
}

/// Decodes a legacy version-1 snapshot; returns the point count, or -1 on failure.
pub fn decode_legacy_v1(data: &[u8], out: &mut [TrendPoint]) -> i32 {
    if data.len() < 12 {
        return -1;
    }
    let magic = match read_i32(data, 0) {
        Some(v) => v,
        None => return -1,
    };
    let version = match read_i32(data, 4) {
        Some(v) => v,
        None => return -1,
    };
    let count = match read_i32(data, 8) {
        Some(v) => v,
        None => return -1,
    };
    if magic != FILE_MAGIC || version != FILE_VERSION_LEGACY {
        return -1;
    }
    if count < 0 || count > MAX_LEGACY_POINTS {
        return -1;
    }
    let count_usize = count as usize;
    let needed = 12usize.saturating_add(count_usize.saturating_mul(72));
    if data.len() < needed {
        return -1;
    }
    if count_usize > out.len() {
        return -2;
    }
    let mut offset = 12usize;
    for i in 0..count_usize {
        let ts = match read_i64(data, offset) {
            Some(v) => v,
            None => return -1,
        };
        let cpu_temp = read_f64(data, offset + 8).unwrap_or(f64::NAN);
        let gpu_temp = read_f64(data, offset + 16).unwrap_or(f64::NAN);
        let cpu_power = read_f64(data, offset + 24).unwrap_or(f64::NAN);
        let gpu_power = read_f64(data, offset + 32).unwrap_or(f64::NAN);
        let cpu_fan = read_i32(data, offset + 40).unwrap_or(-1);
        let gpu_fan = read_i32(data, offset + 44).unwrap_or(-1);
        let battery_percent = read_f64(data, offset + 48).unwrap_or(f64::NAN);
        let battery_charge = read_f64(data, offset + 56).unwrap_or(f64::NAN);
        let battery_discharge = read_f64(data, offset + 64).unwrap_or(f64::NAN);
        out[i] = TrendPoint {
            timestamp_binary: ts,
            cpu_temperature: cpu_temp,
            gpu_temperature: gpu_temp,
            cpu_power,
            gpu_power,
            battery_percent,
            battery_charge,
            battery_discharge,
            cpu_fan,
            gpu_fan,
            ..TrendPoint::default()
        };
        offset += 72;
    }
    count
}

/// Builds a full version-2 snapshot; returns the written byte count or a negative error.
pub fn build_snapshot(
    points: &[TrendPoint],
    retention_minutes: i32,
    now_binary: i64,
    out: &mut [u8],
) -> i32 {
    let needed = HISTORY_HEADER_SIZE.saturating_add(points.len().saturating_mul(POINT_RECORD_SIZE));
    if out.len() < needed {
        return -1;
    }
    out[..needed].fill(0);
    write_i32(out, 0, FILE_MAGIC);
    write_i32(out, 4, FILE_VERSION_STREAM);
    write_i32(out, 8, retention_minutes.clamp(1, MAX_RANGE_MINUTES));
    write_i32(out, 12, points.len() as i32);
    write_i64(out, 16, now_binary);
    let mut offset = HISTORY_HEADER_SIZE;
    for point in points {
        let result = encode_point_record(point, &mut out[offset..]);
        if result != POINT_RECORD_SIZE as i32 {
            return -2;
        }
        offset += POINT_RECORD_SIZE;
    }
    needed as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    fn point(ts: i64) -> TrendPoint {
        TrendPoint {
            timestamp_binary: ts,
            cpu_temperature: 55.5,
            gpu_temperature: 45.0,
            cpu_power: 42.0,
            gpu_power: 28.0,
            battery_percent: 69.0,
            battery_charge: 0.0,
            battery_discharge: 12.5,
            cpu_fan: 1850,
            gpu_fan: -1,
            cpu_ia_power: 32.0,
            cpu_gt_power: 1.5,
            cpu_dram_power: 4.5,
            gpu_aux_power: 2.0,
            pch_temperature: 49.0,
            gpu_hotspot_temperature: 54.0,
            gpu_memory_temperature: 58.0,
            memory_temperature: 41.0,
            disk_temperature: 39.0,
            gpu_fan2: 1920,
            system_fan: 1500,
        }
    }

    #[test]
    fn crc32_matches_known_vector() {
        assert_eq!(crc32(b"123456789"), 0xCBF4_3926);
    }

    #[test]
    fn crc32_table_matches_bitwise_reference() {
        fn bitwise(data: &[u8]) -> u32 {
            let mut crc = 0xFFFF_FFFFu32;
            for &byte in data {
                crc ^= byte as u32;
                for _ in 0..8 {
                    crc = if crc & 1 != 0 {
                        (crc >> 1) ^ 0xEDB8_8320
                    } else {
                        crc >> 1
                    };
                }
            }
            crc ^ 0xFFFF_FFFF
        }
        let mut state = 0x1234_5678u32;
        let mut data = [0u8; 333];
        for _ in 0..200 {
            for b in &mut data {
                state = state.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
                *b = (state >> 24) as u8;
            }
            assert_eq!(crc32(&data), bitwise(&data));
        }
        assert_eq!(crc32(&[]), 0);
    }

    #[test]
    fn record_round_trip_and_stream_decode() {
        let pts = [point(123456789), point(987654321)];
        let mut snapshot = vec![0u8; HISTORY_HEADER_SIZE + pts.len() * POINT_RECORD_SIZE];
        let written = build_snapshot(&pts, 60, 42, &mut snapshot);
        assert_eq!(written as usize, snapshot.len());
        let mut decoded = [TrendPoint::default(); 4];
        let result = decode_stream(&snapshot, &mut decoded);
        assert_eq!(result.error, 0);
        assert!(!result.torn);
        assert_eq!(result.records, 2);
        assert_eq!(result.retention_minutes, 60);
        assert_eq!(decoded[0], pts[0]);
        assert_eq!(decoded[1], pts[1]);
    }

    #[test]
    fn torn_record_is_reported() {
        let pts = [point(1)];
        let mut snapshot = vec![0u8; HISTORY_HEADER_SIZE + POINT_RECORD_SIZE];
        build_snapshot(&pts, 30, 0, &mut snapshot);
        let last = snapshot.len() - 1;
        snapshot[last] ^= 0xFF;
        let mut decoded = [TrendPoint::default(); 2];
        let result = decode_stream(&snapshot, &mut decoded);
        assert!(result.torn);
        assert_eq!(result.records, 0);
    }

    #[test]
    fn legacy_v1_decode_and_reject() {
        let mut data = Vec::new();
        data.extend_from_slice(&FILE_MAGIC.to_le_bytes());
        data.extend_from_slice(&FILE_VERSION_LEGACY.to_le_bytes());
        data.extend_from_slice(&1i32.to_le_bytes());
        data.extend_from_slice(&77i64.to_le_bytes());
        data.extend_from_slice(&50.0f64.to_le_bytes());
        data.extend_from_slice(&f64::NAN.to_le_bytes());
        data.extend_from_slice(&40.0f64.to_le_bytes());
        data.extend_from_slice(&20.0f64.to_le_bytes());
        data.extend_from_slice(&(-1i32).to_le_bytes());
        data.extend_from_slice(&1700i32.to_le_bytes());
        data.extend_from_slice(&70.0f64.to_le_bytes());
        data.extend_from_slice(&f64::NAN.to_le_bytes());
        data.extend_from_slice(&5.0f64.to_le_bytes());
        let mut out = [TrendPoint::default(); 2];
        assert_eq!(decode_legacy_v1(&data, &mut out), 1);
        assert_eq!(out[0].timestamp_binary, 77);
        assert_eq!(out[0].cpu_temperature, 50.0);
        assert_eq!(out[0].gpu_fan, 1700);
        // Wrong magic is rejected.
        data[0] ^= 0xFF;
        assert_eq!(decode_legacy_v1(&data, &mut out), -1);
    }
}
