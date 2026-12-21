// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure hardware identity and environment rules: the two Clevo Insyde AcpiBridge IDs,
//! ACPI signature masks and component completeness flags. Registry/device probing stays managed.

pub const ACPI_BRIDGE_ID: &str = "ACPI\\CLV0001";
pub const ACPI_BRIDGE1_ID: &str = "ACPI\\CLV0002";
pub const CORE_ACPI_COUNT: i32 = 2;
pub const ALL_CORE_MASK: i32 = 3;

pub const COMPONENT_ACPI_BRIDGE: i32 = 1;
pub const COMPONENT_DCHU_SERVICE: i32 = 2;
pub const COMPONENT_PAWNIO: i32 = 4;
pub const COMPONENT_DCHU: i32 = 8;

/// Returns 0 for ACPI\CLV0001, 1 for ACPI\CLV0002, or -1 for any other ID.
pub fn core_id_index(id: &str) -> i32 {
    if id.eq_ignore_ascii_case(ACPI_BRIDGE_ID) {
        0
    } else if id.eq_ignore_ascii_case(ACPI_BRIDGE1_ID) {
        1
    } else {
        -1
    }
}

pub fn core_mask_from_ids<'a, I: IntoIterator<Item = &'a str>>(ids: I) -> i32 {
    let mut mask = 0;
    for id in ids {
        let index = core_id_index(id);
        if index >= 0 {
            mask |= 1 << index;
        }
    }
    mask
}

pub fn core_mask_from_signature(signature: &str) -> i32 {
    let mut mask = 0;
    for token in signature.split(';') {
        let trimmed = token.trim();
        if trimmed.is_empty() {
            continue;
        }
        let index = core_id_index(trimmed);
        if index >= 0 {
            mask |= 1 << index;
        }
    }
    mask
}

pub fn build_core_signature(mask: i32) -> String {
    let mut parts: Vec<&str> = Vec::with_capacity(2);
    if mask & 1 != 0 {
        parts.push(ACPI_BRIDGE_ID);
    }
    if mask & 2 != 0 {
        parts.push(ACPI_BRIDGE1_ID);
    }
    parts.join(";")
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct HardwareEnvironment {
    pub acpi_complete: bool,
    pub missing_mask: i32,
    pub current_mask: i32,
    pub previous_mask: i32,
    pub previously_complete: bool,
    pub had_snapshot: bool,
    pub model_changed: bool,
    pub board_changed: bool,
}

/// A single bridge can be native to a model. Losing an observed bridge on the
/// same machine is not proof of a new layout: preserve the prior snapshot.
pub fn evaluate_environment(
    current_mask: i32,
    previous_mask: i32,
    had_previous_model: bool,
    had_previous_board: bool,
    model_changed: bool,
    board_changed: bool,
) -> HardwareEnvironment {
    let current = current_mask & ALL_CORE_MASK;
    let previous = previous_mask & ALL_CORE_MASK;
    let missing = if current == 0 {
        if previous == 0 { ALL_CORE_MASK } else { previous }
    } else if model_changed || board_changed {
        0
    } else {
        previous & !current
    };
    HardwareEnvironment {
        acpi_complete: current != 0 && missing == 0,
        missing_mask: missing,
        current_mask: current,
        previous_mask: previous,
        previously_complete: previous != 0,
        had_snapshot: had_previous_model || had_previous_board || previous != 0,
        model_changed,
        board_changed,
    }
}

/// Returns the component-missing bitmask in the same order as the managed health check.
pub fn missing_components(
    acpi_missing: bool,
    acpi_bad: bool,
    has_ccdchu_service: bool,
    needs_pawnio: bool,
    has_pawnio: bool,
    has_dchu: bool,
) -> i32 {
    let mut mask = 0;
    if acpi_missing || acpi_bad {
        mask |= COMPONENT_ACPI_BRIDGE;
    }
    if !has_ccdchu_service {
        mask |= COMPONENT_DCHU_SERVICE;
    }
    if needs_pawnio && !has_pawnio {
        mask |= COMPONENT_PAWNIO;
    }
    if !has_dchu {
        mask |= COMPONENT_DCHU;
    }
    mask
}

/// Decoded keyboard lock/swap policy from package 24 (bytes 0..3 must each be 1 or 2).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct KeyboardSettings {
    pub fn_lock: bool,
    pub win_lock: bool,
    pub swap_win_fn: bool,
}

pub fn decode_keyboard_settings(packet: &[u8]) -> Option<KeyboardSettings> {
    if packet.len() < 5 {
        return None;
    }
    let valid_state = |v: u8| v == 1 || v == 2;
    if !valid_state(packet[0]) || !valid_state(packet[1]) || !valid_state(packet[2]) {
        return None;
    }
    let settings = KeyboardSettings {
        fn_lock: packet[0] == 1,
        win_lock: packet[1] == 2,
        swap_win_fn: packet[2] == 1,
    };
    Some(settings)
}

/// Builds the 3-byte saved policy and the 6-byte package 25 request prefix.
pub fn build_keyboard_request(
    win_lock: bool,
    swap_win_fn: bool,
    fn_lock: bool,
    live3: u8,
    live4: u8,
) -> ([u8; 3], [u8; 6]) {
    let target = [
        if fn_lock { 1 } else { 2 },
        if win_lock { 2 } else { 1 },
        if swap_win_fn { 1 } else { 2 },
    ];
    let request = [0, target[0], target[1], target[2], live3, live4];
    (target, request)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn core_ids_and_masks() {
        assert_eq!(core_id_index("ACPI\\CLV0001"), 0);
        assert_eq!(core_id_index("acpi\\clv0002"), 1);
        assert_eq!(core_id_index("ACPI\\CLV0003"), -1);
        assert_eq!(core_id_index(""), -1);
        assert_eq!(
            core_mask_from_signature(" ACPI\\CLV0002 ; ACPI\\CLV0001 ; other ; "),
            3
        );
        assert_eq!(core_mask_from_signature(""), 0);
        assert_eq!(build_core_signature(0), "");
        assert_eq!(build_core_signature(1), "ACPI\\CLV0001");
        assert_eq!(build_core_signature(2), "ACPI\\CLV0002");
        assert_eq!(build_core_signature(3), "ACPI\\CLV0001;ACPI\\CLV0002");
        assert_eq!(build_core_signature(0xFF), "ACPI\\CLV0001;ACPI\\CLV0002");
        assert_eq!(
            core_mask_from_ids(["ACPI\\CLV0001", "OTHER", "acpi\\clv0001", "ACPI\\CLV0002"]),
            3
        );
    }

    #[test]
    fn environment_evaluation() {
        let report = evaluate_environment(3, 3, true, true, false, false);
        assert!(report.acpi_complete);
        assert!(report.previously_complete);
        assert!(report.had_snapshot);
        assert_eq!(report.missing_mask, 0);

        let report = evaluate_environment(1, 3, true, false, false, false);
        assert!(!report.acpi_complete);
        assert_eq!(report.missing_mask, 2);
        assert!(report.previously_complete);
        assert!(report.had_snapshot);

        let report = evaluate_environment(0, 0, false, false, false, false);
        assert!(!report.acpi_complete);
        assert_eq!(report.missing_mask, 3);
        assert!(!report.previously_complete);
        assert!(!report.had_snapshot);

        let report = evaluate_environment(3, 0, false, true, true, false);
        assert!(report.had_snapshot);
        assert!(!report.previously_complete);
        assert!(report.model_changed);
    }

    #[test]
    fn single_bridge_and_interrupted_detection() {
        for mask in [1, 2] {
            for previous in [0, mask] {
                let report = evaluate_environment(mask, previous, false, false, false, false);
                assert!(report.acpi_complete);
                assert_eq!(report.missing_mask, 0);
            }
            assert!(evaluate_environment(mask, 3, true, true, false, true).acpi_complete);
            let lost = evaluate_environment(mask, 3, true, true, false, false);
            assert!(!lost.acpi_complete);
            assert_eq!(lost.missing_mask, 3 ^ mask);
            assert!(evaluate_environment(3, mask, true, true, false, false).acpi_complete);
            assert_eq!(evaluate_environment(0, mask, true, true, false, false).missing_mask, mask);
        }
        assert!(!evaluate_environment(4, 0, false, false, false, false).acpi_complete);
    }

    #[test]
    fn keyboard_settings_rules() {
        assert_eq!(decode_keyboard_settings(&[1, 2, 1, 9, 8]), Some(KeyboardSettings {
            fn_lock: true,
            win_lock: true,
            swap_win_fn: true,
        }));
        assert_eq!(decode_keyboard_settings(&[2, 1, 2, 0, 0]), Some(KeyboardSettings::default()));
        assert_eq!(decode_keyboard_settings(&[3, 2, 1, 0, 0]), None);
        assert_eq!(decode_keyboard_settings(&[1, 2, 1, 0]), None);
        let (target, request) = build_keyboard_request(true, false, true, 7, 9);
        assert_eq!(target, [1, 2, 2]);
        assert_eq!(request, [0, 1, 2, 2, 7, 9]);
        let (target, request) = build_keyboard_request(false, true, false, 0, 0);
        assert_eq!(target, [2, 1, 1]);
        assert_eq!(request, [0, 2, 1, 1, 0, 0]);
    }

    #[test]
    fn component_missing_flags() {
        assert_eq!(
            missing_components(false, false, true, true, true, true),
            0
        );
        assert_eq!(
            missing_components(true, false, true, true, true, true),
            COMPONENT_ACPI_BRIDGE
        );
        assert_eq!(
            missing_components(false, true, false, true, false, false),
            COMPONENT_ACPI_BRIDGE
                | COMPONENT_DCHU_SERVICE
                | COMPONENT_PAWNIO
                | COMPONENT_DCHU
        );
        // Other CPU platforms do not require PawnIO.
        assert_eq!(
            missing_components(false, false, true, false, false, true),
            0
        );
    }
}
