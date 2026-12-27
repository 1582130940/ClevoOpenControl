// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! PawnIO transport owned by the core service.
//!
//! Signed modules are loaded and executed only inside this process. The UI may request
//! only the app-private modules bundled with COC and the documented IOCTL names declared
//! for each module; arbitrary paths and unknown device functions are rejected.

use std::collections::HashMap;
use std::fs;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::Mutex;
use windows_sys::Win32::Foundation::{
    CloseHandle, GetLastError, GENERIC_READ, GENERIC_WRITE, HANDLE, INVALID_HANDLE_VALUE,
};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, FILE_ATTRIBUTE_NORMAL, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING,
};
use windows_sys::Win32::System::IO::DeviceIoControl;

use crate::settings::wide;

const DEVICE_PATHS: [&str; 2] = [r"\\.\PawnIO", r"\\?\GLOBALROOT\Device\PawnIO"];
const IOCTL_LOAD_BINARY: u32 = (41394u32 << 16) | (0x821u32 << 2);
const IOCTL_EXECUTE_FN: u32 = (41394u32 << 16) | (0x841u32 << 2);
const MAX_MODULE_BYTES: u64 = 16 * 1024 * 1024;

const MODULES: [(&str, &[&str]); 6] = [
    ("IntelMSR.bin", &["ioctl_read_msr"]),
    ("AMDFamily17.bin", &["ioctl_read_msr", "ioctl_read_smn"]),
    ("IntelPCHThermal.bin", &["ioctl_read_raw", "ioctl_identity"]),
    ("IntelOOBMSM.bin", &["ioctl_identity", "ioctl_read_dword"]),
    ("SmbusI801.bin", &["ioctl_identity", "ioctl_smbus_xfer"]),
    ("LpcACPIEC.bin", &["ioctl_pio_read", "ioctl_pio_write"]),
];

struct Session {
    handle: usize,
    allowed_functions: &'static [&'static str],
}

pub struct PawnIo {
    app_dir: PathBuf,
    safe_mode: bool,
    next_session: AtomicU32,
    sessions: Mutex<HashMap<u32, Session>>,
}

impl PawnIo {
    pub fn new(app_dir: &str, safe_mode: bool) -> Self {
        let canonical = fs::canonicalize(app_dir).unwrap_or_else(|_| PathBuf::from(app_dir));
        Self {
            app_dir: canonical,
            safe_mode,
            next_session: AtomicU32::new(1),
            sessions: Mutex::new(HashMap::new()),
        }
    }

    pub fn present(&self) -> bool {
        if self.safe_mode {
            return false;
        }
        match open_device() {
            Some(handle) => {
                unsafe { CloseHandle(handle) };
                true
            }
            None => false,
        }
    }

    pub fn load(&self, module_name: &str) -> Result<u32, String> {
        if self.safe_mode {
            return Err("safe mode".to_string());
        }
        let Some((_, allowed_functions)) = MODULES.iter().find(|(name, _)| *name == module_name) else {
            return Err("module not allowed".to_string());
        };
        let module_path = self.resolve_module(module_name).ok_or_else(|| "module not found".to_string())?;
        let metadata = fs::metadata(&module_path).map_err(|_| "module not found".to_string())?;
        if !metadata.is_file() || metadata.len() == 0 || metadata.len() > MAX_MODULE_BYTES {
            return Err("invalid module size".to_string());
        }
        let blob = fs::read(&module_path).map_err(|_| "module read failed".to_string())?;
        if blob.is_empty() || blob.len() as u64 > MAX_MODULE_BYTES {
            return Err("invalid module size".to_string());
        }
        let handle = open_device().ok_or_else(|| {
            format!("open PawnIO failed (Win32={})", unsafe { GetLastError() })
        })?;
        let mut returned = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                handle,
                IOCTL_LOAD_BINARY,
                blob.as_ptr() as *const core::ffi::c_void,
                blob.len() as u32,
                std::ptr::null_mut(),
                0,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            let error = unsafe { GetLastError() };
            unsafe { CloseHandle(handle) };
            return Err(format!("module rejected (Win32={})", error));
        }
        let session = self.next_session.fetch_add(1, Ordering::Relaxed);
        let mut sessions = self.sessions.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        sessions.insert(session, Session { handle: handle as usize, allowed_functions });
        Ok(session)
    }

    pub fn execute(&self, session: u32, name: &str, input_blob: &[u8], output_length: usize) -> Result<Vec<u8>, String> {
        if self.safe_mode {
            return Err("safe mode".to_string());
        }
        if name.is_empty() || name.len() > 31 || !name.bytes().all(|b| (0x20..=0x7E).contains(&b)) {
            return Err("invalid function name".to_string());
        }
        if input_blob.len() % 8 != 0 || input_blob.len() > 32 * 8 {
            return Err("invalid input".to_string());
        }
        if output_length > 64 {
            return Err("invalid output length".to_string());
        }
        let mut input = vec![0u8; 32 + input_blob.len()];
        input[..name.len()].copy_from_slice(name.as_bytes());
        input[32..].copy_from_slice(input_blob);
        let sessions = self.sessions.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        let Some(session) = sessions.get(&session) else {
            return Err("unknown session".to_string());
        };
        if !session.allowed_functions.iter().any(|allowed| *allowed == name) {
            return Err("function not allowed for module".to_string());
        }
        let handle = session.handle as HANDLE;
        let mut returned = 0u32;
        if output_length == 0 {
            let ok = unsafe {
                DeviceIoControl(
                    handle,
                    IOCTL_EXECUTE_FN,
                    input.as_ptr() as *const core::ffi::c_void,
                    input.len() as u32,
                    std::ptr::null_mut(),
                    0,
                    &mut returned,
                    std::ptr::null_mut(),
                )
            };
            return if ok != 0 && returned == 0 {
                Ok(Vec::new())
            } else {
                Err("execute failed".to_string())
            };
        }
        let mut output = vec![0u8; output_length * 8];
        let ok = unsafe {
            DeviceIoControl(
                handle,
                IOCTL_EXECUTE_FN,
                input.as_ptr() as *const core::ffi::c_void,
                input.len() as u32,
                output.as_mut_ptr() as *mut core::ffi::c_void,
                output.len() as u32,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 || returned as usize != output.len() {
            return Err("execute failed".to_string());
        }
        Ok(output)
    }

    pub fn close(&self, session: u32) {
        let mut sessions = self.sessions.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if let Some(session) = sessions.remove(&session) {
            unsafe { CloseHandle(session.handle as HANDLE) };
        }
    }

    fn resolve_module(&self, module_name: &str) -> Option<PathBuf> {
        let candidates = [
            self.app_dir.join("PawnIO").join(module_name),
            self.app_dir.join(module_name),
            self.app_dir.join("Assets").join("PawnIO").join(module_name),
        ];
        for candidate in candidates {
            if !candidate.is_file() {
                continue;
            }
            let Ok(canonical) = fs::canonicalize(&candidate) else { continue; };
            if !canonical.starts_with(&self.app_dir) {
                continue;
            }
            return Some(canonical);
        }
        None
    }
}

impl Drop for PawnIo {
    fn drop(&mut self) {
        let mut sessions = self.sessions.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        for (_, session) in sessions.drain() {
            unsafe { CloseHandle(session.handle as HANDLE) };
        }
    }
}

fn open_device() -> Option<HANDLE> {
    for path in DEVICE_PATHS {
        let wide_path = wide(path);
        let handle = unsafe {
            CreateFileW(
                wide_path.as_ptr(),
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                std::ptr::null(),
                OPEN_EXISTING,
                FILE_ATTRIBUTE_NORMAL,
                std::ptr::null_mut(),
            )
        };
        if handle != INVALID_HANDLE_VALUE && !handle.is_null() {
            return Some(handle);
        }
    }
    None
}
