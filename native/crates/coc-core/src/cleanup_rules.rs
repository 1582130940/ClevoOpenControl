// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure matching rules. A process name is a cheap candidate filter, not permission to kill.
//! The caller must verify product ownership, actual install roots, and reject reparse points.

pub const CC_PROCESS_NAMES: [&str; 38] = [
    "CC40", "CC30", "ControlCenter30", "ControlCenter", "FanSpeedSetting", "LedKeyboardSetting",
    "KB_Perkey", "BatteryPackUtility", "BatteryUtility", "EnergySave", "FnKey", "LaunchFnkey",
    "COUWP", "Flexikey", "CPUOC_BG", "CPU_OC", "GPUOverclocking", "GPUOC", "perkeyhook", "CClnk",
    "WakePanelUp_Hook", "HkeyTray",
    "CC30_BG", "cc30wk", "PreCC30", "WKGPU", "OSFD", "TPStatus",
    "PowerBiosServer", "HotkeyService", "ControlCenterTray", "Hotkey", "LedKB",
    "DeviceControl", "FlexiAccessSrv", "QueKb", "KbColorPicker", "hotkeyrtk",
];

pub const KEEP_PROCESS_NAMES: [&str; 9] = [
    "ClevoOpenControl", "ClevoOpenControl.SetupHelper", "DCHUService", "CCDCHUService", "HKClipSvc",
    "explorer", "dwm", "csrss", "winlogon",
];

fn one_of(text: &str, names: &[&str]) -> bool {
    names.iter().any(|name| text.eq_ignore_ascii_case(name))
}

pub fn is_cc_process_name(name: &str) -> bool {
    one_of(name, &CC_PROCESS_NAMES)
}

pub fn is_keep_process_name(name: &str) -> bool {
    one_of(name, &KEEP_PROCESS_NAMES) || name.to_ascii_lowercase().starts_with("clevoopencontrol.")
}

// Keep in sync with CcCleanupService's AppX allowlist. An unrelated CLEVOCO package
// (in particular a driver component) is not a Control Center package.
fn is_cc_package_dir(dir: &str) -> bool {
    let fields: Vec<_> = dir.split('_').collect();
    fields.len() == 5
        && one_of(fields[0], &[
            "CLEVOCO.FnhotkeysandOSD", "CLEVOCO.ControlCenter", "CLEVOCO.ControlCenter3.0",
            "CLEVOCO.ControlCenter4.0", "CLEVOCO.CC30", "CLEVOCO.CC40", "CLEVOCO.FanSpeedSetting",
            "CLEVOCO.504814C03D814", "CLEVOCO.LEDKeyboardSetting", "CLEVOCO.BatteryPackUtility",
            "CLEVOCO.BatteryUtility", "CLEVOCO.Flexikey", "CLEVOCO.EnergySave",
            "CLEVOCO.EnergySaveUtility", "CLEVOCO.GPUOverclocking",
            "CLEVOCO.CPUOverclocking", "Clevo.ControlCenter", "ControlCenter",
        ])
        && fields[1].split('.').count() == 4
        && fields[1].split('.').all(|n| !n.is_empty() && n.bytes().all(|b| b.is_ascii_digit()))
        && one_of(fields[2], &["x64", "x86", "arm64", "neutral"])
        && fields[3].is_empty()
        && fields[4].eq_ignore_ascii_case("6h6z29zh29qx0")
}

fn is_local_path(path: &str) -> bool {
    let bytes = path.as_bytes();
    bytes.len() > 3 && bytes[0].is_ascii_alphabetic() && &bytes[1..3] == b":\\"
        && path[3..].split('\\').all(|part| {
            !part.is_empty() && !part.ends_with(['.', ' '])
                && !part.contains([':', '/', '"', '*', '?', '<', '>', '|', '\0'])
        })
}

/// Only direct Program Files install roots and known, publisher-qualified WindowsApps packages.
/// Neither a keyword in an argument nor an unrelated executable inside a CC tree is sufficient.
pub fn is_cc_tree_path(path: &str) -> bool {
    if !is_local_path(path) {
        return false;
    }
    let mut parts = path[3..].split('\\');
    let root = parts.next().unwrap_or_default();
    let folder = parts.next().unwrap_or_default();
    if !one_of(root, &["Program Files", "Program Files (x86)"]) {
        return false;
    }
    if folder.eq_ignore_ascii_case("WindowsApps") {
        if !is_cc_package_dir(parts.next().unwrap_or_default()) {
            return false;
        }
    } else if !folder.eq_ignore_ascii_case("ControlCenter") {
        return false;
    }
    let file = parts.next_back().unwrap_or_default();
    if parts.any(|part| {
        let part = part.to_ascii_lowercase();
        part.contains("dchuservice") || part.starts_with("clevoopencontrol") || part.starts_with("clevo open control")
    }) {
        return false;
    }
    match file.rsplit_once('.') {
        Some((name, ext)) => ext.eq_ignore_ascii_case("exe") && is_cc_process_name(name),
        None => false,
    }
}

fn known_display(display: &str) -> bool {
    let display = display.trim().to_ascii_lowercase();
    let name = display.strip_prefix("clevo ").unwrap_or(&display);
    if matches!(name, "fn hotkeys and osd" | "fn hot keys and osd" | "fnkeypack") {
        return true;
    }
    let Some(suffix) = name.strip_prefix("control center").or_else(|| name.strip_prefix("controlcenter")) else {
        return false;
    };
    let suffix = suffix.strip_prefix(' ').unwrap_or(suffix);
    if matches!(suffix, "" | "package") {
        return true;
    }
    let (version, package) = suffix.split_once(' ').unwrap_or((suffix, ""));
    matches!(version, "2.0" | "3.0" | "4.0")
        && (matches!(package, "" | "package") || package.strip_prefix("package v").is_some_and(|v| {
            v.split('.').all(|n| !n.is_empty() && n.bytes().all(|b| b.is_ascii_digit()))
        }))
}

/// Display names alone never authorize an uninstall, including FnKeyPack and ControlCenter.
pub fn is_control_center_entry(display: &str, publisher: &str) -> bool {
    one_of(publisher.trim(), &[
        // Explicit legal-name variants only. Do not strip arbitrary punctuation or
        // accept a vendor prefix (e.g. "Clevo CO.,LTD. Software").
        "Clevo", "CLEVO CO.", "CLEVO CORP.", "CLEVO CORPORATION",
        "CLEVO CO., LTD.", "CLEVO CO.,LTD.", "CLEVO CO., LTD", "CLEVO CO.,LTD",
        "CLEVO CO. LTD.", "CLEVO CO. LTD", "CLEVO CO LTD.", "CLEVO CO LTD",
    ]) && known_display(display)
}

/// A name-only hint must carry the vendor. Never use this for Installer registry deletion.
pub fn is_control_center_product_name(name: &str) -> bool {
    name.trim().to_ascii_lowercase().starts_with("clevo ") && known_display(name)
}

pub fn looks_like_cc_install_dir(full_path: &str, program_files: &str, program_files_x86: &str) -> bool {
    is_local_path(full_path) && full_path.rsplit_once('\\').is_some_and(|(parent, leaf)| {
        leaf.eq_ignore_ascii_case("ControlCenter") && one_of(parent, &[program_files, program_files_x86])
    })
}

pub fn split_command_line(command_line: &str) -> (String, String) {
    let line = command_line.trim();
    if let Some(quoted) = line.strip_prefix('"') {
        if let Some((exe, args)) = quoted.split_once('"') {
            if args.is_empty() || args.starts_with(char::is_whitespace) {
                return (exe.to_string(), args.trim().to_string());
            }
        }
        return (String::new(), String::new());
    }
    let (exe, args) = line.split_once(char::is_whitespace).unwrap_or((line, ""));
    (exe.to_string(), args.trim().to_string())
}

fn valid_product_code(code: &str) -> bool {
    code.len() == 38 && code != "{00000000-0000-0000-0000-000000000000}"
        && code.bytes().enumerate().all(|(i, b)| match i {
            0 => b == b'{',
            37 => b == b'}',
            9 | 14 | 19 | 24 => b == b'-',
            _ => b.is_ascii_hexdigit(),
        })
}

/// MSI commands are constructed only from the caller-verified product code. In particular
/// never inherit a different product, transform, property, or executable from UninstallString.
pub fn build_uninstall_command(
    quiet_uninstall: &str,
    uninstall: &str,
    product_code: &str,
    is_msi: bool,
) -> (String, String) {
    if is_msi {
        return if valid_product_code(product_code) {
            ("msiexec.exe".to_string(), format!("/x {product_code} /qn /norestart"))
        } else {
            (String::new(), String::new())
        };
    }
    let quiet = !quiet_uninstall.trim().is_empty();
    let (exe, args) = split_command_line(if quiet { quiet_uninstall } else { uninstall });
    let file = exe.rsplit('\\').next().unwrap_or_default().to_ascii_lowercase();
    if !is_local_path(&exe) || !matches!(file.as_str(), "unins000.exe" | "unins.exe" | "uninstall.exe" | "uninst.exe")
        || !args.split_whitespace().all(|a| one_of(a, &["/S", "/SILENT", "/VERYSILENT", "/NORESTART", "/SUPPRESSMSGBOXES", "/LOG"]))
    {
        return (String::new(), String::new());
    }
    if quiet && !args.is_empty() {
        return (exe, args);
    }
    let flags = if matches!(file.as_str(), "unins000.exe" | "unins.exe") {
        "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES"
    } else {
        "/S"
    };
    (exe, format!("{args} {flags}").trim().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_candidates_and_trusted_trees() {
        assert!(is_cc_process_name("controlcenter"));
        assert!(!is_cc_process_name("CC400"));
        assert!(is_keep_process_name("ClevoOpenControl.SetupHelper"));
        assert!(is_keep_process_name("ccdchuservice"));
        assert!(is_cc_tree_path(r"C:\Program Files (x86)\ControlCenter\CC40.exe"));
        assert!(is_cc_tree_path(r"C:\Program Files (x86)\ControlCenter\PowerBiosServer.exe"));
        assert!(is_cc_tree_path(r"C:\Program Files\WindowsApps\CLEVOCO.FnhotkeysandOSD_7.1.0.0_x64__6h6z29zh29qx0\FnKey.exe"));
        assert!(is_cc_tree_path(r"C:\Program Files\WindowsApps\CLEVOCO.504814C03D814_1.0.44.0_x64__6h6z29zh29qx0\FanSpeedSetting.exe"));
        assert!(is_cc_tree_path(r"C:\Program Files\WindowsApps\CLEVOCO.EnergySaveUtility_1.0.44.0_x64__6h6z29zh29qx0\EnergySave.exe"));
        assert!(is_cc_tree_path(r"C:\Program Files\WindowsApps\CLEVOCO.ControlCenter3.0_6.0.105.0_x64__6h6z29zh29qx0\CC30_BG.exe"));
        for path in [
            r"C:\Users\Clevo\AppData\ControlCenter\CC40.exe",
            r"C:\Program Files\AnotherVendor\ControlCenter\ControlCenter.exe",
            r"C:\Program Files\AnotherVendor\DeviceControl.exe",
            r"C:\Program Files\Hotkey\Hotkey.exe",
            r"C:\Windows\System32\OSFD.exe",
            r"C:\Program Files\ControlCenter\..\Other\FnKey.exe",
            r"C:\Program Files\ControlCenter\Other.exe",
            r"C:\Program Files\ControlCenter\ClevoOpenControl.exe",
            r"C:\Program Files\ControlCenter\CCDCHUService.exe",
            r"C:\Program Files\ControlCenter\FnKey.exe /start",
            r"C:\Program Files\ControlCenter\FnKey.exe:stream.exe",
            r"D:\CLEVOCO.test\FnKey.exe",
            r"C:\Program Files\WindowsApps\CLEVOCO.Unrelated_1.0.0.0_x64__6h6z29zh29qx0\FnKey.exe",
            r"C:\Program Files\WindowsApps\CLEVOCO.FnhotkeysandOSD_1.0.0.0_x64__other\FnKey.exe",
            r"C:\Program Files\WindowsApps\CLEVOCO.504814C03D814_1.0.44.0_x64__other\FanSpeedSetting.exe",
        ] {
            assert!(!is_cc_tree_path(path), "{path}");
        }
    }

    #[test]
    fn require_product_and_publisher() {
        assert!(is_control_center_entry("Control Center 3.0", "Clevo"));
        assert!(is_control_center_entry("Control Center 3.0 Package v7.102", "CLEVO CO."));
        assert!(is_control_center_entry("Fn hotkeys and OSD", "clevo"));
        assert!(is_control_center_product_name("Clevo Control Center"));
        for (display, publisher) in [
            ("Example Control Center", "Example Inc"), ("Example Control Center", "Clevo"),
            ("ControlCenter", "Example Inc"), ("Control Center 3.0", "NotClevo"),
            ("Control Center", "Control Center"), ("Killer Control Center", "Rivet"),
            ("Clevo Open Control", "Clevo"), ("FnKeyPack", ""), ("Fn hotkeys and OSD", ""),
            ("ControlCenter3.0 Backup", "Clevo"), ("Control Center Driver", "Clevo"),
        ] {
            assert!(!is_control_center_entry(display, publisher), "{display}");
            assert!(!is_control_center_product_name(display), "{display}");
        }
    }

    #[test]
    fn publisher_variants_do_not_match_another_company() {
        for publisher in [" CLEVO CO.,LTD. ", "Clevo Co., Ltd.", "clevo co.,ltd", "CLEVO CO. LTD.", "Clevo Co Ltd"] {
            assert!(is_control_center_entry("ControlCenter3.0", publisher), "{publisher}");
            assert!(!is_control_center_entry("Control Center Driver", publisher));
        }
        for publisher in ["", "CLEVOCO", "CLEVO CO.,LTD. Software", "Not CLEVO CO., LTD.",
                          "Clevo Europe", "CLEVO CO.,LTD.\0", "CLEVO & Other Co., Ltd."] {
            assert!(!is_control_center_entry("Clevo Control Center", publisher), "{publisher}");
        }
    }

    #[test]
    fn protected_subtrees_and_lookalike_packages_are_not_candidates() {
        for path in [
            r"C:\Program Files\ControlCenter\CCDCHUService\FnKey.exe",
            r"C:\Program Files\ControlCenter\ClevoOpenControl.SetupHelper\CC40.exe",
            r"C:\Program Files\ControlCenter\Clevo Open Control\CC30.exe",
            r"C:\Program Files\ControlCenter.\CC40.exe",
            r"C:\Program Files\ControlCenter2\ControlCenter.exe",
            r"C:\Program Files\WindowsApps\CLEVOCO.ControlCenter_1.2.3_x64__6h6z29zh29qx0\CC40.exe",
            r"C:\Program Files\WindowsApps\CLEVOCO.ControlCenter_1.2.3.4_x64__6h6z29zh29qx0.fake\CC40.exe",
        ] {
            assert!(!is_cc_tree_path(path), "{path}");
        }
    }

    #[test]
    fn install_dir_must_be_a_specific_direct_child() {
        let allowed = |path| looks_like_cc_install_dir(path, r"C:\Program Files", r"C:\Program Files (x86)");
        assert!(allowed(r"C:\Program Files (x86)\ControlCenter"));
        assert!(!allowed(r"C:\Program Files\MyControlCenterApp"));
        assert!(!allowed(r"C:\Program Files\Other\ControlCenter"));
        assert!(!allowed(r"C:\Program Files\..\ControlCenter"));
        assert!(!allowed(r"D:\ControlCenter"));
        assert!(!looks_like_cc_install_dir(r"\ControlCenter", "", ""));
    }

    #[test]
    fn uninstall_never_inherits_a_different_msi_or_arbitrary_program() {
        let code = "{01234567-89AB-CDEF-0123-456789ABCDEF}";
        assert_eq!(
            build_uninstall_command("other.exe /S", "msiexec /i {OTHER} TRANSFORMS=x", code, true),
            ("msiexec.exe".into(), format!("/x {code} /qn /norestart"))
        );
        for invalid in ["", "{OTHER}", "{00000000-0000-0000-0000-000000000000}", "{01234567-89AB-CDEF-0123-456789ABCDEF} /i"] {
            assert_eq!(build_uninstall_command("", "msiexec /x {OTHER}", invalid, true), Default::default());
        }
        for line in ["msiexec.exe /i {OTHER}", "cmd.exe /C anything", r"C:\CC\remove.exe /S", r"C:\CC\unins000.exe /LOG=other"] {
            assert_eq!(build_uninstall_command(line, "", code, false), Default::default());
        }
        assert_eq!(split_command_line("\"C:\\Unclosed"), Default::default());
        assert_eq!(build_uninstall_command("", r"C:\CC\unins000.exe /LOG", "", false),
                   (r"C:\CC\unins000.exe".into(), "/LOG /VERYSILENT /NORESTART /SUPPRESSMSGBOXES".into()));
    }
}
