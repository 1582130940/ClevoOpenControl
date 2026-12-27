// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Discrete GPU presence and PnP power-state queries owned by the core service.
//!
//! CfgMgr32 reads the display-adapter class list and DEVPKEY_Device_PowerData without
//! waking the GPU, matching the managed DgpuPowerService. Adapter names come from the
//! device registry keys so the Rust name classifier can identify discrete adapters.

use std::sync::Mutex;
use std::time::{Duration, Instant};

use coc_core::gpu_rules::{is_discrete_gpu_name, is_virtual_gpu_name};
use windows_sys::core::GUID;
use windows_sys::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_DevNode_PropertyW, CM_Get_DevNode_Status, CM_Get_Device_ID_ListW, CM_Get_Device_ID_List_SizeW,
    CM_Locate_DevNodeW, CR_SUCCESS, DN_STARTED, CM_GETIDLIST_FILTER_CLASS, CM_GETIDLIST_FILTER_PRESENT,
    CM_PROB_DISABLED,
};
use windows_sys::Win32::Devices::Properties::DEVPROPTYPE;
use windows_sys::Win32::Foundation::DEVPROPKEY;
use windows_sys::Win32::System::Registry::{
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_LOCAL_MACHINE, KEY_READ, REG_SZ,
};

use crate::settings::wide;

const DISPLAY_CLASS_FILTER: &str = "{4d36e968-e325-11ce-bfc1-08002be10318}";
const ADAPTER_CACHE: Duration = Duration::from_secs(10);
const POWER_STATE_D3: i32 = 4;

/// Managed GpuPowerState values: Unknown 0, Active 1, D3Sleep 2, Disabled 3.
pub const GPU_UNKNOWN: i32 = 0;
pub const GPU_ACTIVE: i32 = 1;
pub const GPU_D3_SLEEP: i32 = 2;
pub const GPU_DISABLED: i32 = 3;

const DEV_PKEY_DEVICE_POWER_DATA: DEVPROPKEY = DEVPROPKEY {
    fmtid: GUID::from_u128(0xa45c254e_df1c_4efd_8020_67d146a850e0),
    pid: 32,
};

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FanGpuState {
    pub sleeping: bool,
    pub single_active: bool,
    pub ambiguous: bool,
}

struct AdapterCache {
    at: Option<Instant>,
    adapters: Vec<(String, Vec<u16>, Vec<u16>)>,
}

pub struct GpuPowerMonitor {
    cache: Mutex<AdapterCache>,
}

impl GpuPowerMonitor {
    pub fn new() -> Self {
        Self {
            cache: Mutex::new(AdapterCache { at: None, adapters: Vec::new() }),
        }
    }

    /// Present discrete display adapters: (device instance id, wide id, wide name).
    fn discrete_adapters(&self) -> Vec<(String, Vec<u16>, Vec<u16>)> {
        let mut cache = self.cache.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        if cache.at.map(|at| at.elapsed() < ADAPTER_CACHE).unwrap_or(false) {
            return cache.adapters.clone();
        }
        let instances = enumerate_display_instance_ids();
        let mut adapters = Vec::new();
        for instance in instances {
            let name = adapter_friendly_name(&instance).unwrap_or_default();
            if name.trim().is_empty() || is_virtual_gpu_name(&name) || !is_discrete_gpu_name(&name) {
                continue;
            }
            let mut devinst = 0u32;
            let idw = wide(&instance);
            if unsafe { CM_Locate_DevNodeW(&mut devinst, idw.as_ptr(), 0) } != CR_SUCCESS {
                continue;
            }
            adapters.push((instance, idw, wide(&name)));
        }
        cache.at = Some(Instant::now());
        cache.adapters = adapters.clone();
        adapters
    }

    /// Power states (managed enum values) for every present discrete display adapter.
    pub fn discrete_states(&self) -> Vec<i32> {
        self.discrete_adapters()
            .iter()
            .map(|(_, idw, _)| query_state(idw))
            .collect()
    }

    /// Consistent fan-scheduler view of every discrete adapter, matching
    /// FanSchedulerRules.TrySleepState and the single-active NVML fallback.
    pub fn fan_state(&self) -> FanGpuState {
        classify_fan_state(&self.discrete_states())
    }
}

fn classify_fan_state(states: &[i32]) -> FanGpuState {
    let sleeping = states.iter().any(|s| *s == GPU_D3_SLEEP || *s == GPU_DISABLED);
    let awake = states.iter().any(|s| *s == GPU_ACTIVE);
    let unknown = states.iter().any(|s| *s == GPU_UNKNOWN);
    FanGpuState {
        sleeping,
        single_active: states.len() == 1 && states[0] == GPU_ACTIVE,
        ambiguous: sleeping && (awake || unknown),
    }
}

fn query_state(idw: &[u16]) -> i32 {
    let mut devinst = 0u32;
    if unsafe { CM_Locate_DevNodeW(&mut devinst, idw.as_ptr(), 0) } != CR_SUCCESS {
        return GPU_UNKNOWN;
    }
    let mut status = 0u32;
    let mut problem = 0u32;
    if unsafe { CM_Get_DevNode_Status(&mut status, &mut problem, devinst, 0) } != CR_SUCCESS {
        return GPU_UNKNOWN;
    }
    if problem == CM_PROB_DISABLED || (status & DN_STARTED) == 0 {
        return GPU_DISABLED;
    }
    let mut buffer = [0u8; 64];
    let mut size = buffer.len() as u32;
    let mut property_type: DEVPROPTYPE = 0;
    let result = unsafe {
        CM_Get_DevNode_PropertyW(
            devinst,
            &DEV_PKEY_DEVICE_POWER_DATA,
            &mut property_type,
            buffer.as_mut_ptr(),
            &mut size,
            0,
        )
    };
    if result == CR_SUCCESS && size >= 8 {
        let current = i32::from_le_bytes([buffer[4], buffer[5], buffer[6], buffer[7]]);
        if current == POWER_STATE_D3 {
            return GPU_D3_SLEEP;
        }
        if current > 0 && current < POWER_STATE_D3 {
            return GPU_ACTIVE;
        }
    }
    GPU_ACTIVE
}

fn enumerate_display_instance_ids() -> Vec<String> {
    let filter = wide(DISPLAY_CLASS_FILTER);
    let flags = CM_GETIDLIST_FILTER_PRESENT | CM_GETIDLIST_FILTER_CLASS;
    let mut length = 0u32;
    if unsafe { CM_Get_Device_ID_List_SizeW(&mut length, filter.as_ptr(), flags) } != CR_SUCCESS
        || length == 0
        || length > 65536
    {
        return Vec::new();
    }
    let mut buffer = vec![0u16; length as usize];
    if unsafe { CM_Get_Device_ID_ListW(filter.as_ptr(), buffer.as_mut_ptr(), length, flags) } != CR_SUCCESS {
        return Vec::new();
    }
    let mut result = Vec::new();
    let mut start = 0usize;
    for i in 0..buffer.len() {
        if buffer[i] != 0 {
            continue;
        }
        if i > start {
            if let Ok(text) = String::from_utf16(&buffer[start..i]) {
                if !text.is_empty() {
                    result.push(text);
                }
            }
        }
        start = i + 1;
    }
    result
}

fn adapter_friendly_name(instance_id: &str) -> Option<String> {
    let enum_key = format!(r"SYSTEM\CurrentControlSet\Enum\{}", instance_id);
    if let Some(friendly) = read_registry_string(&enum_key, "FriendlyName") {
        if !friendly.trim().is_empty() {
            return Some(friendly.trim().to_string());
        }
    }
    if let Some(driver) = read_registry_string(&enum_key, "Driver") {
        if !driver.trim().is_empty() {
            let class_key = format!(r"SYSTEM\CurrentControlSet\Control\Class\{}", driver);
            if let Some(desc) = read_registry_string(&class_key, "DriverDesc") {
                if !desc.trim().is_empty() {
                    return Some(desc.trim().to_string());
                }
            }
        }
    }
    if let Some(desc) = read_registry_string(&enum_key, "DeviceDesc") {
        let trimmed = desc.trim();
        if !trimmed.is_empty() {
            let text = trimmed.rsplit(';').next().unwrap_or(trimmed);
            return Some(text.trim().to_string());
        }
    }
    None
}

fn read_registry_string(subkey: &str, value: &str) -> Option<String> {
    let subkey_w = wide(subkey);
    let value_w = wide(value);
    let mut key: HKEY = std::ptr::null_mut();
    let opened = unsafe {
        RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            subkey_w.as_ptr(),
            0,
            KEY_READ,
            &mut key,
        )
    };
    if opened != 0 || key.is_null() {
        return None;
    }
    let mut value_type = 0u32;
    let mut size = 0u32;
    let query = unsafe {
        RegQueryValueExW(
            key,
            value_w.as_ptr(),
            std::ptr::null(),
            &mut value_type,
            std::ptr::null_mut(),
            &mut size,
        )
    };
    if query != 0 || size == 0 || size > 8192 || value_type != REG_SZ {
        unsafe { RegCloseKey(key) };
        return None;
    }
    let mut bytes = vec![0u8; size as usize];
    let query = unsafe {
        RegQueryValueExW(
            key,
            value_w.as_ptr(),
            std::ptr::null(),
            &mut value_type,
            bytes.as_mut_ptr(),
            &mut size,
        )
    };
    unsafe { RegCloseKey(key) };
    if query != 0 || size < 2 {
        return None;
    }
    let units: Vec<u16> = bytes[..size as usize]
        .chunks_exact(2)
        .map(|pair| u16::from_le_bytes([pair[0], pair[1]]))
        .take_while(|unit| *unit != 0)
        .collect();
    String::from_utf16(&units).ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn power_state_decode_matches_managed_semantics() {
        // Pure helper mirroring query_state's buffer decode.
        fn decode(size: u32, bytes: [u8; 8]) -> i32 {
            if size >= 8 {
                let current = i32::from_le_bytes([bytes[4], bytes[5], bytes[6], bytes[7]]);
                if current == POWER_STATE_D3 {
                    return GPU_D3_SLEEP;
                }
                if current > 0 && current < POWER_STATE_D3 {
                    return GPU_ACTIVE;
                }
            }
            GPU_ACTIVE
        }
        assert_eq!(decode(8, [0, 0, 0, 0, 4, 0, 0, 0]), GPU_D3_SLEEP);
        assert_eq!(decode(8, [0, 0, 0, 0, 1, 0, 0, 0]), GPU_ACTIVE);
        assert_eq!(decode(4, [0, 0, 0, 0, 4, 0, 0, 0]), GPU_ACTIVE);
    }

    #[test]
    fn fan_state_preserves_awake_and_unknown_states() {
        let active = classify_fan_state(&[GPU_ACTIVE]);
        assert!(!active.sleeping && active.single_active && !active.ambiguous);
        let unknown = classify_fan_state(&[GPU_UNKNOWN]);
        assert!(!unknown.sleeping && !unknown.single_active && !unknown.ambiguous);
        let empty = classify_fan_state(&[]);
        assert!(!empty.sleeping && !empty.single_active && !empty.ambiguous);
        let sleeping = classify_fan_state(&[GPU_D3_SLEEP]);
        assert!(sleeping.sleeping && !sleeping.single_active && !sleeping.ambiguous);
        let disabled = classify_fan_state(&[GPU_DISABLED]);
        assert!(disabled.sleeping && !disabled.ambiguous);
        let mixed = classify_fan_state(&[GPU_D3_SLEEP, GPU_ACTIVE]);
        assert!(mixed.sleeping && mixed.ambiguous);
        let mixed_unknown = classify_fan_state(&[GPU_D3_SLEEP, GPU_UNKNOWN]);
        assert!(mixed_unknown.sleeping && mixed_unknown.ambiguous);
    }
}
