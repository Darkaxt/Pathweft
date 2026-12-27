//! What Windows shows now, for `source` to decide on (AMB-12, AMB-15). Window titles are never asked for.
use crate::{
    config::program_key,
    levels::Ramp,
    source::{Desk, Host, Monitor, Rect, Window},
};
use std::{ffi::c_void, mem::size_of, mem::zeroed, ptr::null, ptr::null_mut};
use windows_sys::Win32::{
    Foundation::{CloseHandle, GetLastError, HWND, LPARAM, RECT},
    Graphics::{
        Dwm::{DwmGetWindowAttribute, DWMWA_CLOAKED, DWMWA_EXTENDED_FRAME_BOUNDS},
        Gdi::{
            CreateDCW, DeleteDC, EnumDisplayMonitors, GetMonitorInfoW, MonitorFromWindow, HDC, HMONITOR, MONITORINFO, MONITORINFOEXW,
            MONITOR_DEFAULTTONULL,
        },
    },
    System::{
        StationsAndDesktops::{CloseDesktop, GetUserObjectInformationW, OpenInputDesktop, DESKTOP_READOBJECTS, UOI_NAME},
        Threading::{OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION},
    },
    UI::{
        ColorSystem::GetDeviceGammaRamp,
        Controls::LVM_GETITEMCOUNT,
        Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO},
        WindowsAndMessaging::{
            EnumChildWindows, EnumWindows, GetClassNameW, GetWindowLongPtrW, GetWindowRect, GetWindowThreadProcessId, IsIconic,
            IsWindowVisible, IsZoomed, SendMessageTimeoutW, SystemParametersInfoW, GWL_EXSTYLE, GWL_STYLE, MONITORINFOF_PRIMARY,
            SMTO_ABORTIFHUNG, SPI_GETSCREENSAVERRUNNING, WS_CAPTION, WS_EX_TOOLWINDOW,
        },
    },
};

pub trait Eyes: Send {
    fn desk(&mut self) -> Desk;
    /// The windows that are shown, front to back.
    fn windows(&mut self) -> Vec<Window>;
    fn hosts(&mut self) -> Vec<Host>;
    /// When there was input last; not what it was.
    fn last_input(&mut self) -> Option<u32>;
    /// The gamma table of a display.
    fn ramp(&mut self, display: &str) -> Result<Ramp, String>;
}

/// The real desktop. Its thread has to see true pixels: `Real::new` sees to that.
pub struct Real(());

impl Real {
    /// For the calling thread.
    pub fn new() -> Self {
        crate::thread::see_true_pixels();
        Self(())
    }
}

impl Default for Real {
    fn default() -> Self {
        Self::new()
    }
}

fn text(of: &[u16]) -> String {
    String::from_utf16_lossy(&of[..of.iter().position(|c| *c == 0).unwrap_or(of.len())])
}

fn wide(of: &str) -> Vec<u16> {
    of.encode_utf16().chain([0]).collect()
}

fn rect(r: &RECT) -> Rect {
    Rect(r.left, r.top, r.right, r.bottom)
}

const NOWHERE: RECT = RECT { left: 0, top: 0, right: 0, bottom: 0 };

fn class(window: HWND) -> String {
    let mut name = [0u16; 256];
    // SAFETY: the length is that of the buffer
    unsafe { GetClassNameW(window, name.as_mut_ptr(), 256) };
    text(&name)
}

fn pid(window: HWND) -> u32 {
    let mut id = 0;
    // SAFETY: plain query
    unsafe { GetWindowThreadProcessId(window, &mut id) };
    id
}

fn program(window: HWND) -> String {
    let mut path = vec![0u16; 1024];
    let mut length = path.len() as u32;
    let id = pid(window);
    // SAFETY: the process handle is closed here; the length is that of the buffer
    let fine = unsafe {
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, id);
        if process.is_null() {
            return String::new();
        }
        let fine = QueryFullProcessImageNameW(process, 0, path.as_mut_ptr(), &mut length);
        CloseHandle(process);
        fine != 0
    };
    if fine { program_key(&text(&path)) } else { String::new() }
}

fn bounds(window: HWND) -> Option<Rect> {
    let mut r = NOWHERE;
    // SAFETY: plain query
    (unsafe { GetWindowRect(window, &mut r) } != 0).then(|| rect(&r))
}

fn is_shown(window: HWND) -> bool {
    // SAFETY: plain query; a window that is gone is not shown
    unsafe { IsWindowVisible(window) != 0 }
}

/// Calls `each` for every top-level window, or every window inside `parent`.
fn windows_of(parent: Option<HWND>, mut each: impl FnMut(HWND)) {
    unsafe extern "system" fn next<F: FnMut(HWND)>(window: HWND, to: LPARAM) -> i32 {
        // SAFETY: `to` is the closure below, which outlives the enumeration
        unsafe { (*(to as *mut F))(window) };
        1
    }
    fn go<F: FnMut(HWND)>(parent: Option<HWND>, each: &mut F) {
        let to = std::ptr::from_mut(each) as LPARAM;
        // SAFETY: both call back only until they return
        unsafe {
            match parent {
                Some(parent) => EnumChildWindows(parent, Some(next::<F>), to),
                None => EnumWindows(Some(next::<F>), to),
            }
        };
    }
    go(parent, &mut each);
}

fn main_display() -> Option<Monitor> {
    unsafe extern "system" fn next(handle: HMONITOR, _: HDC, _: *mut RECT, to: LPARAM) -> i32 {
        // SAFETY: `to` is the variable below; the size says which structure is meant
        unsafe {
            let mut info: MONITORINFOEXW = zeroed();
            info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
            let known = GetMonitorInfoW(handle, std::ptr::from_mut(&mut info).cast::<MONITORINFO>()) != 0;
            if known && info.monitorInfo.dwFlags & MONITORINFOF_PRIMARY != 0 {
                let found = Monitor { handle: handle as isize, bounds: rect(&info.monitorInfo.rcMonitor), name: text(&info.szDevice) };
                *(to as *mut Option<Monitor>) = Some(found);
                return 0;
            }
        }
        1
    }
    let mut found: Option<Monitor> = None;
    // SAFETY: the callback is only used until this returns
    unsafe { EnumDisplayMonitors(null_mut(), null(), Some(next), std::ptr::from_mut(&mut found) as LPARAM) };
    found
}

/// The desktop that takes input is only named, never switched to.
fn input_desktop() -> Option<String> {
    let mut name = [0u16; 256];
    // SAFETY: the desktop is closed here; the size is that of the buffer in bytes
    unsafe {
        let desktop = OpenInputDesktop(0, 0, DESKTOP_READOBJECTS);
        if desktop.is_null() {
            return None;
        }
        let mut needed = 0;
        let known = GetUserObjectInformationW(desktop, UOI_NAME, name.as_mut_ptr().cast(), size_of_val(&name) as u32, &mut needed);
        CloseDesktop(desktop);
        (known != 0).then(|| text(&name))
    }
}

/// An attribute of the window manager, or nothing when it has none.
fn attribute<T>(window: HWND, which: i32, mut value: T) -> Option<T> {
    // SAFETY: the size is that of the value
    let answer = unsafe { DwmGetWindowAttribute(window, which as u32, std::ptr::from_mut(&mut value).cast::<c_void>(), size_of::<T>() as u32) };
    (answer >= 0).then_some(value)
}

fn seen(window: HWND) -> Option<Window> {
    // SAFETY: plain query
    if !is_shown(window) || unsafe { IsIconic(window) } != 0 {
        return None;
    }
    let bounds = bounds(window)?;
    let frame = attribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, NOWHERE).map_or(bounds, |r| rect(&r));
    // SAFETY: plain queries
    let (style, extra, monitor, maximised) = unsafe {
        (
            GetWindowLongPtrW(window, GWL_STYLE) as u32,
            GetWindowLongPtrW(window, GWL_EXSTYLE) as u32,
            MonitorFromWindow(window, MONITOR_DEFAULTTONULL) as isize,
            IsZoomed(window) != 0,
        )
    };
    Some(Window {
        handle: window as isize,
        pid: pid(window),
        class: class(window),
        program: program(window),
        bounds,
        frame,
        monitor,
        maximised,
        caption: style & WS_CAPTION == WS_CAPTION,
        tool: extra & WS_EX_TOOLWINDOW != 0,
        cloaked: attribute(window, DWMWA_CLOAKED, 0u32).is_some_and(|c| c != 0),
    })
}

/// How many icons a list shows. Explorer may be stuck: then none, after a moment.
fn icons(list: HWND) -> usize {
    let mut count = 0;
    // SAFETY: a message without pointers
    unsafe { SendMessageTimeoutW(list, LVM_GETITEMCOUNT, 0, 0, SMTO_ABORTIFHUNG, 200, &mut count) };
    count
}

impl Eyes for Real {
    fn desk(&mut self) -> Desk {
        let mut saver = 0i32;
        // SAFETY: the answer is one BOOL
        unsafe { SystemParametersInfoW(SPI_GETSCREENSAVERRUNNING, 0, std::ptr::from_mut(&mut saver).cast(), 0) };
        Desk { monitor: main_display(), desktop: input_desktop(), saver: saver != 0 }
    }

    fn windows(&mut self) -> Vec<Window> {
        let mut all = Vec::new();
        windows_of(None, |w| all.extend(seen(w)));
        all
    }

    fn hosts(&mut self) -> Vec<Host> {
        let mut roots = Vec::new();
        windows_of(None, |w| {
            if is_shown(w) && matches!(class(w).as_str(), "Progman" | "WorkerW") && program(w) == "explorer.exe" {
                roots.push(w);
            }
        });
        let host = |root: HWND| {
            let mut host = Host { handle: root as isize, pid: pid(root), class: class(root), program: program(root), bounds: bounds(root)?, ..Host::default() };
            windows_of(Some(root), |w| {
                if !is_shown(w) {
                    return;
                }
                if class(w) == "SysListView32" && icons(w) > 0 {
                    host.icons = true;
                }
                host.inside.extend(bounds(w).map(|at| (program(w), at)));
            });
            Some(host)
        };
        roots.into_iter().filter_map(host).collect()
    }

    fn last_input(&mut self) -> Option<u32> {
        let mut info = LASTINPUTINFO { cbSize: size_of::<LASTINPUTINFO>() as u32, dwTime: 0 };
        // SAFETY: the size is set
        (unsafe { GetLastInputInfo(&mut info) } != 0).then_some(info.dwTime)
    }

    fn ramp(&mut self, display: &str) -> Result<Ramp, String> {
        let mut ramp: Ramp = [[0; 256]; 3];
        // SAFETY: the table has the size Windows writes, 3 times 256 values; the context is given back here
        unsafe {
            let screen = CreateDCW(wide("DISPLAY").as_ptr(), wide(display).as_ptr(), null(), null());
            let fine = !screen.is_null() && GetDeviceGammaRamp(screen, ramp.as_mut_ptr().cast()) != 0;
            let error = GetLastError();
            if !screen.is_null() {
                DeleteDC(screen);
            }
            if fine { Ok(ramp) } else { Err(format!("the gamma table cannot be read ({error})")) }
        }
    }
}
