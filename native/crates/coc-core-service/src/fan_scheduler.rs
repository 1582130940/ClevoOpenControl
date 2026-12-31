// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Software fan scheduler owned by the COC Core Service.
//!
//! The managed UI/shell asks the core to start a schedule with a resolved layout and
//! per-slot curves. The core samples the EC fan telemetry and direct CPU temperature,
//! evaluates the shared curve/safety math and writes the PK04(1)/0xC1 manual duty packets
//! itself. The schedule survives client reconnects and releases the C1 override when it is
//! stopped, superseded, suspended or rejected by the EC.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use coc_core::fan_curve::{self, FanCurvePoint};
use coc_core::fan_rules::{
    decode_fan_mode_bits, fan_mode_slot_value, fan_slot_index, manual_duty_packet, FAN_MODE_CUSTOM,
};
use coc_core::fan_telemetry::FanStatusData;
use coc_core::power_rules::power_mode_from_hardware;
use coc_safety::{
    apply_hysteresis, filter_update, prediction_offset, slew_duty, target_with_deadband, thermal_guard,
    FilterState, HysteresisState,
};

use crate::State;

const SAMPLE_LIFETIME_MS: u64 = 4000;
const TICK_MS: u64 = 1000;
const REASSERT_INTERVAL_MS: u64 = 5_000;
const MAX_FEEDBACK_MISSES: u32 = 3;
const DUTY_MIN: f64 = 20.0;
const DUTY_MAX: f64 = 100.0;
const FULL_DUTY_C: f64 = 90.0;
const HIGH_TEMP_C: f64 = 86.0;
const TEMP_MIN: f64 = 15.0;
const TEMP_MAX: f64 = 115.0;
const FAN_SLOT_MODE_BASE: i32 = 1094;
const DCHU_APP_SETTINGS_OK: i32 = 4096;
const MAX_RELEASE_CALLS: u32 = 3;

#[derive(Clone, Debug, PartialEq)]
pub struct ScheduleConfig {
    pub is_legacy: bool,
    pub is_software_only: bool,
    pub is_integer_fan: bool,
    pub cross_fan_assist: bool,
    pub has_discrete_gpu: bool,
    pub has_nvidia_gpu: bool,
    pub has_pawnio: bool,
    pub cpu_direct_supported: bool,
    pub manual_mask: u32,
    pub power_mode: i32,
    pub software: bool,
    pub offset: i32,
    pub cpu_vendor: i32,
    pub cpu_name: String,
    pub curves: Vec<(usize, Vec<FanCurvePoint>)>,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct ScheduleStatus {
    pub active: bool,
    pub current_duty: i32,
    pub last_cpu: Option<f64>,
    pub last_gpu: Option<f64>,
    pub error: String,
    pub release_pending: bool,
    pub power_mode: i32,
    pub software: bool,
    pub manual_mask: u32,
}

struct Channel {
    slot: usize,
    points: Vec<FanCurvePoint>,
    smoothed: Option<f64>,
    anchor: Option<f64>,
    slope: f64,
    target: f64,
    current: f64,
}

impl Channel {
    fn new(slot: usize, points: Vec<FanCurvePoint>) -> Self {
        Self {
            slot,
            points,
            smoothed: None,
            anchor: None,
            slope: 0.0,
            target: 0.0,
            current: 0.0,
        }
    }

    fn evaluate(&mut self, raw: f64, hottest: f64, dt: f64) -> i32 {
        let first = self.smoothed.is_none();
        let mut filter = FilterState {
            has_smoothed: self.smoothed.is_some(),
            smoothed: self.smoothed.unwrap_or(0.0),
            slope: self.slope,
        };
        let filtered = filter_update(raw, dt, &mut filter);
        self.smoothed = Some(filter.smoothed);
        self.slope = filter.slope;

        let mut hysteresis = HysteresisState {
            has_anchor: self.anchor.is_some(),
            anchor: self.anchor.unwrap_or(0.0),
        };
        let control = apply_hysteresis(filtered, &mut hysteresis) + prediction_offset(self.slope);
        self.anchor = Some(hysteresis.anchor);

        let duty = if self.points.len() == 4 {
            evaluate_legacy_linear(&self.points, control)
        } else {
            fan_curve::evaluate(&self.points, control)
        };
        let duty = guard(duty, hottest);
        self.target = if first { duty } else { target_with_deadband(self.target, duty, hottest) };
        self.current = if first {
            duty
        } else {
            slew_duty(self.current, self.target, dt.clamp(0.1, 1.5), self.slope, 0.0, hottest)
        };
        self.current = guard(self.current, hottest);
        round_ties_even(self.current) as i32
    }

    fn force_full(&mut self) -> i32 {
        self.smoothed = None;
        self.anchor = None;
        self.slope = 0.0;
        self.target = 100.0;
        self.current = 100.0;
        100
    }
}

struct Rules {
    channels: Vec<Channel>,
    last_sample_ms: Option<u64>,
}

impl Rules {
    fn create(config: &ScheduleConfig) -> Option<Self> {
        if config.manual_mask == 0 || config.manual_mask > 0x0F {
            return None;
        }
        let mut channels = Vec::new();
        for slot in 0..4usize {
            if config.manual_mask & (1 << slot) == 0 {
                continue;
            }
            let points = config
                .curves
                .iter()
                .find(|(curve_slot, _)| *curve_slot == slot)
                .map(|(_, points)| points.clone())?;
            if points.len() != 4 && points.len() != 10 {
                return None;
            }
            channels.push(Channel::new(slot, points));
        }
        if channels.len() != (config.manual_mask.count_ones() as usize) {
            return None;
        }
        Some(Self { channels, last_sample_ms: None })
    }

    fn is_fresh(sample_ms: u64, now_ms: u64) -> bool {
        now_ms >= sample_ms && now_ms - sample_ms < SAMPLE_LIFETIME_MS
    }

    fn has_fresh_sample(&self, now_ms: u64) -> bool {
        self.last_sample_ms.map(|last| Self::is_fresh(last, now_ms)).unwrap_or(false)
    }

    fn evaluate(
        &mut self,
        status: &FanStatusData,
        gpu_sleeping: bool,
        sample_ms: u64,
        software_offset: i32,
        guard_missing_gpu: bool,
        cpu_override: Option<f64>,
        cross_fan_assist: bool,
    ) -> Option<Vec<i32>> {
        let cpu = cpu_override.or_else(|| temperature(status.cpu_temp_c as f64));
        let gpu = if gpu_sleeping { None } else { temperature(status.gpu_temp_c as f64) };
        let gpu2 = if gpu_sleeping { None } else { temperature(status.gpu2_temp_c as f64) };
        let sys = temperature(status.sys_temp_c as f64);
        let hottest = cpu
            .unwrap_or(0.0)
            .max(gpu.unwrap_or(0.0))
            .max(gpu2.unwrap_or(0.0))
            .max(sys.unwrap_or(0.0));
        let sensors = [cpu, if gpu_sleeping { cpu } else { gpu }, if gpu_sleeping { cpu } else { gpu2 }, sys];
        for channel in &self.channels {
            if sensors[channel.slot].is_some() {
                continue;
            }
            if guard_missing_gpu && (channel.slot == 1 || channel.slot == 2) {
                continue;
            }
            if hottest >= HIGH_TEMP_C {
                self.last_sample_ms = None;
            }
            return None;
        }
        let dt = self
            .last_sample_ms
            .map(|last| (sample_ms as i128 - last as i128) as f64 / 1000.0)
            .unwrap_or(0.0);
        let mut duties = Vec::with_capacity(self.channels.len());
        let offset = software_offset.clamp(0, 100) as f64;
        for channel in &mut self.channels {
            let unverified_gpu = guard_missing_gpu && (channel.slot == 1 || channel.slot == 2) &&
                sensors[channel.slot].is_none();
            let target = if unverified_gpu {
                channel.force_full()
            } else {
                channel.evaluate(sensors[channel.slot]?, hottest, dt)
            };
            duties.push((target as f64 + offset).clamp(DUTY_MIN, DUTY_MAX).round_ties_even() as i32);
        }
        if cross_fan_assist {
            apply_cross_fan_assist(&mut duties, hottest);
        }
        self.last_sample_ms = Some(sample_ms);
        Some(duties)
    }
}

/// Prevents a secondary fan from idling while another channel on a shared heatpipe runs hot.
/// Stays quiet at <= 45% peak duty; above that, ramps non-peak channels from 65% to 90% of
/// peak duty (with a 75%/85% minimum ratio once package temperature reaches 75 C / 80 C).
fn apply_cross_fan_assist(duties: &mut [i32], hottest: f64) {
    if duties.len() < 2 {
        return;
    }
    let peak = *duties.iter().max().unwrap_or(&0) as f64;
    if peak <= 45.0 {
        return;
    }
    let t = ((peak - 45.0) / 55.0).clamp(0.0, 1.0);
    let mut ratio = 0.65 + 0.25 * t;
    if hottest >= 80.0 {
        ratio = ratio.max(0.85);
    } else if hottest >= 75.0 {
        ratio = ratio.max(0.75);
    }
    let floor = round_ties_even(peak * ratio) as i32;
    for duty in duties.iter_mut() {
        *duty = (*duty).max(floor).clamp(DUTY_MIN as i32, DUTY_MAX as i32);
    }
}

struct Session {
    config: ScheduleConfig,
    rules: Rules,
    last_written: Option<Vec<i32>>,
    last_apply_ms: u64,
    missed_checks: u32,
    release_needed: bool,
    current_duty: f64,
    last_cpu: Option<f64>,
    last_gpu: Option<f64>,
}

struct Inner {
    session: Option<Session>,
    stop: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
    active: bool,
    current_duty: f64,
    last_cpu: Option<f64>,
    last_gpu: Option<f64>,
    error: String,
    pending_mask: u32,
    pending_integer_fan: bool,
}

pub struct FanScheduler {
    control: Mutex<()>,
    inner: Mutex<Inner>,
}

impl FanScheduler {
    pub fn new() -> Self {
        Self {
            control: Mutex::new(()),
            inner: Mutex::new(Inner {
                session: None,
                stop: Arc::new(AtomicBool::new(false)),
                thread: None,
                active: false,
                current_duty: -1.0,
                last_cpu: None,
                last_gpu: None,
                error: String::new(),
                pending_mask: 0,
                pending_integer_fan: false,
            }),
        }
    }

    pub fn parse_config(
        layout_flags: i32,
        manual_mask: i32,
        power_mode: i32,
        software: bool,
        offset: i32,
        cpu_vendor: i32,
        cpu_name: &str,
        curves_text: &str,
    ) -> Result<ScheduleConfig, String> {
        if !(0..=255).contains(&layout_flags) {
            return Err("invalid layout flags".into());
        }
        if !(1..=15).contains(&manual_mask) {
            return Err("invalid manual fan mask".into());
        }
        if !(0..=3).contains(&power_mode) {
            return Err("invalid power mode".into());
        }
        if !(0..=100).contains(&offset) {
            return Err("invalid fan offset".into());
        }
        if offset != 0 && !software {
            return Err("fan offset requires a software schedule".into());
        }
        if !(0..=3).contains(&cpu_vendor) {
            return Err("invalid CPU vendor".into());
        }
        if cpu_name.len() > 256 {
            return Err("CPU name too long".into());
        }
        let is_legacy = layout_flags & 1 != 0;
        let is_software_only = layout_flags & 2 != 0;
        let is_integer_fan = layout_flags & 64 != 0;
        let cross_fan_assist = layout_flags & 128 != 0;
        if is_legacy && is_software_only {
            return Err("invalid layout flags".into());
        }
        if is_integer_fan && (!is_software_only || !software || manual_mask != 3) {
            return Err("invalid integer fan layout".into());
        }
        let expected_points = if is_legacy { 4 } else { 10 };
        let mut curves: Vec<(usize, Vec<FanCurvePoint>)> = Vec::new();
        for group in curves_text.split(';').filter(|g| !g.trim().is_empty()) {
            let Some((slot_text, list)) = group.split_once(':') else {
                return Err("invalid curve group".into());
            };
            let Ok(slot) = slot_text.trim().parse::<usize>() else {
                return Err("invalid curve slot".into());
            };
            if slot > 3 || curves.iter().any(|(existing, _)| *existing == slot) {
                return Err("duplicate or invalid curve slot".into());
            }
            let mut points = Vec::new();
            for pair in list.split(',').filter(|p| !p.trim().is_empty()) {
                let Some((temp_text, duty_text)) = pair.split_once('/') else {
                    return Err("invalid curve point".into());
                };
                let (Ok(temp), Ok(duty)) = (temp_text.trim().parse::<i32>(), duty_text.trim().parse::<i32>()) else {
                    return Err("invalid curve point value".into());
                };
                points.push(FanCurvePoint { temperature: temp, duty });
            }
            validate_curve(&points, expected_points)?;
            curves.push((slot, points));
        }
        curves.sort_by_key(|(slot, _)| *slot);
        for slot in 0..4usize {
            if manual_mask & (1 << slot) != 0 && !curves.iter().any(|(existing, _)| *existing == slot) {
                return Err("missing fan curve".into());
            }
            if manual_mask & (1 << slot) == 0 && curves.iter().any(|(existing, _)| *existing == slot) {
                return Err("curve outside manual fan mask".into());
            }
        }
        Ok(ScheduleConfig {
            is_legacy,
            is_software_only,
            is_integer_fan,
            cross_fan_assist,
            has_discrete_gpu: layout_flags & 4 != 0,
            has_nvidia_gpu: layout_flags & 8 != 0,
            has_pawnio: layout_flags & 16 != 0,
            cpu_direct_supported: layout_flags & 32 != 0,
            manual_mask: manual_mask as u32,
            power_mode,
            software,
            offset,
            cpu_vendor,
            cpu_name: cpu_name.to_string(),
            curves,
        })
    }

    pub fn status(&self) -> ScheduleStatus {
        let inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let session = inner.session.as_ref();
        ScheduleStatus {
            active: inner.active,
            current_duty: if inner.current_duty >= 0.0 { inner.current_duty.round() as i32 } else { -1 },
            last_cpu: inner.last_cpu,
            last_gpu: inner.last_gpu,
            error: inner.error.clone(),
            release_pending: inner.pending_mask != 0,
            power_mode: session.map(|s| s.config.power_mode).unwrap_or(-1),
            software: session.map(|s| s.config.software).unwrap_or(false),
            manual_mask: session.map(|s| s.config.manual_mask).unwrap_or(0),
        }
    }

    pub fn start(self: &Arc<Self>, state: &Arc<State>, config: ScheduleConfig) -> Result<(), String> {
        let _control = self.control.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        self.stop_locked(state, true);
        if self.status().release_pending {
            let message = "firmware auto restore pending; refusing new fan schedule".to_string();
            let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
            inner.error = message.clone();
            return Err(message);
        }
        let rules = Rules::create(&config).ok_or_else(|| "invalid curves or missing EC endpoints".to_string())?;
        let mut session = Session {
            config,
            rules,
            last_written: None,
            last_apply_ms: 0,
            missed_checks: 0,
            release_needed: false,
            current_duty: -1.0,
            last_cpu: None,
            last_gpu: None,
        };
        if let Err(message) = evaluate_and_apply(state, &mut session, true) {
            if session.release_needed {
                let released = release_owned_fan_auto(
                    state,
                    session.config.manual_mask,
                    session.config.is_integer_fan,
                );
                if !released {
                    let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
                    inner.pending_mask = session.config.manual_mask;
                    inner.pending_integer_fan = session.config.is_integer_fan;
                    inner.error = format!("{}; firmware auto restore pending", message);
                    return Err(inner.error.clone());
                }
            }
            let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
            inner.error = message.clone();
            return Err(message);
        }
        let stop = Arc::new(AtomicBool::new(false));
        let current_duty = session.current_duty;
        let (last_cpu, last_gpu) = (session.last_cpu, session.last_gpu);
        {
            let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
            inner.session = Some(session);
            inner.stop = stop.clone();
            inner.active = true;
            inner.current_duty = current_duty;
            inner.last_cpu = last_cpu;
            inner.last_gpu = last_gpu;
            inner.error.clear();
        }
        let thread_state = state.clone();
        let thread_stop = stop;
        match thread::Builder::new()
            .name("coc-core-service-fan-scheduler".into())
            .spawn(move || scheduler_thread(thread_state, thread_stop))
        {
            Ok(handle) => {
                let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
                inner.thread = Some(handle);
                Ok(())
            }
            Err(_) => {
                let _ = self.stop_locked(state, true);
                Err("fan scheduler thread unavailable".into())
            }
        }
    }

    pub fn stop(&self, state: &Arc<State>, release: bool) -> bool {
        let _control = self.control.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        self.stop_locked(state, release)
    }

    /// Stops from inside the scheduler thread without joining the current thread.
    fn stop_from_tick(&self, state: &State, message: String) {
        let (session, mut error) = {
            let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
            inner.active = false;
            inner.stop.store(true, Ordering::Release);
            inner.error = message;
            inner.current_duty = -1.0;
            let session = inner.session.take();
            if let Some(session) = session.as_ref() {
                if session.release_needed {
                    // Publish the pending release before the I/O so a concurrent status
                    // or stop cannot observe an idle schedule while C1 is still owned.
                    inner.pending_mask = session.config.manual_mask;
                    inner.pending_integer_fan = session.config.is_integer_fan;
                }
            }
            (session, inner.error.clone())
        };
        if let Some(session) = session {
            if session.release_needed {
                let released = release_owned_fan_auto(
                    state,
                    session.config.manual_mask,
                    session.config.is_integer_fan,
                );
                let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
                if released {
                    if inner.pending_mask == session.config.manual_mask {
                        inner.pending_mask = 0;
                        inner.pending_integer_fan = false;
                    }
                } else {
                    inner.pending_mask = session.config.manual_mask;
                    inner.pending_integer_fan = session.config.is_integer_fan;
                    inner.error.push_str("; firmware auto restore pending");
                }
                error = inner.error.clone();
            }
        }
        state.log.write(&format!("fan schedule stopped: {}", error));
    }

    fn stop_locked(&self, state: &State, release: bool) -> bool {
        let thread = {
            let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
            inner.active = false;
            inner.stop.store(true, Ordering::Release);
            inner.thread.take()
        };
        if let Some(thread) = thread {
            if thread.thread().id() != thread::current().id() {
                let _ = thread.join();
            }
        }
        let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let pending_integer = inner.pending_integer_fan;
        if release && inner.pending_mask != 0 &&
            release_owned_fan_auto(state, inner.pending_mask, pending_integer)
        {
            inner.pending_mask = 0;
            inner.pending_integer_fan = false;
        }
        let Some(session) = inner.session.take() else {
            inner.current_duty = -1.0;
            if !release {
                inner.pending_mask = 0;
                inner.pending_integer_fan = false;
            }
            let released = inner.pending_mask == 0;
            if released {
                inner.error.clear();
            }
            return released;
        };
        let mut released = true;
        if release && session.release_needed {
            if release_owned_fan_auto(state, session.config.manual_mask, session.config.is_integer_fan) {
                inner.pending_mask = 0;
                inner.pending_integer_fan = false;
            } else {
                inner.pending_mask = session.config.manual_mask;
                inner.pending_integer_fan = session.config.is_integer_fan;
                released = false;
            }
        } else if !release {
            // Installer handoff keeps the active C1 duties for the next instance.
            inner.pending_mask = 0;
            inner.pending_integer_fan = false;
        }
        inner.current_duty = -1.0;
        inner.last_cpu = session.last_cpu;
        inner.last_gpu = session.last_gpu;
        if released {
            inner.error.clear();
        } else {
            inner.error = "firmware auto restore pending".into();
        }
        released
    }

    fn tick(&self, state: &State) {
        let mut inner = self.inner.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if !inner.active || inner.stop.load(Ordering::Acquire) {
            return;
        }
        let result = match inner.session.as_mut() {
            Some(session) => evaluate_and_apply(state, session, false),
            None => Err("no active fan schedule".into()),
        };
        match result {
            Ok(()) => {
                if let Some(session) = inner.session.as_ref() {
                    let (duty, cpu, gpu) = (session.current_duty, session.last_cpu, session.last_gpu);
                    inner.current_duty = duty;
                    inner.last_cpu = cpu;
                    inner.last_gpu = gpu;
                }
            }
            Err(message) => {
                // Drop the lock before releasing to avoid holding the inner mutex across DCHU I/O.
                drop(inner);
                self.stop_from_tick(state, message);
            }
        }
    }
}

fn scheduler_thread(state: Arc<State>, stop: Arc<AtomicBool>) {
    loop {
        for _ in 0..(TICK_MS / 100) {
            if stop.load(Ordering::Acquire) {
                return;
            }
            thread::sleep(Duration::from_millis(100));
        }
        if stop.load(Ordering::Acquire) {
            return;
        }
        state.fan_scheduler.tick(&state);
    }
}

impl Session {
    fn set_temps(&mut self, cpu: Option<f64>, gpu: Option<f64>) {
        self.last_cpu = cpu;
        self.last_gpu = gpu;
    }
}

fn evaluate_and_apply(state: &State, session: &mut Session, initial: bool) -> Result<(), String> {
    let started_ms = now_ms();
    if !initial && !session.rules.has_fresh_sample(started_ms) {
        return Err("previous sample expired".into());
    }
    if !schedule_still_selected(state, &session.config) {
        return Err("mode, layout or ownership changed".into());
    }
    let mut status = match state.fan.sample(&state.dchu, true) {
        Some(status) => status,
        // Mirror the managed MissingSampleLocked grace: a transient read failure may
        // hold the last output while the previous complete sample is still fresh,
        // but never renews the sample lifetime.
        None if !initial && session.rules.has_fresh_sample(started_ms) => return Ok(()),
        None => return Err("fan telemetry unavailable".into()),
    };
    let mut cpu = temperature(status.cpu_temp_c as f64);
    if session.config.has_pawnio || cpu.is_none() {
        if let Some(direct) = state.cpu_temp.sample(
            &state.pawnio,
            session.config.cpu_vendor,
            &session.config.cpu_name,
            session.config.cpu_direct_supported,
        ) {
            if let Some(valid) = temperature(direct) {
                cpu = Some(cpu.unwrap_or(0.0).max(valid));
            }
        }
    }
    let mut sleeping = false;
    let mut single_active = false;
    let mut guard_missing_gpu = false;
    if session.config.has_discrete_gpu && (session.config.manual_mask & 6) != 0 {
        let gpu = state.gpu_power.fan_state();
        if gpu.ambiguous {
            return Err("ambiguous GPU power states".into());
        }
        sleeping = gpu.sleeping;
        single_active = gpu.single_active;
        guard_missing_gpu = !sleeping;
    }
    if single_active &&
        session.config.has_nvidia_gpu &&
        (session.config.manual_mask & 2) != 0 &&
        temperature(status.gpu_temp_c as f64).is_none()
    {
        if let Some(sample) = state.nvml.sample() {
            if let Some(temp) = sample.temp_c {
                if temperature(temp).is_some() {
                    status.gpu_temp_c = temp.round() as i32;
                }
            }
        }
    }
    if !schedule_still_selected(state, &session.config) {
        return Err("mode, layout or ownership changed".into());
    }
    let now = now_ms();
    if !Rules::is_fresh(started_ms, now) || (!initial && !session.rules.has_fresh_sample(now)) {
        return Err("sensor read expired".into());
    }
    let offset = if session.config.software { session.config.offset.clamp(0, 100) } else { 0 };
    let Some(duties) = session.rules.evaluate(
        &status,
        sleeping,
        started_ms,
        offset,
        guard_missing_gpu,
        cpu,
        session.config.cross_fan_assist,
    ) else {
        if !initial && session.rules.has_fresh_sample(now_ms()) {
            return Ok(());
        }
        return Err("fan mode or temperature unavailable".into());
    };
    let gpu_temp = if sleeping {
        None
    } else if session.config.manual_mask & 6 == 4 {
        temperature(status.gpu2_temp_c as f64)
    } else {
        temperature(status.gpu_temp_c as f64)
    };
    session.set_temps(cpu, gpu_temp);

    // Check every tick against the duties written on the previous tick. A new target must
    // not reset the miss counter: a lost C1 override has to be noticed even while the curve
    // is moving. When the EC silently drops manual duty while the profile still names
    // Custom, re-assert the last duties instead of leaving the fans on the firmware curve.
    if session.config.software {
        if let Some(last) = session.last_written.clone() {
            if duties_match(session.config.manual_mask, &last, &status) {
                session.missed_checks = 0;
            } else {
                session.missed_checks = session.missed_checks.saturating_add(1);
                state.log.write(&format!(
                    "fan software duty mismatch target={:?} actual=[{},{},{},{}] missed={}",
                    last,
                    status.fan1_duty,
                    status.fan2_duty,
                    status.fan3_duty,
                    status.fan4_duty,
                    session.missed_checks
                ));
                if session.missed_checks > MAX_FEEDBACK_MISSES {
                    return Err("software fan duty no longer matches feedback".into());
                }
                let target_changed = duties.as_slice() != last.as_slice();
                if !target_changed {
                    if !Rules::is_fresh(started_ms, now_ms()) {
                        return Err("write cancelled or sample expired".into());
                    }
                    session.release_needed = true;
                    if !apply_scheduled_duties(state, session, &last, false) {
                        return Err("scheduled duty re-assert rejected".into());
                    }
                    session.last_apply_ms = now_ms();
                    session.current_duty = last.iter().copied().max().unwrap_or(0) as f64;
                    state.log.write(&format!(
                        "fan duty re-asserted target={:?} attempt={}",
                        last, session.missed_checks
                    ));
                    return Ok(());
                }
            }
        }
    }

    let target_changed = session.last_written.as_deref() != Some(duties.as_slice());
    if !target_changed {
        // Refresh the C1 override even when the target is unchanged: some ECs silently
        // return to their own curve after a period without manual duty packets.
        if session.config.software && session.last_apply_ms > 0 &&
            now.saturating_sub(session.last_apply_ms) >= REASSERT_INTERVAL_MS
        {
            if !Rules::is_fresh(started_ms, now_ms()) {
                return Err("write cancelled or sample expired".into());
            }
            session.release_needed = true;
            if !apply_scheduled_duties(state, session, &duties, false) {
                return Err("scheduled duty refresh rejected".into());
            }
            session.last_apply_ms = now_ms();
        }
        return Ok(());
    }
    if !Rules::is_fresh(started_ms, now_ms()) {
        return Err("write cancelled or sample expired".into());
    }
    session.release_needed = true;
    if !apply_scheduled_duties(state, session, &duties, initial) {
        return Err("scheduled duty write or feedback rejected".into());
    }
    if !session.rules.has_fresh_sample(now_ms()) {
        return Err("write superseded or sample expired".into());
    }
    session.current_duty = duties.iter().copied().max().unwrap_or(0) as f64;
    session.last_written = Some(duties);
    session.last_apply_ms = now_ms();
    Ok(())
}

fn apply_scheduled_duties(state: &State, session: &mut Session, duties: &[i32], initial: bool) -> bool {
    if !apply_manual_duties(state, &session.config, duties) {
        // evaluate_and_apply set release_needed; its caller performs the single release.
        return false;
    }
    if !session.config.software || !initial {
        return true;
    }
    verify_duties(state, session.config.manual_mask, duties) == VerifyOutcome::Matched &&
        schedule_still_selected(state, &session.config)
}

fn apply_manual_duties(state: &State, config: &ScheduleConfig, duties: &[i32]) -> bool {
    let mask = config.manual_mask;
    if mask == 0 || mask > 0x0F || duties.is_empty() {
        return false;
    }
    if config.is_integer_fan {
        if mask != 3 || duties.len() != 2 {
            return false;
        }
        let to_raw = |percent: i32| -> u8 {
            ((percent.clamp(20, 100) * 255 + 50) / 100) as u8
        };
        let first = to_raw(duties[0]);
        let second = to_raw(duties[1]);
        // One whole-group write: both fans plus the mirrored third channel.
        let payload = [first, second, first.max(second), 0];
        let status = match state.dchu.set_data(0x68, &payload, 4) {
            Ok(status) => status,
            Err(_) => 0,
        };
        state.fan.clear();
        return status > 0;
    }
    let mut index = 0usize;
    for slot in 0..4usize {
        if mask & (1 << slot) == 0 {
            continue;
        }
        let percent = duties.get(index).copied().unwrap_or(20).clamp(20, 100);
        index += 1;
        let mut packet = [0u8; 256];
        if manual_duty_packet(slot as i32, percent, &mut packet[..7]) != 0 {
            return false;
        }
        let status = match state.dchu.set_data(4, &packet, 256) {
            Ok(status) => status,
            Err(_) => 0,
        };
        state.fan.clear();
        if status <= 0 {
            return false;
        }
    }
    true
}

/// Restores firmware automatic fan control only while the live EC mode still names Custom.
/// A newer Auto/Silent/Max/MaxQ mode owns the fan policy; sending 0x69 then could clear a
/// Max/MaxQ C1 fallback written after this scheduler stopped. Unreadable mode or the
/// software zero-bitmap session both still release the C1 channels we wrote.
fn should_release_for_mode(live_mode: Option<i32>) -> bool {
    match live_mode {
        Some(mode) => mode == FAN_MODE_CUSTOM,
        None => true,
    }
}

fn release_owned_fan_auto(state: &State, mask: u32, is_integer_fan: bool) -> bool {
    if mask == 0 || mask > 0x0F {
        return false;
    }
    if is_integer_fan {
        return restore_fan_auto_integer(state);
    }
    if !should_release_for_mode(read_live_fan_mode(state)) {
        return true;
    }
    restore_fan_auto(state, mask)
}

/// Legacy DCHU integer fans return to firmware control with 0x69 / 0x0F. The write
/// reply only echoes the method ID, so require a fresh 0x63/0x64 readback as well.
fn restore_fan_auto_integer(state: &State) -> bool {
    let payload = [0x0F, 0, 0, 0];
    state.log.write("fan release command integer mask=0xF");
    for attempt in 0..MAX_RELEASE_CALLS {
        if attempt != 0 {
            thread::sleep(Duration::from_millis(25 * attempt as u64));
        }
        let status = match state.dchu.set_data(0x69, &payload, 4) {
            Ok(status) => status,
            Err(_) => 0,
        };
        state.fan.clear();
        if status > 0 && state.fan.sample(&state.dchu, true).is_some() {
            return true;
        }
    }
    false
}

fn restore_fan_auto(state: &State, mask: u32) -> bool {
    if mask == 0 || mask > 0x0F {
        return false;
    }
    let payload = mask.to_le_bytes();
    state.log.write(&format!("fan release command mask=0x{:X}", mask));
    for attempt in 0..MAX_RELEASE_CALLS {
        if attempt != 0 {
            thread::sleep(Duration::from_millis(25 * attempt as u64));
        }
        let status = match state.dchu.set_data(0x69, &payload, 4) {
            Ok(status) => status,
            Err(_) => 0,
        };
        state.fan.clear();
        if status > 0 {
            return true;
        }
    }
    false
}

#[derive(PartialEq, Eq)]
enum VerifyOutcome {
    Matched,
    Mismatch,
    Unavailable,
}

fn verify_duties(state: &State, mask: u32, duties: &[i32]) -> VerifyOutcome {
    let mut last: Option<FanStatusData> = None;
    for i in 0..5 {
        thread::sleep(Duration::from_millis(if i < 2 { 120 } else { 200 }));
        let Some(sample) = state.fan.sample(&state.dchu, true) else {
            continue;
        };
        if duties_match(mask, duties, &sample) {
            return VerifyOutcome::Matched;
        }
        last = Some(sample);
    }
    if last.is_some() {
        VerifyOutcome::Mismatch
    } else {
        VerifyOutcome::Unavailable
    }
}

fn duties_match(mask: u32, duties: &[i32], status: &FanStatusData) -> bool {
    if mask == 0 || mask > 0x0F {
        return false;
    }
    let mut index = 0usize;
    for slot in 0..4usize {
        if mask & (1 << slot) == 0 {
            continue;
        }
        let Some(target) = duties.get(index).copied() else {
            return false;
        };
        index += 1;
        if !(20..=100).contains(&target) {
            return false;
        }
        let actual = duty_for_slot(status, slot);
        let tolerance = if target == 100 { 0 } else { 1 };
        if (actual - target).abs() > tolerance {
            return false;
        }
    }
    index == duties.len()
}

fn duty_for_slot(status: &FanStatusData, slot: usize) -> i32 {
    match slot {
        0 => status.fan1_duty,
        1 => status.fan2_duty,
        2 => status.fan3_duty,
        _ => status.fan4_duty,
    }
}

fn read_app_byte(state: &State, page: i32, offset: i32) -> Option<u8> {
    let (status, scratch) = state.dchu.read_settings(page, offset, 1).ok()?;
    if status != DCHU_APP_SETTINGS_OK || scratch.is_empty() {
        return None;
    }
    Some(scratch[0])
}

fn read_linear_byte(state: &State, address: i32) -> Option<u8> {
    read_app_byte(state, address / 256, address % 256)
}

fn read_fan_info(state: &State) -> Option<Vec<u8>> {
    let (status, scratch) = state.dchu.get_buffer(13).ok()?;
    if status != 13 || scratch.len() < 257 || scratch[0] != scratch[256] {
        return None;
    }
    Some(scratch)
}

fn read_power_mode(state: &State) -> Option<i32> {
    let value = read_app_byte(state, 1, 1)?;
    if value > 3 {
        return None;
    }
    Some(power_mode_from_hardware(value as i32))
}

fn read_live_fan_mode(state: &State) -> Option<i32> {
    let info = read_fan_info(state)?;
    decode_fan_mode_bits(info[14])
}

fn physical_slots(count: i32, mask: i32) -> i32 {
    if !(0..=15).contains(&mask) {
        return 0;
    }
    if mask != 0 {
        return mask;
    }
    if (1..=4).contains(&count) {
        (1 << count) - 1
    } else {
        0
    }
}

pub fn is_zero_report(info: &[u8], mask: u32) -> bool {
    info.len() >= 51 &&
        info[14] == 0 &&
        mask != 0 &&
        physical_slots(info[12] as i32, info[50] as i32) == mask as i32
}

fn software_session_matches(state: &State, config: &ScheduleConfig) -> bool {
    let Some(info) = read_fan_info(state) else { return false; };
    if !is_zero_report(&info, config.manual_mask) {
        return false;
    }
    if read_app_byte(state, 4, 5) != Some(FAN_MODE_CUSTOM as u8) {
        return false;
    }
    let slot_index = fan_slot_index(config.power_mode);
    let slot_address = FAN_SLOT_MODE_BASE + slot_index;
    read_linear_byte(state, slot_address) == Some(fan_mode_slot_value(FAN_MODE_CUSTOM) as u8)
}

fn schedule_still_selected(state: &State, config: &ScheduleConfig) -> bool {
    if config.is_integer_fan {
        // The firmware exposes no persistent mode byte for the integer fan channel;
        // ownership lives in this session and telemetry confirms the EC is responsive.
        return true;
    }
    if read_power_mode(state) != Some(config.power_mode) {
        return false;
    }
    if config.software {
        software_session_matches(state, config)
    } else {
        read_live_fan_mode(state) == Some(FAN_MODE_CUSTOM)
    }
}

pub fn temperature(value: f64) -> Option<f64> {
    if value.is_finite() && (TEMP_MIN..=TEMP_MAX).contains(&value) {
        Some(value)
    } else {
        None
    }
}

fn guard(duty: f64, hottest: f64) -> f64 {
    if !duty.is_finite() || hottest >= FULL_DUTY_C {
        return 100.0;
    }
    thermal_guard(duty, hottest).max(DUTY_MIN)
}

fn evaluate_legacy_linear(points: &[FanCurvePoint], temperature_c: f64) -> f64 {
    let mut below: Option<FanCurvePoint> = None;
    let mut above: Option<FanCurvePoint> = None;
    for point in points {
        if point.temperature <= 0 {
            continue;
        }
        let t = point.temperature as f64;
        if t <= temperature_c && below.map(|b| point.temperature > b.temperature).unwrap_or(true) {
            below = Some(*point);
        }
        if t >= temperature_c && above.map(|a| point.temperature < a.temperature).unwrap_or(true) {
            above = Some(*point);
        }
    }
    match (below, above) {
        (None, a) => (a.map(|p| p.duty).unwrap_or(0)).clamp(0, 100) as f64,
        (Some(b), None) => b.duty.clamp(0, 100) as f64,
        (Some(b), Some(a)) if a.temperature == b.temperature => b.duty.clamp(0, 100) as f64,
        (Some(b), Some(a)) => {
            let t = (temperature_c - b.temperature as f64) / (a.temperature as f64 - b.temperature as f64);
            (b.duty as f64 + (a.duty as f64 - b.duty as f64) * t).clamp(0.0, 100.0)
        }
    }
}

fn validate_curve(points: &[FanCurvePoint], expected_points: usize) -> Result<(), String> {
    if points.len() != expected_points {
        return Err(format!("fan curve must have {} points for this layout", expected_points));
    }
    for point in points {
        if !(0..=100).contains(&point.temperature) || !(0..=100).contains(&point.duty) {
            return Err("fan curve point out of range".into());
        }
    }
    if points.len() == 4 {
        if points[1].temperature <= 0 ||
            points[2].temperature <= points[1].temperature ||
            points[2].temperature > 100
        {
            return Err("invalid legacy fan curve".into());
        }
        if points[0].temperature > 0 && points[1].temperature <= points[0].temperature {
            return Err("invalid legacy fan curve".into());
        }
        if points[3].temperature > 0 && points[2].temperature >= points[3].temperature {
            return Err("invalid legacy fan curve".into());
        }
        if points[2].duty < points[1].duty {
            return Err("invalid legacy fan curve".into());
        }
        return Ok(());
    }
    for i in 1..points.len() {
        if points[i].temperature <= points[i - 1].temperature {
            return Err("fan curve temperatures must increase".into());
        }
        if points[i].duty < points[i - 1].duty {
            return Err("fan curve duties must not decrease".into());
        }
    }
    if points.iter().any(|p| p.duty < 20) {
        return Err("fan curve duty below 20%".into());
    }
    Ok(())
}

fn round_ties_even(value: f64) -> f64 {
    value.round_ties_even()
}

fn now_ms() -> u64 {
    // Monotonic process-relative milliseconds are sufficient for sample freshness.
    static START: std::sync::OnceLock<Instant> = std::sync::OnceLock::new();
    let start = START.get_or_init(Instant::now);
    start.elapsed().as_millis().min(u64::MAX as u128) as u64
}

#[cfg(test)]
mod tests {
    use super::*;

    fn default_points() -> Vec<FanCurvePoint> {
        fan_curve::default_points().to_vec()
    }

    fn parse(manual_mask: i32, curves: &str) -> Result<ScheduleConfig, String> {
        FanScheduler::parse_config(0, manual_mask, 1, false, 0, 1, "Test CPU", curves)
    }

    #[test]
    fn config_parser_accepts_sorted_curves_and_rejects_bad_input() {
        let points = default_points();
        let encoded = points.iter().map(|p| format!("{}/{}", p.temperature, p.duty)).collect::<Vec<_>>().join(",");
        let config = parse(3, &format!("1:{0};0:{0}", encoded)).unwrap();
        assert_eq!(config.manual_mask, 3);
        assert_eq!(config.curves.len(), 2);
        assert_eq!(config.curves[0].0, 0);
        assert_eq!(config.curves[1].0, 1);
        assert!(parse(0, "").is_err());
        assert!(parse(3, &format!("0:{}", encoded)).is_err());
        assert!(parse(1, &format!("0:{},1:{}", encoded, encoded)).is_err());
        assert!(parse(1, &format!("0:{}", encoded.replace("35/20", "35/10"))).is_err());
        assert!(FanScheduler::parse_config(0, 1, 4, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        // A local offset only makes sense on the C1-only software schedule.
        assert!(FanScheduler::parse_config(0, 1, 1, false, 10, 1, "CPU", &format!("0:{}", encoded)).is_err());
        assert!(FanScheduler::parse_config(0, 1, 1, true, 10, 1, "CPU", &format!("0:{}", encoded)).is_ok());
        // The curve point count must match the detected legacy/modern layout.
        assert!(FanScheduler::parse_config(1, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        assert!(FanScheduler::parse_config(3, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        assert!(FanScheduler::parse_config(32, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_ok());
        assert!(FanScheduler::parse_config(36, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded))
            .unwrap()
            .cpu_direct_supported);
        assert!(FanScheduler::parse_config(64, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        let both = format!("0:{0};1:{0}", encoded);
        assert!(FanScheduler::parse_config(66, 3, 1, true, 0, 1, "CPU", &both).is_ok());
        assert!(FanScheduler::parse_config(66, 3, 1, false, 0, 1, "CPU", &both).is_err());
        assert!(FanScheduler::parse_config(66, 1, 1, true, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        assert!(FanScheduler::parse_config(128, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded))
            .unwrap()
            .cross_fan_assist);
        assert!(FanScheduler::parse_config(256, 1, 1, false, 0, 1, "CPU", &format!("0:{}", encoded)).is_err());
        let legacy = "0/30,50/40,70/70,90/100";
        assert!(FanScheduler::parse_config(1, 1, 1, false, 0, 1, "CPU", &format!("0:{}", legacy)).is_ok());
        assert!(FanScheduler::parse_config(0, 1, 1, false, 0, 1, "CPU", &format!("0:{}", legacy)).is_err());
        // More than ten points or an extra 11th curve point must be rejected.
        let extra = format!("{} ,100/100", encoded);
        assert!(parse(1, &format!("0:{}", extra)).is_err());
    }

    #[test]
    fn release_guard_protects_newer_non_custom_modes() {
        assert!(should_release_for_mode(None));
        assert!(should_release_for_mode(Some(FAN_MODE_CUSTOM)));
        assert!(!should_release_for_mode(Some(0)));
        assert!(!should_release_for_mode(Some(1)));
        assert!(!should_release_for_mode(Some(2)));
        assert!(!should_release_for_mode(Some(5)));
    }

    #[test]
    fn legacy_curve_interpolates_and_skips_zero_endpoints() {
        let points = [
            FanCurvePoint { temperature: 0, duty: 30 },
            FanCurvePoint { temperature: 50, duty: 40 },
            FanCurvePoint { temperature: 70, duty: 70 },
            FanCurvePoint { temperature: 90, duty: 100 },
        ];
        assert!((evaluate_legacy_linear(&points, 60.0) - 55.0).abs() < 1e-9);
        assert!((evaluate_legacy_linear(&points, 10.0) - 40.0).abs() < 1e-9);
        assert_eq!(evaluate_legacy_linear(&points, 100.0), 100.0);
    }

    #[test]
    fn rules_guard_missing_gpu_and_apply_offset() {
        let points = default_points();
        let config = ScheduleConfig {
            is_legacy: false,
            is_software_only: false,
            is_integer_fan: false,
            cross_fan_assist: true,
            has_discrete_gpu: true,
            has_nvidia_gpu: true,
            has_pawnio: true,
            cpu_direct_supported: true,
            manual_mask: 3,
            power_mode: 1,
            software: false,
            offset: 10,
            cpu_vendor: 1,
            cpu_name: "Test CPU".into(),
            curves: vec![(0, points.clone()), (1, points)],
        };
        let mut rules = Rules::create(&config).unwrap();
        let status = FanStatusData {
            cpu_temp_c: 50,
            gpu_temp_c: -1,
            gpu2_temp_c: -1,
            sys_temp_c: 45,
            ..Default::default()
        };
        let duties = rules.evaluate(&status, false, 1_000, 10, true, Some(50.0), false).unwrap();
        assert_eq!(duties.len(), 2);
        assert_eq!(duties[1], 100, "awake GPU without a usable reading must force full duty");
        assert!(duties[0] >= 30 && duties[0] <= 100, "offset must raise the CPU curve duty");
        // Missing CPU sensor (not guarded by the GPU fallback) returns None.
        let mut broken = status;
        broken.cpu_temp_c = -1;
        let mut second = Rules::create(&config).unwrap();
        assert!(second.evaluate(&broken, false, 2_000, 0, true, None, true).is_none());
    }

    #[test]
    fn cross_fan_assist_boosts_secondary_fan_above_threshold() {
        let mut duties = [100, 30];
        apply_cross_fan_assist(&mut duties, 85.0);
        assert_eq!(duties, [100, 90]);

        let mut quiet = [45, 25];
        apply_cross_fan_assist(&mut quiet, 60.0);
        assert_eq!(quiet, [45, 25]);

        let mut warm = [65, 25];
        apply_cross_fan_assist(&mut warm, 82.0);
        assert_eq!(warm, [65, 55]);

        let mut single = [100];
        apply_cross_fan_assist(&mut single, 90.0);
        assert_eq!(single, [100]);
    }

    #[test]
    fn zero_report_and_freshness_follow_managed_rules() {
        let mut info = vec![0u8; 52];
        info[12] = 2;
        info[50] = 0;
        assert!(is_zero_report(&info, 3));
        assert!(!is_zero_report(&info, 1));
        info[14] = 4;
        assert!(!is_zero_report(&info, 3));
        assert!(Rules::is_fresh(1_000, 4_999));
        assert!(!Rules::is_fresh(1_000, 5_000));
        assert!(!Rules::is_fresh(1_000, 999));
    }

    #[test]
    fn idle_status_reports_default_schedule_fields() {
        let status = FanScheduler::new().status();
        assert!(!status.active);
        assert_eq!(status.current_duty, -1);
        assert_eq!(status.power_mode, -1);
        assert!(!status.software);
        assert_eq!(status.manual_mask, 0);
        assert!(!status.release_pending);
    }
}
