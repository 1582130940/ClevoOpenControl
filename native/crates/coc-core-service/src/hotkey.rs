// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Clevo Fn hotkey event listener hosted by the COC Core Service.
//!
//! The listener opens the ACPI\CLV0001/CLV0002 event interface, enables firmware event
//! delivery through DCHU 0x46, and falls back to the classic OutLog event log. Hotkey
//! events are broadcast to UI event-stream subscribers; the listener keeps running while
//! the UI is closed or reconnecting.

use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use windows_sys::core::GUID;
use windows_sys::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_Device_Interface_ListW, CM_Get_Device_Interface_List_SizeW, CM_GET_DEVICE_INTERFACE_LIST_PRESENT,
    CR_SUCCESS,
};
use windows_sys::Win32::Foundation::{
    CloseHandle, GetLastError, ERROR_INSUFFICIENT_BUFFER, HANDLE, INVALID_HANDLE_VALUE, WAIT_OBJECT_0,
    WAIT_TIMEOUT,
};
use windows_sys::Win32::Storage::FileSystem::{CreateFileW, OPEN_EXISTING};
use windows_sys::Win32::System::EventLog::{
    CloseEventLog, GetNumberOfEventLogRecords, GetOldestEventLogRecord, NotifyChangeEventLog,
    OpenEventLogW, ReadEventLogW,
};
use windows_sys::Win32::System::IO::DeviceIoControl;
use windows_sys::Win32::System::Threading::{
    CreateEventW, ResetEvent, WaitForSingleObject,
};

use crate::settings::wide;
use crate::State;

const ACPI_INTERFACE_GUID: GUID = GUID {
    data1: 0x86994c74,
    data2: 0xad43,
    data3: 0x4812,
    data4: [0xb7, 0xe7, 0x0c, 0x42, 0x0b, 0x5c, 0x5f, 0xd7],
};
const REGISTER_EVENT_IOCTL: u32 = 0x322404;
const READ_EVENT_IOCTL: u32 = 0x322408;
const LOG_NAME: &str = "OutLog";
const LOG_SOURCE: &str = "PowerBIOSServer_Out";
const EVENT_LOG_SEEK_FORWARDS: u32 = 0x0006;
const REENABLE_INTERVAL_MS: u64 = 60_000;
const DIRECT_PUMP_TIMEOUT_MS: u32 = 30_000;
const MAX_ENABLE_ATTEMPTS: u32 = 3;
const MAX_LOG_BYTES: u32 = 1_048_576;

pub struct HotkeyService {
    started: AtomicBool,
    running: AtomicBool,
    restart: AtomicBool,
    stop: AtomicBool,
    stop_gate: Mutex<()>,
    handle: Mutex<Option<thread::JoinHandle<()>>>,
    status: Mutex<String>,
}

impl HotkeyService {
    pub fn new() -> Self {
        Self {
            started: AtomicBool::new(false),
            running: AtomicBool::new(false),
            restart: AtomicBool::new(false),
            stop: AtomicBool::new(false),
            stop_gate: Mutex::new(()),
            handle: Mutex::new(None),
            status: Mutex::new("Fn events unavailable".to_string()),
        }
    }

    pub fn start(self: &Arc<Self>, state: Arc<State>) {
        let mut slot = self.handle.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if self.stop.load(Ordering::Acquire) || self.started.swap(true, Ordering::SeqCst) {
            return;
        }
        match thread::Builder::new()
            .name("coc-core-service-hotkeys".to_string())
            .spawn(move || run_listener(state))
        {
            Ok(join) => *slot = Some(join),
            Err(_) => self.started.store(false, Ordering::SeqCst),
        }
    }

    pub fn stop(&self) {
        self.stop.store(true, Ordering::Release);
        // Serialize concurrent stop() callers (e.g. WM_ENDSESSION + shutdown RPC) so none
        // returns before run_listener finishes clearing firmware ready flag (1, 12).
        let _stopping = self.stop_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let join = self.handle.lock().unwrap_or_else(|poisoned| poisoned.into_inner()).take();
        if let Some(join) = join {
            let _ = join.join();
        }
    }

    pub fn stop_requested(&self) -> bool {
        self.stop.load(Ordering::Acquire)
    }

    pub fn request_restart(&self) {
        self.restart.store(true, Ordering::Release);
    }

    pub fn restart_requested(&self) -> bool {
        self.restart.load(Ordering::Acquire)
    }

    pub fn status(&self) -> (bool, String) {
        let status = self.status.lock().unwrap_or_else(|poisoned| poisoned.into_inner()).clone();
        (self.running.load(Ordering::Relaxed), status)
    }

    fn set_status(&self, running: bool, text: &str) {
        self.running.store(running, Ordering::Relaxed);
        *self.status.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = text.to_string();
    }
}

fn publish_hotkey(state: &State, raw: i32) {
    let code = raw & 0xFF;
    let data = raw >> 8;
    state.events.publish(format!("event\thotkey\t{}\t{}\t{}", code, data, raw));
}

fn run_listener(state: Arc<State>) {
    let mut connection = HotkeyConnection::new();
    let mut failures: u32 = 0;
    let mut retry_at = Instant::now();
    let mut reenable_at: Option<Instant> = None;
    loop {
        if state.hotkeys.stop_requested() {
            break;
        }
        if state.hotkeys.restart.swap(false, Ordering::AcqRel) {
            // An explicit restart (or resume) starts a fresh listener generation, so
            // failed enable/ready attempts from the previous source must not stay sticky.
            connection.disconnect(&state, true);
            failures = 0;
            retry_at = Instant::now();
            reenable_at = None;
        }
        // Attempt direct ACPI attachment (bounded retries and backoff).
        if !connection.has_direct() && Instant::now() >= retry_at {
            for path in interface_paths() {
                if connection.try_attach_direct(&path, &state) {
                    break;
                }
            }
            retry_at = Instant::now() + Duration::from_millis(backoff_ms(failures));
            failures = failures.saturating_add(1);
        }
        if !connection.has_source() {
            connection.try_attach_log(&state);
        }
        let kind = connection.kind();
        let running = kind.is_some();
        let mut status = match kind {
            Some(SourceKind::Direct) => "ACPI events".to_string(),
            Some(SourceKind::Log) => "OutLog fallback".to_string(),
            None => "Fn events unavailable".to_string(),
        };
        if connection.enable_failed() {
            status.push_str(" (BIOS enable failed)");
        }
        state.hotkeys.set_status(running, &status);

        let Some(kind) = kind else {
            reenable_at = None;
            let deadline = Instant::now() + Duration::from_millis(backoff_ms(failures));
            while Instant::now() < deadline
                && !state.hotkeys.restart_requested()
                && !state.hotkeys.stop_requested()
            {
                thread::sleep(Duration::from_millis(100));
            }
            continue;
        };
        if matches!(kind, SourceKind::Direct) {
            let now = Instant::now();
            match reenable_at {
                None => reenable_at = Some(now + Duration::from_millis(REENABLE_INTERVAL_MS)),
                Some(at) if now >= at => {
                    connection.reenable(&state);
                    reenable_at = Some(now + Duration::from_millis(REENABLE_INTERVAL_MS));
                }
                Some(_) => {}
            }
        } else {
            reenable_at = None;
        }

        let timeout_ms = match kind {
            SourceKind::Direct => DIRECT_PUMP_TIMEOUT_MS,
            SourceKind::Log => {
                let remaining = retry_at.saturating_duration_since(Instant::now()).as_millis();
                remaining.clamp(1, 2000) as u32
            }
        };
        let pumped = match connection.source_mut() {
            Some(Source::Direct(source)) => source.pump(timeout_ms, &state),
            Some(Source::Log(source)) => source.pump(timeout_ms, &state),
            None => false,
        };
        if pumped {
            if matches!(kind, SourceKind::Direct) {
                failures = 0;
            }
            continue;
        }
        if state.hotkeys.stop_requested() {
            break;
        }
        let bridge_lost = matches!(kind, SourceKind::Direct) && interface_paths().is_empty();
        connection.disconnect(&state, bridge_lost);
        state.hotkeys.set_status(false, "Fn events reconnecting");
        thread::sleep(Duration::from_millis(250));
    }
    connection.disconnect(&state, true);
    state.hotkeys.set_status(false, "Fn events stopped");
}

enum Source {
    Direct(DirectSource),
    Log(LogSource),
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum SourceKind {
    Direct,
    Log,
}

struct HotkeyConnection {
    source: Option<Source>,
    enabled: Option<bool>,
    enable_attempts: u32,
    ready_attempts: u32,
}

impl HotkeyConnection {
    fn new() -> Self {
        Self { source: None, enabled: None, enable_attempts: 0, ready_attempts: 0 }
    }

    fn has_direct(&self) -> bool {
        matches!(self.source, Some(Source::Direct(_)))
    }

    fn has_source(&self) -> bool {
        self.source.is_some()
    }

    fn kind(&self) -> Option<SourceKind> {
        match self.source {
            Some(Source::Direct(_)) => Some(SourceKind::Direct),
            Some(Source::Log(_)) => Some(SourceKind::Log),
            None => None,
        }
    }

    fn enable_failed(&self) -> bool {
        self.enabled == Some(false)
    }

    fn source_mut(&mut self) -> Option<&mut Source> {
        self.source.as_mut()
    }

    fn try_attach_direct(&mut self, path: &str, state: &State) -> bool {
        if self.has_direct() || self.ready_attempts >= MAX_ENABLE_ATTEMPTS {
            return false;
        }
        let Some(mut candidate) = DirectSource::open(path) else {
            return false;
        };
        if !candidate.register() {
            candidate.dispose();
            return false;
        }
        if self.enabled != Some(true) && self.enable_attempts < MAX_ENABLE_ATTEMPTS {
            self.enable_attempts += 1;
            self.enabled = Some(enable_key_events(state));
        }
        if self.enabled == Some(false) {
            candidate.dispose();
            return false;
        }
        if !write_ready(state, 1) {
            self.ready_attempts += 1;
            candidate.dispose();
            return false;
        }
        self.ready_attempts = 0;
        if let Some(previous) = self.source.take() {
            previous.dispose();
        }
        self.source = Some(Source::Direct(candidate));
        true
    }

    fn try_attach_log(&mut self, _state: &State) -> bool {
        if self.has_direct() || self.source.is_some() {
            return false;
        }
        let Some(log) = LogSource::open() else {
            return false;
        };
        self.source = Some(Source::Log(log));
        true
    }

    fn disconnect(&mut self, state: &State, bridge_lost: bool) {
        if let Some(source) = self.source.take() {
            let direct = matches!(source, Source::Direct(_));
            if direct {
                write_ready(state, 0);
            }
            source.dispose();
        }
        if bridge_lost {
            self.enabled = None;
            self.enable_attempts = 0;
            self.ready_attempts = 0;
        }
    }

    fn reenable(&mut self, state: &State) -> bool {
        if !self.has_direct() {
            return false;
        }
        let enabled = enable_key_events(state);
        self.enabled = Some(enabled);
        enabled
    }
}

impl Source {
    fn dispose(self) {
        match self {
            Source::Direct(source) => source.dispose(),
            Source::Log(source) => source.dispose(),
        }
    }
}

fn enable_key_events(state: &State) -> bool {
    // GetAP (0x46) wakes EC Fn-event delivery after cold boot/resume; some builds
    // only respond to the integer read while others require the legacy write.
    let read_ok = state
        .dchu
        .get_integer(0x46, 0)
        .map(|(status, value)| status != 0 || value != 0)
        .unwrap_or(false);
    let write_ok = state
        .dchu
        .set_data(0x46, &[0, 0, 0, 0], 4)
        .map(|status| status > 0)
        .unwrap_or(false);
    read_ok || write_ok
}

fn write_ready(state: &State, value: u8) -> bool {
    state
        .dchu
        .write_settings(1, 12, 1, &[value])
        .map(|status| status == 1)
        .unwrap_or(false)
}

fn backoff_ms(failures: u32) -> u64 {
    let shift = failures.min(5);
    (1_000u64 << shift).min(30_000)
}

struct DirectSource {
    path: String,
    device: HANDLE,
    event: HANDLE,
    claim: Option<ClaimWatcher>,
}

impl DirectSource {
    fn open(path: &str) -> Option<Self> {
        let wide_path = wide(path);
        let device = unsafe {
            CreateFileW(
                wide_path.as_ptr(),
                0xC000_0000,
                0,
                std::ptr::null(),
                OPEN_EXISTING,
                0,
                std::ptr::null_mut(),
            )
        };
        if device.is_null() || device == INVALID_HANDLE_VALUE {
            return None;
        }
        let event = unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) };
        if event.is_null() || event == INVALID_HANDLE_VALUE {
            unsafe { CloseHandle(device) };
            return None;
        }
        Some(Self { path: path.to_string(), device, event, claim: ClaimWatcher::open() })
    }

    fn register(&mut self) -> bool {
        let handle_bits = self.event as usize;
        let mut output = [0u8; 256];
        let mut returned = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                self.device,
                REGISTER_EVENT_IOCTL,
                &handle_bits as *const usize as *const core::ffi::c_void,
                std::mem::size_of::<usize>() as u32,
                output.as_mut_ptr() as *mut core::ffi::c_void,
                output.len() as u32,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        ok != 0 && returned as usize <= output.len()
    }

    fn pump(&mut self, timeout_ms: u32, state: &State) -> bool {
        let deadline = Instant::now() + Duration::from_millis(timeout_ms as u64);
        let mut last_poll = Instant::now();
        loop {
            if state.hotkeys.stop_requested() {
                return false;
            }
            let remaining = deadline.saturating_duration_since(Instant::now()).as_millis();
            if remaining == 0 {
                return true;
            }
            let wait_ms = remaining.min(250) as u32;
            let wait = unsafe { WaitForSingleObject(self.event, wait_ms) };
            if wait == WAIT_OBJECT_0 {
                unsafe { ResetEvent(self.event) };
                let mut buffer = [0u8; 8];
                let mut returned = 0u32;
                let ok = unsafe {
                    DeviceIoControl(
                        self.device,
                        READ_EVENT_IOCTL,
                        std::ptr::null(),
                        0,
                        buffer.as_mut_ptr() as *mut core::ffi::c_void,
                        buffer.len() as u32,
                        &mut returned,
                        std::ptr::null_mut(),
                    )
                };
                if !valid_notification(ok != 0, returned) {
                    return false;
                }
                let raw = i32::from_le_bytes([buffer[0], buffer[1], buffer[2], buffer[3]]);
                publish_hotkey(state, raw);
                // Re-arm immediately so rapid Fn keypresses are not missed.
                if !self.register() {
                    return false;
                }
                return true;
            }
            if wait == WAIT_TIMEOUT {
                if state.hotkeys.stop_requested() || state.hotkeys.restart_requested() {
                    return false;
                }
                if last_poll.elapsed() < Duration::from_millis(1_000) {
                    continue;
                }
                last_poll = Instant::now();
                if !interface_paths().iter().any(|path| path.eq_ignore_ascii_case(&self.path)) {
                    return false;
                }
                // DCHUService.exe logs "dchu^110" when it claims the single ACPI wait
                // slot; reclaim it after its initial IOCTL and keep listening.
                match self.claim.as_mut().map(|claim| claim.poll()) {
                    Some(ClaimPoll::Claimed) => {
                        thread::sleep(Duration::from_millis(300));
                        if state.hotkeys.stop_requested() {
                            return false;
                        }
                        if !self.register() {
                            return false;
                        }
                    }
                    Some(ClaimPoll::Stale) => {
                        if let Some(old) = self.claim.take() {
                            old.dispose();
                        }
                        self.claim = ClaimWatcher::open();
                    }
                    Some(ClaimPoll::None) => {}
                    None => {
                        self.claim = ClaimWatcher::open();
                    }
                }
                continue;
            }
            return false;
        }
    }

    fn dispose(self) {
        if let Some(claim) = self.claim {
            claim.dispose();
        }
        unsafe {
            if !self.event.is_null() && self.event != INVALID_HANDLE_VALUE {
                CloseHandle(self.event);
            }
            if !self.device.is_null() && self.device != INVALID_HANDLE_VALUE {
                CloseHandle(self.device);
            }
        }
    }
}

/// Future-only OutLog watcher used alongside the direct ACPI listener to notice
/// CCDCHUService taking over the wait slot ("dchu^110").
struct ClaimWatcher {
    handle: HANDLE,
    cursor: u32,
    buffer: Vec<u8>,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum ClaimPoll {
    None,
    Claimed,
    Stale,
}

impl ClaimWatcher {
    fn open() -> Option<Self> {
        let log_name = wide(LOG_NAME);
        let handle = unsafe { OpenEventLogW(std::ptr::null(), log_name.as_ptr()) };
        if handle.is_null() || handle == INVALID_HANDLE_VALUE {
            return None;
        }
        let Some((_, end)) = try_extent(handle) else {
            unsafe { CloseEventLog(handle) };
            return None;
        };
        Some(Self { handle, cursor: end, buffer: vec![0u8; 65_536] })
    }

    fn poll(&mut self) -> ClaimPoll {
        let Some((oldest, end)) = try_extent(self.handle) else {
            return ClaimPoll::Stale;
        };
        if self.cursor < oldest || self.cursor > end {
            self.cursor = end;
        }
        let mut claimed = false;
        while self.cursor < end {
            let mut read = 0u32;
            let mut needed = 0u32;
            let ok = unsafe {
                ReadEventLogW(
                    self.handle,
                    EVENT_LOG_SEEK_FORWARDS,
                    self.cursor,
                    self.buffer.as_mut_ptr() as *mut core::ffi::c_void,
                    self.buffer.len() as u32,
                    &mut read,
                    &mut needed,
                )
            };
            if ok == 0 {
                let error = unsafe { GetLastError() };
                if error != ERROR_INSUFFICIENT_BUFFER
                    || needed as usize <= self.buffer.len()
                    || needed > MAX_LOG_BYTES
                {
                    return if claimed { ClaimPoll::Claimed } else { ClaimPoll::Stale };
                }
                self.buffer.resize(needed as usize, 0);
                continue;
            }
            let before = self.cursor;
            let read = (read as usize).min(self.buffer.len());
            parse_records_with_claim(
                &self.buffer[..read],
                &mut self.cursor,
                |_| {},
                || claimed = true,
            );
            if self.cursor <= before {
                break;
            }
        }
        if claimed { ClaimPoll::Claimed } else { ClaimPoll::None }
    }

    fn dispose(self) {
        unsafe {
            if !self.handle.is_null() && self.handle != INVALID_HANDLE_VALUE {
                CloseEventLog(self.handle);
            }
        }
    }
}

struct LogSource {
    handle: HANDLE,
    event: HANDLE,
    cursor: u32,
    buffer: Vec<u8>,
}

impl LogSource {
    fn open() -> Option<Self> {
        let log_name = wide(LOG_NAME);
        let handle = unsafe { OpenEventLogW(std::ptr::null(), log_name.as_ptr()) };
        if handle.is_null() || handle == INVALID_HANDLE_VALUE {
            return None;
        }
        let event = unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) };
        if event.is_null() || event == INVALID_HANDLE_VALUE {
            unsafe { CloseEventLog(handle) };
            return None;
        }
        let _ = unsafe { NotifyChangeEventLog(handle, event) };
        let Some((_, end)) = try_extent(handle) else {
            unsafe {
                CloseHandle(event);
                CloseEventLog(handle);
            }
            return None;
        };
        Some(Self { handle, event, cursor: end, buffer: vec![0u8; 65_536] })
    }

    fn pump(&mut self, timeout_ms: u32, state: &State) -> bool {
        if state.hotkeys.stop_requested() {
            return false;
        }
        let wait_ms = timeout_ms.min(250);
        let wait = unsafe { WaitForSingleObject(self.event, wait_ms) };
        if state.hotkeys.stop_requested() {
            return false;
        }
        if wait == WAIT_OBJECT_0 {
            unsafe { ResetEvent(self.event) };
        }
        let Some((oldest, end)) = try_extent(self.handle) else {
            return false;
        };
        if self.cursor < oldest || self.cursor > end {
            self.cursor = end;
        }
        while self.cursor < end {
            let mut read = 0u32;
            let mut needed = 0u32;
            let ok = unsafe {
                ReadEventLogW(
                    self.handle,
                    EVENT_LOG_SEEK_FORWARDS,
                    self.cursor,
                    self.buffer.as_mut_ptr() as *mut core::ffi::c_void,
                    self.buffer.len() as u32,
                    &mut read,
                    &mut needed,
                )
            };
            if ok == 0 {
                let error = unsafe { GetLastError() };
                if error != ERROR_INSUFFICIENT_BUFFER
                    || needed as usize <= self.buffer.len()
                    || needed > MAX_LOG_BYTES
                {
                    return false;
                }
                self.buffer.resize(needed as usize, 0);
                continue;
            }
            let before = self.cursor;
            let read = (read as usize).min(self.buffer.len());
            parse_records_with_claim(
                &self.buffer[..read],
                &mut self.cursor,
                |raw| publish_hotkey(state, raw),
                || {},
            );
            if self.cursor <= before {
                return false;
            }
        }
        true
    }

    fn dispose(self) {
        unsafe {
            if !self.event.is_null() && self.event != INVALID_HANDLE_VALUE {
                CloseHandle(self.event);
            }
            if !self.handle.is_null() && self.handle != INVALID_HANDLE_VALUE {
                CloseEventLog(self.handle);
            }
        }
    }
}

fn interface_paths() -> Vec<String> {
    let mut size = 0u32;
    let result = unsafe {
        CM_Get_Device_Interface_List_SizeW(
            &mut size,
            &ACPI_INTERFACE_GUID,
            std::ptr::null(),
            CM_GET_DEVICE_INTERFACE_LIST_PRESENT,
        )
    };
    if result != CR_SUCCESS || size < 2 || size > 65_536 {
        return Vec::new();
    }
    let mut paths = vec![0u16; size as usize];
    let result = unsafe {
        CM_Get_Device_Interface_ListW(
            &ACPI_INTERFACE_GUID,
            std::ptr::null(),
            paths.as_mut_ptr(),
            size,
            CM_GET_DEVICE_INTERFACE_LIST_PRESENT,
        )
    };
    if result != CR_SUCCESS {
        return Vec::new();
    }
    paths
        .split(|value| *value == 0)
        .filter(|segment| !segment.is_empty())
        .map(String::from_utf16_lossy)
        .filter(|path| is_bridge_path(path))
        .collect()
}

fn is_bridge_path(path: &str) -> bool {
    let lower = path.to_ascii_lowercase();
    lower.starts_with("\\\\?\\acpi#clv0001#") || lower.starts_with("\\\\?\\acpi#clv0002#")
}

fn valid_notification(ok: bool, bytes: u32) -> bool {
    ok && (bytes == 4 || bytes == 8)
}

fn try_extent(handle: HANDLE) -> Option<(u32, u32)> {
    let mut count = 0u32;
    if unsafe { GetNumberOfEventLogRecords(handle, &mut count) } == 0 {
        return None;
    }
    let mut oldest = 0u32;
    if count == 0 {
        if unsafe { GetOldestEventLogRecord(handle, &mut oldest) } == 0 {
            oldest = 1;
        }
        return Some((oldest, oldest));
    }
    if unsafe { GetOldestEventLogRecord(handle, &mut oldest) } == 0 {
        return None;
    }
    Some((oldest, oldest.wrapping_add(count)))
}

#[cfg(test)]
fn parse_records(buffer: &[u8], cursor: &mut u32, receive: impl FnMut(i32)) {
    parse_records_with_claim(buffer, cursor, receive, || {});
}

fn is_dchu_claim(value: &str) -> bool {
    let trimmed = value.trim();
    trimmed == "dchu^110" || value.contains("<Data>dchu^110</Data>")
}

fn parse_records_with_claim(
    buffer: &[u8],
    cursor: &mut u32,
    mut receive: impl FnMut(i32),
    mut claimed: impl FnMut(),
) {
    let mut offset = 0usize;
    let length = buffer.len();
    while length.saturating_sub(offset) >= 56 {
        let record_length = i32::from_le_bytes([
            buffer[offset],
            buffer[offset + 1],
            buffer[offset + 2],
            buffer[offset + 3],
        ]);
        if record_length < 64 || record_length as usize > length - offset {
            break;
        }
        let record_length = record_length as usize;
        let record_number = u32::from_le_bytes([
            buffer[offset + 8],
            buffer[offset + 9],
            buffer[offset + 10],
            buffer[offset + 11],
        ]);
        if record_number < *cursor {
            break;
        }
        *cursor = record_number;
        let num_strings = u16::from_le_bytes([buffer[offset + 26], buffer[offset + 27]]);
        let string_offset = i32::from_le_bytes([
            buffer[offset + 36],
            buffer[offset + 37],
            buffer[offset + 38],
            buffer[offset + 39],
        ]);
        let record_end = offset + record_length;
        if string_offset > 56 && (string_offset as usize) < record_length {
            if let Some(value) = try_read_wide(buffer, offset + string_offset as usize, record_end) {
                if is_dchu_claim(&value) {
                    *cursor = cursor.wrapping_add(1);
                    claimed();
                    offset = record_end;
                    continue;
                }
                if num_strings == 1 {
                    if let Some(source) = try_read_wide(buffer, offset + 56, record_end) {
                        if source == LOG_SOURCE {
                            if let Some(rest) = value.strip_prefix("Arg001^") {
                                if let Ok(raw) = rest.parse::<i32>() {
                                    if raw.to_string() == rest {
                                        *cursor = cursor.wrapping_add(1);
                                        receive(raw);
                                        offset = record_end;
                                        continue;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        *cursor = cursor.wrapping_add(1);
        offset = record_end;
    }
}

fn try_read_wide(buffer: &[u8], start: usize, end: usize) -> Option<String> {
    if start >= end || end > buffer.len() {
        return None;
    }
    let mut position = start;
    while position + 1 < end {
        if buffer[position] == 0 && buffer[position + 1] == 0 {
            let bytes = &buffer[start..position];
            let units: Vec<u16> = bytes
                .chunks_exact(2)
                .map(|pair| u16::from_le_bytes([pair[0], pair[1]]))
                .collect();
            return Some(String::from_utf16_lossy(&units));
        }
        position += 2;
        if position - start > 8192 {
            return None;
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bridge_and_notification_validation() {
        assert!(valid_notification(true, 4));
        assert!(valid_notification(true, 8));
        assert!(!valid_notification(false, 8));
        assert!(!valid_notification(true, 1));
        assert!(is_bridge_path(r"\\?\ACPI#CLV0001#42#{mock}"));
        assert!(is_bridge_path(r"\\?\acpi#clv0002#7"));
        assert!(!is_bridge_path(r"\\?\ACPI#OTHER#1"));
    }

    #[test]
    fn backoff_is_bounded() {
        assert_eq!(backoff_ms(0), 1_000);
        assert_eq!(backoff_ms(1), 2_000);
        assert_eq!(backoff_ms(99), 30_000);
    }

    #[test]
    fn parses_outlog_records_once() {
        let mut entry = vec![0u8; 160];
        entry[0..4].copy_from_slice(&160i32.to_le_bytes());
        entry[8] = 1;
        entry[26] = 1;
        entry[36..40].copy_from_slice(&104i32.to_le_bytes());
        for (index, byte) in "PowerBIOSServer_Out\0".encode_utf16().enumerate() {
            entry[56 + index * 2..58 + index * 2].copy_from_slice(&byte.to_le_bytes());
        }
        for (index, byte) in "Arg001^-257\0".encode_utf16().enumerate() {
            entry[104 + index * 2..106 + index * 2].copy_from_slice(&byte.to_le_bytes());
        }
        let mut cursor = 1u32;
        let mut events = Vec::new();
        parse_records(&entry, &mut cursor, |raw| events.push(raw));
        parse_records(&entry, &mut cursor, |raw| events.push(raw));
        assert_eq!(cursor, 2);
        assert_eq!(events, vec![-257]);
    }

    #[test]
    fn parses_dchu_claim_record_once() {
        let mut entry = vec![0u8; 160];
        entry[0..4].copy_from_slice(&160i32.to_le_bytes());
        entry[8] = 1;
        entry[26] = 1;
        entry[36..40].copy_from_slice(&104i32.to_le_bytes());
        for (index, byte) in "CCDCHUService\0".encode_utf16().enumerate() {
            entry[56 + index * 2..58 + index * 2].copy_from_slice(&byte.to_le_bytes());
        }
        for (index, byte) in "dchu^110\0".encode_utf16().enumerate() {
            entry[104 + index * 2..106 + index * 2].copy_from_slice(&byte.to_le_bytes());
        }
        let mut cursor = 1u32;
        let mut claims = 0;
        parse_records_with_claim(&entry, &mut cursor, |_| {}, || claims += 1);
        parse_records_with_claim(&entry, &mut cursor, |_| {}, || claims += 1);
        assert_eq!(cursor, 2);
        assert_eq!(claims, 1);
    }
}
