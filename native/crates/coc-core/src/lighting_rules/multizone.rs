// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

use super::{
    EFFECT_BREATHE, EFFECT_CUSTOM, EFFECT_RANDOM, EFFECT_RIPPLE, EFFECT_SCAN, EFFECT_SNAKE, EFFECT_WAVE,
};

pub const MULTIZONE_PAYLOAD_SIZE: usize = 37;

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

#[cfg(test)]
mod tests {
    use super::super::{EFFECT_BLINK, EFFECT_WAVE};
    use super::{build_multizone_payload, MULTIZONE_PAYLOAD_SIZE};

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
}
