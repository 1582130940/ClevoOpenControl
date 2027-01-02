// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

#![windows_subsystem = "windows"]

use std::ffi::OsStr;
use std::os::windows::ffi::OsStrExt;
use std::path::PathBuf;
use std::ptr;

#[repr(C)]
struct StartupInfoW {
    cb: u32,
    lp_reserved: *mut u16,
    lp_desktop: *mut u16,
    lp_title: *mut u16,
    dw_x: u32,
    dw_y: u32,
    dw_x_size: u32,
    dw_y_size: u32,
    dw_x_count_chars: u32,
    dw_y_count_chars: u32,
    dw_fill_attribute: u32,
    dw_flags: u32,
    w_show_window: u16,
    cb_reserved2: u16,
    lp_reserved2: *mut u8,
    h_std_input: isize,
    h_std_output: isize,
    h_std_error: isize,
}

#[repr(C)]
struct ProcessInformation {
    h_process: isize,
    h_thread: isize,
    dw_process_id: u32,
    dw_thread_id: u32,
}

#[repr(C)]
struct ShellExecuteInfoW {
    cb_size: u32,
    f_mask: u32,
    hwnd: isize,
    lp_verb: *const u16,
    lp_file: *const u16,
    lp_parameters: *const u16,
    lp_directory: *const u16,
    n_show: i32,
    h_inst_app: isize,
    lp_id_list: *mut core::ffi::c_void,
    lp_class: *const u16,
    hkey_class: isize,
    dw_hot_key: u32,
    h_icon_or_monitor: isize,
    h_process: isize,
}

const INFINITE: u32 = 0xFFFF_FFFF;
const ERROR_ELEVATION_REQUIRED: u32 = 740;
const SEE_MASK_NOCLOSEPROCESS: u32 = 0x0000_0040;
const SW_SHOWNORMAL: i32 = 1;
const COINIT_APARTMENTTHREADED: u32 = 0x2;
const COINIT_DISABLE_OLE1DDE: u32 = 0x4;

#[link(name = "kernel32")]
extern "system" {
    fn GetCommandLineW() -> *const u16;
    fn GetLastError() -> u32;
    fn SetEnvironmentVariableW(lp_name: *const u16, lp_value: *const u16) -> i32;
    fn CreateProcessW(
        lp_application_name: *const u16,
        lp_command_line: *mut u16,
        lp_process_attributes: *mut core::ffi::c_void,
        lp_thread_attributes: *mut core::ffi::c_void,
        b_inherit_handles: i32,
        dw_creation_flags: u32,
        lp_environment: *mut core::ffi::c_void,
        lp_current_directory: *const u16,
        lp_startup_info: *const StartupInfoW,
        lp_process_information: *mut ProcessInformation,
    ) -> i32;
    fn WaitForSingleObject(h_handle: isize, dw_milliseconds: u32) -> u32;
    fn GetExitCodeProcess(h_process: isize, lp_exit_code: *mut u32) -> i32;
    fn CloseHandle(h_object: isize) -> i32;
}

#[link(name = "shell32")]
extern "system" {
    fn ShellExecuteExW(p_exec_info: *mut ShellExecuteInfoW) -> i32;
}

#[link(name = "ole32")]
extern "system" {
    fn CoInitializeEx(pv_reserved: *mut core::ffi::c_void, dw_co_init: u32) -> i32;
    fn CoUninitialize();
}

fn to_wide_z(s: &OsStr) -> Vec<u16> {
    s.encode_wide().chain(Some(0)).collect()
}

fn raw_args_after_exe() -> Vec<u16> {
    let ptr = unsafe { GetCommandLineW() };
    if ptr.is_null() {
        return Vec::new();
    }
    let mut len = 0usize;
    unsafe {
        while *ptr.add(len) != 0 {
            len += 1;
        }
    }
    let slice = unsafe { std::slice::from_raw_parts(ptr, len) };
    let mut i = 0usize;
    // Skip leading whitespace
    while i < slice.len() && (slice[i] == b' ' as u16 || slice[i] == b'\t' as u16) {
        i += 1;
    }
    // Skip argv[0] (quoted or unquoted)
    if i < slice.len() && slice[i] == b'"' as u16 {
        i += 1;
        while i < slice.len() && slice[i] != b'"' as u16 {
            i += 1;
        }
        if i < slice.len() {
            i += 1;
        }
    } else {
        while i < slice.len() && slice[i] != b' ' as u16 && slice[i] != b'\t' as u16 {
            i += 1;
        }
    }
    while i < slice.len() && (slice[i] == b' ' as u16 || slice[i] == b'\t' as u16) {
        i += 1;
    }
    slice[i..].to_vec()
}

fn should_wait(args_utf16: &[u16]) -> bool {
    if args_utf16.is_empty() {
        return false;
    }
    let text = String::from_utf16_lossy(args_utf16).to_ascii_lowercase();
    text.contains("--exit")
        || text.contains("--setup-logon")
        || text.contains("--setup-profile")
        || text.contains("--remove-autostart")
        || text.contains("--setup-helper")
        || text.contains("--check-acpi")
        || text.contains("--silent")
}

fn strip_setup_helper_prefix(args_utf16: &[u16]) -> Option<Vec<u16>> {
    let text = String::from_utf16_lossy(args_utf16);
    let trimmed = text.trim_start();
    const PREFIX: &str = "--setup-helper";
    if trimmed.len() >= PREFIX.len() && trimmed[..PREFIX.len()].eq_ignore_ascii_case(PREFIX) {
        let rest = &trimmed[PREFIX.len()..];
        if rest.is_empty() || rest.starts_with(' ') || rest.starts_with('\t') {
            return Some(rest.trim_start().encode_utf16().collect());
        }
    }
    None
}

fn main() {
    let exe = match std::env::current_exe() {
        Ok(p) => p,
        Err(_) => std::process::exit(1),
    };
    let root = match exe.parent() {
        Some(p) => p,
        None => std::process::exit(1),
    };
    let app_dir: PathBuf = root.join("app");
    // Point .NET apphost at the bundled private runtime under <root>\host\ and <root>\shared\.
    let env_name = to_wide_z(OsStr::new("DOTNET_ROOT"));
    let env_val = to_wide_z(root.as_os_str());
    unsafe {
        SetEnvironmentVariableW(env_name.as_ptr(), env_val.as_ptr());
    }

    let raw_args = raw_args_after_exe();
    let (target_exe, extra_args) = if let Some(helper_args) = strip_setup_helper_prefix(&raw_args) {
        (app_dir.join("ClevoOpenControl.SetupHelper.exe"), helper_args)
    } else {
        (app_dir.join("ClevoOpenControl.exe"), raw_args)
    };
    let wait_for_child = should_wait(&extra_args) || target_exe.ends_with("ClevoOpenControl.SetupHelper.exe");

    let mut cmd_line = Vec::<u16>::new();
    cmd_line.push(b'"' as u16);
    cmd_line.extend(target_exe.as_os_str().encode_wide());
    cmd_line.push(b'"' as u16);
    if !extra_args.is_empty() {
        cmd_line.push(b' ' as u16);
        cmd_line.extend_from_slice(&extra_args);
    }
    cmd_line.push(0);

    let app_name = to_wide_z(target_exe.as_os_str());
    let work_dir = to_wide_z(app_dir.as_os_str());

    let mut si = StartupInfoW {
        cb: std::mem::size_of::<StartupInfoW>() as u32,
        lp_reserved: ptr::null_mut(),
        lp_desktop: ptr::null_mut(),
        lp_title: ptr::null_mut(),
        dw_x: 0,
        dw_y: 0,
        dw_x_size: 0,
        dw_y_size: 0,
        dw_x_count_chars: 0,
        dw_y_count_chars: 0,
        dw_fill_attribute: 0,
        dw_flags: 0,
        w_show_window: 0,
        cb_reserved2: 0,
        lp_reserved2: ptr::null_mut(),
        h_std_input: 0,
        h_std_output: 0,
        h_std_error: 0,
    };
    let mut pi = ProcessInformation {
        h_process: 0,
        h_thread: 0,
        dw_process_id: 0,
        dw_thread_id: 0,
    };

    let child_process;
    let mut child_thread = 0isize;
    let ok = unsafe {
        CreateProcessW(
            app_name.as_ptr(),
            cmd_line.as_mut_ptr(),
            ptr::null_mut(),
            ptr::null_mut(),
            0,
            0,
            ptr::null_mut(),
            work_dir.as_ptr(),
            &mut si,
            &mut pi,
        )
    };
    if ok != 0 {
        child_process = pi.h_process;
        child_thread = pi.h_thread;
    } else if unsafe { GetLastError() } == ERROR_ELEVATION_REQUIRED {
        let mut params = extra_args.clone();
        params.push(0);
        let mut sei = ShellExecuteInfoW {
            cb_size: std::mem::size_of::<ShellExecuteInfoW>() as u32,
            f_mask: SEE_MASK_NOCLOSEPROCESS,
            hwnd: 0,
            lp_verb: ptr::null(),
            lp_file: app_name.as_ptr(),
            lp_parameters: if extra_args.is_empty() { ptr::null() } else { params.as_ptr() },
            lp_directory: work_dir.as_ptr(),
            n_show: SW_SHOWNORMAL,
            h_inst_app: 0,
            lp_id_list: ptr::null_mut(),
            lp_class: ptr::null(),
            hkey_class: 0,
            dw_hot_key: 0,
            h_icon_or_monitor: 0,
            h_process: 0,
        };
        let com_hr = unsafe { CoInitializeEx(ptr::null_mut(), COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE) };
        let shell_ok = unsafe { ShellExecuteExW(&mut sei) };
        if com_hr >= 0 {
            unsafe { CoUninitialize() };
        }
        if shell_ok == 0 {
            std::process::exit(2);
        }
        child_process = sei.h_process;
    } else {
        std::process::exit(2);
    }

    let mut exit_code = 0u32;
    if wait_for_child && child_process != 0 {
        unsafe {
            WaitForSingleObject(child_process, INFINITE);
            GetExitCodeProcess(child_process, &mut exit_code);
        }
    }
    unsafe {
        if child_thread != 0 {
            CloseHandle(child_thread);
        }
        if child_process != 0 {
            CloseHandle(child_process);
        }
    }
    std::process::exit(exit_code as i32);
}
