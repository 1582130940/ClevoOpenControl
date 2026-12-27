// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Minimal read-only NVML telemetry for the core service's background tray snapshot.
//! The DLL is loaded only from fixed system/driver directories and only temperature and
//! power usage are queried; no process spawning and no limit writes.

use std::ffi::c_void;
use std::path::PathBuf;
use std::sync::Mutex;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::FreeLibrary;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};
use windows_sys::Win32::System::SystemInformation::GetSystemDirectoryW;

use crate::settings::wide;

const RETRY_AFTER: Duration = Duration::from_secs(30);
const CACHE_LIFETIME: Duration = Duration::from_millis(1000);

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NvmlSample {
    pub temp_c: Option<f64>,
    pub power_w: Option<f64>,
}

impl NvmlSample {
    pub fn has_any(&self) -> bool {
        self.temp_c.is_some() || self.power_w.is_some()
    }
}

type InitFn = unsafe extern "C" fn() -> i32;
type ShutdownFn = unsafe extern "C" fn() -> i32;
type GetHandleFn = unsafe extern "C" fn(u32, *mut *mut c_void) -> i32;
type GetTemperatureFn = unsafe extern "C" fn(*mut c_void, u32, *mut u32) -> i32;
type GetPowerUsageFn = unsafe extern "C" fn(*mut c_void, *mut u32) -> i32;

struct Funcs {
    init: InitFn,
    shutdown: Option<ShutdownFn>,
    get_handle: GetHandleFn,
    get_temperature: Option<GetTemperatureFn>,
    get_power_usage: Option<GetPowerUsageFn>,
}

struct State {
    module: usize,
    funcs: Option<Funcs>,
    initialized: bool,
    next_attempt: Instant,
    cached: Option<(Instant, NvmlSample)>,
}

pub struct NvmlClient {
    state: Mutex<State>,
}

impl NvmlClient {
    pub fn new() -> Self {
        Self {
            state: Mutex::new(State {
                module: 0,
                funcs: None,
                initialized: false,
                next_attempt: Instant::now(),
                cached: None,
            }),
        }
    }

    pub fn invalidate(&self) {
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        state.cached = None;
    }

    pub fn sample(&self) -> Option<NvmlSample> {
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if let Some((at, sample)) = state.cached {
            if at.elapsed() < CACHE_LIFETIME {
                return sample.has_any().then_some(sample);
            }
        }
        if !state.initialized && Instant::now() < state.next_attempt {
            return None;
        }
        if !ensure_initialized(&mut state) {
            state.cached = Some((Instant::now(), NvmlSample::default()));
            return None;
        }
        let Some(funcs) = state.funcs.as_ref() else { return None; };
        let mut sample = NvmlSample::default();
        let mut device: *mut c_void = std::ptr::null_mut();
        let ok = unsafe { (funcs.get_handle)(0, &mut device) } == 0 && !device.is_null();
        if ok {
            if let Some(get_temperature) = funcs.get_temperature {
                let mut temp = 0u32;
                if unsafe { get_temperature(device, 0, &mut temp) } == 0 && temp > 0 && temp < 150 {
                    sample.temp_c = Some(temp as f64);
                }
            }
            if let Some(get_power_usage) = funcs.get_power_usage {
                let mut milliwatts = 0u32;
                if unsafe { get_power_usage(device, &mut milliwatts) } == 0 {
                    sample.power_w = Some(milliwatts as f64 / 1000.0);
                }
            }
        }
        state.cached = Some((Instant::now(), sample));
        sample.has_any().then_some(sample)
    }
}

impl Drop for NvmlClient {
    fn drop(&mut self) {
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if let Some(funcs) = state.funcs.as_ref() {
            if state.initialized {
                if let Some(shutdown) = funcs.shutdown {
                    unsafe { shutdown() };
                }
            }
        }
        if state.module != 0 {
            unsafe { FreeLibrary(state.module as *mut c_void) };
            state.module = 0;
        }
    }
}

fn ensure_initialized(state: &mut State) -> bool {
    if state.initialized && state.funcs.is_some() {
        return true;
    }
    if Instant::now() < state.next_attempt {
        return false;
    }
    state.next_attempt = Instant::now() + RETRY_AFTER;
    let Some(path) = resolve_nvml_path() else { return false; };
    let wide_path = wide(&path.to_string_lossy());
    let module = unsafe { LoadLibraryW(wide_path.as_ptr()) };
    if module.is_null() {
        return false;
    }
    let funcs = unsafe { bind(module) };
    let Some(funcs) = funcs else {
        unsafe { FreeLibrary(module) };
        return false;
    };
    if unsafe { (funcs.init)() } != 0 {
        if let Some(shutdown) = funcs.shutdown {
            unsafe { shutdown() };
        }
        unsafe { FreeLibrary(module) };
        return false;
    }
    state.module = module as usize;
    state.funcs = Some(funcs);
    state.initialized = true;
    true
}

unsafe fn bind(module: *mut c_void) -> Option<Funcs> {
    let init = symbol::<InitFn>(module, &["nvmlInit_v2\0", "nvmlInit\0"])?;
    let shutdown = symbol::<ShutdownFn>(module, &["nvmlShutdown\0"]);
    let get_handle = symbol::<GetHandleFn>(module, &["nvmlDeviceGetHandleByIndex_v2\0", "nvmlDeviceGetHandleByIndex\0"])?;
    let get_temperature = symbol::<GetTemperatureFn>(module, &["nvmlDeviceGetTemperature\0"]);
    let get_power_usage = symbol::<GetPowerUsageFn>(module, &["nvmlDeviceGetPowerUsage\0"]);
    Some(Funcs {
        init,
        shutdown,
        get_handle,
        get_temperature,
        get_power_usage,
    })
}

unsafe fn symbol<T: Copy>(module: *mut c_void, names: &[&str]) -> Option<T> {
    for name in names {
        let address = GetProcAddress(module, name.as_ptr() as *const u8);
        if let Some(address) = address {
            return Some(std::mem::transmute_copy(&address));
        }
    }
    None
}

fn resolve_nvml_path() -> Option<PathBuf> {
    let mut buffer = [0u16; 260];
    let length = unsafe { GetSystemDirectoryW(buffer.as_mut_ptr(), buffer.len() as u32) } as usize;
    if length > 0 && length < buffer.len() {
        let sysdir = String::from_utf16(&buffer[..length]).ok()?;
        let candidate = PathBuf::from(sysdir).join("nvml.dll");
        if candidate.is_file() {
            return Some(candidate);
        }
    }
    let fallback = PathBuf::from(r"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll");
    fallback.is_file().then_some(fallback)
}

