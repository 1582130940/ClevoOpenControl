// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Documented Win32 process and system-state helpers implemented with windows-sys.
//! Hardware, driver, WMI and window APIs stay in the managed layers.

#[cfg(windows)]
mod imp {
    use core::ffi::c_void;
    use core::mem::size_of;
    use windows_sys::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS};
    use windows_sys::Win32::System::SystemInformation::GetTickCount;
    use windows_sys::Win32::System::Threading::{
        GetCurrentProcess, SetPriorityClass, SetProcessInformation, SetProcessWorkingSetSize,
        BELOW_NORMAL_PRIORITY_CLASS, MEMORY_PRIORITY_INFORMATION, MEMORY_PRIORITY_NORMAL,
        MEMORY_PRIORITY_VERY_LOW, NORMAL_PRIORITY_CLASS, PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
        PROCESS_POWER_THROTTLING_STATE, ProcessMemoryPriority, ProcessPowerThrottling,
    };
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO};

    pub fn set_background(background: bool) -> bool {
        let process = unsafe { GetCurrentProcess() };
        let priority = if background {
            BELOW_NORMAL_PRIORITY_CLASS
        } else {
            NORMAL_PRIORITY_CLASS
        };
        let mut ok = unsafe { SetPriorityClass(process, priority) } != 0;

        let throttling = PROCESS_POWER_THROTTLING_STATE {
            Version: 1,
            ControlMask: PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask: if background {
                PROCESS_POWER_THROTTLING_EXECUTION_SPEED
            } else {
                0
            },
        };
        if unsafe {
            SetProcessInformation(
                process,
                ProcessPowerThrottling,
                &throttling as *const _ as *const c_void,
                size_of::<PROCESS_POWER_THROTTLING_STATE>() as u32,
            )
        } == 0
        {
            ok = false;
        }

        let memory = MEMORY_PRIORITY_INFORMATION {
            MemoryPriority: if background {
                MEMORY_PRIORITY_VERY_LOW
            } else {
                MEMORY_PRIORITY_NORMAL
            },
        };
        if unsafe {
            SetProcessInformation(
                process,
                ProcessMemoryPriority,
                &memory as *const _ as *const c_void,
                size_of::<MEMORY_PRIORITY_INFORMATION>() as u32,
            )
        } == 0
        {
            ok = false;
        }
        ok
    }

    pub fn trim_working_set() -> bool {
        unsafe { SetProcessWorkingSetSize(GetCurrentProcess(), usize::MAX, usize::MAX) != 0 }
    }

    pub fn idle_time_ms() -> u64 {
        let mut info = LASTINPUTINFO {
            cbSize: size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        if unsafe { GetLastInputInfo(&mut info) } == 0 {
            return 0;
        }
        let now = unsafe { GetTickCount() };
        u64::from(now.wrapping_sub(info.dwTime))
    }

    pub fn is_on_ac_power() -> Option<bool> {
        let mut status: SYSTEM_POWER_STATUS = unsafe { core::mem::zeroed() };
        if unsafe { GetSystemPowerStatus(&mut status) } == 0 || status.ACLineStatus == 255 {
            return None;
        }
        Some(status.ACLineStatus == 1)
    }
}

#[cfg(not(windows))]
mod imp {
    pub fn set_background(_background: bool) -> bool {
        false
    }

    pub fn trim_working_set() -> bool {
        false
    }

    pub fn idle_time_ms() -> u64 {
        0
    }

    pub fn is_on_ac_power() -> Option<bool> {
        None
    }
}

/// Applies background EcoQoS, process priority and memory priority to this process.
pub fn set_background(background: bool) -> bool {
    imp::set_background(background)
}

/// Releases unused pages from this process working set.
pub fn trim_working_set() -> bool {
    imp::trim_working_set()
}

/// Milliseconds since the last keyboard or mouse input, or zero if unavailable.
pub fn idle_time_ms() -> u64 {
    imp::idle_time_ms()
}

/// AC adapter state, or `None` when Windows does not report it.
pub fn is_on_ac_power() -> Option<bool> {
    imp::is_on_ac_power()
}
