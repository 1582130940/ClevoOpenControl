// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! DCHU transport owned by the COC Core Service.
//!
//! The vendor DLL is loaded only inside this process. The managed UI sends raw read/write
//! requests over the user-session named pipe; command allow-lists, packet range checks and
//! payload validation run here (using the same Rust rule tables as the managed layer)
//! before any DLL export is called.

use std::collections::VecDeque;
use std::path::Path;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::{FreeLibrary, HMODULE};
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

use crate::acpi_bridge::AcpiBridge;
use crate::settings::wide;

const SCRATCH_SIZE: usize = 4096;
const PACKET_SIZE: usize = 256;

type GetIntegerFn = unsafe extern "system" fn(i32, *mut i32) -> i32;
type GetBufferFn = unsafe extern "system" fn(i32, *mut u8) -> i32;
type ReadSettingsFn = unsafe extern "system" fn(i32, i32, i32, *mut u8) -> i32;
type WriteSettingsFn = unsafe extern "system" fn(i32, i32, i32, *const u8) -> i32;
type SetDataFn = unsafe extern "system" fn(i32, *const u8, i32) -> i32;
type SetDataExFn = unsafe extern "system" fn(i32, *mut u8, i32, *mut u8) -> i32;

#[derive(Clone, Copy)]
struct Funcs {
    get_integer: GetIntegerFn,
    get_buffer: GetBufferFn,
    read_settings: ReadSettingsFn,
    write_settings: WriteSettingsFn,
    set_data: SetDataFn,
    set_data_ex: Option<SetDataExFn>,
}

#[derive(Clone)]
enum Transport {
    Direct(Arc<AcpiBridge>),
    Dll(Funcs),
}

struct DchuState {
    module: usize,
    path: String,
    transport: Option<Transport>,
    attempted: bool,
    retry_after: Instant,
}

const FENCE_WINDOW: Duration = Duration::from_secs(10);
const MAX_COMMAND_WRITES: usize = 200;
const MAX_COMMAND_READS: usize = 1200;
const MAX_APP_WRITES: usize = 600;
const COMMAND_WRITE_COOLDOWN: Duration = Duration::from_secs(2);
const COMMAND_READ_COOLDOWN: Duration = Duration::from_secs(1);
const APP_WRITE_COOLDOWN: Duration = Duration::from_secs(1);

struct Fence {
    command_writes: VecDeque<Instant>,
    command_reads: VecDeque<Instant>,
    app_writes: VecDeque<Instant>,
    command_write_blocked_until: Option<Instant>,
    command_read_blocked_until: Option<Instant>,
    app_write_blocked_until: Option<Instant>,
}

impl Fence {
    fn new() -> Self {
        Self {
            command_writes: VecDeque::new(),
            command_reads: VecDeque::new(),
            app_writes: VecDeque::new(),
            command_write_blocked_until: None,
            command_read_blocked_until: None,
            app_write_blocked_until: None,
        }
    }

    fn allow(queue: &mut VecDeque<Instant>, blocked_until: &mut Option<Instant>, max: usize, cooldown: Duration, now: Instant) -> bool {
        if let Some(until) = *blocked_until {
            if now < until {
                return false;
            }
            *blocked_until = None;
        }
        while let Some(front) = queue.front() {
            if now.duration_since(*front) >= FENCE_WINDOW {
                queue.pop_front();
            } else {
                break;
            }
        }
        if queue.len() >= max {
            *blocked_until = Some(now + cooldown);
            return false;
        }
        queue.push_back(now);
        true
    }

    fn command_write(&mut self) -> bool {
        Self::allow(&mut self.command_writes, &mut self.command_write_blocked_until, MAX_COMMAND_WRITES, COMMAND_WRITE_COOLDOWN, Instant::now())
    }

    fn command_read(&mut self) -> bool {
        Self::allow(&mut self.command_reads, &mut self.command_read_blocked_until, MAX_COMMAND_READS, COMMAND_READ_COOLDOWN, Instant::now())
    }

    fn app_write(&mut self) -> bool {
        Self::allow(&mut self.app_writes, &mut self.app_write_blocked_until, MAX_APP_WRITES, APP_WRITE_COOLDOWN, Instant::now())
    }
}

pub struct Dchu {
    app_dir: String,
    safe_mode: bool,
    state: Mutex<DchuState>,
    fence: Mutex<Fence>,
    call_gate: Mutex<()>,
    manual_fan_mask: AtomicU32,
}

pub struct DchuInfo {
    pub loaded: bool,
    pub has_package: bool,
    pub path: String,
}

impl Dchu {
    pub fn new(app_dir: String, safe_mode: bool) -> Self {
        Self {
            app_dir,
            safe_mode,
            state: Mutex::new(DchuState {
                module: 0,
                path: String::new(),
                transport: None,
                attempted: false,
                retry_after: Instant::now(),
            }),
            fence: Mutex::new(Fence::new()),
            call_gate: Mutex::new(()),
            manual_fan_mask: AtomicU32::new(0),
        }
    }

    pub fn info(&self) -> DchuInfo {
        if self.safe_mode {
            return DchuInfo { loaded: false, has_package: false, path: String::new() };
        }
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let loaded = ensure_loaded(&self.app_dir, &mut state);
        match &state.transport {
            Some(Transport::Direct(_)) if loaded => DchuInfo {
                loaded: true,
                has_package: true,
                path: state.path.clone(),
            },
            Some(Transport::Dll(funcs)) if loaded => DchuInfo {
                loaded: true,
                has_package: funcs.set_data_ex.is_some(),
                path: state.path.clone(),
            },
            _ => DchuInfo { loaded: false, has_package: false, path: String::new() },
        }
    }

    pub fn get_integer(&self, cmd: i32, initial: i32) -> Result<(i32, i32), &'static str> {
        if !coc_protocol::is_allowed_get_integer(cmd) {
            return Err("denied");
        }
        self.allow_read()?;
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        match transport {
            Transport::Direct(bridge) => Ok(bridge.get_integer(cmd).unwrap_or((0, initial))),
            Transport::Dll(funcs) => {
                let mut value = initial;
                let status = unsafe { (funcs.get_integer)(cmd, &mut value) };
                Ok((status, value))
            }
        }
    }

    pub fn get_buffer(&self, cmd: i32) -> Result<(i32, Vec<u8>), &'static str> {
        if !coc_protocol::is_allowed_get_buffer(cmd) {
            return Err("denied");
        }
        self.allow_read()?;
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let mut scratch = reset_scratch();
        let status = match transport {
            Transport::Direct(bridge) => bridge.get_buffer(cmd, &mut scratch).unwrap_or(0),
            Transport::Dll(funcs) => unsafe { (funcs.get_buffer)(cmd, scratch.as_mut_ptr()) },
        };
        Ok((status, scratch))
    }

    pub fn read_settings(&self, page: i32, offset: i32, length: i32) -> Result<(i32, Vec<u8>), &'static str> {
        if !coc_protocol::validate_app_range(page, offset, length) {
            return Err("range");
        }
        self.allow_read()?;
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let mut scratch = reset_scratch();
        let status = match transport {
            Transport::Direct(bridge) => bridge.read_settings(page, offset, length, &mut scratch).unwrap_or(0),
            Transport::Dll(funcs) => unsafe { (funcs.read_settings)(page, offset, length, scratch.as_mut_ptr()) },
        };
        Ok((status, scratch))
    }

    pub fn write_settings(&self, page: i32, offset: i32, length: i32, payload: &[u8]) -> Result<i32, &'static str> {
        if !coc_protocol::validate_app_range(page, offset, length) {
            return Err("range");
        }
        if length <= 0 || length as usize != payload.len() || payload.len() > PACKET_SIZE {
            return Err("payload");
        }
        self.allow_app_write()?;
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let status = match transport {
            Transport::Direct(bridge) => bridge.write_settings(page, offset, payload).unwrap_or(0),
            Transport::Dll(funcs) => unsafe { (funcs.write_settings)(page, offset, length, payload.as_ptr()) },
        };
        Ok(status)
    }

    pub fn set_data(&self, cmd: i32, payload: &[u8], length: i32) -> Result<i32, &'static str> {
        if length <= 0 || length as usize != payload.len() || !coc_protocol::validate_set_data(cmd, payload, length) {
            return Err("denied");
        }
        self.allow_write()?;
        self.set_data_unthrottled(cmd, payload, length)
    }

    fn set_data_unthrottled(&self, cmd: i32, payload: &[u8], length: i32) -> Result<i32, &'static str> {
        if length <= 0 || length as usize != payload.len() || !coc_protocol::validate_set_data(cmd, payload, length) {
            return Err("denied");
        }
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let status = match transport {
            Transport::Direct(bridge) => bridge.set_data(cmd, payload).unwrap_or(0),
            Transport::Dll(funcs) => unsafe { (funcs.set_data)(cmd, payload.as_ptr(), length) },
        };
        if status > 0 {
            self.track_manual_fan_write(cmd, payload);
        }
        Ok(status)
    }

    pub fn set_data_ex(&self, cmd: i32, payload: &[u8], length: i32) -> Result<(i32, Vec<u8>), &'static str> {
        if cmd != 4 || length != PACKET_SIZE as i32 || payload.len() != PACKET_SIZE {
            return Err("denied");
        }
        if payload[0] == 0
            || !coc_protocol::is_allowed_package(payload[0] as i32)
            || !coc_protocol::validate_package_input(payload[0] as i32, Some(payload))
        {
            return Err("denied");
        }
        if coc_protocol::is_mutating_package(payload[0] as i32) {
            self.allow_write()?;
        } else {
            self.allow_read()?;
        }
        let transport = self.ensure_transport()?;
        let _call = self.call_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let mut scratch = reset_scratch();
        let status = match transport {
            Transport::Direct(bridge) => bridge.set_data_ex(cmd, payload, &mut scratch).unwrap_or(0),
            Transport::Dll(funcs) => {
                let Some(set_data_ex) = funcs.set_data_ex else {
                    return Err("no_package_channel");
                };
                let mut input = [0u8; PACKET_SIZE];
                input.copy_from_slice(&payload[..PACKET_SIZE]);
                unsafe { set_data_ex(cmd, input.as_mut_ptr(), PACKET_SIZE as i32, scratch.as_mut_ptr()) }
            }
        };
        Ok((status, scratch))
    }

    pub fn manual_fan_mask(&self) -> u32 {
        self.manual_fan_mask.load(Ordering::Relaxed)
    }

    /// Releases any tracked manual fan duty channels back to EC automatic control via `0x69`,
    /// bypassing the rate-limit fence so safety-critical release on crash/suspend/shutdown
    /// cannot be blocked. Returns `(mask, succeeded)`.
    pub fn restore_manual_fans(&self) -> (u32, bool) {
        let mask = self.manual_fan_mask.load(Ordering::Relaxed) & 0x0F;
        if mask == 0 {
            return (0, true);
        }
        let payload = [mask as u8, 0, 0, 0];
        for attempt in 0..3u64 {
            if attempt > 0 {
                std::thread::sleep(Duration::from_millis(25 * attempt));
            }
            if let Ok(status) = self.set_data_unthrottled(0x69, &payload, 4) {
                if status > 0 {
                    self.manual_fan_mask.fetch_and(!mask, Ordering::Relaxed);
                    return (mask, true);
                }
            }
        }
        (mask, false)
    }

    fn track_manual_fan_write(&self, cmd: i32, payload: &[u8]) {
        match cmd {
            // PK04(1)/0xC1 manual fan duty write for 1-based channel slot in payload[1].
            4 if payload.len() >= 7 && payload[0] == 1 && (1..=4).contains(&payload[1]) && payload[6] == 0xC1 => {
                let bit = 1u32 << (payload[1] - 1);
                self.manual_fan_mask.fetch_or(bit, Ordering::Relaxed);
            }
            // Legacy integer fan duty write (0x68) takes manual control of channels 1..3.
            0x68 => {
                self.manual_fan_mask.fetch_or(0x0F, Ordering::Relaxed);
            }
            // Explicit release to automatic firmware control (0x69).
            0x69 if !payload.is_empty() => {
                let cleared = (payload[0] as u32) & 0x0F;
                self.manual_fan_mask.fetch_and(!cleared, Ordering::Relaxed);
            }
            // Any non-Custom fan mode switch (Auto=0, Max=1, Silent=2, MaxQ=5) hands control
            // back to EC firmware so the disconnect watchdog must not override it later.
            121 if payload.len() >= 4 && payload[3] == 1 && matches!(payload[0], 0 | 1 | 2 | 5) => {
                self.manual_fan_mask.store(0, Ordering::Relaxed);
            }
            _ => {}
        }
    }

    fn allow_read(&self) -> Result<(), &'static str> {
        let mut fence = self.fence.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if fence.command_read() { Ok(()) } else { Err("fence") }
    }

    fn allow_write(&self) -> Result<(), &'static str> {
        let mut fence = self.fence.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if fence.command_write() { Ok(()) } else { Err("fence") }
    }

    fn allow_app_write(&self) -> Result<(), &'static str> {
        let mut fence = self.fence.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if fence.app_write() { Ok(()) } else { Err("fence") }
    }

    fn ensure_transport(&self) -> Result<Transport, &'static str> {
        if self.safe_mode {
            return Err("safe_mode");
        }
        let mut state = self.state.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if !ensure_loaded(&self.app_dir, &mut state) {
            return Err("not_loaded");
        }
        state.transport.clone().ok_or("not_loaded")
    }
}

fn reset_scratch() -> Vec<u8> {
    let mut scratch = vec![0xA5u8; SCRATCH_SIZE];
    scratch[PACKET_SIZE] = 0x5A;
    scratch
}

fn ensure_loaded(app_dir: &str, state: &mut DchuState) -> bool {
    if state.transport.is_some() {
        return true;
    }
    if state.attempted && Instant::now() < state.retry_after {
        return false;
    }
    state.attempted = true;
    // Prefer direct AcpiBridge.sys IOCTL (0x322400 / 0x32240C) to avoid InsydeDCHU.dll's
    // off-by-one trailing write and handle/heap leaks; fall back to bundled DLL if absent.
    if let Some(bridge) = AcpiBridge::try_discover() {
        state.path = "AcpiBridge IOCTL (direct)".to_string();
        state.transport = Some(Transport::Direct(Arc::new(bridge)));
        return true;
    }
    let candidates = [
        Path::new(app_dir).join("DCHU").join("InsydeDCHU.dll"),
        Path::new(app_dir).join("InsydeDCHU.dll"),
        Path::new(app_dir).join("Native").join("InsydeDCHU.dll"),
    ];
    for candidate in candidates {
        if !candidate.is_file() {
            continue;
        }
        let path_text = candidate.to_string_lossy().into_owned();
        let wide_path = wide(&path_text);
        let module = unsafe { LoadLibraryW(wide_path.as_ptr()) };
        if module.is_null() {
            continue;
        }
        let funcs = unsafe {
            let Some(get_integer) = export_fn::<GetIntegerFn>(module, b"GetDCHU_Data_Integer\0") else { FreeLibrary(module); continue; };
            let Some(get_buffer) = export_fn::<GetBufferFn>(module, b"GetDCHU_Data_Buffer\0") else { FreeLibrary(module); continue; };
            let Some(read_settings) = export_fn::<ReadSettingsFn>(module, b"ReadAppSettings\0") else { FreeLibrary(module); continue; };
            let Some(write_settings) = export_fn::<WriteSettingsFn>(module, b"WriteAppSettings\0") else { FreeLibrary(module); continue; };
            let Some(set_data) = export_fn::<SetDataFn>(module, b"SetDCHU_Data\0") else { FreeLibrary(module); continue; };
            let set_data_ex = export_fn::<SetDataExFn>(module, b"SetDCHU_DataEx\0");
            Funcs { get_integer, get_buffer, read_settings, write_settings, set_data, set_data_ex }
        };
        state.module = module as usize;
        state.path = path_text;
        state.transport = Some(Transport::Dll(funcs));
        return true;
    }
    state.retry_after = Instant::now() + Duration::from_secs(5);
    false
}

unsafe fn export_fn<T: Copy>(module: HMODULE, name: &[u8]) -> Option<T> {
    let address = GetProcAddress(module, name.as_ptr())?;
    Some(std::mem::transmute_copy(&address))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fence_allows_up_to_limit_then_blocks() {
        let now = Instant::now();
        let mut queue = VecDeque::new();
        let mut blocked = None;
        for _ in 0..3 {
            assert!(Fence::allow(&mut queue, &mut blocked, 3, Duration::from_secs(2), now));
        }
        assert!(!Fence::allow(&mut queue, &mut blocked, 3, Duration::from_secs(2), now));
        assert!(blocked.is_some());
        assert!(!Fence::allow(&mut queue, &mut blocked, 3, Duration::from_secs(2), now + Duration::from_secs(1)));
        assert!(Fence::allow(&mut queue, &mut blocked, 3, Duration::from_secs(2), now + Duration::from_secs(11)));
    }
}
