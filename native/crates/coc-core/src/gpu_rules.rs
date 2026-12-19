// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure GPU adapter name normalization and vendor/model classification. Device enumeration and
//! WMI/NVML/PDH access stay managed.

pub const GPU_VENDOR_VIRTUAL_KEYWORDS: [&str; 6] = [
    "Oray",
    "Virtual",
    "GameViewer",
    "Basic Display",
    "Remote Display",
    "Parsec",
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

/// Removes (TM)/(R) suffixes and registered/trademark signs, then collapses whitespace.
pub fn normalize_gpu_name(name: &str) -> String {
    if name.trim().is_empty() {
        return String::new();
    }
    let chars: Vec<char> = name.chars().collect();
    let mut cleaned = String::with_capacity(name.len());
    let mut i = 0usize;
    while i < chars.len() {
        let c = chars[i];
        if c == '®' || c == '™' {
            i += 1;
            continue;
        }
        if c == '(' {
            if i + 3 < chars.len()
                && chars[i + 3] == ')'
                && chars[i + 1].eq_ignore_ascii_case(&'t')
                && chars[i + 2].eq_ignore_ascii_case(&'m')
            {
                i += 4;
                continue;
            }
            if i + 2 < chars.len()
                && chars[i + 2] == ')'
                && chars[i + 1].eq_ignore_ascii_case(&'r')
            {
                i += 3;
                continue;
            }
        }
        cleaned.push(c);
        i += 1;
    }
    let mut out = String::with_capacity(cleaned.len());
    let mut pending_space = false;
    for c in cleaned.chars() {
        if c.is_whitespace() {
            if !out.is_empty() {
                pending_space = true;
            }
        } else {
            if pending_space {
                out.push(' ');
                pending_space = false;
            }
            out.push(c);
        }
    }
    out
}

pub fn is_virtual_gpu_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    GPU_VENDOR_VIRTUAL_KEYWORDS
        .iter()
        .any(|keyword| contains_ignore_ascii_case(name, keyword))
}

pub fn gpu_names_match(a: &str, b: &str) -> bool {
    let na = normalize_gpu_name(a);
    let nb = normalize_gpu_name(b);
    if na.is_empty() || nb.is_empty() {
        return false;
    }
    na.eq_ignore_ascii_case(&nb)
        || contains_ignore_ascii_case(&na, &nb)
        || contains_ignore_ascii_case(&nb, &na)
}

pub fn is_nvidia_gpu_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    let n = normalize_gpu_name(name);
    contains_ignore_ascii_case(&n, "NVIDIA")
        || contains_ignore_ascii_case(&n, "GeForce")
        || contains_ignore_ascii_case(&n, "Quadro")
        || starts_with_ignore_ascii_case(&n, "RTX ")
        || starts_with_ignore_ascii_case(&n, "GTX ")
}

pub fn is_amd_gpu_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    let n = normalize_gpu_name(name);
    contains_ignore_ascii_case(&n, "AMD")
        || contains_ignore_ascii_case(&n, "Radeon")
        || contains_ignore_ascii_case(&n, "FirePro")
}

pub fn is_intel_gpu_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    let n = normalize_gpu_name(name);
    contains_ignore_ascii_case(&n, "Intel")
        || contains_ignore_ascii_case(&n, "Iris")
        || contains_ignore_ascii_case(&n, "UHD Graphics")
}

fn is_word_char(c: char) -> bool {
    c.is_alphanumeric() || c == '_'
}

fn matches_at_ignore_case(chars: &[char], start: usize, word: &str) -> bool {
    let mut index = start;
    for expected in word.chars() {
        if index >= chars.len() {
            return false;
        }
        let actual = chars[index];
        if actual.to_ascii_lowercase() != expected.to_ascii_lowercase() {
            return false;
        }
        index += 1;
    }
    true
}

fn has_word_boundary_before(chars: &[char], start: usize) -> bool {
    start == 0 || !is_word_char(chars[start - 1])
}

/// Matches `\bRadeon\s+(?:RX|Pro)\b` (case-insensitive).
fn has_radeon_rx_or_pro(chars: &[char]) -> bool {
    for i in 0..chars.len() {
        if !has_word_boundary_before(chars, i) || !matches_at_ignore_case(chars, i, "radeon") {
            continue;
        }
        let mut j = i + 6;
        let ws_start = j;
        while j < chars.len() && chars[j].is_whitespace() {
            j += 1;
        }
        if j == ws_start {
            continue;
        }
        for keyword in ["rx", "pro"] {
            if matches_at_ignore_case(chars, j, keyword) {
                let end = j + keyword.len();
                if end >= chars.len() || !is_word_char(chars[end]) {
                    return true;
                }
            }
        }
    }
    false
}

/// Matches `\bArc(?:\s+Pro)?\s+[AB]\d` (case-insensitive).
fn has_arc_discrete(chars: &[char]) -> bool {
    for i in 0..chars.len() {
        if !has_word_boundary_before(chars, i) || !matches_at_ignore_case(chars, i, "arc") {
            continue;
        }
        let mut j = i + 3;
        let ws_start = j;
        while j < chars.len() && chars[j].is_whitespace() {
            j += 1;
        }
        if j == ws_start {
            continue;
        }
        // Optional "Pro" followed by whitespace.
        if matches_at_ignore_case(chars, j, "pro") {
            let after_pro = j + 3;
            if after_pro < chars.len() && chars[after_pro].is_whitespace() {
                let mut k = after_pro;
                while k < chars.len() && chars[k].is_whitespace() {
                    k += 1;
                }
                if k + 1 < chars.len()
                    && (chars[k].eq_ignore_ascii_case(&'a') || chars[k].eq_ignore_ascii_case(&'b'))
                    && chars[k + 1].is_numeric()
                {
                    return true;
                }
                continue;
            }
        }
        if j + 1 < chars.len()
            && (chars[j].eq_ignore_ascii_case(&'a') || chars[j].eq_ignore_ascii_case(&'b'))
            && chars[j + 1].is_numeric()
        {
            return true;
        }
    }
    false
}

pub fn is_discrete_gpu_name(name: &str) -> bool {
    if name.trim().is_empty() {
        return false;
    }
    if is_nvidia_gpu_name(name) {
        return true;
    }
    let n = normalize_gpu_name(name);
    if contains_ignore_ascii_case(&n, "FirePro") {
        return true;
    }
    let chars: Vec<char> = n.chars().collect();
    has_radeon_rx_or_pro(&chars) || has_arc_discrete(&chars)
}

fn find_ignore_ascii_case(haystack: &str, needle: &str) -> Option<usize> {
    let haystack = haystack.as_bytes();
    let needle = needle.as_bytes();
    if needle.is_empty() {
        return Some(0);
    }
    if needle.len() > haystack.len() {
        return None;
    }
    for start in 0..=haystack.len() - needle.len() {
        if haystack[start..start + needle.len()]
            .iter()
            .zip(needle.iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
        {
            return Some(start);
        }
    }
    None
}

fn parse_dotnet_int(text: &str) -> Option<i32> {
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return None;
    }
    let mut chars = trimmed.chars().peekable();
    let mut negative = false;
    match chars.peek() {
        Some('+') => {
            chars.next();
        }
        Some('-') => {
            negative = true;
            chars.next();
        }
        _ => {}
    }
    let mut saw_digit = false;
    let mut value: i64 = 0;
    for c in chars {
        if !c.is_ascii_digit() {
            return None;
        }
        saw_digit = true;
        value = value * 10 + (c as u8 - b'0') as i64;
        if value > 0x8000_0000 {
            return None;
        }
    }
    if !saw_digit {
        return None;
    }
    if negative {
        if value > 0x8000_0000 {
            return None;
        }
        Some((-value) as i32)
    } else if value > 0x7FFF_FFFF {
        None
    } else {
        Some(value as i32)
    }
}

/// Extracts the process ID from a "GPU Engine" instance name (`pid_<n>_...`).
/// Returns 0 when the name does not start with `pid_` or the number is invalid.
pub fn parse_perf_counter_pid(instance: &str) -> i32 {
    let bytes = instance.as_bytes();
    if bytes.len() < 5 || !starts_with_ignore_ascii_case(instance, "pid_") {
        return 0;
    }
    let Some(relative_end) = bytes[4..].iter().position(|&b| b == b'_') else {
        return 0;
    };
    let end = 4 + relative_end;
    if end <= 4 {
        return 0;
    }
    parse_dotnet_int(&instance[4..end]).unwrap_or(0)
}

/// Clamps a utilization percentage to 0..100 (NaN is preserved, matching Math.Clamp).
pub fn clamp_percent(value: f64) -> f64 {
    value.clamp(0.0, 100.0)
}

/// Formats the LUID token used by Windows GPU performance counter instances.
pub fn luid_token(luid: u64) -> String {
    format!(
        "luid_0x{:08X}_0x{:08X}",
        (luid >> 32) as u32,
        luid as u32
    )
}

pub fn matches_luid(luid: u64, low_part: u32, high_part: i32) -> bool {
    (luid >> 32) as u32 as i32 == high_part && luid as u32 == low_part
}

/// Checks whether a GPU Engine counter instance belongs to an adapter with the given
/// LUID and (optionally) physical address.
pub fn matches_perf_counter_instance(
    luid: Option<u64>,
    phys_addr: Option<u32>,
    instance: &str,
) -> bool {
    if instance.is_empty() {
        return false;
    }
    let Some(luid) = luid else {
        return false;
    };
    let token = luid_token(luid);
    if find_ignore_ascii_case(instance, &token).is_none() {
        return false;
    }
    if let Some(phys) = phys_addr {
        let phys_token = format!("phys_{}", phys);
        let Some(at) = find_ignore_ascii_case(instance, &phys_token) else {
            return false;
        };
        let end = at + phys_token.len();
        if end < instance.len() {
            if let Some(next) = instance.get(end..).and_then(|rest| rest.chars().next()) {
                if next.is_numeric() {
                    return false;
                }
            }
        }
    }
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalizes_vendor_suffixes_and_whitespace() {
        assert_eq!(
            normalize_gpu_name("  NVIDIA   GeForce   RTX(TM)  4090 (R) "),
            "NVIDIA GeForce RTX 4090"
        );
        assert_eq!(
            normalize_gpu_name("Intel(R) Arc(TM) Graphics®™"),
            "Intel Arc Graphics"
        );
        assert_eq!(normalize_gpu_name("   "), "");
        assert_eq!(normalize_gpu_name(""), "");
        assert_eq!(normalize_gpu_name("Radeon™ RX 7900"), "Radeon RX 7900");
    }

    #[test]
    fn vendor_and_match_rules() {
        assert!(is_nvidia_gpu_name("NVIDIA GeForce RTX 4090"));
        assert!(is_nvidia_gpu_name("RTX 5070 Ti"));
        assert!(is_nvidia_gpu_name("GTX 1660"));
        assert!(!is_nvidia_gpu_name("RTX5070"));
        assert!(is_amd_gpu_name("AMD Radeon(TM) Graphics"));
        assert!(is_amd_gpu_name("FirePro W5130"));
        assert!(is_intel_gpu_name("Intel(R) UHD Graphics 770"));
        assert!(is_intel_gpu_name("Iris Xe Graphics"));
        assert!(is_virtual_gpu_name("Parsec Virtual Display Adapter"));
        assert!(!is_virtual_gpu_name("Intel UHD Graphics"));
        assert!(gpu_names_match("NVIDIA GeForce RTX(TM) 4090", "NVIDIA GeForce RTX 4090"));
        assert!(!gpu_names_match("", "NVIDIA GeForce RTX 4090"));
    }

    #[test]
    fn discrete_classification() {
        assert!(is_discrete_gpu_name("NVIDIA GeForce RTX 4090"));
        assert!(is_discrete_gpu_name("AMD Radeon RX 7900 XTX"));
        assert!(is_discrete_gpu_name("Radeon Pro W6800"));
        assert!(is_discrete_gpu_name("Intel Arc A770 Graphics"));
        assert!(is_discrete_gpu_name("Intel Arc Pro B60"));
        assert!(is_discrete_gpu_name("FirePro W5130"));
        assert!(!is_discrete_gpu_name("AMD Radeon(TM) Graphics"));
        assert!(!is_discrete_gpu_name("Intel UHD Graphics 770"));
        assert!(!is_discrete_gpu_name("Intel Arc Graphics"));
        assert!(is_discrete_gpu_name("Radeon RX"));
        assert!(!is_discrete_gpu_name("Radeon RXSeries"));
        assert!(!is_discrete_gpu_name("Arc ProB60"));
    }

    #[test]
    fn perf_counter_pid_parsing() {
        assert_eq!(parse_perf_counter_pid("pid_1234_luid_0x00000000_0x0000ABCD_phys_0_eng_0_engtype_3D"), 1234);
        assert_eq!(parse_perf_counter_pid("PID_42_foo"), 42);
        assert_eq!(parse_perf_counter_pid("pid_ 77 _foo"), 77);
        assert_eq!(parse_perf_counter_pid("pid_+9_foo"), 9);
        assert_eq!(parse_perf_counter_pid("pid_-9_foo"), -9);
        assert_eq!(parse_perf_counter_pid("pid_2147483647_foo"), 2147483647);
        assert_eq!(parse_perf_counter_pid("pid_2147483648_foo"), 0);
        assert_eq!(parse_perf_counter_pid("pid_-2147483648_foo"), i32::MIN);
        assert_eq!(parse_perf_counter_pid("pid_12x_foo"), 0);
        assert_eq!(parse_perf_counter_pid("pid__foo"), 0);
        assert_eq!(parse_perf_counter_pid("pid_12"), 0);
        assert_eq!(parse_perf_counter_pid("pid_foo"), 0);
        assert_eq!(parse_perf_counter_pid("xxx_12_foo"), 0);
        assert_eq!(parse_perf_counter_pid(""), 0);
    }

    #[test]
    fn luid_tokens_and_instance_matching() {
        let luid = 0x00000001_0000ABCDu64;
        assert_eq!(luid_token(luid), "luid_0x00000001_0x0000ABCD");
        assert_eq!(luid_token(0x00000000_00000000), "luid_0x00000000_0x00000000");
        assert!(matches_luid(luid, 0x0000ABCD, 1));
        assert!(!matches_luid(luid, 0x0000ABCD, 2));
        assert!(!matches_luid(luid, 0x0000ABCE, 1));
        let instance = "pid_1234_luid_0x00000001_0x0000ABCD_phys_134217728_eng_0";
        assert!(matches_perf_counter_instance(Some(luid), Some(134217728), instance));
        assert!(matches_perf_counter_instance(Some(luid), None, instance));
        assert!(!matches_perf_counter_instance(Some(luid), Some(134217729), instance));
        assert!(matches_perf_counter_instance(
            Some(luid),
            Some(134217728),
            "pid_1_LUID_0x00000001_0x0000abcd_PHYS_134217728"
        ));
        let digit_following = "pid_1_luid_0x00000001_0x0000ABCD_phys_1342177289";
        assert!(!matches_perf_counter_instance(Some(luid), Some(134217728), digit_following));
        assert!(!matches_perf_counter_instance(None, None, instance));
        assert!(!matches_perf_counter_instance(Some(luid), None, ""));
        assert!(matches_perf_counter_instance(
            Some(luid),
            Some(134217728),
            "pid_1_luid_0x00000001_0x0000ABCD_phys_134217728_eng"
        ));
    }

    #[test]
    fn clamp_percent_bounds() {
        assert_eq!(clamp_percent(-5.0), 0.0);
        assert_eq!(clamp_percent(42.5), 42.5);
        assert_eq!(clamp_percent(250.0), 100.0);
        assert!(clamp_percent(f64::NAN).is_nan());
    }
}
