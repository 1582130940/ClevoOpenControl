// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure Control Center cleanup matching rules: process name sets, CC tree path checks,
//! uninstall/product name classification and install-directory checks. Process/registry/file
//! operations stay managed.

pub const CC_PROCESS_NAMES: [&str; 22] = [
    "CC40",
    "CC30",
    "ControlCenter30",
    "ControlCenter",
    "FanSpeedSetting",
    "LedKeyboardSetting",
    "KB_Perkey",
    "BatteryPackUtility",
    "BatteryUtility",
    "EnergySave",
    "FnKey",
    "LaunchFnkey",
    "COUWP",
    "Flexikey",
    "CPUOC_BG",
    "CPU_OC",
    "GPUOverclocking",
    "GPUOC",
    "perkeyhook",
    "CClnk",
    "WakePanelUp_Hook",
    "HkeyTray",
];

pub const KEEP_PROCESS_NAMES: [&str; 9] = [
    "ClevoOpenControl",
    "ClevoOpenControl.SetupHelper",
    "DCHUService",
    "CCDCHUService",
    "HKClipSvc",
    "explorer",
    "dwm",
    "csrss",
    "winlogon",
];

fn contains_ignore_ascii_case(haystack: &str, needle: &str) -> bool {
    if needle.is_empty() {
        return true;
    }
    let haystack = haystack.as_bytes();
    let needle = needle.as_bytes();
    if needle.len() > haystack.len() {
        return false;
    }
    for start in 0..=haystack.len() - needle.len() {
        if haystack[start..start + needle.len()]
            .iter()
            .zip(needle.iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
        {
            return true;
        }
    }
    false
}

fn starts_with_ignore_ascii_case(text: &str, prefix: &str) -> bool {
    let text = text.as_bytes();
    let prefix = prefix.as_bytes();
    text.len() >= prefix.len()
        && text[..prefix.len()]
            .iter()
            .zip(prefix.iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
}

pub fn is_cc_process_name(name: &str) -> bool {
    CC_PROCESS_NAMES
        .iter()
        .any(|known| name.eq_ignore_ascii_case(known))
}

pub fn is_keep_process_name(name: &str) -> bool {
    KEEP_PROCESS_NAMES
        .iter()
        .any(|known| name.eq_ignore_ascii_case(known))
}

/// True for executables inside the Control Center install folder or CLEVOCO AppX package tree.
pub fn is_cc_tree_path(path: &str) -> bool {
    contains_ignore_ascii_case(path, "\\ControlCenter\\")
        || contains_ignore_ascii_case(path, "\\WindowsApps\\CLEVOCO.")
        || contains_ignore_ascii_case(path, "\\CLEVOCO.")
}

/// Matches uninstall-registry entries whose display name/publisher identifies Control Center.
pub fn is_control_center_entry(display: &str, publisher: &str) -> bool {
    if contains_ignore_ascii_case(display, "Clevo Open Control") {
        return false;
    }
    if contains_ignore_ascii_case(display, "Killer") || contains_ignore_ascii_case(publisher, "Rivet") {
        return false;
    }
    if contains_ignore_ascii_case(display, "Fn hotkeys") || contains_ignore_ascii_case(display, "FnKeyPack") {
        return true;
    }
    if contains_ignore_ascii_case(display, "ControlCenter") {
        return true;
    }
    contains_ignore_ascii_case(display, "Control Center")
        && (contains_ignore_ascii_case(publisher, "Control Center")
            || contains_ignore_ascii_case(publisher, "Clevo"))
}

/// Matches product display names for orphaned MSI registration cleanup.
pub fn is_control_center_product_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    if contains_ignore_ascii_case(name, "Clevo Open Control") {
        return false;
    }
    if contains_ignore_ascii_case(name, "Killer") {
        return false;
    }
    contains_ignore_ascii_case(name, "ControlCenter")
        || contains_ignore_ascii_case(name, "Control Center")
        || contains_ignore_ascii_case(name, "Fn hotkeys")
        || contains_ignore_ascii_case(name, "FnKeyPack")
}

/// True when the normalized install directory is directly under Program Files or Program Files
/// (x86) and its folder name contains "ControlCenter".
pub fn looks_like_cc_install_dir(full_path: &str, program_files: &str, program_files_x86: &str) -> bool {
    if full_path.is_empty() || full_path.chars().count() < 4 {
        return false;
    }
    let under_program_files = {
        let pf = format!("{}\\", program_files);
        let pfx = format!("{}\\", program_files_x86);
        starts_with_ignore_ascii_case(full_path, &pf) || starts_with_ignore_ascii_case(full_path, &pfx)
    };
    if !under_program_files {
        return false;
    }
    let file_name = full_path
        .rsplit(|c| c == '\\' || c == '/')
        .next()
        .unwrap_or(full_path);
    contains_ignore_ascii_case(file_name, "ControlCenter")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn process_lists_match() {
        assert!(is_cc_process_name("CC40"));
        assert!(is_cc_process_name("controlcenter"));
        assert!(is_cc_process_name("wakepanelup_hook"));
        assert!(!is_cc_process_name("notepad"));
        assert!(!is_cc_process_name("CC400"));
        assert!(is_keep_process_name("ClevoOpenControl"));
        assert!(is_keep_process_name("ccdchuservice"));
        assert!(!is_keep_process_name("chrome"));
    }

    #[test]
    fn tree_path_and_entry_rules() {
        assert!(is_cc_tree_path("C:\\Program Files (x86)\\ControlCenter\\CC40.exe"));
        assert!(is_cc_tree_path("C:\\Program Files\\WindowsApps\\CLEVOCO.FnhotkeysandOSD_1.0\\app.exe"));
        assert!(is_cc_tree_path("D:\\CLEVOCO.test\\x.exe"));
        assert!(!is_cc_tree_path("C:\\Tools\\clevo\\x.exe"));
        assert!(is_control_center_entry("Control Center 3.0", "Clevo"));
        assert!(!is_control_center_entry("Control Center 3.0", "Rivet"));
        assert!(!is_control_center_entry("Clevo Open Control", "Clevo"));
        assert!(is_control_center_entry("Fn hotkeys and OSD", ""));
        assert!(!is_control_center_entry("Killer Control Center", "Intel"));
        assert!(is_control_center_product_name("Clevo Control Center"));
        assert!(!is_control_center_product_name("Clevo Open Control"));
        assert!(!is_control_center_product_name("   "));
    }

    #[test]
    fn install_dir_rule() {
        assert!(looks_like_cc_install_dir(
            "C:\\Program Files (x86)\\ControlCenter",
            "C:\\Program Files",
            "C:\\Program Files (x86)"
        ));
        assert!(looks_like_cc_install_dir(
            "C:\\Program Files\\MyControlCenterApp",
            "C:\\Program Files",
            "C:\\Program Files (x86)"
        ));
        assert!(!looks_like_cc_install_dir(
            "C:\\Program Files\\Other",
            "C:\\Program Files",
            "C:\\Program Files (x86)"
        ));
        assert!(!looks_like_cc_install_dir(
            "D:\\ControlCenter",
            "C:\\Program Files",
            "C:\\Program Files (x86)"
        ));
    }
}
