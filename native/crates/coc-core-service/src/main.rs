// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

//! COC Core Service: resident Rust process behind the WinUI client.
//!
//! The service owns the per-session named-pipe endpoint, settings document, runtime policy
//! evaluation, DCHU DLL transport and PawnIO handles. Connections are limited to the app's
//! own executable in the same user session and must authenticate with the user-scoped
//! token created by the client before any request is accepted.

mod acpi_bridge;
mod cpu_temp;
mod dchu;
mod events;
mod fan;
mod fan_scheduler;
mod gpu_power;
mod hotkey;
mod nvml;
mod pawnio;
mod protocol;
mod settings;
mod system_events;
mod tray_status;

use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering};
use std::sync::mpsc::Receiver;
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant};

use coc_core::runtime_policy::{self, RuntimePolicyInput};
use windows_sys::Win32::Foundation::{
    CloseHandle, GetLastError, LocalFree, ERROR_ALREADY_EXISTS, ERROR_PIPE_CONNECTED, HANDLE,
    INVALID_HANDLE_VALUE,
};
use windows_sys::Win32::Security::Authorization::{
    ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
};
use windows_sys::Win32::Security::{PSECURITY_DESCRIPTOR, SECURITY_ATTRIBUTES};
use windows_sys::Win32::Storage::FileSystem::{
    FlushFileBuffers, GetFileAttributesW, ReadFile, WriteFile, FILE_ATTRIBUTE_REPARSE_POINT,
    FILE_FLAG_FIRST_PIPE_INSTANCE, INVALID_FILE_ATTRIBUTES, PIPE_ACCESS_DUPLEX,
};
use windows_sys::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, GetNamedPipeClientProcessId, GetNamedPipeClientSessionId,
    PeekNamedPipe, PIPE_READMODE_BYTE, PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_WAIT,
};
use windows_sys::Win32::System::RemoteDesktop::ProcessIdToSessionId;
use windows_sys::Win32::System::Threading::{
    CreateMutexW, GetCurrentProcessId, OpenProcess, QueryFullProcessImageNameW,
    PROCESS_QUERY_LIMITED_INFORMATION,
};

use cpu_temp::CpuTempSampler;
use dchu::Dchu;
use events::EventHub;
use fan::FanSampler;
use fan_scheduler::FanScheduler;
use gpu_power::GpuPowerMonitor;
use hotkey::HotkeyService;
use nvml::NvmlClient;
use pawnio::PawnIo;
use protocol::{
    b64_decode, b64_encode, b64_text, bool_field, err, format_response, ok, parse_b64_text, parse_bool,
    parse_i32, parse_u64, sanitize, Response, MAX_LINE_BYTES, PROTOCOL_VERSION,
};
use settings::{wide, ReadResult, SettingsStore, MAX_SETTINGS_BYTES};

// The UI and shell roles each hold a command pipe and an event stream; leave room for
// reconnect overlap and one pending listener instance.
const MAX_PIPE_INSTANCES: u32 = 16;
const MAX_HANDSHAKE_BYTES: usize = 1024;
const MAX_ENCODED_DCHU_BYTES: usize = 512;
const MAX_ENCODED_SETTINGS_BYTES: usize = 6_000_000;
const HANDSHAKE_TIMEOUT_MS: u64 = 5000;
const SLOW_REQUEST_LOG_MS: u128 = 5_000;
const PIPE_SDDL: &str = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;OW)";

enum Action {
    Continue,
    Close,
    Exit,
    EventStream(u64, Receiver<String>),
}

const MAX_LOG_BYTES: u64 = 512 * 1024;

#[repr(C)]
struct WinSystemTime {
    year: u16,
    month: u16,
    day_of_week: u16,
    day: u16,
    hour: u16,
    minute: u16,
    second: u16,
    milliseconds: u16,
}

#[link(name = "kernel32")]
extern "system" {
    fn GetLocalTime(lp_system_time: *mut WinSystemTime);
}

fn local_timestamp() -> String {
    let mut st = WinSystemTime {
        year: 0, month: 0, day_of_week: 0, day: 0,
        hour: 0, minute: 0, second: 0, milliseconds: 0,
    };
    unsafe { GetLocalTime(&mut st) };
    format!(
        "{:04}-{:02}-{:02} {:02}:{:02}:{:02}.{:03}",
        st.year, st.month, st.day, st.hour, st.minute, st.second, st.milliseconds
    )
}

struct Logger {
    path: Option<String>,
    gate: Mutex<()>,
}

impl Logger {
    fn new(path: Option<String>) -> Self {
        if let Some(path) = &path {
            if let Some(parent) = Path::new(path).parent() {
                if !parent.as_os_str().is_empty() {
                    let _ = fs::create_dir_all(parent);
                }
            }
        }
        Self { path, gate: Mutex::new(()) }
    }

    fn write(&self, message: &str) {
        let Some(path) = &self.path else { return; };
        let _guard = self.gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if let Ok(meta) = fs::metadata(path) {
            if meta.len() >= MAX_LOG_BYTES {
                let backup = format!("{path}.1");
                let _ = fs::remove_file(&backup);
                let _ = fs::rename(path, &backup);
            }
        }
        if let Ok(mut file) = OpenOptions::new().create(true).append(true).open(path) {
            let _ = writeln!(file, "{} [pid={}] {}", local_timestamp(), std::process::id(), message);
        }
    }
}

struct State {
    start: Instant,
    version: String,
    safe_mode: bool,
    settings: SettingsStore,
    dchu: Dchu,
    fan: FanSampler,
    cpu_temp: CpuTempSampler,
    fan_scheduler: Arc<FanScheduler>,
    gpu_power: GpuPowerMonitor,
    nvml: NvmlClient,
    pawnio: PawnIo,
    hardware_disabled: bool,
    events: EventHub,
    hotkeys: Arc<HotkeyService>,
    token: Vec<u8>,
    expected_client: String,
    active_clients: AtomicUsize,
    last_activity_ms: AtomicU64,
    background: AtomicBool,
    log: Logger,
}

impl State {
    fn touch(&self) {
        self.last_activity_ms.store(uptime_ms(self), Ordering::Relaxed);
    }
}

struct Options {
    pipe: String,
    settings: Option<String>,
    log: Option<String>,
    app_dir: String,
    safe_mode: bool,
    no_hardware: bool,
    idle_timeout_ms: u64,
    version: String,
    token_file: String,
    client_path: String,
}

fn main() {
    let options = match parse_options() {
        Ok(options) => options,
        Err(_) => std::process::exit(2),
    };
    let logger = Logger::new(options.log.clone());
    logger.write(&format!(
        "starting pipe={} safe={} version={}",
        options.pipe, options.safe_mode, options.version
    ));
    if !valid_pipe_name(&options.pipe) {
        logger.write("invalid pipe name");
        std::process::exit(2);
    }
    let Some((token, expected_client)) = load_credentials(&options, &logger) else {
        std::process::exit(2);
    };
    let mutex = acquire_single_instance(&options.pipe, &logger);
    let Some(_mutex) = mutex else { std::process::exit(0); };
    let hardware_safe = options.safe_mode || options.no_hardware;
    let state = Arc::new(State {
        start: Instant::now(),
        version: options.version.clone(),
        safe_mode: options.safe_mode,
        settings: SettingsStore::new(options.settings.clone(), options.safe_mode),
        dchu: Dchu::new(options.app_dir.clone(), hardware_safe),
        fan: FanSampler::new(),
        cpu_temp: CpuTempSampler::new(),
        fan_scheduler: Arc::new(FanScheduler::new()),
        gpu_power: GpuPowerMonitor::new(),
        nvml: NvmlClient::new(),
        pawnio: PawnIo::new(&options.app_dir, hardware_safe),
        hardware_disabled: hardware_safe,
        events: EventHub::new(),
        hotkeys: Arc::new(HotkeyService::new()),
        token,
        expected_client,
        active_clients: AtomicUsize::new(0),
        last_activity_ms: AtomicU64::new(0),
        background: AtomicBool::new(false),
        log: logger,
    });
    system_events::start(state.clone());
    spawn_idle_watchdog(state.clone(), options.idle_timeout_ms);
    run_server(&options.pipe, state);
}

fn parse_options() -> Result<Options, String> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let exe_dir = std::env::current_exe()
        .ok()
        .and_then(|path| path.parent().map(|parent| parent.to_string_lossy().into_owned()))
        .unwrap_or_else(|| ".".to_string());
    let mut options = Options {
        pipe: "ClevoOpenControl.CoreService.0".to_string(),
        settings: None,
        log: None,
        app_dir: exe_dir,
        safe_mode: false,
        no_hardware: false,
        idle_timeout_ms: 300_000,
        version: env!("CARGO_PKG_VERSION").to_string(),
        token_file: String::new(),
        client_path: String::new(),
    };
    let mut index = 0;
    while index < args.len() {
        let arg = args[index].as_str();
        let value = |offset: usize| -> Result<String, String> {
            args.get(index + offset).cloned().ok_or_else(|| format!("missing value for {}", arg))
        };
        match arg {
            "--pipe" => { options.pipe = value(1)?; index += 2; }
            "--settings" => { options.settings = Some(value(1)?); index += 2; }
            "--log" => { options.log = Some(value(1)?); index += 2; }
            "--app-dir" => { options.app_dir = value(1)?; index += 2; }
            "--version" => { options.version = value(1)?; index += 2; }
            "--token-file" => { options.token_file = value(1)?; index += 2; }
            "--client-path" => { options.client_path = value(1)?; index += 2; }
            "--idle-timeout-ms" => {
                let parsed: u64 = value(1)?.parse().map_err(|_| "bad idle timeout".to_string())?;
                options.idle_timeout_ms = parsed.clamp(5_000, 24 * 60 * 60 * 1000);
                index += 2;
            }
            "--safe" => { options.safe_mode = true; index += 1; }
            "--no-hardware" => { options.no_hardware = true; index += 1; }
            _ => return Err(format!("unknown argument: {}", arg)),
        }
    }
    Ok(options)
}

fn valid_pipe_name(name: &str) -> bool {
    !name.is_empty()
        && name.len() <= 200
        && name.starts_with("ClevoOpenControl.CoreService")
        && name.bytes().all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'-' | b'_'))
}

fn load_credentials(options: &Options, logger: &Logger) -> Option<(Vec<u8>, String)> {
    if options.token_file.is_empty() {
        logger.write("token file argument missing");
        return None;
    }
    if is_reparse_point(&options.token_file) {
        logger.write("token file is a reparse point");
        return None;
    }
    let metadata = fs::metadata(&options.token_file).ok()?;
    if metadata.len() == 0 || metadata.len() > 1024 {
        logger.write("token file has an invalid size");
        return None;
    }
    let token_text = fs::read_to_string(&options.token_file).ok()?;
    let token = token_text.trim().as_bytes().to_vec();
    if token.len() < 16
        || token.len() > 256
        || !token.iter().all(|b| (0x21..=0x7e).contains(b) && *b != b'\t')
    {
        logger.write("token file has an invalid token");
        return None;
    }
    let client = options.client_path.trim();
    if client.is_empty() || client.len() > 1024 || !Path::new(client).is_absolute() {
        logger.write("client path is invalid");
        return None;
    }
    Some((token, client.to_lowercase()))
}

fn is_reparse_point(path: &str) -> bool {
    let wide_path = wide(path);
    let attributes = unsafe { GetFileAttributesW(wide_path.as_ptr()) };
    attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0
}

fn acquire_single_instance(pipe_name: &str, logger: &Logger) -> Option<usize> {
    let mutex_name = format!("Local\\{}", pipe_name);
    let wide_name = wide(&mutex_name);
    let handle = unsafe { CreateMutexW(std::ptr::null(), 0, wide_name.as_ptr()) };
    if handle.is_null() {
        logger.write("could not create single-instance mutex");
        return None;
    }
    if unsafe { GetLastError() } == ERROR_ALREADY_EXISTS {
        logger.write("another core service instance already owns the pipe");
        unsafe { CloseHandle(handle) };
        return None;
    }
    Some(handle as usize)
}

const FAN_DISCONNECT_GRACE_MS: u64 = 15_000;

fn spawn_idle_watchdog(state: Arc<State>, timeout_ms: u64) {
    thread::Builder::new()
        .name("coc-core-service-watchdog".to_string())
        .spawn(move || {
            let mut empty_since: Option<Instant> = None;
            let mut next_restore_retry: Option<Instant> = None;
            let mut restore_failures: u32 = 0;
            loop {
                thread::sleep(Duration::from_millis(1000));
                if state.active_clients.load(Ordering::Relaxed) == 0 {
                    let since = *empty_since.get_or_insert_with(Instant::now);
                    // If every UI client exits or crashes without releasing manual fan control,
                    // hand fans back to the EC after a short reconnect grace period so they
                    // never stay pinned at a stale duty. Back off on failure instead of hammering.
                    let retry_due = next_restore_retry.map(|t| Instant::now() >= t).unwrap_or(true);
                    if since.elapsed() >= Duration::from_millis(FAN_DISCONNECT_GRACE_MS) && retry_due {
                        let sched = state.fan_scheduler.status();
                        let sched_needs_release = sched.active || sched.release_pending;
                        let manual_mask = state.dchu.manual_fan_mask();
                        if sched_needs_release || manual_mask != 0 {
                            let sched_released = if sched_needs_release {
                                state.fan_scheduler.stop(&state, true)
                            } else {
                                true
                            };
                            // Only call direct 0x69 restore for channels not owned by fan_scheduler.
                            let (dchu_mask, dchu_ok) = if !sched_needs_release && state.dchu.manual_fan_mask() != 0 {
                                state.dchu.restore_manual_fans()
                            } else {
                                (0, true)
                            };
                            if sched_released && dchu_ok {
                                restore_failures = 0;
                                next_restore_retry = None;
                                state.log.write(&format!(
                                    "no UI client for {}ms; restored EC automatic fan control (scheduler_released={} manual_mask=0x{:X})",
                                    FAN_DISCONNECT_GRACE_MS, sched_released, dchu_mask
                                ));
                            } else {
                                restore_failures = restore_failures.saturating_add(1);
                                let backoff_secs = (5u64 << restore_failures.min(4)).min(60);
                                next_restore_retry = Some(Instant::now() + Duration::from_secs(backoff_secs));
                                if restore_failures <= 2 {
                                    state.log.write(&format!(
                                        "no UI client; EC fan restore incomplete (scheduler_released={} manual_mask=0x{:X} dchu_ok={} retry_s={})",
                                        sched_released, dchu_mask, dchu_ok, backoff_secs
                                    ));
                                }
                            }
                        }
                    }
                    if timeout_ms > 0 {
                        let last = state.last_activity_ms.load(Ordering::Relaxed);
                        if uptime_ms(&state).saturating_sub(last) >= timeout_ms {
                            state.log.write("no UI client within idle timeout; exiting");
                            state.fan_scheduler.stop(&state, true);
                            let _ = state.dchu.restore_manual_fans();
                            state.hotkeys.stop();
                            std::process::exit(0);
                        }
                    }
                } else {
                    empty_since = None;
                    next_restore_retry = None;
                    restore_failures = 0;
                }
            }
        })
        .ok();
}

fn create_pipe_instance(wide_pipe: &[u16], first: bool, logger: &Logger) -> Option<HANDLE> {
    let sddl = wide(PIPE_SDDL);
    let mut descriptor: PSECURITY_DESCRIPTOR = std::ptr::null_mut();
    let created = unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            std::ptr::null_mut(),
        )
    };
    if created == 0 || descriptor.is_null() {
        logger.write(&format!("pipe security descriptor failed: win32={}", unsafe { GetLastError() }));
        return None;
    }
    let attributes = SECURITY_ATTRIBUTES {
        nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
        lpSecurityDescriptor: descriptor,
        bInheritHandle: 0,
    };
    let open_mode = PIPE_ACCESS_DUPLEX | if first { FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
    let pipe_mode = PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;
    let handle = unsafe {
        CreateNamedPipeW(
            wide_pipe.as_ptr(),
            open_mode,
            pipe_mode,
            MAX_PIPE_INSTANCES,
            64 * 1024,
            64 * 1024,
            0,
            &attributes,
        )
    };
    unsafe { LocalFree(descriptor as _) };
    if handle.is_null() || handle == INVALID_HANDLE_VALUE {
        logger.write(&format!("pipe create failed: win32={}", unsafe { GetLastError() }));
        None
    } else {
        Some(handle)
    }
}

fn run_server(pipe_name: &str, state: Arc<State>) {
    let full_pipe = format!(r"\\.\pipe\{}", pipe_name);
    let wide_pipe = wide(&full_pipe);
    let mut first = true;
    loop {
        let Some(handle) = create_pipe_instance(&wide_pipe, first, &state.log) else {
            if first {
                std::process::exit(2);
            }
            thread::sleep(Duration::from_millis(100));
            continue;
        };
        first = false;
        let connected = unsafe { ConnectNamedPipe(handle, std::ptr::null_mut()) } != 0
            || unsafe { GetLastError() } == ERROR_PIPE_CONNECTED;
        if !connected {
            unsafe { CloseHandle(handle) };
            continue;
        }
        state.active_clients.fetch_add(1, Ordering::Relaxed);
        state.touch();
        let client_state = state.clone();
        let raw_handle = handle as usize;
        if thread::Builder::new()
            .name("coc-core-service-client".to_string())
            .spawn(move || serve_client(raw_handle as HANDLE, client_state))
            .is_err()
        {
            unsafe { CloseHandle(handle) };
            state.active_clients.fetch_sub(1, Ordering::Relaxed);
        }
    }
}

fn verify_client(handle: HANDLE, state: &State) -> bool {
    let mut pid = 0u32;
    if unsafe { GetNamedPipeClientProcessId(handle, &mut pid) } == 0 || pid == 0 {
        state.log.write("client rejected: no client process id");
        return false;
    }
    let mut client_session = 0u32;
    let mut own_session = 0u32;
    if unsafe { GetNamedPipeClientSessionId(handle, &mut client_session) } == 0
        || unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut own_session) } == 0
        || client_session != own_session
    {
        state.log.write("client rejected: session mismatch");
        return false;
    }
    let process = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
    if process.is_null() {
        state.log.write("client rejected: open process failed");
        return false;
    }
    let mut buffer = [0u16; 2048];
    let mut length = buffer.len() as u32;
    let ok = unsafe { QueryFullProcessImageNameW(process, 0, buffer.as_mut_ptr(), &mut length) };
    unsafe { CloseHandle(process) };
    if ok == 0 || length == 0 || length as usize > buffer.len() {
        state.log.write("client rejected: image name unavailable");
        return false;
    }
    let image = String::from_utf16_lossy(&buffer[..length as usize]).to_lowercase();
    if image != state.expected_client {
        state.log.write(&format!("client rejected: unexpected image pid={}", pid));
        return false;
    }
    true
}

fn wait_for_input(handle: HANDLE, timeout_ms: u64) -> bool {
    let deadline = Instant::now() + Duration::from_millis(timeout_ms);
    loop {
        let mut available = 0u32;
        let ok = unsafe {
            PeekNamedPipe(
                handle,
                std::ptr::null_mut(),
                0,
                std::ptr::null_mut(),
                &mut available,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            return false;
        }
        if available > 0 {
            return true;
        }
        if Instant::now() >= deadline {
            return false;
        }
        thread::sleep(Duration::from_millis(10));
    }
}

fn serve_client(handle: HANDLE, state: Arc<State>) {
    let mut pending = Vec::new();
    let mut buffer = [0u8; 64 * 1024];
    let mut authenticated = false;
    let mut action = Action::Close;
    if !verify_client(handle, &state) {
        finish_client(handle, &state, true);
        return;
    }
    if !wait_for_input(handle, HANDSHAKE_TIMEOUT_MS) {
        state.log.write("client closed before handshake");
        finish_client(handle, &state, true);
        return;
    }
    loop {
        let mut read = 0u32;
        let ok = unsafe {
            ReadFile(
                handle,
                buffer.as_mut_ptr(),
                buffer.len() as u32,
                &mut read,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 || read == 0 {
            break;
        }
        state.touch();
        pending.extend_from_slice(&buffer[..read as usize]);
        let mut stop = false;
        while let Some(newline) = pending.iter().position(|b| *b == b'\n') {
            let line_bytes: Vec<u8> = pending.drain(..=newline).collect();
            let line_length = line_bytes.len().saturating_sub(1);
            let limit = if authenticated { MAX_LINE_BYTES } else { MAX_HANDSHAKE_BYTES };
            if line_length > limit {
                let output = format!("{}\n", format_response(err("too_large", "request line too large")));
                let _ = write_all(handle, output.as_bytes());
                stop = true;
                action = Action::Close;
                break;
            }
            let line = String::from_utf8_lossy(&line_bytes[..line_length]);
            let line = line.trim_end_matches('\r');
            let op = line.split('\t').next().unwrap_or("?");
            let started = Instant::now();
            let (response, next) = dispatch(line, &state, &mut authenticated);
            let elapsed_ms = started.elapsed().as_millis();
            if elapsed_ms >= SLOW_REQUEST_LOG_MS {
                state.log.write(&format!("slow request op={} elapsed_ms={}", sanitize(op), elapsed_ms));
            }
            let output = format!("{}\n", format_response(response));
            action = next;
            if !write_all(handle, output.as_bytes()) {
                stop = true;
                if !matches!(action, Action::Exit) {
                    action = Action::Close;
                }
                break;
            }
            if let Action::EventStream(subscriber, receiver) = action {
                stream_events(handle, &state, subscriber, receiver);
                action = Action::Close;
                stop = true;
                break;
            }
            if !matches!(action, Action::Continue) {
                stop = true;
                break;
            }
        }
        if pending.len() > if authenticated { MAX_LINE_BYTES } else { MAX_HANDSHAKE_BYTES } {
            let output = format!("{}\n", format_response(err("too_large", "request line too large")));
            let _ = write_all(handle, output.as_bytes());
            action = Action::Close;
            break;
        }
        if stop {
            break;
        }
    }
    finish_client(handle, &state, false);
    if matches!(action, Action::Exit) {
        state.log.write("shutdown requested");
        thread::sleep(Duration::from_millis(20));
        std::process::exit(0);
    }
}

fn stream_events(handle: HANDLE, state: &State, subscriber: u64, receiver: Receiver<String>) {
    loop {
        match receiver.recv_timeout(Duration::from_secs(2)) {
            Ok(line) => {
                if !write_all(handle, line.as_bytes()) {
                    break;
                }
            }
            Err(std::sync::mpsc::RecvTimeoutError::Timeout) => {
                let mut available = 0u32;
                let alive = unsafe {
                    PeekNamedPipe(
                        handle,
                        std::ptr::null_mut(),
                        0,
                        std::ptr::null_mut(),
                        &mut available,
                        std::ptr::null_mut(),
                    )
                };
                if alive == 0 {
                    break;
                }
            }
            Err(std::sync::mpsc::RecvTimeoutError::Disconnected) => break,
        }
    }
    state.events.unsubscribe(subscriber);
}

fn finish_client(handle: HANDLE, state: &State, silent: bool) {
    if !silent {
        let _ = unsafe { FlushFileBuffers(handle) };
    }
    unsafe { CloseHandle(handle) };
    state.active_clients.fetch_sub(1, Ordering::Relaxed);
    state.touch();
}

fn write_all(handle: HANDLE, bytes: &[u8]) -> bool {
    let mut offset = 0;
    while offset < bytes.len() {
        let mut written = 0u32;
        let ok = unsafe {
            WriteFile(
                handle,
                bytes[offset..].as_ptr(),
                (bytes.len() - offset) as u32,
                &mut written,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 || written == 0 {
            return false;
        }
        offset += written as usize;
    }
    true
}

fn dispatch(line: &str, state: &Arc<State>, authenticated: &mut bool) -> (Response, Action) {
    let fields: Vec<&str> = line.split('\t').collect();
    let Some(&op) = fields.first() else {
        return (err("bad_request", "empty request"), Action::Close);
    };
    let args = &fields[1..];
    if op == "hello" {
        if *authenticated {
            return (err("bad_request", "already authenticated"), Action::Close);
        }
        if args.len() != 4 {
            return (err("bad_request", "hello requires protocol, version, role, token"), Action::Close);
        }
        let Ok(protocol) = parse_i32(args[0]) else { return close_bad("protocol"); };
        if protocol as u32 != PROTOCOL_VERSION {
            return (err("protocol", format!("unsupported protocol {}", protocol)), Action::Close);
        }
        if parse_b64_text(args[1]).is_err() {
            return close_bad("version");
        }
        let role = match parse_b64_text(args[2]) {
            Ok(value) => value,
            Err(_) => return close_bad("role"),
        };
        if role != "ui" || !token_matches(&state.token, args[3]) {
            state.log.write("authentication rejected");
            return (err("auth", "authentication failed"), Action::Close);
        }
        *authenticated = true;
        return (
            ok(vec![
                PROTOCOL_VERSION.to_string(),
                std::process::id().to_string(),
                b64_text(&state.version),
                uptime_ms(state).to_string(),
            ]),
            Action::Continue,
        );
    }
    if !*authenticated {
        return (err("auth", "authentication required"), Action::Close);
    }
    if !args.is_empty()
        && matches!(
            op,
            "ping" | "status" | "settings.get" | "dchu.info" | "pawnio.present" | "hotkeys.start"
                | "hotkeys.status" | "hotkeys.restart" | "events.subscribe"
        )
    {
        return (err("bad_request", format!("{} takes no arguments", op)), Action::Continue);
    }
    match op {
        "ping" => (ok(vec![uptime_ms(state).to_string()]), Action::Continue),
        "status" => {
            let ac = match coc_win32::is_on_ac_power() {
                Some(true) => "1".to_string(),
                Some(false) => "0".to_string(),
                None => "-1".to_string(),
            };
            (
                ok(vec![
                    std::process::id().to_string(),
                    uptime_ms(state).to_string(),
                    state.active_clients.load(Ordering::Relaxed).to_string(),
                    bool_field(state.background.load(Ordering::Relaxed)),
                    ac,
                    coc_win32::idle_time_ms().to_string(),
                ]),
                Action::Continue,
            )
        }
        "runtime.evaluate" => (handle_runtime(args, state), Action::Continue),
        "settings.get" => (handle_settings_get(state), Action::Continue),
        "settings.put" => (handle_settings_put(args, state), Action::Continue),
        "cpu.temp" => {
            if args.len() != 3 {
                return bad("cpu.temp requires vendor, cpu name and direct support flag");
            }
            let Ok(vendor) = parse_i32(args[0]) else { return bad("vendor"); };
            let Ok(cpu_name) = parse_b64_text(args[1]) else { return bad("cpu_name"); };
            let Ok(direct_supported) = parse_bool(args[2]) else { return bad("direct_supported"); };
            if !(0..=3).contains(&vendor) || cpu_name.len() > 256 {
                return bad("cpu.temp field range");
            }
            if state.hardware_disabled {
                return (ok(vec!["0".to_string()]), Action::Continue);
            }
            match state.cpu_temp.sample(&state.pawnio, vendor, &cpu_name, direct_supported) {
                Some(temp) => {
                    let milli = (temp * 1000.0).round() as i64;
                    (ok(vec!["1".to_string(), milli.to_string()]), Action::Continue)
                }
                None => (ok(vec!["0".to_string()]), Action::Continue),
            }
        }
        "fan.sample" => {
            if args.len() != 1 {
                return bad("fan.sample requires fresh flag");
            }
            let Ok(fresh) = parse_bool(args[0]) else { return bad("fresh"); };
            match state.fan.sample(&state.dchu, fresh) {
                Some(data) => (
                    ok(vec![
                        "1".to_string(),
                        data.fan1_rpm.to_string(),
                        data.fan2_rpm.to_string(),
                        data.fan3_rpm.to_string(),
                        data.fan4_rpm.to_string(),
                        data.fan1_duty.to_string(),
                        data.fan2_duty.to_string(),
                        data.fan3_duty.to_string(),
                        data.fan4_duty.to_string(),
                        data.cpu_temp_c.to_string(),
                        data.gpu_temp_c.to_string(),
                        data.gpu2_temp_c.to_string(),
                        data.sys_temp_c.to_string(),
                    ]),
                    Action::Continue,
                ),
                None => (ok(vec!["0".to_string()]), Action::Continue),
            }
        }
        "dchu.info" => {
            let info = state.dchu.info();
            (
                ok(vec![
                    bool_field(info.loaded),
                    bool_field(info.has_package),
                    b64_text(&info.path),
                ]),
                Action::Continue,
            )
        }
        "dchu.get_integer" => {
            if args.len() != 2 {
                return bad("dchu.get_integer requires cmd and initial value");
            }
            let Ok(cmd) = parse_i32(args[0]) else { return bad("cmd"); };
            let Ok(initial) = parse_i32(args[1]) else { return bad("initial"); };
            match state.dchu.get_integer(cmd, initial) {
                Ok((status, value)) => (ok(vec![status.to_string(), value.to_string()]), Action::Continue),
                Err(code) => (err(code, "DCHU integer read failed"), Action::Continue),
            }
        }
        "dchu.get_buffer" => {
            if args.len() != 1 {
                return bad("dchu.get_buffer requires cmd");
            }
            let Ok(cmd) = parse_i32(args[0]) else { return bad("cmd"); };
            match state.dchu.get_buffer(cmd) {
                Ok((status, scratch)) => (ok(vec![status.to_string(), b64_encode(&scratch)]), Action::Continue),
                Err(code) => (err(code, "DCHU buffer read failed"), Action::Continue),
            }
        }
        "dchu.read_settings" => {
            if args.len() != 3 {
                return bad("dchu.read_settings requires page, offset, length");
            }
            let (Ok(page), Ok(offset), Ok(length)) = (parse_i32(args[0]), parse_i32(args[1]), parse_i32(args[2])) else {
                return bad("dchu.read_settings arguments");
            };
            match state.dchu.read_settings(page, offset, length) {
                Ok((status, scratch)) => (ok(vec![status.to_string(), b64_encode(&scratch)]), Action::Continue),
                Err(code) => (err(code, "DCHU app read failed"), Action::Continue),
            }
        }
        "dchu.write_settings" => {
            if args.len() != 4 || args[3].len() > MAX_ENCODED_DCHU_BYTES {
                return bad("dchu.write_settings requires page, offset, length, payload");
            }
            let (Ok(page), Ok(offset), Ok(length)) = (parse_i32(args[0]), parse_i32(args[1]), parse_i32(args[2])) else {
                return bad("dchu.write_settings arguments");
            };
            let Ok(payload) = b64_decode(args[3]) else { return bad("payload"); };
            let head = &payload[..payload.len().min(4)];
            let result = state.dchu.write_settings(page, offset, length, &payload);
            // A failed call may have partially changed firmware; clear after the write so
            // concurrent telemetry reads cannot repopulate stale pre-write values.
            state.fan.clear();
            if page == 1 || page == 4 {
                state.log.write(&format!(
                    "dchu.write_settings page={} offset={} len={} head={:02X?} result={:?}",
                    page, offset, length, head, result
                ));
            }
            match result {
                Ok(status) => (ok(vec![status.to_string()]), Action::Continue),
                Err(code) => (err(code, "DCHU app write failed"), Action::Continue),
            }
        }
        "dchu.set_data" => {
            if args.len() != 3 || args[1].len() > MAX_ENCODED_DCHU_BYTES {
                return bad("dchu.set_data requires cmd, payload, length");
            }
            let Ok(cmd) = parse_i32(args[0]) else { return bad("cmd"); };
            let Ok(payload) = b64_decode(args[1]) else { return bad("payload"); };
            let Ok(length) = parse_i32(args[2]) else { return bad("length"); };
            let head = &payload[..payload.len().min(4)];
            let result = state.dchu.set_data(cmd, &payload, length);
            state.fan.clear();
            if cmd == 121 || cmd == 0x69 {
                state.log.write(&format!(
                    "dchu.set_data cmd=0x{:X} len={} head={:02X?} result={:?}",
                    cmd, length, head, result
                ));
            }
            match result {
                Ok(status) => (ok(vec![status.to_string()]), Action::Continue),
                Err(code) => (err(code, "DCHU set data failed"), Action::Continue),
            }
        }
        "dchu.set_data_ex" => {
            if args.len() != 3 || args[1].len() > MAX_ENCODED_DCHU_BYTES {
                return bad("dchu.set_data_ex requires cmd, payload, length");
            }
            let Ok(cmd) = parse_i32(args[0]) else { return bad("cmd"); };
            let Ok(payload) = b64_decode(args[1]) else { return bad("payload"); };
            let Ok(length) = parse_i32(args[2]) else { return bad("length"); };
            let mutating = payload.len() == 256 && coc_protocol::is_mutating_package(payload[0] as i32);
            if mutating && (payload[0] == 41 || payload[0] == 43) {
                state.log.write(&format!(
                    "dchu.set_data_ex package={} head={:02X?}",
                    payload[0],
                    &payload[..payload.len().min(8)]
                ));
            }
            let result = state.dchu.set_data_ex(cmd, &payload, length);
            if mutating {
                state.fan.clear();
            }
            match result {
                Ok((status, scratch)) => {
                    (ok(vec![status.to_string(), b64_encode(&scratch)]), Action::Continue)
                }
                Err(code) => (err(code, "DCHU package failed"), Action::Continue),
            }
        }
        "pawnio.present" => (ok(vec![bool_field(state.pawnio.present())]), Action::Continue),
        "pawnio.load" => {
            if args.len() != 1 || args[0].len() > 256 {
                return bad("pawnio.load requires module name");
            }
            let Ok(module_name) = parse_b64_text(args[0]) else { return bad("module"); };
            match state.pawnio.load(&module_name) {
                Ok(session) => (ok(vec![session.to_string()]), Action::Continue),
                Err(message) => (err("pawnio", message), Action::Continue),
            }
        }
        "pawnio.execute" => {
            if args.len() != 4 || args[2].len() > MAX_ENCODED_DCHU_BYTES {
                return bad("pawnio.execute requires session, name, input, output length");
            }
            let Ok(session) = args[0].parse::<u32>() else { return bad("session"); };
            let Ok(name) = parse_b64_text(args[1]) else { return bad("name"); };
            let Ok(input) = b64_decode(args[2]) else { return bad("input"); };
            let Ok(output_length) = args[3].parse::<usize>() else { return bad("output length"); };
            match state.pawnio.execute(session, &name, &input, output_length) {
                Ok(output) => {
                    let values = output.len() / 8;
                    (ok(vec![values.to_string(), b64_encode(&output)]), Action::Continue)
                }
                Err(message) => (err("pawnio", message), Action::Continue),
            }
        }
        "pawnio.close" => {
            if args.len() != 1 {
                return bad("pawnio.close requires session");
            }
            let Ok(session) = args[0].parse::<u32>() else { return bad("session"); };
            state.pawnio.close(session);
            (ok(vec![]), Action::Continue)
        }
        "fan.schedule.start" => {
            if args.len() != 8 {
                return bad("fan.schedule.start requires layout, mask, power, software, offset, cpu vendor, cpu name, curves");
            }
            if state.hardware_disabled {
                return (err("disabled", "hardware access is disabled"), Action::Continue);
            }
            let (Ok(layout), Ok(mask), Ok(power), Ok(offset), Ok(vendor)) = (
                parse_i32(args[0]), parse_i32(args[1]), parse_i32(args[2]), parse_i32(args[4]), parse_i32(args[5]),
            ) else {
                return bad("fan.schedule.start numeric field");
            };
            let Ok(software) = parse_bool(args[3]) else { return bad("software"); };
            let Ok(cpu_name) = parse_b64_text(args[6]) else { return bad("cpu name"); };
            let Ok(curves) = parse_b64_text(args[7]) else { return bad("curves"); };
            if cpu_name.len() > 256 || curves.len() > 8192 {
                return bad("fan.schedule.start field length");
            }
            let config = match FanScheduler::parse_config(layout, mask, power, software, offset, vendor, &cpu_name, &curves) {
                Ok(config) => config,
                Err(message) => return (err("bad_request", message), Action::Continue),
            };
            let (start_mask, start_power, start_software, start_offset) =
                (config.manual_mask, config.power_mode, config.software, config.offset);
            match state.fan_scheduler.start(state, config) {
                Ok(()) => {
                    state.log.write(&format!(
                        "fan schedule started mask={} power={} software={} offset={}",
                        start_mask, start_power, start_software, start_offset
                    ));
                    (ok(vec![]), Action::Continue)
                }
                Err(message) => {
                    state.log.write(&format!("fan schedule start rejected: {}", message));
                    (err("schedule", message), Action::Continue)
                }
            }
        }
        "fan.schedule.stop" => {
            if args.len() != 1 {
                return bad("fan.schedule.stop requires release flag");
            }
            let Ok(release) = parse_bool(args[0]) else { return bad("release"); };
            let released = state.fan_scheduler.stop(state, release);
            state.log.write(&format!("fan schedule stop release={} released={}", release, released));
            (ok(vec![bool_field(released)]), Action::Continue)
        }
        "fan.schedule.status" => {
            if !args.is_empty() {
                return bad("fan.schedule.status takes no arguments");
            }
            let status = state.fan_scheduler.status();
            let milli = |value: Option<f64>| value
                .map(|v| ((v * 1000.0).round() as i64).to_string())
                .unwrap_or_else(|| "-1".to_string());
            (
                ok(vec![
                    bool_field(status.active),
                    status.current_duty.to_string(),
                    milli(status.last_cpu),
                    milli(status.last_gpu),
                    b64_text(&status.error),
                    bool_field(status.release_pending),
                    status.power_mode.to_string(),
                    bool_field(status.software),
                    status.manual_mask.to_string(),
                ]),
                Action::Continue,
            )
        }
        "tray.status" => {
            if args.len() != 3 {
                return bad("tray.status requires cpu vendor, cpu name, flags");
            }
            let (Ok(vendor), Ok(flags)) = (parse_i32(args[0]), parse_i32(args[2])) else {
                return bad("tray.status numeric field");
            };
            let Ok(cpu_name) = parse_b64_text(args[1]) else { return bad("cpu name"); };
            if !(0..=3).contains(&vendor) || !(0..=7).contains(&flags) || cpu_name.len() > 256 {
                return bad("tray.status field range");
            }
            let data = tray_status::sample(state, vendor, &cpu_name, flags);
            (ok(tray_status::format_fields(&data)), Action::Continue)
        }
        "hotkeys.start" => {
            if state.hardware_disabled {
                (err("disabled", "hardware access is disabled"), Action::Continue)
            } else {
                state.hotkeys.start(state.clone());
                (ok(vec![]), Action::Continue)
            }
        }
        "hotkeys.status" => {
            let (running, status) = state.hotkeys.status();
            (ok(vec![bool_field(running), b64_text(&status)]), Action::Continue)
        }
        "hotkeys.restart" => {
            state.hotkeys.request_restart();
            (ok(vec![]), Action::Continue)
        }
        "events.subscribe" => {
            let (id, receiver) = state.events.subscribe();
            (ok(vec![]), Action::EventStream(id, receiver))
        }
        "shutdown" => {
            let release = if args.is_empty() {
                true
            } else if args.len() == 1 {
                match parse_bool(args[0]) {
                    Ok(value) => value,
                    Err(_) => return bad("shutdown release flag"),
                }
            } else {
                return bad("shutdown takes at most one release flag");
            };
            let released = state.fan_scheduler.stop(state, release);
            if release {
                let _ = state.dchu.restore_manual_fans();
            }
            state.hotkeys.stop();
            state.log.write(&format!("shutdown release={} fan_released={}", release, released));
            (ok(vec![]), Action::Exit)
        }
        _ => (err("unknown", format!("unknown command {}", op)), Action::Continue),
    }
}

fn token_matches(expected: &[u8], actual: &str) -> bool {
    let actual = actual.as_bytes();
    if actual.len() != expected.len() {
        return false;
    }
    let mut difference = 0u8;
    for (left, right) in expected.iter().zip(actual.iter()) {
        difference |= left ^ right;
    }
    difference == 0
}

fn handle_runtime(args: &[&str], state: &State) -> Response {
    if args.len() != 9 {
        return err("bad_request", "runtime.evaluate requires 9 inputs");
    }
    let visible = match parse_bool(args[0]) { Ok(v) => v, Err(_) => return err("bad_request", "visible") };
    let efficiency = match parse_bool(args[1]) { Ok(v) => v, Err(_) => return err("bad_request", "efficiency") };
    let fan_work = match parse_bool(args[2]) { Ok(v) => v, Err(_) => return err("bad_request", "fan_work") };
    let telemetry_idle = match parse_bool(args[3]) { Ok(v) => v, Err(_) => return err("bad_request", "telemetry_idle") };
    let foreground = match parse_bool(args[4]) { Ok(v) => v, Err(_) => return err("bad_request", "foreground") };
    let safe = match parse_bool(args[5]) { Ok(v) => v, Err(_) => return err("bad_request", "safe") };
    let startup = match parse_bool(args[6]) { Ok(v) => v, Err(_) => return err("bad_request", "startup") };
    let idle_ms = match parse_u64(args[7]) { Ok(v) => v, Err(_) => return err("bad_request", "idle_ms") };
    let since_trim_ms = match parse_u64(args[8]) { Ok(v) => v, Err(_) => return err("bad_request", "since_trim_ms") };
    let input = RuntimePolicyInput {
        window_visible: visible,
        efficiency_enabled: efficiency,
        fan_work_active: fan_work,
        telemetry_idle,
        app_foreground: foreground,
        safe_mode: safe || state.safe_mode,
        startup_complete: startup,
        idle_time_ms: idle_ms,
        since_last_trim_ms: since_trim_ms,
    };
    let plan = runtime_policy::evaluate(&input);
    // Pure policy evaluation: each client applies the returned plan to its own process.
    // The resident core must never throttle or trim itself because the UI is hidden.
    state.touch();
    ok(vec![
        bool_field(plan.background_throttle),
        bool_field(plan.pause_telemetry),
        bool_field(plan.trim_after_background),
        bool_field(plan.trim_idle),
    ])
}

fn handle_settings_get(state: &State) -> Response {
    let generation = state.settings.generation();
    match state.settings.read() {
        ReadResult::Ok(data) => ok(vec![generation.to_string(), "ok".to_string(), b64_encode(&data)]),
        ReadResult::Missing => ok(vec![generation.to_string(), "missing".to_string(), String::new()]),
        ReadResult::Unsafe => ok(vec![generation.to_string(), "unsafe".to_string(), String::new()]),
        ReadResult::TooLarge => ok(vec![generation.to_string(), "too_large".to_string(), String::new()]),
        ReadResult::Failed => ok(vec![generation.to_string(), "failed".to_string(), String::new()]),
    }
}

fn handle_settings_put(args: &[&str], state: &State) -> Response {
    if args.is_empty() || args.len() > 2 || args[0].len() > MAX_ENCODED_SETTINGS_BYTES {
        return err("bad_request", "settings.put requires the encoded document and optional generation");
    }
    let expected = if args.len() == 2 {
        match args[1].parse::<u64>() {
            Ok(value) => Some(value),
            Err(_) => return err("bad_request", "invalid settings generation"),
        }
    } else {
        None
    };
    let Ok(data) = b64_decode(args[0]) else {
        return err("bad_request", "invalid settings encoding");
    };
    if data.len() > MAX_SETTINGS_BYTES {
        return err("size", "settings document too large");
    }
    let Ok(text) = std::str::from_utf8(&data) else {
        return err("encoding", "settings document must be UTF-8");
    };
    let trimmed = text.trim_start_matches('\u{feff}').trim();
    if !trimmed.starts_with('{') || !trimmed.ends_with('}') {
        return err("format", "settings document must be a JSON object");
    }
    match state.settings.write_checked(&data, expected) {
        Ok(generation) => {
            state.log.write(&format!("settings saved generation={}", generation));
            ok(vec![generation.to_string()])
        }
        Err(code) => err(code, "settings write failed"),
    }
}

fn uptime_ms(state: &State) -> u64 {
    state.start.elapsed().as_millis().min(u64::MAX as u128) as u64
}

fn bad(field: &str) -> (Response, Action) {
    (err("bad_request", format!("invalid field: {}", field)), Action::Continue)
}

fn close_bad(field: &str) -> (Response, Action) {
    (err("bad_request", format!("invalid field: {}", field)), Action::Close)
}
