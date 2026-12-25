//! AMB-17: which program is in front, and whether another one that changes the screen runs. No titles, and nothing is stored.
use crate::screen::Front;
use std::mem::{size_of, zeroed};
use windows_sys::Win32::{
    Foundation::{CloseHandle, HWND, INVALID_HANDLE_VALUE, RECT},
    Graphics::Gdi::{GetMonitorInfoW, MonitorFromWindow, MONITORINFO, MONITOR_DEFAULTTONULL},
    System::{
        Diagnostics::ToolHelp::{CreateToolhelp32Snapshot, Process32FirstW, Process32NextW, PROCESSENTRY32W, TH32CS_SNAPPROCESS},
        Threading::{OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION},
    },
    UI::WindowsAndMessaging::{
        GetForegroundWindow, GetWindowLongPtrW, GetWindowRect, GetWindowThreadProcessId, IsWindowVisible, IsZoomed, GWL_STYLE, WS_CAPTION,
    },
};

pub trait Outside: Send {
    fn front(&mut self) -> Front;
    /// `program`: its file name in small letters.
    fn runs(&mut self, program: &str) -> bool;
}

/// Its thread has to see true pixels.
pub struct Real;

fn path(window: HWND) -> String {
    let mut path = vec![0u16; 32768];
    let mut length = path.len() as u32;
    // SAFETY: the process handle is closed here; the length is that of the buffer
    unsafe {
        let mut id = 0;
        GetWindowThreadProcessId(window, &mut id);
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, id);
        if process.is_null() {
            return String::new();
        }
        let fine = QueryFullProcessImageNameW(process, 0, path.as_mut_ptr(), &mut length) != 0;
        CloseHandle(process);
        if fine { String::from_utf16_lossy(&path[..length as usize]) } else { String::new() }
    }
}

/// A maximised window with a title bar covers the display when the taskbar hides itself; that is no fullscreen program.
fn covers(window: HWND) -> bool {
    // SAFETY: plain queries; the size says which structure is meant
    unsafe {
        if IsZoomed(window) != 0 && GetWindowLongPtrW(window, GWL_STYLE) as u32 & WS_CAPTION == WS_CAPTION {
            return false;
        }
        let monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
        let (mut at, mut info): (RECT, MONITORINFO) = (zeroed(), zeroed());
        info.cbSize = size_of::<MONITORINFO>() as u32;
        if monitor.is_null() || GetWindowRect(window, &mut at) == 0 || GetMonitorInfoW(monitor, &mut info) == 0 {
            return false;
        }
        let all = info.rcMonitor;
        at.left <= all.left && at.top <= all.top && at.right >= all.right && at.bottom >= all.bottom
    }
}

impl Outside for Real {
    fn front(&mut self) -> Front {
        // SAFETY: plain queries
        let window = unsafe { GetForegroundWindow() };
        if window.is_null() || unsafe { IsWindowVisible(window) } == 0 {
            return Front::default();
        }
        Front { path: path(window), covers: covers(window) }
    }

    fn runs(&mut self, program: &str) -> bool {
        // SAFETY: the size says which structure is meant; the list is closed here
        unsafe {
            let all = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if all == INVALID_HANDLE_VALUE {
                return false;
            }
            let mut one: PROCESSENTRY32W = zeroed();
            one.dwSize = size_of::<PROCESSENTRY32W>() as u32;
            let mut more = Process32FirstW(all, &mut one) != 0;
            let mut found = false;
            while more && !found {
                let name = &one.szExeFile;
                let name = String::from_utf16_lossy(&name[..name.iter().position(|c| *c == 0).unwrap_or(name.len())]);
                found = name.to_lowercase() == program;
                more = Process32NextW(all, &mut one) != 0;
            }
            CloseHandle(all);
            found
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_running_program_is_found_by_its_name() {
        let own = std::env::current_exe().unwrap();
        assert!(Real.runs(&own.file_name().unwrap().to_string_lossy().to_lowercase()));
        assert!(!Real.runs("no-such-program.exe"));
    }
}
