// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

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

#[cfg(test)]
mod tests {
    use super::*;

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
}
