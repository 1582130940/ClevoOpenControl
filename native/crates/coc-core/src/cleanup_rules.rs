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

fn file_stem(path: &str) -> &str {
    let base = path.rsplit(|c| c == '\\' || c == '/').next().unwrap_or(path);
    match base.rfind('.') {
        Some(index) => &base[..index],
        None => base,
    }
}

/// Splits a registry uninstall command line into executable and arguments. Quoted
/// executables keep spaces; unquoted command lines split on the first space.
pub fn split_command_line(command_line: &str) -> (String, String) {
    let line = command_line.trim();
    if line.is_empty() {
        return (String::new(), String::new());
    }
    if line.starts_with('"') {
        let bytes = line.as_bytes();
        match bytes[1..].iter().position(|&b| b == b'"') {
            Some(relative) => {
                let end = 1 + relative;
                (line[1..end].to_string(), line[end + 1..].trim().to_string())
            }
            None => (line.trim_matches('"').to_string(), String::new()),
        }
    } else {
        match line.find(' ') {
            Some(space) => (line[..space].to_string(), line[space + 1..].trim().to_string()),
            None => (line.to_string(), String::new()),
        }
    }
}

fn replace_msi_install_flag(args: &str) -> String {
    let chars: Vec<char> = args.chars().collect();
    let mut out = String::with_capacity(args.len());
    let mut i = 0usize;
    while i < chars.len() {
        let c = chars[i];
        if c == '/'
            && i + 1 < chars.len()
            && chars[i + 1].eq_ignore_ascii_case(&'i')
            && (i == 0 || chars[i - 1].is_whitespace())
            && (i + 2 == chars.len() || chars[i + 2].is_whitespace() || chars[i + 2] == '{')
        {
            out.push('/');
            out.push('X');
            i += 2;
            continue;
        }
        out.push(c);
        i += 1;
    }
    out
}

fn is_word_char(c: char) -> bool {
    c.is_alphanumeric() || c == '_'
}

fn has_msi_quiet_flag(args: &str) -> bool {
    let chars: Vec<char> = args.chars().collect();
    let mut i = 0usize;
    while i + 1 < chars.len() {
        if chars[i] == '/' && chars[i + 1].eq_ignore_ascii_case(&'q') {
            let mut after = i + 2;
            if after < chars.len()
                && matches!(chars[after].to_ascii_lowercase(), 'n' | 'b' | 'r' | 'f')
            {
                after += 1;
            }
            if after == chars.len() || !is_word_char(chars[after]) {
                return true;
            }
        }
        i += 1;
    }
    false
}

/// Normalizes msiexec arguments: switches /I to /X, defaults to /qn and appends /norestart.
pub fn normalize_msi_args(exe: &str, args: &str, product_code: &str) -> String {
    if !file_stem(exe).eq_ignore_ascii_case("msiexec") {
        return args.to_string();
    }
    let mut a = args.to_string();
    if a.trim().is_empty() && !product_code.is_empty() {
        a = format!("/x {}", product_code);
    }
    a = replace_msi_install_flag(&a);
    if !has_msi_quiet_flag(&a) {
        a.push_str(" /qn");
    }
    if !contains_ignore_ascii_case(&a, "/norestart") {
        a.push_str(" /norestart");
    }
    a.trim().to_string()
}

/// Builds the quiet uninstall command for a Control Center registry entry.
pub fn build_uninstall_command(
    quiet_uninstall: &str,
    uninstall: &str,
    product_code: &str,
    is_msi: bool,
) -> (String, String) {
    if !quiet_uninstall.trim().is_empty() {
        let (exe, args) = split_command_line(quiet_uninstall.trim());
        if !exe.is_empty() {
            let normalized = normalize_msi_args(&exe, &args, product_code);
            return (exe, normalized);
        }
    }
    if !uninstall.trim().is_empty() {
        let (exe, args) = split_command_line(uninstall.trim());
        if !exe.is_empty() {
            let name = file_stem(&exe);
            if name.eq_ignore_ascii_case("msiexec") {
                let normalized = normalize_msi_args(&exe, &args, product_code);
                return (exe, normalized);
            }
            if starts_with_ignore_ascii_case(name, "unins") {
                return (
                    exe,
                    format!("{} /VERYSILENT /NORESTART /SUPPRESSMSGBOXES", args)
                        .trim()
                        .to_string(),
                );
            }
            if contains_ignore_ascii_case(name, "uninst") {
                return (exe, format!("{} /S", args).trim().to_string());
            }
            if !is_msi {
                return (exe, args);
            }
        }
    }
    if is_msi && !product_code.is_empty() {
        return (
            "msiexec.exe".to_string(),
            format!("/x {} /qn /norestart", product_code),
        );
    }
    (String::new(), String::new())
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

    #[test]
    fn command_line_splitting() {
        assert_eq!(
            split_command_line("  \"C:\\Program Files\\CC\\unins000.exe\" /S  "),
            ("C:\\Program Files\\CC\\unins000.exe".to_string(), "/S".to_string())
        );
        assert_eq!(
            split_command_line("msiexec.exe /x {ABC}"),
            ("msiexec.exe".to_string(), "/x {ABC}".to_string())
        );
        assert_eq!(
            split_command_line("C:\\Tools\\unins.exe"),
            ("C:\\Tools\\unins.exe".to_string(), String::new())
        );
        assert_eq!(
            split_command_line("\"C:\\Unclosed"),
            ("C:\\Unclosed".to_string(), String::new())
        );
        assert_eq!(split_command_line("   "), (String::new(), String::new()));
    }

    #[test]
    fn msi_argument_normalization() {
        assert_eq!(
            normalize_msi_args("C:\\Windows\\System32\\msiexec.exe", "/I {PRODUCT}", "{PRODUCT}"),
            "/X {PRODUCT} /qn /norestart"
        );
        assert_eq!(
            normalize_msi_args("msiexec.exe", "", "{PRODUCT}"),
            "/x {PRODUCT} /qn /norestart"
        );
        assert_eq!(
            normalize_msi_args("MsiExec", " /I{P} /qb /NORESTART ", "{P}"),
            "/X{P} /qb /NORESTART"
        );
        assert_eq!(
            normalize_msi_args("msiexec.exe", "/x {P} /qn", "{P}"),
            "/x {P} /qn /norestart"
        );
        assert_eq!(
            normalize_msi_args("msiexec.exe", "/x {P} /qbf", "{P}"),
            "/x {P} /qbf /qn /norestart"
        );
        assert_eq!(
            normalize_msi_args("C:\\CC\\unins000.exe", "/S", "{P}"),
            "/S"
        );
        assert_eq!(
            normalize_msi_args("msiexec.exe", "/quiet", "{P}"),
            "/quiet /qn /norestart"
        );
        assert_eq!(
            normalize_msi_args("msiexec.exe", "/q", "{P}"),
            "/q /norestart"
        );
    }

    #[test]
    fn uninstall_command_selection() {
        assert_eq!(
            build_uninstall_command("", "\"C:\\CC\\unins000.exe\" /LOG", "{P}", false),
            ("C:\\CC\\unins000.exe".to_string(), "/LOG /VERYSILENT /NORESTART /SUPPRESSMSGBOXES".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "C:\\CC\\myuninst.exe /x", "{P}", false),
            ("C:\\CC\\myuninst.exe".to_string(), "/x /S".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "\"C:\\Program Files\\CC\\uninst.exe\"", "{P}", false),
            ("C:\\Program Files\\CC\\uninst.exe".to_string(), "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "C:\\CC\\remove.exe /x", "{P}", false),
            ("C:\\CC\\remove.exe".to_string(), "/x".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "C:\\CC\\remove.exe /x", "{P}", true),
            ("msiexec.exe".to_string(), "/x {P} /qn /norestart".to_string())
        );
        assert_eq!(
            build_uninstall_command("\"C:\\Windows\\System32\\msiexec.exe\" /I {P}", "", "{P}", true),
            ("C:\\Windows\\System32\\msiexec.exe".to_string(), "/X {P} /qn /norestart".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "", "{P}", true),
            ("msiexec.exe".to_string(), "/x {P} /qn /norestart".to_string())
        );
        assert_eq!(
            build_uninstall_command("", "", "{P}", false),
            (String::new(), String::new())
        );
    }
}
