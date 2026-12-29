// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

pub const LIGHTBAR_EFFECT_STATIC: i32 = 0;
pub const LIGHTBAR_EFFECT_BREATHE: i32 = 1;
pub const LIGHTBAR_EFFECT_WAVE: i32 = 2;
pub const LIGHTBAR_EFFECT_RANDOM: i32 = 3;
pub const LIGHTBAR_EFFECT_SCAN: i32 = 4;
pub const LIGHTBAR_EFFECT_COLOR: i32 = 12;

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

/// Builds the clamped X58xWNx light bar state and firmware command sequence. `existing` is the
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
}
