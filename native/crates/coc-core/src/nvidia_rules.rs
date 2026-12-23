// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Pure parsers for read-only nvidia-smi output: telemetry CSV rows, power-limit CSV rows
//! and `-q -d POWER` detail text. Process spawning, NVML and hardware I/O stay managed.

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NvidiaTelemetry {
    pub valid: bool,
    pub usage: Option<f64>,
    pub clock_mhz: Option<f64>,
    pub mem_clock_mhz: Option<f64>,
    pub temp_c: Option<f64>,
    pub mem_temp_c: Option<f64>,
    pub power_w: Option<f64>,
    pub mem_used_mb: Option<f64>,
    pub mem_total_mb: Option<f64>,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct GpuPowerLimit {
    pub current_w: f64,
    pub min_w: f64,
    pub max_w: f64,
    pub default_w: f64,
    pub requested_w: Option<f64>,
    pub enforced_w: Option<f64>,
}

/// Mirrors managed double.TryParse(NumberStyles.Float, InvariantCulture) after N/A filtering.
pub fn parse_double_or_null(text: &str) -> Option<f64> {
    let trimmed = text.trim();
    if trimmed.is_empty() {
        return None;
    }
    let mut value = trimmed;
    if value.starts_with('[') && value.ends_with(']') && value.len() >= 2 {
        value = value[1..value.len() - 1].trim();
    }
    if value.is_empty()
        || value.eq_ignore_ascii_case("N/A")
        || value.eq_ignore_ascii_case("Not Supported")
    {
        return None;
    }
    value.parse::<f64>().ok()
}

fn parse_nvidia_watts(text: &str) -> Option<f64> {
    let cleaned = text.trim();
    if cleaned.is_empty() {
        return None;
    }
    let bytes = cleaned.as_bytes();
    if bytes.len() >= 3 && bytes[..3].eq_ignore_ascii_case(b"N/A") {
        return None;
    }
    let cleaned = match cleaned.chars().last() {
        Some('W') | Some('w') => {
            let end = cleaned.len() - 1;
            cleaned[..end].trim()
        }
        _ => cleaned,
    };
    parse_double_or_null(cleaned)
}

fn first_nonempty_line(output: &str) -> Option<&str> {
    output
        .split(|c| c == '\r' || c == '\n')
        .find(|line| !line.is_empty())
}

fn split_csv_trim(line: &str) -> Vec<&str> {
    line.split(',').map(|part| part.trim()).collect()
}

fn line_starts_with_ignore_case(line: &str, prefix: &str) -> bool {
    line.len() >= prefix.len()
        && line.as_bytes()[..prefix.len()]
            .iter()
            .zip(prefix.as_bytes().iter())
            .all(|(a, b)| a.to_ascii_lowercase() == b.to_ascii_lowercase())
}

/// Parses a comma-separated nvidia-smi telemetry row. `fields` is 8 (modern) or 6 (legacy).
pub fn parse_telemetry_csv(output: &str, fields: i32) -> Option<NvidiaTelemetry> {
    if fields != 8 && fields != 6 {
        return None;
    }
    let line = first_nonempty_line(output)?;
    if line.trim().is_empty() {
        return None;
    }
    let parts = split_csv_trim(line);
    if parts.len() < fields as usize {
        return None;
    }
    let mut telemetry = NvidiaTelemetry {
        valid: true,
        ..Default::default()
    };
    if fields == 8 {
        telemetry.usage = parse_double_or_null(parts[0]);
        telemetry.clock_mhz = parse_double_or_null(parts[1]);
        telemetry.mem_clock_mhz = parse_double_or_null(parts[2]);
        telemetry.temp_c = parse_double_or_null(parts[3]);
        telemetry.mem_temp_c = parse_double_or_null(parts[4]);
        telemetry.power_w = parse_double_or_null(parts[5]);
        telemetry.mem_used_mb = parse_double_or_null(parts[6]);
        telemetry.mem_total_mb = parse_double_or_null(parts[7]);
    } else {
        telemetry.usage = parse_double_or_null(parts[0]);
        telemetry.clock_mhz = parse_double_or_null(parts[1]);
        telemetry.temp_c = parse_double_or_null(parts[2]);
        telemetry.power_w = parse_double_or_null(parts[3]);
        telemetry.mem_used_mb = parse_double_or_null(parts[4]);
        telemetry.mem_total_mb = parse_double_or_null(parts[5]);
    }
    Some(telemetry)
}

impl GpuPowerLimit {
    pub fn is_configurable(&self) -> bool {
        self.max_w - self.min_w >= 0.5
    }
}

pub fn build_gpu_power_limit(
    min: Option<f64>,
    max: Option<f64>,
    def: Option<f64>,
    requested: Option<f64>,
    enforced: Option<f64>,
) -> Option<GpuPowerLimit> {
    let min = min?;
    let max = max?;
    if !min.is_finite() || !max.is_finite() || max <= 0.0 || min < 0.0 || min > max {
        return None;
    }
    let valid = |v: Option<f64>| v.filter(|x| x.is_finite() && *x >= min - 0.5 && *x <= max + 0.5);
    let requested_w = valid(requested);
    let enforced_w = valid(enforced);
    let default_filtered = valid(def);
    let current_w = enforced_w.or(requested_w).or(default_filtered)?;
    Some(GpuPowerLimit {
        current_w,
        min_w: min,
        max_w: max,
        default_w: default_filtered.unwrap_or(current_w),
        requested_w,
        enforced_w,
    })
}

/// Parses modern (5 fields) or legacy (3-4 fields) power-limit CSV output.
pub fn parse_power_csv(output: &str, modern: bool) -> Option<GpuPowerLimit> {
    let line = first_nonempty_line(output)?;
    if line.trim().is_empty() {
        return None;
    }
    let parts = split_csv_trim(line);
    let (requested, enforced, def, min, max) = if modern {
        if parts.len() < 5 {
            return None;
        }
        (
            parse_double_or_null(parts[0]),
            parse_double_or_null(parts[1]),
            parse_double_or_null(parts[2]),
            parse_double_or_null(parts[3]),
            parse_double_or_null(parts[4]),
        )
    } else {
        if parts.len() < 3 {
            return None;
        }
        (
            parse_double_or_null(parts[0]),
            None,
            if parts.len() > 3 {
                parse_double_or_null(parts[3])
            } else {
                None
            },
            parse_double_or_null(parts[1]),
            parse_double_or_null(parts[2]),
        )
    };
    build_gpu_power_limit(min, max, def, requested, enforced)
}

/// Parses `nvidia-smi -q -d POWER` output, reading only the "GPU Power Readings" block.
pub fn parse_power_details(output: &str) -> Option<GpuPowerLimit> {
    let mut current: Option<f64> = None;
    let mut requested: Option<f64> = None;
    let mut def: Option<f64> = None;
    let mut min: Option<f64> = None;
    let mut max: Option<f64> = None;
    let mut in_gpu_block = false;
    for raw_line in output.split(|c| c == '\r' || c == '\n') {
        if raw_line.is_empty() {
            continue;
        }
        let line = raw_line.trim();
        if line_starts_with_ignore_case(line, "GPU Power Readings") {
            in_gpu_block = true;
            continue;
        }
        if !in_gpu_block {
            continue;
        }
        if line_starts_with_ignore_case(line, "Power Samples")
            || line_starts_with_ignore_case(line, "GPU Memory Power Readings")
            || line_starts_with_ignore_case(line, "Module Power Readings")
        {
            break;
        }
        let Some(colon) = line.find(':') else {
            continue;
        };
        if colon == 0 {
            continue;
        }
        let label = line[..colon].trim();
        let value = parse_nvidia_watts(&line[colon + 1..]);
        if label.eq_ignore_ascii_case("Current Power Limit") {
            current = value;
        } else if label.eq_ignore_ascii_case("Requested Power Limit") {
            requested = value;
        } else if label.eq_ignore_ascii_case("Default Power Limit") {
            def = value;
        } else if label.eq_ignore_ascii_case("Min Power Limit") {
            min = value;
        } else if label.eq_ignore_ascii_case("Max Power Limit") {
            max = value;
        }
    }
    build_gpu_power_limit(min, max, def, requested, current)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_double_values_and_nulls() {
        assert_eq!(parse_double_or_null(" 45.5 "), Some(45.5));
        assert_eq!(parse_double_or_null("[123.4]"), Some(123.4));
        assert_eq!(parse_double_or_null("N/A"), None);
        assert_eq!(parse_double_or_null("not supported"), None);
        assert_eq!(parse_double_or_null(""), None);
        assert_eq!(parse_double_or_null("1e2"), Some(100.0));
    }

    #[test]
    fn parses_telemetry_rows() {
        let modern = "10, 1200, 9001, 45, [N/A], 23.4, 5000, 24463\n";
        let parsed = parse_telemetry_csv(modern, 8).unwrap();
        assert!(parsed.valid);
        assert_eq!(parsed.usage, Some(10.0));
        assert_eq!(parsed.mem_clock_mhz, Some(9001.0));
        assert_eq!(parsed.mem_temp_c, None);
        assert_eq!(parsed.power_w, Some(23.4));
        assert_eq!(parsed.mem_total_mb, Some(24463.0));
        assert!(parse_telemetry_csv("10, 1200", 8).is_none());
        let legacy = "10, 1200, 45, 23.4, 5000, 24463";
        let parsed = parse_telemetry_csv(legacy, 6).unwrap();
        assert_eq!(parsed.temp_c, Some(45.0));
        assert!(parsed.mem_clock_mhz.is_none());
    }

    #[test]
    fn parses_power_csv_and_details() {
        let modern = "150.00, 175.00, 150.00, 5.00, 175.00";
        let limit = parse_power_csv(modern, true).unwrap();
        assert_eq!(limit.current_w, 175.0);
        assert_eq!(limit.requested_w, Some(150.0));
        assert_eq!(limit.enforced_w, Some(175.0));
        assert_eq!(limit.default_w, 150.0);
        assert!(limit.is_configurable());

        let external = "175.00, 175.00, 150.00, 5.00, 175.00";
        let limit = parse_power_csv(external, true).unwrap();
        assert_eq!(limit.current_w, 175.0);
        assert_eq!(limit.requested_w, Some(175.0));
        assert_eq!(limit.enforced_w, Some(175.0));

        let unset = "N/A, 150.00, 150.00, 5.00, 175.00";
        let limit = parse_power_csv(unset, true).unwrap();
        assert_eq!(limit.current_w, 150.0);
        assert_eq!(limit.requested_w, None);
        assert_eq!(limit.enforced_w, Some(150.0));

        let legacy = "N/A, 5.00, 175.00, 150.00";
        let limit = parse_power_csv(legacy, false).unwrap();
        assert_eq!(limit.current_w, 150.0);
        assert_eq!(limit.requested_w, None);

        let locked = "150.00, 150.00, 150.00, 150.00, 150.00";
        let limit = parse_power_csv(locked, true).unwrap();
        assert_eq!(limit.current_w, 150.0);
        assert!(!limit.is_configurable());

        let bad_enforced = "150.00, 0.00, 150.00, 5.00, 175.00";
        let limit = parse_power_csv(bad_enforced, true).unwrap();
        assert_eq!(limit.current_w, 150.0);
        assert_eq!(limit.requested_w, Some(150.0));
        assert_eq!(limit.enforced_w, None);

        let details = "\
GPU Power Readings
    Power Draw                  : 25.00 W
    Current Power Limit         : 175.00 W
    Requested Power Limit       : N/A
    Default Power Limit         : 150.00 W
    Min Power Limit             : 5.00 W
    Max Power Limit             : 175.00 W
Power Samples
    Current Power Limit         : 99.00 W
";
        let limit = parse_power_details(details).unwrap();
        assert_eq!(limit.current_w, 175.0);
        assert_eq!(limit.requested_w, None);
        assert_eq!(limit.default_w, 150.0);
        assert_eq!(limit.min_w, 5.0);
        assert_eq!(limit.max_w, 175.0);

        let details = "\
GPU Power Readings
    Current Power Limit         : 175.00 W
    Requested Power Limit       : 150.00 W
    Default Power Limit         : 150.00 W
    Min Power Limit             : 5.00 W
    Max Power Limit             : 175.00 W
";
        let limit = parse_power_details(details).unwrap();
        assert_eq!(limit.current_w, 175.0);
        assert_eq!(limit.requested_w, Some(150.0));
        assert_eq!(limit.enforced_w, Some(175.0));
    }

    #[test]
    fn rejects_non_ascii_values_without_panicking() {
        let details = "GPU Power Readings\n    Current Power Limit : \u{00E9}\u{00E9}\n    Min Power Limit : 5.00 W\n    Max Power Limit : 175.00 W\n";
        assert!(parse_power_details(details).is_none());
        let details = "GPU Power Readings\n    Current Power Limit : \u{4E2D}\u{6587} W\n    Min Power Limit : 5.00 W\n    Max Power Limit : 175.00 W\n";
        assert!(parse_power_details(details).is_none());
    }
}
