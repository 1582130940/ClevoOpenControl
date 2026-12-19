// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure internal display mode rules: filtering/sorting enumerated modes and classifying
//! active display targets as internal. Win32 display API calls stay managed.

pub const MIN_WIDTH: i32 = 640;
pub const MIN_HEIGHT: i32 = 480;
pub const MIN_REFRESH: i32 = 1;
pub const MAX_REFRESH: i32 = 1000;
pub const REQUIRED_BITS_PER_PEL: u32 = 32;

pub const TARGET_FLAG_IS_INTERNAL: u32 = 0x0000_0002;
pub const OUTPUT_TECHNOLOGY_INTERNAL: u32 = 0x8000_0000;
pub const OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED: u32 = 0x0000_000B;
pub const OUTPUT_TECHNOLOGY_UDI_EMBEDDED: u32 = 0x0000_000D;
pub const OUTPUT_TECHNOLOGY_LVDS: u32 = 0x0000_0006;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct DisplayModeCandidate {
    pub width: i32,
    pub height: i32,
    pub refresh_rate: i32,
    pub bits_per_pel: u32,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct DisplayMode {
    pub width: i32,
    pub height: i32,
    pub refresh_rate: i32,
}

pub fn mode_allowed(width: i32, height: i32, refresh_rate: i32, bits_per_pel: u32) -> bool {
    width >= MIN_WIDTH
        && height >= MIN_HEIGHT
        && (MIN_REFRESH..=MAX_REFRESH).contains(&refresh_rate)
        && bits_per_pel == REQUIRED_BITS_PER_PEL
}

pub fn is_internal_target(output_technology: u32, flags: u32) -> bool {
    if flags & TARGET_FLAG_IS_INTERNAL != 0 {
        return true;
    }
    matches!(
        output_technology,
        OUTPUT_TECHNOLOGY_INTERNAL
            | OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
            | OUTPUT_TECHNOLOGY_UDI_EMBEDDED
            | OUTPUT_TECHNOLOGY_LVDS
    )
}

/// Filters enumerated modes by resolution, refresh rate and 32-bit colour depth,
/// removes duplicates and sorts by pixel count, width and refresh rate descending.
/// Returns the number of modes written, or -1 when the output slice is too small.
pub fn select_modes(input: &[DisplayModeCandidate], out: &mut [DisplayMode]) -> i32 {
    let mut modes: Vec<DisplayMode> = Vec::new();
    for candidate in input {
        if !mode_allowed(
            candidate.width,
            candidate.height,
            candidate.refresh_rate,
            candidate.bits_per_pel,
        ) {
            continue;
        }
        let mode = DisplayMode {
            width: candidate.width,
            height: candidate.height,
            refresh_rate: candidate.refresh_rate,
        };
        if !modes.contains(&mode) {
            modes.push(mode);
        }
    }
    modes.sort_by(|a, b| {
        let pixels_a = a.width as i64 * a.height as i64;
        let pixels_b = b.width as i64 * b.height as i64;
        pixels_b
            .cmp(&pixels_a)
            .then_with(|| b.width.cmp(&a.width))
            .then_with(|| b.refresh_rate.cmp(&a.refresh_rate))
    });
    if modes.len() > out.len() {
        return -1;
    }
    out[..modes.len()].copy_from_slice(&modes);
    modes.len() as i32
}

#[cfg(test)]
mod tests {
    use super::*;

    fn candidate(width: i32, height: i32, refresh_rate: i32, bits_per_pel: u32) -> DisplayModeCandidate {
        DisplayModeCandidate { width, height, refresh_rate, bits_per_pel }
    }

    #[test]
    fn filter_dedupe_and_sort() {
        let input = [
            candidate(1920, 1080, 60, 32),
            candidate(1920, 1080, 144, 32),
            candidate(1920, 1080, 60, 32),
            candidate(2560, 1600, 165, 32),
            candidate(800, 600, 60, 32),
            candidate(640, 480, 0, 32),
            candidate(1600, 1200, 60, 32),
            candidate(1920, 1200, 60, 32),
            candidate(2560, 1600, 240, 32),
            candidate(1280, 720, 1001, 32),
            candidate(1280, 720, 60, 16),
        ];
        let mut out = [DisplayMode::default(); 16];
        let count = select_modes(&input, &mut out);
        assert_eq!(count, 7);
        assert_eq!(out[0], DisplayMode { width: 2560, height: 1600, refresh_rate: 240 });
        assert_eq!(out[1], DisplayMode { width: 2560, height: 1600, refresh_rate: 165 });
        assert_eq!(out[2], DisplayMode { width: 1920, height: 1200, refresh_rate: 60 });
        assert_eq!(out[3], DisplayMode { width: 1920, height: 1080, refresh_rate: 144 });
        assert_eq!(out[4], DisplayMode { width: 1920, height: 1080, refresh_rate: 60 });
        assert_eq!(out[5], DisplayMode { width: 1600, height: 1200, refresh_rate: 60 });
        assert_eq!(out[6], DisplayMode { width: 800, height: 600, refresh_rate: 60 });
        let mut small = [DisplayMode::default(); 2];
        assert_eq!(select_modes(&input, &mut small), -1);
        assert_eq!(select_modes(&[], &mut out), 0);
    }

    #[test]
    fn mode_validation_and_internal_target() {
        assert!(mode_allowed(640, 480, 1, 32));
        assert!(mode_allowed(2560, 1600, 1000, 32));
        assert!(!mode_allowed(639, 480, 60, 32));
        assert!(!mode_allowed(640, 479, 60, 32));
        assert!(!mode_allowed(640, 480, 0, 32));
        assert!(!mode_allowed(640, 480, 1001, 32));
        assert!(!mode_allowed(640, 480, 60, 16));
        assert!(is_internal_target(0, TARGET_FLAG_IS_INTERNAL));
        assert!(is_internal_target(OUTPUT_TECHNOLOGY_INTERNAL, 0));
        assert!(is_internal_target(OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED, 0));
        assert!(is_internal_target(OUTPUT_TECHNOLOGY_UDI_EMBEDDED, 0));
        assert!(is_internal_target(OUTPUT_TECHNOLOGY_LVDS, 0));
        assert!(!is_internal_target(0x0000_000A, 0));
        assert!(!is_internal_target(0x0000_000A, 0x0000_0010));
    }
}
