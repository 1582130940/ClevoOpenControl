// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure keyboard and light bar protocol rules: per-key matrix layout, legacy Clevo RGB
//! packets, multi-zone payload layout and light bar palette/state validation.
//! HID/DCHU transport stays managed.

pub const PER_KEY_LED_COUNT: usize = 120;
pub const PER_KEY_MATRIX_SIZE: usize = 384;
pub const MULTIZONE_PAYLOAD_SIZE: usize = 37;

pub const EFFECT_WAVE: i32 = 0;
pub const EFFECT_BREATHE: i32 = 1;
pub const EFFECT_BLINK: i32 = 2;
pub const EFFECT_RANDOM: i32 = 3;
pub const EFFECT_SCAN: i32 = 4;
pub const EFFECT_RIPPLE: i32 = 5;
pub const EFFECT_SNAKE: i32 = 6;
pub const EFFECT_CUSTOM: i32 = 12;
pub const EFFECT_FADE: i32 = 13;

pub const LIGHTBAR_EFFECT_STATIC: i32 = 0;
pub const LIGHTBAR_EFFECT_BREATHE: i32 = 1;
pub const LIGHTBAR_EFFECT_WAVE: i32 = 2;
pub const LIGHTBAR_EFFECT_RANDOM: i32 = 3;
pub const LIGHTBAR_EFFECT_SCAN: i32 = 4;
pub const LIGHTBAR_EFFECT_COLOR: i32 = 12;

pub fn per_key_matrix_offset(led_index: i32) -> i32 {
    let index = led_index as i64;
    let row = index / 20;
    let col = index % 20;
    (row * 64 + col * 3 + col / 5) as i32
}

pub fn per_key_brightness_raw(brightness: i32) -> i32 {
    match brightness {
        0 => 0,
        1 => 2,
        2 => 4,
        3 => 6,
        _ => 10,
    }
}

/// Builds the 384-byte per-key colour matrix (row*64 + col*3 + col/5 layout).
pub fn build_per_key_matrix(colors: &[i32], out: &mut [u8]) -> i32 {
    if out.len() < PER_KEY_MATRIX_SIZE {
        return -1;
    }
    out[..PER_KEY_MATRIX_SIZE].fill(0);
    let limit = colors.len().min(PER_KEY_LED_COUNT);
    for i in 0..limit {
        let offset = per_key_matrix_offset(i as i32) as usize;
        let rgb = colors[i] & 0xFFFFFF;
        out[offset] = ((rgb >> 16) & 0xFF) as u8;
        out[offset + 1] = ((rgb >> 8) & 0xFF) as u8;
        out[offset + 2] = (rgb & 0xFF) as u8;
    }
    0
}

pub fn legacy_effect_from_byte(value: u8) -> i32 {
    match value {
        1 => EFFECT_RANDOM,
        2 => EFFECT_BREATHE,
        3 => EFFECT_FADE,
        4 => EFFECT_WAVE,
        5 => EFFECT_SCAN,
        7 => EFFECT_BLINK,
        _ => EFFECT_CUSTOM,
    }
}

pub fn legacy_effect_to_byte(effect: i32) -> i32 {
    match effect {
        EFFECT_RANDOM => 1,
        EFFECT_BREATHE => 2,
        EFFECT_FADE => 3,
        EFFECT_WAVE => 4,
        EFFECT_SCAN => 5,
        EFFECT_BLINK => 7,
        _ => 0,
    }
}

pub fn legacy_brightness_level(brightness: i32, type38: bool) -> i32 {
    if type38 {
        match brightness {
            1 => 47,
            2 => 102,
            3 => 155,
            _ => 212,
        }
    } else {
        match brightness {
            1 => 47,
            2 => 95,
            3 => 143,
            _ => 191,
        }
    }
}

pub fn legacy_effect_packet(effect: i32, speed: i32) -> u32 {
    let speed = speed as u32;
    match effect {
        EFFECT_RANDOM => 0x7000_0000,
        EFFECT_BREATHE => 0x1002_A000,
        EFFECT_FADE => 0x3301_0000 | speed,
        EFFECT_WAVE => 0xB000_0000 | speed,
        EFFECT_SCAN => 0x8000_0000 | speed,
        EFFECT_BLINK => 0xA000_0000 | speed,
        _ => 0,
    }
}

pub fn legacy_zone_packet(sub_command: u8, rgb: i32, full_blue_range: bool) -> u32 {
    let r = (rgb >> 16) & 0xFF;
    let g = (rgb >> 8) & 0xFF;
    let b = rgb & 0xFF;
    let blue = if full_blue_range {
        if r == 0 && g == 255 && b == 127 {
            70
        } else {
            b
        }
    } else {
        ((200.0 / 255.0) * b as f64).round_ties_even() as i32
    };
    let payload = ((blue & 0xFF) << 16) | (r << 8) | g;
    ((sub_command as u32) << 24) | ((payload as u32) & 0x00FF_FFFF)
}

pub fn multizone_effect(effect: i32) -> i32 {
    match effect {
        EFFECT_WAVE => 1,
        EFFECT_BREATHE => 2,
        EFFECT_RANDOM => 3,
        EFFECT_SCAN => 4,
        EFFECT_RIPPLE => 5,
        EFFECT_SNAKE => 6,
        EFFECT_CUSTOM => 7,
        _ => 0,
    }
}

fn rgb_bytes(rgb: i32) -> [u8; 3] {
    let rgb = rgb & 0xFFFFFF;
    [
        ((rgb >> 16) & 0xFF) as u8,
        ((rgb >> 8) & 0xFF) as u8,
        (rgb & 0xFF) as u8,
    ]
}

/// Builds the 37-byte CC 4.0 multi-zone keyboard payload (package 44).
pub fn build_multizone_payload(
    effect: i32,
    speed: i32,
    brightness: i32,
    enabled: bool,
    zone_count: i32,
    zone_colors: &[i32; 6],
    out: &mut [u8],
) -> i32 {
    let mapped = multizone_effect(effect);
    if !(1..=7).contains(&mapped) {
        return -1;
    }
    if out.len() < MULTIZONE_PAYLOAD_SIZE {
        return -1;
    }
    out[..MULTIZONE_PAYLOAD_SIZE].fill(0);
    let zone_count = zone_count.clamp(3, 6);
    out[1] = mapped as u8;
    out[2] = speed.clamp(1, 3) as u8;
    let brightness = if !enabled || brightness == 0 {
        0
    } else {
        brightness.clamp(1, 4)
    };
    out[16] = brightness as u8;
    for i in 0..4 {
        if i < zone_count as usize {
            let c = rgb_bytes(zone_colors[i]);
            out[17 + i * 3] = c[0];
            out[18 + i * 3] = c[1];
            out[19 + i * 3] = c[2];
        }
    }
    if zone_count >= 5 {
        let c5 = rgb_bytes(zone_colors[4]);
        out[29] = c5[0];
        out[30] = c5[1];
        out[31] = c5[2];
        out[32] = brightness as u8;
    }
    if zone_count >= 6 {
        let c6 = rgb_bytes(zone_colors[5]);
        out[33] = c6[0];
        out[34] = c6[1];
        out[35] = c6[2];
        out[36] = brightness as u8;
    }
    0
}

pub fn lightbar_palette_id(rgb: i32) -> i32 {
    const PALETTE: [(i32, i32); 7] = [
        (0xFF0000, 1),
        (0xFFFF00, 2),
        (0x80FF00, 3),
        (0x00FF00, 4),
        (0x00FFFF, 5),
        (0x0000FF, 6),
        (0x8000FF, 7),
    ];
    let r = (rgb >> 16) & 0xFF;
    let g = (rgb >> 8) & 0xFF;
    let b = rgb & 0xFF;
    let mut best_id = PALETTE[0].1;
    let mut best_distance = i32::MAX;
    for (value, id) in PALETTE {
        let pr = (value >> 16) & 0xFF;
        let pg = (value >> 8) & 0xFF;
        let pb = value & 0xFF;
        let distance = (pr - r) * (pr - r) + (pg - g) * (pg - g) + (pb - b) * (pb - b);
        if distance < best_distance {
            best_distance = distance;
            best_id = id;
        }
    }
    best_id
}

pub fn lightbar_effect_mode(effect: i32) -> i32 {
    match effect {
        LIGHTBAR_EFFECT_STATIC => 0,
        LIGHTBAR_EFFECT_BREATHE => 1,
        LIGHTBAR_EFFECT_WAVE => 2,
        LIGHTBAR_EFFECT_RANDOM => 3,
        LIGHTBAR_EFFECT_SCAN => 4,
        LIGHTBAR_EFFECT_COLOR => 5,
        _ => 0,
    }
}

pub const LIGHTBAR_STATE_SIZE: usize = 19;
pub const LIGHTBAR_MAX_PACKETS: usize = 4;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct LightBarCommand {
    pub len: usize,
    pub data: [u8; 2],
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct LightBarPlan {
    pub firmware_mode: i32,
    pub brightness: i32,
    pub speed: i32,
    pub color_id: i32,
    pub state: [u8; LIGHTBAR_STATE_SIZE],
    pub commands: [LightBarCommand; LIGHTBAR_MAX_PACKETS],
    pub command_count: usize,
}

impl Default for LightBarPlan {
    fn default() -> Self {
        Self {
            firmware_mode: 0,
            brightness: 0,
            speed: 0,
            color_id: 0,
            state: [0u8; LIGHTBAR_STATE_SIZE],
            commands: [LightBarCommand::default(); LIGHTBAR_MAX_PACKETS],
            command_count: 0,
        }
    }
}

/// Reverse palette lookup used when loading the persisted light bar state.
pub fn lightbar_palette_rgb(id: i32) -> i32 {
    match id {
        1 => 0xFF0000,
        2 => 0xFFFF00,
        3 => 0x80FF00,
        4 => 0x00FF00,
        5 => 0x00FFFF,
        6 => 0x0000FF,
        7 => 0x8000FF,
        _ => 0x0000FF,
    }
}

/// Converts a hue angle (degrees, random blink colours) to an RGB value.
pub fn hsv_hue_color(hue: f64) -> i32 {
    if !hue.is_finite() {
        return 0;
    }
    const S: f64 = 0.84;
    const V: f64 = 1.0;
    let c = V * S;
    let x = c * (1.0 - ((hue / 60.0) % 2.0 - 1.0).abs());
    let m = V - c;
    let (r, g, b) = if hue < 60.0 {
        (c, x, 0.0)
    } else if hue < 120.0 {
        (x, c, 0.0)
    } else if hue < 180.0 {
        (0.0, c, x)
    } else if hue < 240.0 {
        (0.0, x, c)
    } else if hue < 300.0 {
        (x, 0.0, c)
    } else {
        (c, 0.0, x)
    };
    let to_byte = |value: f64| -> i32 { ((value + m) * 255.0).clamp(0.0, 255.0) as i32 };
    (to_byte(r) << 16) | (to_byte(g) << 8) | to_byte(b)
}

/// Builds the clamped X58 light bar state and firmware command sequence. `existing` is the
/// persisted 19-byte block read from AppSettings, if available.
pub fn build_lightbar_plan(
    firmware_mode: i32,
    brightness: i32,
    speed: i32,
    color_id: i32,
    existing: Option<&[u8]>,
) -> LightBarPlan {
    let firmware_mode = firmware_mode.clamp(0, 5);
    let brightness = brightness.clamp(0, 4);
    let speed = speed.clamp(1, 3);
    let color_id = color_id.clamp(1, 7);
    let mut state = [0u8; LIGHTBAR_STATE_SIZE];
    if let Some(existing) = existing {
        let count = existing.len().min(LIGHTBAR_STATE_SIZE);
        state[..count].copy_from_slice(&existing[..count]);
    }
    state[0] = firmware_mode as u8;
    state[1] = speed as u8;
    state[2] = brightness as u8;
    if firmware_mode == 0 {
        state[3] = color_id as u8;
    } else if firmware_mode == 4 {
        state[4] = color_id as u8;
    }
    if state[3] < 1 || state[3] > 7 {
        state[3] = color_id as u8;
    }
    if state[4] < 1 || state[4] > 7 {
        state[4] = color_id as u8;
    }
    let mut commands = [LightBarCommand::default(); LIGHTBAR_MAX_PACKETS];
    let mut command_count = 0usize;
    commands[command_count] = LightBarCommand { len: 2, data: [1, speed as u8] };
    command_count += 1;
    commands[command_count] = LightBarCommand {
        len: 1,
        data: [(firmware_mode + 5) as u8, 0],
    };
    command_count += 1;
    if firmware_mode == 0 || firmware_mode == 4 {
        commands[command_count] = LightBarCommand { len: 2, data: [3, color_id as u8] };
        command_count += 1;
    }
    commands[command_count] = LightBarCommand {
        len: 2,
        data: [2, (brightness + 1) as u8],
    };
    command_count += 1;
    LightBarPlan {
        firmware_mode,
        brightness,
        speed,
        color_id,
        state,
        commands,
        command_count,
    }
}

/// Decodes a low-level keyboard hook record into a scan code with the extended marker.
/// `raw_scan` 0 or > 255 is rejected; the fake E1 Ctrl+Pause prefix is special-cased.
pub fn decode_keyboard_scan(raw_scan: u32, vk_code: u32, flags: u32) -> i32 {
    if raw_scan == 0 || raw_scan > 255 {
        return 0;
    }
    if vk_code == 19 {
        return 0xE11D;
    }
    let mut scan = raw_scan;
    if (vk_code == 255 || (flags & 0x01) != 0) && vk_code != 144 && vk_code != 161 {
        scan |= 0xE000;
    }
    scan as i32
}

/// Maps a decoded scan code to the per-key MCU scan byte. Extended keys get the high bit;
/// the extended numpad enter (E0 36) is sent as plain 0x36.
pub fn map_scan_key(scan: i32) -> i32 {
    if scan == 0xE036 {
        return 0x36;
    }
    if (scan >> 8) == 0xE0 {
        (scan & 0xFF) | 0x80
    } else {
        scan & 0xFF
    }
}

pub fn lightbar_validate_persisted(state: &[u8]) -> bool {
    if state.len() < 19 {
        return false;
    }
    if state[0] > 5 || state[1] < 1 || state[1] > 3 || state[2] > 4 {
        return false;
    }
    if state[3] > 7 || state[4] > 7 {
        return false;
    }
    if state[0] == 0 && (state[3] < 1 || state[3] > 7) {
        return false;
    }
    if state[0] == 4 && (state[4] < 1 || state[4] > 7) {
        return false;
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn per_key_matrix_layout() {
        assert_eq!(per_key_matrix_offset(0), 0);
        assert_eq!(per_key_matrix_offset(4), 12);
        assert_eq!(per_key_matrix_offset(5), 16);
        assert_eq!(per_key_matrix_offset(20), 64);
        assert_eq!(per_key_matrix_offset(119), 5 * 64 + 19 * 3 + 3);
        let colors = vec![0x112233; PER_KEY_LED_COUNT];
        let mut matrix = vec![0u8; PER_KEY_MATRIX_SIZE];
        assert_eq!(build_per_key_matrix(&colors, &mut matrix), 0);
        assert_eq!(&matrix[0..3], &[0x11, 0x22, 0x33]);
        assert_eq!(&matrix[16..19], &[0x11, 0x22, 0x33]);
        assert!(matrix.iter().filter(|&&b| b != 0).count() == 120 * 3);
    }

    #[test]
    fn legacy_packets_match_protocol() {
        assert_eq!(legacy_effect_from_byte(1), EFFECT_RANDOM);
        assert_eq!(legacy_effect_from_byte(3), EFFECT_FADE);
        assert_eq!(legacy_effect_from_byte(9), EFFECT_CUSTOM);
        assert_eq!(legacy_effect_to_byte(EFFECT_FADE), 3);
        assert_eq!(legacy_effect_to_byte(EFFECT_CUSTOM), 0);
        assert_eq!(legacy_brightness_level(2, true), 102);
        assert_eq!(legacy_brightness_level(2, false), 95);
        assert_eq!(legacy_effect_packet(EFFECT_FADE, 2), 0x3301_0002);
        assert_eq!(legacy_effect_packet(EFFECT_WAVE, 1), 0xB000_0001);
        assert_eq!(legacy_zone_packet(0xF0, 0x00FF7F, true), 0xF046_00FF);
        assert_eq!(legacy_zone_packet(0xF1, 0x0000FF, false), 0xF1C8_0000);
    }

    #[test]
    fn multizone_payload_layout() {
        let colors = [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFFFF, 0x123456, 0xABCDEF];
        let mut payload = [0u8; MULTIZONE_PAYLOAD_SIZE];
        assert_eq!(
            build_multizone_payload(EFFECT_WAVE, 2, 3, true, 6, &colors, &mut payload),
            0
        );
        assert_eq!(payload[1], 1);
        assert_eq!(payload[2], 2);
        assert_eq!(payload[16], 3);
        assert_eq!(&payload[17..20], &[0xFF, 0x00, 0x00]);
        assert_eq!(&payload[29..32], &[0x12, 0x34, 0x56]);
        assert_eq!(payload[32], 3);
        assert_eq!(&payload[33..36], &[0xAB, 0xCD, 0xEF]);
        assert_eq!(payload[36], 3);
        let mut invalid = [0u8; MULTIZONE_PAYLOAD_SIZE];
        assert_eq!(
            build_multizone_payload(EFFECT_BLINK, 1, 1, true, 3, &colors, &mut invalid),
            -1
        );
    }

    #[test]
    fn lightbar_palette_and_validation() {
        assert_eq!(lightbar_palette_id(0xFF0000), 1);
        assert_eq!(lightbar_palette_id(0x0000FF), 6);
        assert_eq!(lightbar_palette_id(0x8000FF), 7);
        assert_eq!(lightbar_palette_id(0x010101), 1);
        let mut state = [0u8; 19];
        state[0] = 0;
        state[1] = 2;
        state[2] = 2;
        state[3] = 1;
        state[4] = 1;
        assert!(lightbar_validate_persisted(&state));
        state[0] = 4;
        state[4] = 0;
        assert!(!lightbar_validate_persisted(&state));
        state[4] = 1;
        state[2] = 5;
        assert!(!lightbar_validate_persisted(&state));
        assert!(!lightbar_validate_persisted(&state[..18]));
    }

    #[test]
    fn keyboard_scan_mapping() {
        assert_eq!(decode_keyboard_scan(0, 65, 0), 0);
        assert_eq!(decode_keyboard_scan(256, 65, 0), 0);
        assert_eq!(decode_keyboard_scan(29, 19, 0), 0xE11D);
        assert_eq!(decode_keyboard_scan(29, 19, 1), 0xE11D);
        assert_eq!(decode_keyboard_scan(0x1C, 13, 0), 0x1C);
        assert_eq!(decode_keyboard_scan(0x1C, 13, 1), 0xE01C);
        assert_eq!(decode_keyboard_scan(0x1C, 255, 0), 0xE01C);
        assert_eq!(decode_keyboard_scan(0x1C, 144, 1), 0x1C);
        assert_eq!(decode_keyboard_scan(0x1C, 161, 1), 0x1C);
        assert_eq!(map_scan_key(0xE036), 0x36);
        assert_eq!(map_scan_key(0xE01C), 0x9C);
        assert_eq!(map_scan_key(0xE11D), 0x1D);
        assert_eq!(map_scan_key(0x39), 0x39);
        assert_eq!(map_scan_key(0x1234), 0x34);
    }

    #[test]
    fn lightbar_plan_and_palette() {
        let mut existing = [0u8; 19];
        existing[3] = 5;
        existing[4] = 2;
        existing[10] = 0xAA;
        let plan = build_lightbar_plan(-1, 99, 99, 0, Some(&existing));
        assert_eq!(plan.firmware_mode, 0);
        assert_eq!(plan.brightness, 4);
        assert_eq!(plan.speed, 3);
        assert_eq!(plan.color_id, 1);
        assert_eq!(plan.state[0], 0);
        assert_eq!(plan.state[1], 3);
        assert_eq!(plan.state[2], 4);
        assert_eq!(plan.state[3], 1);
        assert_eq!(plan.state[4], 2);
        assert_eq!(plan.state[10], 0xAA);
        assert_eq!(plan.command_count, 4);
        assert_eq!(plan.commands[0], LightBarCommand { len: 2, data: [1, 3] });
        assert_eq!(plan.commands[1], LightBarCommand { len: 1, data: [5, 0] });
        assert_eq!(plan.commands[2], LightBarCommand { len: 2, data: [3, 1] });
        assert_eq!(plan.commands[3], LightBarCommand { len: 2, data: [2, 5] });

        let plan = build_lightbar_plan(2, 1, 2, 6, None);
        assert_eq!(plan.command_count, 3);
        assert_eq!(plan.commands[0], LightBarCommand { len: 2, data: [1, 2] });
        assert_eq!(plan.commands[1], LightBarCommand { len: 1, data: [7, 0] });
        assert_eq!(plan.commands[2], LightBarCommand { len: 2, data: [2, 2] });
        assert_eq!(plan.state[3], 6);
        assert_eq!(plan.state[4], 6);

        let plan = build_lightbar_plan(4, 0, 1, 7, Some(&[9u8; 3]));
        assert_eq!(plan.command_count, 4);
        assert_eq!(plan.commands[2], LightBarCommand { len: 2, data: [3, 7] });
        assert_eq!(plan.state[4], 7);
        assert_eq!(plan.state[3], 7);
        assert_eq!(plan.state[10], 0);

        assert_eq!(lightbar_palette_rgb(1), 0xFF0000);
        assert_eq!(lightbar_palette_rgb(3), 0x80FF00);
        assert_eq!(lightbar_palette_rgb(7), 0x8000FF);
        assert_eq!(lightbar_palette_rgb(0), 0x0000FF);
        assert_eq!(lightbar_palette_rgb(99), 0x0000FF);
    }

    #[test]
    fn hsv_hue_colors() {
        assert_eq!(hsv_hue_color(0.0), 0xFF2828);
        assert_eq!(hsv_hue_color(60.0), 0xFFFF28);
        assert_eq!(hsv_hue_color(120.0), 0x28FF28);
        assert_eq!(hsv_hue_color(180.0), 0x28FFFF);
        assert_eq!(hsv_hue_color(240.0), 0x2828FF);
        assert_eq!(hsv_hue_color(300.0), 0xFF28FF);
        assert_eq!(hsv_hue_color(359.999), 0xFF2828);
    }
}
