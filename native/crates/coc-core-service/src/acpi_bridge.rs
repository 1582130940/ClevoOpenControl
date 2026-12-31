// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Direct `AcpiBridge.sys` IOCTL transport for `ACPI\CLV0001`.
//!
//! Talks directly to the published Clevo/Insyde ACPI bridge device interface
//! (`{86994c74-ad43-4812-b7e7-0c420b5c5fd7}`) using its two documented `METHOD_BUFFERED`
//! IOCTLs (`0x00322400` for `_DSM` evaluation and `0x0032240C` for the 4 KiB `AppSettings`
//! registry store). This removes the runtime dependency on `InsydeDCHU.dll` and avoids the
//! vendor DLL's off-by-one trailing write and handle/heap leaks on IOCTL failure.

use std::sync::RwLock;

use windows_sys::core::GUID;
use windows_sys::Win32::Devices::DeviceAndDriverInstallation::{
    CM_Get_Device_Interface_ListW, CM_Get_Device_Interface_List_SizeW,
    CM_GET_DEVICE_INTERFACE_LIST_PRESENT, CR_BUFFER_SMALL, CR_SUCCESS,
};
use windows_sys::Win32::Foundation::{CloseHandle, GENERIC_READ, GENERIC_WRITE, HANDLE, INVALID_HANDLE_VALUE};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, FILE_ATTRIBUTE_NORMAL, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING,
};
use windows_sys::Win32::System::IO::DeviceIoControl;

use crate::settings::wide;

pub const IOCTL_ACPI_DSM: u32 = 0x0032_2400;
pub const IOCTL_APP_SETTINGS: u32 = 0x0032_240C;

const DSM_IN_SIZE: usize = 0x420;
const DSM_OUT_SIZE: usize = 0x40C;
const PACKET_SIZE: usize = 256;
const APP_SETTINGS_SIZE: usize = 4096;
const APP_SETTINGS_WRITE_SIZE: usize = 8 + APP_SETTINGS_SIZE;
const CAMERA_STATE_CMD: i32 = 6;
const WHITE_KB_BRIGHTNESS_CMD: i32 = 61;
const LEGACY_FAN_RPM_CMD: i32 = 0x70;

const INTERFACE_GUID: GUID = GUID {
    data1: 0x8699_4c74,
    data2: 0xad43,
    data3: 0x4812,
    data4: [0xb7, 0xe7, 0x0c, 0x42, 0x0b, 0x5c, 0x5f, 0xd7],
};

// _DSM UUID 93f224e4-fbdc-4bbf-add6-db71bdc0afad in Windows mixed-endian layout.
const DSM_GUID_BYTES: [u8; 16] = [
    0xE4, 0x24, 0xF2, 0x93, 0xDC, 0xFB, 0xBF, 0x4B,
    0xAD, 0xD6, 0xDB, 0x71, 0xBD, 0xC0, 0xAF, 0xAD,
];

#[derive(Debug, PartialEq, Eq)]
pub enum AcpiValue {
    Integer(u32),
    Buffer(Vec<u8>),
}

struct ScopedHandle(HANDLE);

impl Drop for ScopedHandle {
    fn drop(&mut self) {
        if !self.0.is_null() && self.0 != INVALID_HANDLE_VALUE {
            unsafe { CloseHandle(self.0) };
        }
    }
}

pub struct AcpiBridge {
    device_path: RwLock<Vec<u16>>,
}

impl AcpiBridge {
    /// Discovers the present `ACPI#CLV0001#` device interface and verifies that it opens
    /// and answers a read-only `IOCTL_APP_SETTINGS` probe before latching direct IOCTL mode.
    pub fn try_discover() -> Option<Self> {
        for path in enumerate_clv0001_paths() {
            let wide_path = wide(&path);
            let candidate = Self { device_path: RwLock::new(wide_path) };
            let mut probe = [0u8; 4];
            if candidate.read_settings(0, 0, 1, &mut probe).is_some() {
                return Some(candidate);
            }
        }
        None
    }

    pub fn get_integer(&self, cmd: i32) -> Option<(i32, i32)> {
        let input = build_dsm_input(cmd, &[]);
        let output = self.eval_dsm(&input)?;
        match output {
            AcpiValue::Integer(value) => {
                // Direct IOCTL has no error/zero ambiguity. Echo `cmd` as status for getters
                // where 0 is a valid reading (camera off, white backlight off, 0-RPM idle fan).
                let status = if matches!(cmd, CAMERA_STATE_CMD | WHITE_KB_BRIGHTNESS_CMD | LEGACY_FAN_RPM_CMD) {
                    cmd
                } else {
                    value as i32
                };
                Some((status, value as i32))
            }
            AcpiValue::Buffer(_) => None,
        }
    }

    pub fn get_buffer(&self, cmd: i32, scratch: &mut [u8]) -> Option<i32> {
        let input = build_dsm_input(cmd, &[]);
        let AcpiValue::Buffer(data) = self.eval_dsm(&input)? else {
            return None;
        };
        copy_to_scratch(&data, scratch)?;
        Some(cmd)
    }

    pub fn set_data(&self, cmd: i32, payload: &[u8]) -> Option<i32> {
        let input = build_dsm_input(cmd, payload);
        match self.eval_dsm(&input)? {
            AcpiValue::Integer(value) => {
                // 0xFFFFFFFF (ACPI Ones) signals EC unavailable; 0 on a completed _DSM write
                // is normalized to `cmd` so callers distinguish success from transport failure.
                if value == u32::MAX {
                    Some(-1)
                } else if value == 0 {
                    Some(cmd)
                } else {
                    Some(value as i32)
                }
            }
            AcpiValue::Buffer(data) if !data.is_empty() => Some(cmd),
            AcpiValue::Buffer(_) => None,
        }
    }

    pub fn set_data_ex(&self, cmd: i32, payload: &[u8], scratch: &mut [u8]) -> Option<i32> {
        let input = build_dsm_input(cmd, payload);
        let AcpiValue::Buffer(data) = self.eval_dsm(&input)? else {
            return None;
        };
        copy_to_scratch(&data, scratch)?;
        Some(cmd)
    }

    pub fn read_settings(&self, page: i32, offset: i32, length: i32, scratch: &mut [u8]) -> Option<i32> {
        let start = usize::try_from(page).ok()?.checked_mul(PACKET_SIZE)?.checked_add(usize::try_from(offset).ok()?)?;
        let len = usize::try_from(length).ok()?;
        let end = start.checked_add(len)?;
        if end > APP_SETTINGS_SIZE || len > scratch.len() {
            return None;
        }
        let handle = self.open_or_refresh()?;
        let input = build_read_settings_input();
        let mut out = vec![0u8; APP_SETTINGS_SIZE];
        let mut returned = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                handle.0,
                IOCTL_APP_SETTINGS,
                input.as_ptr().cast(),
                input.len() as u32,
                out.as_mut_ptr().cast(),
                out.len() as u32,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 || (returned as usize) < end {
            return None;
        }
        scratch[..len].copy_from_slice(&out[start..end]);
        Some(APP_SETTINGS_SIZE as i32)
    }

    pub fn write_settings(&self, page: i32, offset: i32, payload: &[u8]) -> Option<i32> {
        let input = build_write_settings_input(page, offset, payload)?;
        let handle = self.open_or_refresh()?;
        let mut returned = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                handle.0,
                IOCTL_APP_SETTINGS,
                input.as_ptr().cast(),
                input.len() as u32,
                std::ptr::null_mut(),
                0,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            return None;
        }
        Some(1)
    }

    fn open_or_refresh(&self) -> Option<ScopedHandle> {
        {
            let guard = self.device_path.read().unwrap_or_else(|p| p.into_inner());
            if let Some(handle) = open_device(&guard) {
                return Some(handle);
            }
        }
        // Re-enumerate once in case PnP/resume changed the device interface instance.
        for path in enumerate_clv0001_paths() {
            let wide_path = wide(&path);
            if let Some(handle) = open_device(&wide_path) {
                *self.device_path.write().unwrap_or_else(|p| p.into_inner()) = wide_path;
                return Some(handle);
            }
        }
        None
    }

    fn eval_dsm(&self, input: &[u8; DSM_IN_SIZE]) -> Option<AcpiValue> {
        let handle = self.open_or_refresh()?;
        let mut output = [0u8; DSM_OUT_SIZE];
        let mut returned = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                handle.0,
                IOCTL_ACPI_DSM,
                input.as_ptr().cast(),
                input.len() as u32,
                output.as_mut_ptr().cast(),
                output.len() as u32,
                &mut returned,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            return None;
        }
        parse_acpi_output(&output, returned as usize)
    }
}

fn open_device(wide_path: &[u16]) -> Option<ScopedHandle> {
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
    if handle.is_null() || handle == INVALID_HANDLE_VALUE {
        None
    } else {
        Some(ScopedHandle(handle))
    }
}

fn enumerate_clv0001_paths() -> Vec<String> {
    for _ in 0..3 {
        let mut length = 0u32;
        let status = unsafe {
            CM_Get_Device_Interface_List_SizeW(
                &mut length,
                &INTERFACE_GUID,
                std::ptr::null(),
                CM_GET_DEVICE_INTERFACE_LIST_PRESENT,
            )
        };
        if status != CR_SUCCESS || length <= 1 || length > 32_768 {
            return Vec::new();
        }
        let mut buffer = vec![0u16; length as usize];
        let status = unsafe {
            CM_Get_Device_Interface_ListW(
                &INTERFACE_GUID,
                std::ptr::null(),
                buffer.as_mut_ptr(),
                length,
                CM_GET_DEVICE_INTERFACE_LIST_PRESENT,
            )
        };
        if status == CR_BUFFER_SMALL {
            continue;
        }
        if status != CR_SUCCESS {
            return Vec::new();
        }
        return buffer
            .split(|&unit| unit == 0)
            .filter(|slice| !slice.is_empty())
            .map(String::from_utf16_lossy)
            .filter(|path| path.to_ascii_uppercase().contains("ACPI#CLV0001#"))
            .collect();
    }
    Vec::new()
}

fn copy_to_scratch(data: &[u8], scratch: &mut [u8]) -> Option<()> {
    if scratch.len() <= PACKET_SIZE || data.is_empty() {
        return None;
    }
    scratch[..PACKET_SIZE].fill(0);
    let n = data.len().min(PACKET_SIZE);
    scratch[..n].copy_from_slice(&data[..n]);
    scratch[PACKET_SIZE] = scratch[0];
    Some(())
}

pub fn build_dsm_input(cmd: i32, payload: &[u8]) -> [u8; DSM_IN_SIZE] {
    let mut buf = [0u8; DSM_IN_SIZE];
    buf[0x00..0x10].copy_from_slice(&DSM_GUID_BYTES);
    // +0x10: RevisionId = 0 (already zeroed)
    buf[0x14..0x18].copy_from_slice(b"_DSM");
    buf[0x18..0x1C].copy_from_slice(&(cmd as u32).to_le_bytes());
    buf[0x1C..0x1E].copy_from_slice(&0x0104u16.to_le_bytes()); // ArgBufferSize = 4 + 256
    buf[0x1E..0x20].copy_from_slice(&0x0002u16.to_le_bytes()); // ACPI_METHOD_ARGUMENT_BUFFER
    buf[0x20..0x22].copy_from_slice(&0x0100u16.to_le_bytes()); // ArgDataLength = 256
    let copy_len = payload.len().min(PACKET_SIZE);
    buf[0x22..0x22 + copy_len].copy_from_slice(&payload[..copy_len]);
    buf
}

pub fn parse_acpi_output(output: &[u8], bytes_returned: usize) -> Option<AcpiValue> {
    let mut len = bytes_returned.min(output.len());
    if len < 0x0C {
        return None;
    }
    let declared_len = u32::from_le_bytes(output[0x04..0x08].try_into().ok()?) as usize;
    if declared_len > 0 {
        if declared_len < 0x0C {
            return None;
        }
        len = len.min(declared_len);
    }
    let count = u32::from_le_bytes(output[0x08..0x0C].try_into().ok()?);
    let mut offset = 0x0Cusize;
    for _ in 0..count {
        if offset + 4 > len {
            return None;
        }
        let arg_type = u16::from_le_bytes(output[offset..offset + 2].try_into().ok()?);
        let data_len = u16::from_le_bytes(output[offset + 2..offset + 4].try_into().ok()?) as usize;
        let data_start = offset + 4;
        if data_start + data_len > len {
            return None;
        }
        match arg_type {
            0 if data_len >= 4 => {
                let value = u32::from_le_bytes(output[data_start..data_start + 4].try_into().ok()?);
                return Some(AcpiValue::Integer(value));
            }
            2 => {
                return Some(AcpiValue::Buffer(output[data_start..data_start + data_len].to_vec()));
            }
            _ => {}
        }
        let step = 4usize.checked_add(data_len.max(4))?;
        offset = offset.checked_add(step)?;
    }
    None
}

pub fn build_read_settings_input() -> [u8; 12] {
    let mut buf = [0u8; 12];
    // op = 0 (read), addr = 0, len = 4096 (0x1000)
    buf[6..8].copy_from_slice(&(APP_SETTINGS_SIZE as u16).to_le_bytes());
    buf
}

pub fn build_write_settings_input(page: i32, offset: i32, payload: &[u8]) -> Option<Vec<u8>> {
    let addr = usize::try_from(page).ok()?.checked_mul(PACKET_SIZE)?.checked_add(usize::try_from(offset).ok()?)?;
    if payload.is_empty() || addr.checked_add(payload.len())? > APP_SETTINGS_SIZE {
        return None;
    }
    let mut buf = vec![0u8; APP_SETTINGS_WRITE_SIZE];
    buf[0..4].copy_from_slice(&1u32.to_le_bytes()); // op = 1 (write)
    buf[4..6].copy_from_slice(&(addr as u16).to_le_bytes());
    buf[6..8].copy_from_slice(&(payload.len() as u16).to_le_bytes());
    buf[8..8 + payload.len()].copy_from_slice(payload);
    Some(buf)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dsm_input_matches_insyde_layout() {
        let input = build_dsm_input(0x79, &[0x02, 0x00, 0x00, 0x19]);
        assert_eq!(input.len(), 0x420);
        assert_eq!(&input[0x00..0x10], &DSM_GUID_BYTES);
        assert_eq!(&input[0x10..0x14], &[0, 0, 0, 0]);
        assert_eq!(&input[0x14..0x18], b"_DSM");
        assert_eq!(u32::from_le_bytes(input[0x18..0x1C].try_into().unwrap()), 0x79);
        assert_eq!(u16::from_le_bytes(input[0x1C..0x1E].try_into().unwrap()), 0x0104);
        assert_eq!(u16::from_le_bytes(input[0x1E..0x20].try_into().unwrap()), 0x0002);
        assert_eq!(u16::from_le_bytes(input[0x20..0x22].try_into().unwrap()), 0x0100);
        assert_eq!(&input[0x22..0x26], &[0x02, 0x00, 0x00, 0x19]);
        assert!(input[0x26..].iter().all(|&b| b == 0));
    }

    #[test]
    fn acpi_output_parses_integer_and_buffer() {
        let mut int_out = [0u8; 24];
        int_out[0x08..0x0C].copy_from_slice(&1u32.to_le_bytes());
        int_out[0x0C..0x0E].copy_from_slice(&0u16.to_le_bytes());
        int_out[0x0E..0x10].copy_from_slice(&4u16.to_le_bytes());
        int_out[0x10..0x14].copy_from_slice(&0x1234_5678u32.to_le_bytes());
        assert_eq!(parse_acpi_output(&int_out, 20), Some(AcpiValue::Integer(0x1234_5678)));

        let mut buf_out = vec![0u8; 0x10 + 256];
        buf_out[0x08..0x0C].copy_from_slice(&1u32.to_le_bytes());
        buf_out[0x0C..0x0E].copy_from_slice(&2u16.to_le_bytes());
        buf_out[0x0E..0x10].copy_from_slice(&256u16.to_le_bytes());
        buf_out[0x10] = 0xAB;
        buf_out[0x10 + 18] = 55;
        match parse_acpi_output(&buf_out, buf_out.len()) {
            Some(AcpiValue::Buffer(bytes)) => {
                assert_eq!(bytes.len(), 256);
                assert_eq!(bytes[0], 0xAB);
                assert_eq!(bytes[18], 55);
            }
            other => panic!("expected buffer, got {:?}", other),
        }
    }

    #[test]
    fn app_settings_ioctls_encode_offsets() {
        let read_in = build_read_settings_input();
        assert_eq!(read_in, [0, 0, 0, 0, 0, 0, 0x00, 0x10, 0, 0, 0, 0]);

        let write_in = build_write_settings_input(1, 6, &[1]).unwrap();
        assert_eq!(write_in.len(), 0x1008);
        assert_eq!(u32::from_le_bytes(write_in[0..4].try_into().unwrap()), 1);
        assert_eq!(u16::from_le_bytes(write_in[4..6].try_into().unwrap()), 262);
        assert_eq!(u16::from_le_bytes(write_in[6..8].try_into().unwrap()), 1);
        assert_eq!(write_in[8], 1);
        assert!(build_write_settings_input(16, 0, &[1]).is_none());
    }
}
