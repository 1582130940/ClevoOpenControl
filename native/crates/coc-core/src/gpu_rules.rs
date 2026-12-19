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
}
