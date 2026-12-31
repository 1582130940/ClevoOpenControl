// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

//! Core-hosted Windows system event monitor.
//!
//! A hidden top-level message window listens for suspend/resume, display changes, user
//! preference changes and session ending. On suspend/resume it clears the cached fan
//! telemetry sample; on resume it also asks the hotkey listener to re-arm firmware key
//! events. Every event is published to authenticated event-stream subscribers so the UI
//! keeps receiving the same notifications when it is recreated.

use std::sync::{Arc, OnceLock};
use std::thread;

use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DispatchMessageW, GetMessageW, RegisterClassExW, TranslateMessage,
    MSG, WNDCLASSEXW, WM_DISPLAYCHANGE, WM_ENDSESSION, WM_POWERBROADCAST, WM_QUERYENDSESSION,
    WM_SETTINGCHANGE,
};

use crate::settings::wide;
use crate::State;

const PBT_APMSUSPEND: u32 = 4;
const PBT_APMRESUMESUSPEND: u32 = 7;
const PBT_APMRESUMEAUTOMATIC: u32 = 18;
// A hidden popup tool window still receives broadcast power/session messages (message-only
// windows do not) without appearing in the taskbar, Alt+Tab or task switchers.
const WS_POPUP: u32 = 0x8000_0000;
const WS_EX_TOOLWINDOW: u32 = 0x0000_0080;
const WS_EX_NOACTIVATE: u32 = 0x0800_0000;

static STATE: OnceLock<Arc<State>> = OnceLock::new();

pub fn start(state: Arc<State>) {
    let _ = STATE.set(state);
    if thread::Builder::new()
        .name("coc-core-service-events".to_string())
        .spawn(run_message_loop)
        .is_err()
    {
        log("system event monitor thread failed to start");
    }
}

fn log(message: &str) {
    if let Some(state) = STATE.get() {
        state.log.write(message);
    }
}

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    if let Some(state) = STATE.get() {
        match msg {
            WM_POWERBROADCAST => {
                let code = wparam as u32;
                if code == PBT_APMSUSPEND {
                    state.fan.clear();
                    state.nvml.invalidate();
                    let released = state.fan_scheduler.stop(state, true);
                    let (_, dchu_ok) = state.dchu.restore_manual_fans();
                    state.log.write(&format!("system suspend broadcast fan_released={} dchu_released={}", released, dchu_ok));
                    state.events.publish("event\tsystem\tpower\t0");
                } else if code == PBT_APMRESUMESUSPEND || code == PBT_APMRESUMEAUTOMATIC {
                    state.fan.clear();
                    state.hotkeys.request_restart();
                    state.log.write("system resume broadcast");
                    state.events.publish("event\tsystem\tpower\t1");
                }
            }
            WM_DISPLAYCHANGE => state.events.publish("event\tsystem\tdisplay\t1"),
            WM_SETTINGCHANGE => state.events.publish("event\tsystem\tpreference\t1"),
            WM_QUERYENDSESSION => {
                state.events.publish("event\tsystem\tsession\t1");
                return 1;
            }
            WM_ENDSESSION => {
                if wparam != 0 {
                    state.fan.clear();
                    state.nvml.invalidate();
                    let released = state.fan_scheduler.stop(state, true);
                    let (_, dchu_ok) = state.dchu.restore_manual_fans();
                    state.hotkeys.stop();
                    state.log.write(&format!("session ending fan_released={} dchu_released={}", released, dchu_ok));
                    state.events.publish("event\tsystem\tsession\t1");
                }
            }
            _ => {}
        }
    }
    DefWindowProcW(hwnd, msg, wparam, lparam)
}

fn run_message_loop() {
    unsafe {
        let instance = GetModuleHandleW(std::ptr::null());
        let class_name = wide(&format!("ClevoOpenControl.CoreService.Events.{}", std::process::id()));
        let class = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
            style: 0,
            lpfnWndProc: Some(wnd_proc),
            cbClsExtra: 0,
            cbWndExtra: 0,
            hInstance: instance,
            hIcon: std::ptr::null_mut(),
            hCursor: std::ptr::null_mut(),
            hbrBackground: std::ptr::null_mut(),
            lpszMenuName: std::ptr::null(),
            lpszClassName: class_name.as_ptr(),
            hIconSm: std::ptr::null_mut(),
        };
        if RegisterClassExW(&class) == 0 {
            log("system event window class registration failed");
            return;
        }
        let hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            class_name.as_ptr(),
            std::ptr::null(),
            WS_POPUP,
            0,
            0,
            0,
            0,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            instance,
            std::ptr::null_mut(),
        );
        if hwnd.is_null() {
            log("system event window creation failed");
            return;
        }
        log("system event window ready");
        let mut message: MSG = std::mem::zeroed();
        while GetMessageW(&mut message, std::ptr::null_mut(), 0, 0) > 0 {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        log("system event loop exited");
    }
}
