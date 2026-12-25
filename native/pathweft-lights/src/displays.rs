//! AMB-17: the displays of this PC, for `gamma`.
use crate::{
    gamma::{Displays, Found},
    levels::Ramp,
};
use std::{io, mem::size_of, ptr::null, ptr::null_mut};
use windows_sys::Win32::{
    Devices::Display::*,
    Foundation::{ERROR_NOT_SUPPORTED, ERROR_SUCCESS, LPARAM, LUID, RECT},
    Graphics::Gdi::{CreateDCW, DeleteDC, EnumDisplayMonitors, GetMonitorInfoW, HDC, HMONITOR, MONITORINFO, MONITORINFOEXW},
    UI::ColorSystem::{GetDeviceGammaRamp, SetDeviceGammaRamp},
};

pub struct Real;

struct Dc(HDC);

impl Dc {
    fn open(name: &str) -> io::Result<Self> {
        let wide: Vec<u16> = name.encode_utf16().chain([0]).collect();
        // SAFETY: the name ends with a zero
        let dc = unsafe { CreateDCW(windows_sys::core::w!("DISPLAY"), wide.as_ptr(), null(), null()) };
        if dc.is_null() { Err(io::Error::last_os_error()) } else { Ok(Self(dc)) }
    }
    fn ramp(&self) -> io::Result<Ramp> {
        let mut ramp: Ramp = [[0; 256]; 3];
        // SAFETY: the table has the size Windows writes
        if unsafe { GetDeviceGammaRamp(self.0, ramp.as_mut_ptr().cast()) } == 0 { Err(io::Error::last_os_error()) } else { Ok(ramp) }
    }
}

impl Drop for Dc {
    fn drop(&mut self) {
        // SAFETY: our own
        unsafe { DeleteDC(self.0) };
    }
}

fn names() -> Vec<String> {
    unsafe extern "system" fn each(monitor: HMONITOR, _: HDC, _: *mut RECT, all: LPARAM) -> i32 {
        let mut info = MONITORINFOEXW { monitorInfo: MONITORINFO { cbSize: size_of::<MONITORINFOEXW>() as u32, ..Default::default() }, ..Default::default() };
        // SAFETY: `all` is the list below, and nobody else has it now
        unsafe {
            if GetMonitorInfoW(monitor, (&raw mut info).cast()) != 0 {
                let end = info.szDevice.iter().position(|c| *c == 0).unwrap_or(info.szDevice.len());
                (*(all as *mut Vec<String>)).push(String::from_utf16_lossy(&info.szDevice[..end]));
            }
        }
        1
    }
    let mut all: Vec<String> = Vec::new();
    // SAFETY: the list lives longer than the call
    unsafe { EnumDisplayMonitors(null_mut(), null(), Some(each), &raw mut all as LPARAM) };
    all
}

fn header<T>(kind: DISPLAYCONFIG_DEVICE_INFO_TYPE, adapter: LUID, id: u32) -> DISPLAYCONFIG_DEVICE_INFO_HEADER {
    DISPLAYCONFIG_DEVICE_INFO_HEADER { r#type: kind, size: size_of::<T>() as u32, adapterId: adapter, id }
}

/// Where a display is that shows HDR now.
fn hdr(name: &str) -> Option<(LUID, u32)> {
    let (mut paths, mut modes) = (0, 0);
    // SAFETY: the lists have the sizes that are told, and each question the size its header names
    unsafe {
        if GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &mut paths, &mut modes) != ERROR_SUCCESS {
            return None;
        }
        let mut path = vec![DISPLAYCONFIG_PATH_INFO::default(); paths as usize];
        let mut mode = vec![DISPLAYCONFIG_MODE_INFO::default(); modes as usize];
        if QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &mut paths, path.as_mut_ptr(), &mut modes, mode.as_mut_ptr(), null_mut()) != ERROR_SUCCESS {
            return None;
        }
        for p in path.iter().take(paths as usize) {
            let mut source = DISPLAYCONFIG_SOURCE_DEVICE_NAME {
                header: header::<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, p.sourceInfo.adapterId, p.sourceInfo.id),
                ..Default::default()
            };
            if DisplayConfigGetDeviceInfo(&mut source.header) != 0 {
                continue;
            }
            let end = source.viewGdiDeviceName.iter().position(|c| *c == 0).unwrap_or(0);
            if String::from_utf16_lossy(&source.viewGdiDeviceName[..end]) != name {
                continue;
            }
            let (adapter, id) = (p.targetInfo.adapterId, p.targetInfo.id);
            let mut colour = DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO {
                header: header::<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, adapter, id),
                ..Default::default()
            };
            // the second bit: switched on
            let on = DisplayConfigGetDeviceInfo(&mut colour.header) == 0 && colour.Anonymous.value & 2 != 0;
            return on.then_some((adapter, id));
        }
    }
    None
}

fn white((adapter, id): (LUID, u32)) -> Option<u32> {
    let mut level = DISPLAYCONFIG_SDR_WHITE_LEVEL {
        header: header::<DISPLAYCONFIG_SDR_WHITE_LEVEL>(DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, adapter, id),
        ..Default::default()
    };
    // SAFETY: the question has the size its header names
    (unsafe { DisplayConfigGetDeviceInfo(&mut level.header) } == 0).then_some(level.SDRWhiteLevel)
}

/// What the slider "SDR content brightness" of Windows' settings sends. It is not in the documentation.
#[repr(C)]
struct SetWhite {
    header: DISPLAYCONFIG_DEVICE_INFO_HEADER,
    level: u32,
    is_final: u8,
}
const SET_WHITE: DISPLAYCONFIG_DEVICE_INFO_TYPE = 0xFFFF_FFEE_u32 as i32;

impl Displays for Real {
    fn list(&mut self) -> (Vec<Found>, Option<String>) {
        let (mut all, mut error) = (Vec::new(), None);
        for name in names() {
            match Dc::open(&name).and_then(|dc| dc.ramp()) {
                Ok(ramp) => all.push(Found { white: hdr(&name).and_then(white), name, ramp }),
                Err(e) => error = Some(format!("the gamma table of a display cannot be read: {e}")),
            }
        }
        (all, error)
    }
    fn ramp(&mut self, name: &str) -> io::Result<Ramp> {
        Dc::open(name)?.ramp()
    }
    fn set_ramp(&mut self, name: &str, ramp: &Ramp) -> io::Result<()> {
        let dc = Dc::open(name)?;
        // SAFETY: the table has the size Windows reads
        if unsafe { SetDeviceGammaRamp(dc.0, ramp.as_ptr().cast()) } == 0 { Err(io::Error::last_os_error()) } else { Ok(()) }
    }
    fn white(&mut self, name: &str) -> Option<u32> {
        hdr(name).and_then(white)
    }
    fn set_white(&mut self, name: &str, level: u32) -> io::Result<bool> {
        let (adapter, id) = hdr(name).ok_or(io::ErrorKind::NotFound)?;
        let set = SetWhite { header: header::<SetWhite>(SET_WHITE, adapter, id), level, is_final: 1 };
        // SAFETY: the header comes first and names the size of the whole
        match unsafe { DisplayConfigSetDeviceInfo(&set.header) } {
            0 => Ok(true),
            e if e == ERROR_NOT_SUPPORTED as i32 => Ok(false),
            e => Err(io::Error::from_raw_os_error(e)),
        }
    }
}
