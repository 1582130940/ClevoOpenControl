// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

pub const PER_KEY_LED_COUNT: usize = 120;
pub const PER_KEY_MATRIX_SIZE: usize = 384;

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
