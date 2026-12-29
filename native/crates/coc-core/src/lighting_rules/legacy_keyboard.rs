// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

use super::{
    EFFECT_BLINK, EFFECT_BREATHE, EFFECT_CUSTOM, EFFECT_FADE, EFFECT_RANDOM, EFFECT_SCAN, EFFECT_WAVE,
};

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

#[cfg(test)]
mod tests {
    use super::super::{EFFECT_CUSTOM, EFFECT_FADE, EFFECT_RANDOM, EFFECT_WAVE};
    use super::{legacy_brightness_level, legacy_effect_from_byte, legacy_effect_packet, legacy_effect_to_byte, legacy_zone_packet};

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
}
