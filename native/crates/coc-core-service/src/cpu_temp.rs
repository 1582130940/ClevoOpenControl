// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Direct CPU package temperature owned by the COC Core Service.
//!
//! Intel uses the signed PawnIO IntelMSR module (MSR 0x1B1/0x19C with the 0x1A2 target),
//! AMD family 17h-1Ah uses the read-only AMDFamily17 module (SMN 0x00059800) under the
//! shared `Global\Access_PCI` mutex. Both paths are read-only and cached briefly like the
//! managed `HardwareService` did (`CpuFastMs`/`FanFailureMs` = 250 ms).

use std::sync::Mutex;
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::{CloseHandle, HANDLE, WAIT_ABANDONED, WAIT_OBJECT_0};
use windows_sys::Win32::System::Threading::{CreateMutexW, ReleaseMutex, WaitForSingleObject};

use crate::pawnio::PawnIo;
use crate::settings::wide;

const MSR_THERM_STATUS: u32 = 0x19C;
const MSR_TEMP_TARGET: u32 = 0x1A2;
const MSR_PACKAGE_THERM_STATUS: u32 = 0x1B1;
const MSR_RAPL_POWER_UNIT: u32 = 0x606;
const MSR_RAPL_PKG_ENERGY: u32 = 0x611;
const AMD_MSR_PWR_UNIT: u32 = 0xC0010299;
const AMD_MSR_PKG_ENERGY: u32 = 0xC001029B;
const MAX_CPU_PACKAGE_POWER_W: f64 = 500.0;
const F17H_M01H_THM_TCON_CUR_TMP: u32 = 0x0005_9800;
const TEMP_OFFSET_FLAG: u32 = 1 << 19;
const CACHE_LIFETIME: Duration = Duration::from_millis(250);
const MODULE_RETRY: Duration = Duration::from_secs(5);

pub const VENDOR_INTEL: i32 = 1;
pub const VENDOR_AMD: i32 = 2;

struct CachedSample {
    vendor: i32,
    name: String,
    at: Instant,
    value: Option<f64>,
}

#[derive(Default)]
struct SamplerState {
    intel_session: Option<u32>,
    intel_retry_after: Option<Instant>,
    amd_session: Option<u32>,
    amd_retry_after: Option<Instant>,
    cached: Option<CachedSample>,
    power_baseline: Option<(Instant, f64)>,
    power_last_w: Option<(Instant, f64)>,
    power_cached: Option<(Instant, Option<f64>)>,
}

pub struct CpuTempSampler {
    state: Mutex<SamplerState>,
}

impl CpuTempSampler {
    pub fn new() -> Self {
        Self { state: Mutex::new(SamplerState::default()) }
    }

    pub fn sample(&self, pawnio: &PawnIo, vendor: i32, cpu_name: &str, direct_supported: bool) -> Option<f64> {
        if !direct_supported {
            return None;
        }
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let now = Instant::now();
        if let Some(cached) = &state.cached {
            if cached.vendor == vendor && cached.name == cpu_name && now.duration_since(cached.at) < CACHE_LIFETIME {
                return cached.value;
            }
        }
        let value = match vendor {
            VENDOR_INTEL => state
                .ensure_session(pawnio, vendor, now)
                .and_then(|session| read_intel_temperature(pawnio, session)),
            VENDOR_AMD => state
                .ensure_session(pawnio, vendor, now)
                .and_then(|session| read_amd_temperature(pawnio, session, cpu_name)),
            _ => None,
        };
        state.cached = Some(CachedSample {
            vendor,
            name: cpu_name.to_string(),
            at: now,
            value,
        });
        value
    }
}

impl CpuTempSampler {
    /// Average CPU package power from the RAPL energy counter. Returns None while the first
    /// sample establishes a baseline, matching the managed IntelMSR/AMD power readers.
    pub fn sample_power(&self, pawnio: &PawnIo, vendor: i32, cpu_name: &str, direct_supported: bool) -> Option<f64> {
        if !direct_supported {
            return None;
        }
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let now = Instant::now();
        if let Some((at, value)) = state.power_cached {
            if now.duration_since(at) < CACHE_LIFETIME {
                return value;
            }
        }
        let value = state.read_power(pawnio, vendor, cpu_name, now);
        state.power_cached = Some((now, value));
        value
    }
}

impl SamplerState {
    fn read_power(&mut self, pawnio: &PawnIo, vendor: i32, cpu_name: &str, now: Instant) -> Option<f64> {
        let (unit_msr, energy_msr) = match vendor {
            VENDOR_INTEL => (MSR_RAPL_POWER_UNIT, MSR_RAPL_PKG_ENERGY),
            VENDOR_AMD => (AMD_MSR_PWR_UNIT, AMD_MSR_PKG_ENERGY),
            _ => return None,
        };
        let session = self.ensure_session(pawnio, vendor, now)?;
        let unit = read_msr(pawnio, session, unit_msr)?;
        let exponent = ((unit >> 8) & 0x1F) as i32;
        if exponent > 24 {
            return None;
        }
        let unit_joules = 0.5_f64.powi(exponent);
        let energy = read_msr(pawnio, session, energy_msr)?;
        let counter = energy as u32;
        if counter == 0 && self.power_baseline.is_none() {
            return None;
        }
        let joules = counter as f64 * unit_joules;
        if let Some((last_at, last_joules)) = self.power_baseline {
            let seconds = now.duration_since(last_at).as_secs_f64();
            if seconds < 0.2 {
                return self.power_last_w.map(|(_, watts)| watts);
            }
            self.power_baseline = Some((now, joules));
            let watts = power_watts(last_joules, joules, seconds, unit_joules)?;
            self.power_last_w = Some((now, watts));
            return Some(watts);
        }
        self.power_baseline = Some((now, joules));
        // CPU-name offsets only apply to temperature decoding.
        let _ = cpu_name;
        None
    }

    fn ensure_session(&mut self, pawnio: &PawnIo, vendor: i32, now: Instant) -> Option<u32> {
        let (session, retry_after, module) = if vendor == VENDOR_INTEL {
            (&mut self.intel_session, &mut self.intel_retry_after, "IntelMSR.bin")
        } else {
            (&mut self.amd_session, &mut self.amd_retry_after, "AMDFamily17.bin")
        };
        if let Some(id) = *session {
            return Some(id);
        }
        if let Some(at) = *retry_after {
            if now < at {
                return None;
            }
        }
        match pawnio.load(module) {
            Ok(id) => {
                *session = Some(id);
                *retry_after = None;
                Some(id)
            }
            Err(_) => {
                *retry_after = Some(now + MODULE_RETRY);
                None
            }
        }
    }
}

fn read_msr(pawnio: &PawnIo, session: u32, msr: u32) -> Option<u64> {
    let output = pawnio
        .execute(session, "ioctl_read_msr", &(msr as u64).to_le_bytes(), 1)
        .ok()?;
    if output.len() < 8 {
        return None;
    }
    let mut bytes = [0u8; 8];
    bytes.copy_from_slice(&output[..8]);
    let value = u64::from_le_bytes(bytes);
    if value == u64::MAX {
        None
    } else {
        Some(value)
    }
}

fn read_smn(pawnio: &PawnIo, session: u32, offset: u32) -> Option<u32> {
    let mutex = acquire_pci_mutex();
    let locked = match mutex {
        Some(handle) => {
            let wait = unsafe { WaitForSingleObject(handle, 2000) };
            if wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED {
                unsafe { CloseHandle(handle) };
                return None;
            }
            true
        }
        None => false,
    };
    let output = pawnio
        .execute(session, "ioctl_read_smn", &(offset as u64).to_le_bytes(), 1)
        .ok()
        .and_then(|bytes| {
            if bytes.len() < 4 {
                return None;
            }
            Some(u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]))
        });
    if let Some(handle) = mutex {
        if locked {
            unsafe { ReleaseMutex(handle) };
        }
        unsafe { CloseHandle(handle) };
    }
    output
}

/// Average package power from two 32-bit RAPL energy counter readings, handling counter wrap.
fn power_watts(previous_joules: f64, current_joules: f64, seconds: f64, unit_joules: f64) -> Option<f64> {
    if !seconds.is_finite() || seconds <= 0.0 || !unit_joules.is_finite() || unit_joules <= 0.0 {
        return None;
    }
    let mut delta = current_joules - previous_joules;
    if delta < 0.0 {
        delta += 2.0_f64.powi(32) * unit_joules;
    }
    let watts = delta / seconds;
    if watts.is_finite() && (0.0..MAX_CPU_PACKAGE_POWER_W).contains(&watts) {
        Some(watts)
    } else {
        None
    }
}

fn acquire_pci_mutex() -> Option<HANDLE> {
    let global = wide("Global\\Access_PCI");
    let handle = unsafe { CreateMutexW(std::ptr::null(), 0, global.as_ptr()) };
    if !handle.is_null() {
        return Some(handle);
    }
    let fallback = wide("Access_PCI");
    let handle = unsafe { CreateMutexW(std::ptr::null(), 0, fallback.as_ptr()) };
    if handle.is_null() {
        None
    } else {
        Some(handle)
    }
}

fn read_intel_temperature(pawnio: &PawnIo, session: u32) -> Option<f64> {
    let target = read_msr(pawnio, session, MSR_TEMP_TARGET);
    let package_status = read_msr(pawnio, session, MSR_PACKAGE_THERM_STATUS);
    let therm_status = read_msr(pawnio, session, MSR_THERM_STATUS);
    intel_temperature(target, package_status, therm_status)
}

fn read_amd_temperature(pawnio: &PawnIo, session: u32, cpu_name: &str) -> Option<f64> {
    let raw = read_smn(pawnio, session, F17H_M01H_THM_TCON_CUR_TMP)?;
    amd_temperature(raw, cpu_name)
}

/// Intel thermal status decoding: temperature = TjMax (MSR 0x1A2) minus digital readout
/// from package (0x1B1) or core (0x19C) thermal status. Invalid reads return `None`.
pub fn intel_temperature(target_msr: Option<u64>, package_status: Option<u64>, therm_status: Option<u64>) -> Option<f64> {
    let mut target = 100i32;
    if let Some(msr) = target_msr {
        let value = ((msr >> 16) & 0xFF) as i32;
        if (60..=125).contains(&value) {
            target = value;
        }
    }
    let mut readout = 0i32;
    let mut valid = false;
    if let Some(status) = package_status {
        if status & (1u64 << 31) != 0 {
            readout = ((status >> 16) & 0xFF) as i32;
            valid = readout > 0;
        }
    }
    if !valid {
        if let Some(status) = therm_status {
            if status & (1u64 << 31) != 0 {
                readout = ((status >> 16) & 0xFF) as i32;
                valid = readout > 0;
            }
        }
    }
    if !valid {
        return None;
    }
    let temp = (target - readout) as f64;
    if !(5.0..=115.0).contains(&temp) {
        return None;
    }
    Some(temp)
}

/// AMD family 17h/1Ah Tctl/Tdie decoding plus the board-name offsets used by COC.
pub fn amd_temperature(raw: u32, cpu_name: &str) -> Option<f64> {
    let mut value = ((raw >> 21) as f64) * 125.0 * 0.001;
    if raw & TEMP_OFFSET_FLAG != 0 {
        value -= 49.0;
    }
    let name = cpu_name.to_ascii_lowercase();
    if name.contains("1600x") || name.contains("1700x") || name.contains("1800x") {
        value -= 20.0;
    } else if name.contains("threadripper 19") || name.contains("threadripper 29") {
        value -= 27.0;
    } else if name.contains("2700x") {
        value -= 10.0;
    }
    if !value.is_finite() || value <= 5.0 || value >= 125.0 {
        return None;
    }
    Some(value)
}

#[cfg(test)]
mod tests {
    use super::*;

    const VALID_BIT: u64 = 1 << 31;

    #[test]
    fn intel_temperature_uses_package_status_first() {
        let target = 100u64 << 16;
        let pkg = VALID_BIT | (30u64 << 16);
        assert_eq!(intel_temperature(Some(target), Some(pkg), None), Some(70.0));
        // Invalid package status falls back to the core thermal status.
        let therm = VALID_BIT | (40u64 << 16);
        assert_eq!(intel_temperature(Some(target), Some(0), Some(therm)), Some(60.0));
        // Target MSR outside 60..=125 falls back to 100 C.
        assert_eq!(intel_temperature(Some(40u64 << 16), Some(pkg), None), Some(70.0));
        assert_eq!(intel_temperature(None, Some(pkg), None), Some(70.0));
        assert_eq!(intel_temperature(Some(target), Some(0), Some(0)), None);
        assert_eq!(intel_temperature(Some(target), Some(VALID_BIT), None), None);
    }

    #[test]
    fn intel_temperature_rejects_out_of_range() {
        let target = 100u64 << 16;
        let too_cold = VALID_BIT | (99u64 << 16);
        let zero_readout = VALID_BIT;
        let negative = VALID_BIT | (110u64 << 16);
        assert_eq!(intel_temperature(Some(target), Some(too_cold), None), None);
        assert_eq!(intel_temperature(Some(target), Some(zero_readout), None), None);
        assert_eq!(intel_temperature(Some(target), Some(negative), None), None);
    }

    #[test]
    fn power_watts_handles_counter_wrap_and_rejects_implausible() {
        let unit = 2.0_f64.powi(-15);
        // 32768 units * 1/32768 J = 1 J over one second = 1 W.
        assert!((power_watts(0.0, 1.0, 1.0, unit).unwrap() - 1.0).abs() < 1e-9);
        // 32-bit counter wrap: previous 2^32*unit - 1J, current 0 => delta = 1J.
        let full = 2.0_f64.powi(32) * unit;
        assert!((power_watts(full - 1.0, 0.0, 1.0, unit).unwrap() - 1.0).abs() < 1e-6);
        assert_eq!(power_watts(0.0, 1.0, 0.0, unit), None);
        assert_eq!(power_watts(0.0, 600.0, 1.0, unit), None);
    }

    #[test]
    fn amd_temperature_applies_offset_and_name_quirk() {
        // raw >> 21 = 0x300 -> 96.0 C; offset flag subtracts 49 -> 47.0 C
        let raw = (0x300u32 << 21) | TEMP_OFFSET_FLAG;
        assert_eq!(amd_temperature(raw, "AMD Ryzen 7 3700X"), Some(47.0));
        assert_eq!(amd_temperature(raw, "AMD Ryzen 7 1800X"), Some(27.0));
        let no_flag = 0x300u32 << 21;
        assert!((amd_temperature(no_flag, "AMD Ryzen 9 5900X").unwrap() - 96.0).abs() < 1e-9);
        assert_eq!(amd_temperature(0, "AMD Ryzen"), None);
    }
}
