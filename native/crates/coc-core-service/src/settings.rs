// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Owns the settings document for the core process: reads, atomic writes and a
//! generation counter so a recreated UI window can detect stale caches.

use std::fs::{self, OpenOptions};
use std::io::Write;
use std::path::Path;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Mutex;
use windows_sys::Win32::Storage::FileSystem::{
    GetFileAttributesW, MoveFileExW, FILE_ATTRIBUTE_REPARSE_POINT, INVALID_FILE_ATTRIBUTES,
    MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH,
};

pub const MAX_SETTINGS_BYTES: usize = 4 * 1024 * 1024;

pub enum ReadResult {
    Ok(Vec<u8>),
    Missing,
    Unsafe,
    TooLarge,
    Failed,
}

pub struct SettingsStore {
    path: Option<String>,
    safe_mode: bool,
    generation: AtomicU64,
    temp_counter: AtomicU64,
    write_gate: Mutex<()>,
}

impl SettingsStore {
    pub fn new(path: Option<String>, safe_mode: bool) -> Self {
        let store = Self {
            path,
            safe_mode,
            generation: AtomicU64::new(1),
            temp_counter: AtomicU64::new(0),
            write_gate: Mutex::new(()),
        };
        if !safe_mode {
            if let Some(path) = &store.path {
                // Seed the generation so an overlapping UI instance can tell the file changed.
                if let Ok(metadata) = fs::metadata(path) {
                    if metadata.len() > 0 {
                        store.generation.store(2, Ordering::Relaxed);
                    }
                }
            }
        }
        store
    }

    pub fn generation(&self) -> u64 {
        self.generation.load(Ordering::Relaxed)
    }

    pub fn read(&self) -> ReadResult {
        if self.safe_mode {
            return ReadResult::Unsafe;
        }
        let Some(path) = &self.path else {
            return ReadResult::Missing;
        };
        if is_reparse_point_or_parent(path) {
            return ReadResult::Unsafe;
        }
        match fs::metadata(path) {
            Ok(metadata) => {
                if !metadata.is_file() {
                    return ReadResult::Failed;
                }
                if metadata.len() as usize > MAX_SETTINGS_BYTES {
                    return ReadResult::TooLarge;
                }
                match fs::read(path) {
                    Ok(data) => ReadResult::Ok(data),
                    Err(_) => ReadResult::Failed,
                }
            }
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => ReadResult::Missing,
            Err(_) => ReadResult::Failed,
        }
    }

    pub fn write_checked(&self, data: &[u8], expected_generation: Option<u64>) -> Result<u64, &'static str> {
        let _gate = self.write_gate.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if let Some(expected) = expected_generation {
            if self.generation.load(Ordering::Relaxed) != expected {
                return Err("conflict");
            }
        }
        if self.safe_mode {
            return Err("safe_mode");
        }
        let Some(path) = &self.path else {
            return Err("no_path");
        };
        if data.is_empty() || data.len() > MAX_SETTINGS_BYTES {
            return Err("size");
        }
        if std::str::from_utf8(data).is_err() {
            return Err("encoding");
        }
        if is_reparse_point_or_parent(path) {
            return Err("reparse_point");
        }
        if let Some(parent) = Path::new(path).parent() {
            if !parent.as_os_str().is_empty() {
                if let Err(_) = fs::create_dir_all(parent) {
                    return Err("mkdir");
                }
            }
        }
        let suffix = format!("{}-{}", std::process::id(), self.temp_counter.fetch_add(1, Ordering::Relaxed));
        let temp = format!("{}.{}.tmp", path, suffix);
        let write_result = (|| -> std::io::Result<()> {
            let mut file = OpenOptions::new().write(true).create_new(true).open(&temp)?;
            file.write_all(data)?;
            file.flush()?;
            Ok(())
        })();
        if write_result.is_err() {
            let _ = fs::remove_file(&temp);
            return Err("write");
        }
        let source = wide(&temp);
        let target = wide(path);
        let flags = MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH;
        let moved = unsafe { MoveFileExW(source.as_ptr(), target.as_ptr(), flags) };
        if moved == 0 {
            let _ = fs::remove_file(&temp);
            return Err("replace");
        }
        let generation = self.generation.fetch_add(1, Ordering::Relaxed) + 1;
        Ok(generation)
    }
}

fn is_reparse_point_or_parent(path: &str) -> bool {
    if is_reparse_point(path) {
        return true;
    }
    match Path::new(path).parent() {
        Some(parent) if !parent.as_os_str().is_empty() => is_reparse_point(&parent.to_string_lossy()),
        _ => false,
    }
}

fn is_reparse_point(path: &str) -> bool {
    let wide_path = wide(path);
    let attributes = unsafe { GetFileAttributesW(wide_path.as_ptr()) };
    attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0
}

pub fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}
