// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! 10-point Clevo fan curve normalization, smoothing and PCHIP evaluation.
//!
//! These rules match the firmware table constraints and the managed implementation
//! used before 0.0.3.0: temperatures are 0-100 degrees Celsius and strictly increasing,
//! duty is 20-100 percent and non-decreasing, the last stage and everything at or above
//! 90 degrees is pinned to 100 percent, and evaluation applies the thermal guard.

pub const POINT_COUNT: usize = 10;
pub const MIN_DUTY_PERCENT: i32 = 20;
pub const MAX_TEMPERATURE_C: i32 = 100;
pub const THERMAL_FULL_DUTY_C: f64 = 90.0;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct FanCurvePoint {
    pub temperature: i32,
    pub duty: i32,
}

const DEFAULT_TEMPS: [i32; POINT_COUNT] = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];
const DEFAULT_DUTIES: [i32; POINT_COUNT] = [20, 22, 26, 32, 40, 50, 62, 75, 92, 100];

const CC_DEFAULT_TEMPS: [i32; POINT_COUNT] = [35, 40, 45, 50, 60, 65, 70, 80, 90, 100];
const CC_DEFAULT_DUTIES: [i32; POINT_COUNT] = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];

/// Built-in smooth template: 20 percent floor, gradual ramp, 100 percent at 90 C.
pub fn default_points() -> [FanCurvePoint; POINT_COUNT] {
    let mut out = [FanCurvePoint { temperature: 0, duty: 0 }; POINT_COUNT];
    for i in 0..POINT_COUNT {
        out[i] = FanCurvePoint {
            temperature: DEFAULT_TEMPS[i],
            duty: DEFAULT_DUTIES[i],
        };
    }
    out
}

/// Legacy Control Center default table, used only as a firmware fallback/migration marker.
pub fn control_center_default_points() -> [FanCurvePoint; POINT_COUNT] {
    let mut out = [FanCurvePoint { temperature: 0, duty: 0 }; POINT_COUNT];
    for i in 0..POINT_COUNT {
        out[i] = FanCurvePoint {
            temperature: CC_DEFAULT_TEMPS[i],
            duty: CC_DEFAULT_DUTIES[i],
        };
    }
    out
}

pub fn is_built_in_template(points: &[FanCurvePoint]) -> bool {
    if points.len() != POINT_COUNT {
        return false;
    }
    let template = default_points();
    points.iter().zip(template.iter()).all(|(a, b)| a == b)
}

pub fn is_control_center_default(points: &[FanCurvePoint]) -> bool {
    if points.len() != POINT_COUNT {
        return false;
    }
    let template = control_center_default_points();
    points.iter().zip(template.iter()).all(|(a, b)| a == b)
}

/// Returns a sanitized copy following the firmware edit rules.
pub fn normalized(points: &[FanCurvePoint]) -> Vec<FanCurvePoint> {
    let mut copy = points.to_vec();
    let count = copy.len();
    let mut prev_temp: i32 = -1;
    let mut prev_duty: i32 = MIN_DUTY_PERCENT;
    for i in 0..count {
        let p = &mut copy[i];
        // Keep room for all remaining stages so ten strictly increasing values fit in 0-100 C.
        let max_allowed = MAX_TEMPERATURE_C - (count as i32 - 1 - i as i32);
        let min_allowed = if i == 0 { 0 } else { prev_temp + 1 };
        let upper = min_allowed.max(max_allowed).min(MAX_TEMPERATURE_C);
        let lower = min_allowed.min(upper);
        p.temperature = p.temperature.clamp(lower, upper);
        prev_temp = p.temperature;
        let mut duty = p.duty.clamp(MIN_DUTY_PERCENT, 100);
        if duty < prev_duty {
            duty = prev_duty;
        }
        if p.temperature as f64 >= THERMAL_FULL_DUTY_C || i == count - 1 {
            duty = 100;
        }
        p.duty = duty;
        prev_duty = duty;
    }
    copy
}

/// One-shot smoothing of interior duty values using a 1-2-1 kernel (endpoints kept).
pub fn smooth_duties(points: &mut [FanCurvePoint], passes: i32) {
    if points.len() < 3 {
        return;
    }
    let passes = passes.clamp(1, 8);
    for _ in 0..passes {
        let original: Vec<f64> = points.iter().map(|p| p.duty as f64).collect();
        for i in 1..points.len() - 1 {
            let smoothed =
                original[i - 1] * 0.25 + original[i] * 0.5 + original[i + 1] * 0.25;
            let rounded = smoothed.round_ties_even() as i32;
            points[i].duty = rounded.clamp(MIN_DUTY_PERCENT, 100);
        }
    }
}

const STACK_POINTS: usize = 16;

/// Evaluates the monotone cubic Hermite (PCHIP) curve at a temperature in C.
pub fn evaluate(points: &[FanCurvePoint], temperature_c: f64) -> f64 {
    if points.is_empty() {
        return apply_thermal_guard(temperature_c, MIN_DUTY_PERCENT as f64);
    }

    // Curves are normally 10 points; keep the working buffers on the stack for small inputs.
    let mut stack_ordered = [FanCurvePoint { temperature: 0, duty: 0 }; STACK_POINTS];
    let mut heap_ordered = Vec::new();
    let ordered: &mut [FanCurvePoint] = if points.len() <= STACK_POINTS {
        let slice = &mut stack_ordered[..points.len()];
        for (dst, src) in slice.iter_mut().zip(points.iter()) {
            dst.temperature = src.temperature;
            dst.duty = src.duty.clamp(MIN_DUTY_PERCENT, 100);
        }
        slice
    } else {
        heap_ordered.extend(points.iter().map(|p| FanCurvePoint {
            temperature: p.temperature,
            duty: p.duty.clamp(MIN_DUTY_PERCENT, 100),
        }));
        &mut heap_ordered[..]
    };
    ordered.sort_by_key(|p| p.temperature);

    // Merge duplicate temperatures by averaging their duties (stable input order preserved).
    let mut unique_len = 0usize;
    for i in 0..ordered.len() {
        let current = ordered[i];
        if unique_len > 0 && ordered[unique_len - 1].temperature == current.temperature {
            let last = &mut ordered[unique_len - 1];
            last.duty = ((last.duty + current.duty) as f64 / 2.0).round_ties_even() as i32;
        } else {
            ordered[unique_len] = current;
            unique_len += 1;
        }
    }
    let unique = &ordered[..unique_len];
    if unique.len() == 1 {
        return apply_thermal_guard(temperature_c, unique[0].duty as f64);
    }
    if temperature_c <= unique[0].temperature as f64 {
        return apply_thermal_guard(temperature_c, unique[0].duty as f64);
    }
    if temperature_c >= unique[unique.len() - 1].temperature as f64 {
        return apply_thermal_guard(temperature_c, unique[unique.len() - 1].duty as f64);
    }

    let n = unique.len();
    if n <= STACK_POINTS {
        let mut xs = [0.0_f64; STACK_POINTS];
        let mut ys = [0.0_f64; STACK_POINTS];
        let mut hs = [0.0_f64; STACK_POINTS];
        let mut ds = [0.0_f64; STACK_POINTS];
        let mut ms = [0.0_f64; STACK_POINTS];
        evaluate_pchip(
            unique,
            temperature_c,
            &mut xs[..n],
            &mut ys[..n],
            &mut hs[..n - 1],
            &mut ds[..n - 1],
            &mut ms[..n],
        )
    } else {
        let mut xs = vec![0.0_f64; n];
        let mut ys = vec![0.0_f64; n];
        let mut hs = vec![0.0_f64; n - 1];
        let mut ds = vec![0.0_f64; n - 1];
        let mut ms = vec![0.0_f64; n];
        evaluate_pchip(
            unique,
            temperature_c,
            &mut xs,
            &mut ys,
            &mut hs,
            &mut ds,
            &mut ms,
        )
    }
}

fn evaluate_pchip(
    unique: &[FanCurvePoint],
    temperature_c: f64,
    x: &mut [f64],
    y: &mut [f64],
    h: &mut [f64],
    delta: &mut [f64],
    m: &mut [f64],
) -> f64 {
    let n = unique.len();
    for i in 0..n {
        x[i] = unique[i].temperature as f64;
        y[i] = unique[i].duty as f64;
    }
    for i in 0..n - 1 {
        h[i] = x[i + 1] - x[i];
        delta[i] = (y[i + 1] - y[i]) / h[i];
    }
    if n == 2 {
        m[0] = delta[0];
        m[1] = delta[0];
    } else {
        m[0] = endpoint_slope(h[0], h[1], delta[0], delta[1]);
        m[n - 1] = endpoint_slope(h[n - 2], h[n - 3], delta[n - 2], delta[n - 3]);
        for i in 1..n - 1 {
            if delta[i - 1] * delta[i] <= 0.0 {
                m[i] = 0.0;
            } else {
                let w1 = 2.0 * h[i] + h[i - 1];
                let w2 = h[i] + 2.0 * h[i - 1];
                m[i] = (w1 + w2) / (w1 / delta[i - 1] + w2 / delta[i]);
            }
        }
    }
    let mut k = 0_usize;
    while k < n - 2 && temperature_c > x[k + 1] {
        k += 1;
    }
    let t = (temperature_c - x[k]) / h[k];
    let t2 = t * t;
    let t3 = t2 * t;
    let h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
    let h10 = t3 - 2.0 * t2 + t;
    let h01 = -2.0 * t3 + 3.0 * t2;
    let h11 = t3 - t2;
    let value = h00 * y[k] + h10 * h[k] * m[k] + h01 * y[k + 1] + h11 * h[k] * m[k + 1];
    apply_thermal_guard(temperature_c, value)
}

fn apply_thermal_guard(temperature_c: f64, duty: f64) -> f64 {
    let mut duty = duty.clamp(MIN_DUTY_PERCENT as f64, 100.0);
    if temperature_c >= THERMAL_FULL_DUTY_C {
        return 100.0;
    }
    if temperature_c >= 86.0 {
        duty = duty.max(80.0);
    }
    duty.clamp(MIN_DUTY_PERCENT as f64, 100.0)
}

fn sign(value: f64) -> i32 {
    if value > 0.0 {
        1
    } else if value < 0.0 {
        -1
    } else {
        0
    }
}

fn endpoint_slope(h0: f64, h1: f64, d0: f64, d1: f64) -> f64 {
    let m = ((2.0 * h0 + h1) * d0 - h0 * d1) / (h0 + h1);
    if sign(m) != sign(d0) {
        return 0.0;
    }
    if sign(d0) != sign(d1) && m.abs() > 3.0 * d0.abs() {
        return 3.0 * d0;
    }
    m
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn default_template_matches_expected_points() {
        let pts = default_points();
        assert_eq!(pts.len(), POINT_COUNT);
        assert_eq!(pts[0], FanCurvePoint { temperature: 35, duty: 20 });
        assert_eq!(pts[9], FanCurvePoint { temperature: 90, duty: 100 });
        assert!(is_built_in_template(&pts));
        assert!(!is_control_center_default(&pts));
    }

    #[test]
    fn normalize_enforces_firmware_rules() {
        let input = [
            FanCurvePoint { temperature: 120, duty: 5 },
            FanCurvePoint { temperature: 10, duty: 150 },
            FanCurvePoint { temperature: 95, duty: 40 },
            FanCurvePoint { temperature: 100, duty: 30 },
        ];
        let out = normalized(&input);
        assert_eq!(out.len(), 4);
        assert!(out[0].temperature >= 0 && out[0].temperature <= 97);
        for i in 1..out.len() {
            assert!(out[i].temperature > out[i - 1].temperature);
            assert!(out[i].duty >= out[i - 1].duty);
        }
        assert_eq!(out[3].duty, 100);
        assert_eq!(out[2].duty, 100);
    }

    #[test]
    fn normalize_keeps_oversized_inputs_within_temperature_bounds() {
        let input: Vec<FanCurvePoint> = (0..256)
            .map(|_| FanCurvePoint { temperature: 1000, duty: 50 })
            .collect();
        let out = normalized(&input);
        assert_eq!(out.len(), 256);
        assert!(out.iter().all(|p| (0..=MAX_TEMPERATURE_C).contains(&p.temperature)));
    }

    #[test]
    fn evaluate_applies_thermal_guard_and_pchip_bounds() {
        let pts = default_points();
        assert_eq!(evaluate(&pts, 20.0), 20.0);
        assert!(evaluate(&pts, 86.0) >= 80.0);
        assert_eq!(evaluate(&pts, 90.0), 100.0);
        assert_eq!(evaluate(&pts, 120.0), 100.0);
        for t in 35..=90 {
            let v = evaluate(&pts, t as f64);
            assert!((20.0..=100.0).contains(&v));
        }
        // Monotonic non-decreasing across the active ramp.
        let mut prev = 0.0;
        let mut t = 20.0;
        while t <= 100.0 {
            let v = evaluate(&pts, t);
            assert!(v + 1e-9 >= prev);
            prev = v;
            t += 0.5;
        }
    }

    #[test]
    fn duplicate_temperatures_merge_and_single_point_guards() {
        let pts = [
            FanCurvePoint { temperature: 50, duty: 30 },
            FanCurvePoint { temperature: 50, duty: 50 },
            FanCurvePoint { temperature: 70, duty: 90 },
        ];
        let v = evaluate(&pts, 50.0);
        assert_eq!(v, 40.0);
        let single = [FanCurvePoint { temperature: 50, duty: 42 }];
        assert_eq!(evaluate(&single, 40.0), 42.0);
        assert_eq!(evaluate(&single, 86.0), 80.0);
        assert_eq!(evaluate(&[], 40.0), 20.0);
    }

    #[test]
    fn evaluate_matches_reference_across_curve_shapes() {
        fn reference(points: &[FanCurvePoint], temperature_c: f64) -> f64 {
            let mut ordered: Vec<FanCurvePoint> = points
                .iter()
                .map(|p| FanCurvePoint {
                    temperature: p.temperature,
                    duty: p.duty.clamp(MIN_DUTY_PERCENT, 100),
                })
                .collect();
            ordered.sort_by_key(|p| p.temperature);
            let mut unique: Vec<FanCurvePoint> = Vec::new();
            for p in ordered {
                if let Some(last) = unique.last_mut() {
                    if last.temperature == p.temperature {
                        last.duty = ((last.duty + p.duty) as f64 / 2.0).round_ties_even() as i32;
                        continue;
                    }
                }
                unique.push(p);
            }
            if unique.is_empty() {
                return apply_thermal_guard(temperature_c, MIN_DUTY_PERCENT as f64);
            }
            if unique.len() == 1 {
                return apply_thermal_guard(temperature_c, unique[0].duty as f64);
            }
            if temperature_c <= unique[0].temperature as f64 {
                return apply_thermal_guard(temperature_c, unique[0].duty as f64);
            }
            if temperature_c >= unique[unique.len() - 1].temperature as f64 {
                return apply_thermal_guard(temperature_c, unique[unique.len() - 1].duty as f64);
            }
            let n = unique.len();
            let mut x = vec![0.0_f64; n];
            let mut y = vec![0.0_f64; n];
            for i in 0..n {
                x[i] = unique[i].temperature as f64;
                y[i] = unique[i].duty as f64;
            }
            let mut h = vec![0.0_f64; n - 1];
            let mut delta = vec![0.0_f64; n - 1];
            for i in 0..n - 1 {
                h[i] = x[i + 1] - x[i];
                delta[i] = (y[i + 1] - y[i]) / h[i];
            }
            let mut m = vec![0.0_f64; n];
            if n == 2 {
                m[0] = delta[0];
                m[1] = delta[0];
            } else {
                m[0] = endpoint_slope(h[0], h[1], delta[0], delta[1]);
                m[n - 1] = endpoint_slope(h[n - 2], h[n - 3], delta[n - 2], delta[n - 3]);
                for i in 1..n - 1 {
                    if delta[i - 1] * delta[i] <= 0.0 {
                        m[i] = 0.0;
                    } else {
                        let w1 = 2.0 * h[i] + h[i - 1];
                        let w2 = h[i] + 2.0 * h[i - 1];
                        m[i] = (w1 + w2) / (w1 / delta[i - 1] + w2 / delta[i]);
                    }
                }
            }
            let mut k = 0_usize;
            while k < n - 2 && temperature_c > x[k + 1] {
                k += 1;
            }
            let t = (temperature_c - x[k]) / h[k];
            let t2 = t * t;
            let t3 = t2 * t;
            let h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
            let h10 = t3 - 2.0 * t2 + t;
            let h01 = -2.0 * t3 + 3.0 * t2;
            let h11 = t3 - t2;
            let value = h00 * y[k] + h10 * h[k] * m[k] + h01 * y[k + 1] + h11 * h[k] * m[k + 1];
            apply_thermal_guard(temperature_c, value)
        }

        let mut state = 0x9E37_79B9u32;
        let mut next = || {
            state = state.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            state
        };
        for case in 0..200 {
            let count = 1 + (next() as usize % 24);
            let mut pts = Vec::with_capacity(count);
            for _ in 0..count {
                let temperature = (next() % 121) as i32 - 10;
                let duty = (next() % 141) as i32 - 20;
                pts.push(FanCurvePoint { temperature, duty });
            }
            for step in 0..30 {
                let temp = -20.0 + step as f64 * 5.0 + (case % 7) as f64 * 0.37;
                let expected = reference(&pts, temp);
                let actual = evaluate(&pts, temp);
                assert_eq!(
                    actual.to_bits(),
                    expected.to_bits(),
                    "mismatch case={case} temp={temp} points={pts:?}"
                );
            }
        }
    }

    #[test]
    fn smoothing_keeps_endpoints_and_is_bounded() {
        let mut pts = [
            FanCurvePoint { temperature: 30, duty: 20 },
            FanCurvePoint { temperature: 40, duty: 90 },
            FanCurvePoint { temperature: 50, duty: 20 },
            FanCurvePoint { temperature: 60, duty: 100 },
        ];
        smooth_duties(&mut pts, 5);
        assert_eq!(pts[0].duty, 20);
        assert_eq!(pts[3].duty, 100);
        for p in &pts {
            assert!((MIN_DUTY_PERCENT..=100).contains(&p.duty));
        }
    }
}
