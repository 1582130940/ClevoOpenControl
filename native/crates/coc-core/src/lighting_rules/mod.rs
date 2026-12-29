// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure keyboard and light bar protocol rules: per-key matrix layout, legacy Clevo RGB
//! packets, multi-zone payload layout and light bar palette/state validation.
//! HID/DCHU transport stays managed.

mod keyboard_scan;
mod legacy_keyboard;
mod lightbar;
mod multizone;
mod per_key;

pub use keyboard_scan::*;
pub use legacy_keyboard::*;
pub use lightbar::*;
pub use multizone::*;
pub use per_key::*;

pub const EFFECT_WAVE: i32 = 0;
pub const EFFECT_BREATHE: i32 = 1;
pub const EFFECT_BLINK: i32 = 2;
pub const EFFECT_RANDOM: i32 = 3;
pub const EFFECT_SCAN: i32 = 4;
pub const EFFECT_RIPPLE: i32 = 5;
pub const EFFECT_SNAKE: i32 = 6;
pub const EFFECT_CUSTOM: i32 = 12;
pub const EFFECT_FADE: i32 = 13;
