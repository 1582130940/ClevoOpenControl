// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure GitHub release version/tag rules: numeric version comparison, version normalization
//! and release tag extraction from links and Atom ids. Network I/O and HTML decoding stay managed.

/// Compares two dotted numeric versions (up to four components). Missing components are 0 and
/// suffixes after '-' or '+' are ignored. Returns -1, 0 or 1.
pub fn compare_versions(a: &str, b: &str) -> i32 {
    let pa = parse_version(a);
    let pb = parse_version(b);
    for i in 0..4 {
        if pa[i] < pb[i] {
            return -1;
        }
        if pa[i] > pb[i] {
            return 1;
        }
    }
    0
}

fn parse_version(text: &str) -> [i32; 4] {
    let mut result = [0i32; 4];
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return result;
    }
    let core = trimmed
        .split(|c| c == '-' || c == '+')
        .next()
        .unwrap_or("");
    for (i, part) in core.split('.').take(4).enumerate() {
        result[i] = parse_i32(part).unwrap_or(0);
    }
    result
}

/// Matches .NET Int32.TryParse for invariant decimal integers (whitespace and leading sign).
fn parse_i32(text: &str) -> Option<i32> {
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
    let mut value: i64 = 0;
    let mut digits = 0;
    for c in chars {
        let digit = c.to_digit(10)? as i64;
        digits += 1;
        value = value.checked_mul(10)?.checked_add(digit)?;
        if value > i32::MAX as i64 + 1 {
            return None;
        }
    }
    if digits == 0 {
        return None;
    }
    let signed = if negative { -value } else { value };
    if signed < i32::MIN as i64 || signed > i32::MAX as i64 {
        return None;
    }
    Some(signed as i32)
}

fn is_ascii_digit(b: u8) -> bool {
    b.is_ascii_digit()
}

/// Matches the managed rule: first `\d+(?:\.\d+){1,3}` run; otherwise the trimmed text with
/// leading v/V removed. Returns None for empty input.
pub fn normalize_version(text: &str) -> Option<String> {
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return None;
    }
    let bytes = text.as_bytes();
    let mut i = 0usize;
    while i < bytes.len() {
        if !is_ascii_digit(bytes[i]) || (i > 0 && is_ascii_digit(bytes[i - 1])) {
            i += 1;
            continue;
        }
        let start = i;
        let mut end = i;
        while end < bytes.len() && is_ascii_digit(bytes[end]) {
            end += 1;
        }
        let mut j = end;
        let mut groups = 0;
        while groups < 3 && j < bytes.len() && bytes[j] == b'.' {
            let mut k = j + 1;
            let digits_start = k;
            while k < bytes.len() && is_ascii_digit(bytes[k]) {
                k += 1;
            }
            if k == digits_start {
                break;
            }
            groups += 1;
            j = k;
        }
        if groups >= 1 {
            if let Ok(value) = std::str::from_utf8(&bytes[start..j]) {
                return Some(value.to_string());
            }
        }
        i += 1;
    }
    let fallback = trimmed.trim_start_matches(['v', 'V']);
    Some(fallback.to_string())
}

fn ascii_starts_with_ignore_case(bytes: &[u8], prefix: &[u8]) -> bool {
    bytes.len() >= prefix.len()
        && bytes[..prefix.len()]
            .iter()
            .zip(prefix.iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
}

fn find_ignore_case(haystack: &[u8], needle: &[u8]) -> Option<usize> {
    if needle.is_empty() {
        return Some(0);
    }
    if haystack.len() < needle.len() {
        return None;
    }
    for i in 0..=haystack.len() - needle.len() {
        if haystack[i..i + needle.len()]
            .iter()
            .zip(needle.iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
        {
            return Some(i);
        }
    }
    None
}

/// Extracts the raw (not percent-decoded) release tag from a GitHub release link or Atom id.
/// Returns `Some(tag)` when a tag is present (possibly empty), `None` when the input is not a
/// recognized release link/id.
pub fn extract_tag(url: &str) -> Option<String> {
    if url.trim().is_empty() {
        return None;
    }
    let bytes = url.as_bytes();
    const MARKER: &[u8] = b"/releases/tag/";
    if let Some(index) = find_ignore_case(bytes, MARKER) {
        let tail = &bytes[index + MARKER.len()..];
        let cut = tail.iter().position(|&b| b == b'?' || b == b'#' || b == b'/');
        let end = cut.unwrap_or(tail.len());
        return Some(String::from_utf8_lossy(&tail[..end]).into_owned());
    }
    let slash = url.rfind('/');
    if ascii_starts_with_ignore_case(bytes, b"tag:") {
        if let Some(slash_pos) = slash {
            if slash_pos + 1 < bytes.len() {
                return Some(url[slash_pos + 1..].to_string());
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn compares_numeric_versions() {
        assert_eq!(compare_versions("0.0.3.24", "0.0.3.25"), -1);
        assert_eq!(compare_versions("0.0.3.25", "0.0.3.24"), 1);
        assert_eq!(compare_versions("0.0.3.24", "0.0.3.24"), 0);
        assert_eq!(compare_versions("1.2", "1.2.0.0"), 0);
        assert_eq!(compare_versions("1.2.3.4.5", "1.2.3.4"), 0);
        assert_eq!(compare_versions("1.2.3-beta", "1.2.3"), 0);
        assert_eq!(compare_versions("1.2.3+meta", "1.2.4"), -1);
        assert_eq!(compare_versions(null_ish(), "0"), 0);
        assert_eq!(compare_versions("", "0.0.0.1"), -1);
        assert_eq!(compare_versions("v1.0", "1.0"), -1);
        assert_eq!(compare_versions("1.0.0.999999999999", "1.0.0"), 0);
        assert_eq!(compare_versions(" 1.2 ", "1.1"), 1);
        assert_eq!(compare_versions("+1.2", "1.2"), -1);
    }

    fn null_ish() -> &'static str {
        "   "
    }

    #[test]
    fn normalizes_versions() {
        assert_eq!(normalize_version("v1.2.3").as_deref(), Some("1.2.3"));
        assert_eq!(normalize_version("Release v0.0.3.24").as_deref(), Some("0.0.3.24"));
        assert_eq!(normalize_version("1.2.3.4.5").as_deref(), Some("1.2.3.4"));
        assert_eq!(normalize_version("abc 7.8 def").as_deref(), Some("7.8"));
        assert_eq!(normalize_version("  V2 ").as_deref(), Some("2"));
        assert_eq!(normalize_version("   "), None);
        assert_eq!(normalize_version(""), None);
        assert_eq!(normalize_version("1").as_deref(), Some("1"));
        assert_eq!(normalize_version("v").as_deref(), Some(""));
    }

    #[test]
    fn extracts_tags_from_links_and_atom_ids() {
        assert_eq!(
            extract_tag("https://github.com/o/r/releases/tag/v1.2.3").as_deref(),
            Some("v1.2.3")
        );
        assert_eq!(
            extract_tag("https://github.com/o/r/releases/tag/v1.2.3?x=1#top").as_deref(),
            Some("v1.2.3")
        );
        assert_eq!(
            extract_tag("https://github.com/o/r/releases/tag/a/b").as_deref(),
            Some("a")
        );
        assert_eq!(
            extract_tag("tag:github.com,2008:Repository/123456/v1.2.3").as_deref(),
            Some("v1.2.3")
        );
        assert_eq!(extract_tag("https://github.com/o/r/releases"), None);
        assert_eq!(extract_tag(""), None);
        assert_eq!(
            extract_tag("https://github.com/o/r/releases/tag/").as_deref(),
            Some("")
        );
    }
}
