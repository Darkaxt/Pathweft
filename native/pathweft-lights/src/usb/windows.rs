//! HID collections of Windows, handled as hidapi does (https://github.com/libusb/hidapi), which the drivers' messages were
//! made for: writes are filled up to the device's report length, report number 0 is not passed on with an answer.
use super::{Bus, Want};
use crate::devices::{Hid, Info};
use std::{
    ffi::c_void,
    io,
    ptr::{null, null_mut},
    sync::mpsc::{channel, Sender},
    thread::JoinHandle,
    time::Duration,
};
use windows_sys::{
    core::GUID,
    Win32::{
        Devices::{DeviceAndDriverInstallation::*, HumanInterfaceDevice::*},
        Foundation::*,
        Storage::FileSystem::{CreateFileW, ReadFile, WriteFile, FILE_FLAG_OVERLAPPED, FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING},
        System::{
            Threading::{CreateEventW, WaitForSingleObject},
            IO::{CancelIoEx, DeviceIoControl, GetOverlappedResult, OVERLAPPED},
        },
    },
};

const GET_FEATURE: u32 = 0x000B_0192;
const SET_FEATURE: u32 = 0x000B_0191;
const WRITE_TIME: Duration = Duration::from_secs(1);
const FEATURE_TIME: Duration = Duration::from_secs(5);
/// Reports Windows keeps until they are read.
const KEPT: u32 = 64;
/// One device arrives as several collections, one after another.
const SETTLED: Duration = Duration::from_millis(500);

struct Handle(HANDLE);

impl Drop for Handle {
    fn drop(&mut self) {
        // SAFETY: the handle is ours and closed once
        unsafe { CloseHandle(self.0) };
    }
}

fn failed(what: &str, code: u32) -> io::Error {
    io::Error::other(format!("{what}: configuration manager error {code}"))
}

fn hid_class() -> GUID {
    let mut class = GUID { data1: 0, data2: 0, data3: 0, data4: [0; 8] };
    // SAFETY: writes one GUID
    unsafe { HidD_GetHidGuid(&mut class) };
    class
}

fn open_file(path: &str, access: u32) -> io::Result<Handle> {
    let wide: Vec<u16> = path.encode_utf16().chain([0]).collect();
    // SAFETY: `wide` ends with a zero and outlives the call
    let file = unsafe {
        CreateFileW(wide.as_ptr(), access, FILE_SHARE_READ | FILE_SHARE_WRITE, null(), OPEN_EXISTING, FILE_FLAG_OVERLAPPED, null_mut())
    };
    if file == INVALID_HANDLE_VALUE {
        return Err(io::Error::last_os_error());
    }
    Ok(Handle(file))
}

fn caps(file: &Handle) -> io::Result<HIDP_CAPS> {
    // SAFETY: the description is freed after its last use; `HIDP_CAPS` is plain numbers
    unsafe {
        let mut about: PHIDP_PREPARSED_DATA = 0;
        if !HidD_GetPreparsedData(file.0, &mut about) {
            return Err(io::Error::last_os_error());
        }
        let mut caps: HIDP_CAPS = std::mem::zeroed();
        let status = HidP_GetCaps(about, &mut caps);
        HidD_FreePreparsedData(about);
        if status != HIDP_STATUS_SUCCESS {
            return Err(io::Error::other("the device does not describe its reports"));
        }
        Ok(caps)
    }
}

fn all_paths() -> io::Result<Vec<String>> {
    let class = hid_class();
    for _ in 0..5 {
        let mut size = 0;
        // SAFETY: both calls get the buffer length they may use
        let code = unsafe { CM_Get_Device_Interface_List_SizeW(&mut size, &class, null(), CM_GET_DEVICE_INTERFACE_LIST_PRESENT) };
        if code != CR_SUCCESS {
            return Err(failed("list size", code));
        }
        let mut names = vec![0u16; size as usize];
        let code = unsafe { CM_Get_Device_Interface_ListW(&class, null(), names.as_mut_ptr(), size, CM_GET_DEVICE_INTERFACE_LIST_PRESENT) };
        match code {
            CR_SUCCESS => return Ok(names.split(|&c| c == 0).filter(|n| !n.is_empty()).map(String::from_utf16_lossy).collect()),
            CR_BUFFER_SMALL => {} // a device arrived in between
            _ => return Err(failed("list", code)),
        }
    }
    Err(io::ErrorKind::ResourceBusy.into())
}

pub struct Windows;

impl Bus for Windows {
    fn find(&self, want: &Want) -> io::Result<Vec<String>> {
        let mut found: Vec<String> = all_paths()?
            .into_iter()
            .filter(|p| want.matches_path(p))
            // without read or write access: only its description is asked for
            .filter(|p| open_file(p, 0).and_then(|f| caps(&f)).is_ok_and(|c| want.matches_usage(c.UsagePage, c.Usage)))
            .collect();
        found.sort();
        Ok(found)
    }

    fn open(&self, path: &str) -> io::Result<Box<dyn Hid>> {
        Ok(Box::new(Port::open(path)?))
    }
}

/// One request under way. It lives in a box, because Windows writes to it until the request has ended.
struct Request {
    over: Box<OVERLAPPED>,
    done: Handle,
}

impl Request {
    fn new() -> io::Result<Self> {
        // SAFETY: an unnamed event; `OVERLAPPED` is plain numbers
        unsafe {
            let done = CreateEventW(null(), 1, 0, null());
            if done.is_null() {
                return Err(io::Error::last_os_error());
            }
            let mut over: Box<OVERLAPPED> = Box::new(std::mem::zeroed());
            over.hEvent = done;
            Ok(Self { over, done: Handle(done) })
        }
    }

    fn wait(&self, time: Duration) -> bool {
        let ms = time.as_nanos().div_ceil(1_000_000).min(u128::from(u32::MAX - 1)) as u32;
        // SAFETY: the event is ours
        unsafe { WaitForSingleObject(self.done.0, ms) == WAIT_OBJECT_0 }
    }

    /// Only when the request has ended does it give its buffer back, so this always waits for the end.
    fn end(&mut self, file: &Handle, cancel: bool) -> io::Result<usize> {
        let mut count = 0;
        // SAFETY: the request was started on this file with this OVERLAPPED
        unsafe {
            if cancel {
                CancelIoEx(file.0, &*self.over);
            }
            if GetOverlappedResult(file.0, &*self.over, &mut count, 1) == 0 {
                return Err(match GetLastError() {
                    ERROR_OPERATION_ABORTED if cancel => io::ErrorKind::TimedOut.into(),
                    code => io::Error::from_raw_os_error(code as i32),
                });
            }
        }
        Ok(count as usize)
    }

    /// `started`: what the starting call returned. Its last error is still the thread's.
    fn finish(&mut self, file: &Handle, started: i32, time: Duration) -> io::Result<usize> {
        under_way(started)?;
        let ended = self.wait(time);
        self.end(file, !ended)
    }
}

fn under_way(started: i32) -> io::Result<()> {
    // SAFETY: reads the thread's last error
    match unsafe { GetLastError() } {
        code if started == 0 && code != ERROR_IO_PENDING => Err(io::Error::from_raw_os_error(code as i32)),
        _ => Ok(()),
    }
}

fn hid_string(file: &Handle, ask: unsafe extern "system" fn(HANDLE, *mut c_void, u32) -> bool) -> String {
    let mut buf = [0u16; 128];
    // SAFETY: `buf` is owned and its byte length is passed
    let ok = unsafe { ask(file.0, buf.as_mut_ptr().cast(), (buf.len() * 2) as u32) };
    if !ok {
        return String::new();
    }
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end]).trim().to_owned()
}

struct Port {
    file: Handle,
    caps: HIDP_CAPS,
    info: Info,
    /// A read stays under way between calls, so no answer is lost when one comes just after the waiting time.
    read: Request,
    reading: bool,
    input: Vec<u8>,
    other: Request,
}

// SAFETY: the handles belong to this value alone and Windows lets any thread use them
unsafe impl Send for Port {}

impl Port {
    fn open(path: &str) -> io::Result<Self> {
        let file = open_file(path, GENERIC_READ | GENERIC_WRITE)?;
        let caps = caps(&file)?;
        let info = Info {
            maker: hid_string(&file, HidD_GetManufacturerString),
            model: hid_string(&file, HidD_GetProductString),
            firmware: String::new(),
            serial: hid_string(&file, HidD_GetSerialNumberString),
            connection: "USB".into(),
        };
        // SAFETY: an open HID handle; a refusal leaves the usual number
        unsafe { HidD_SetNumInputBuffers(file.0, KEPT) };
        let input = vec![0; usize::from(caps.InputReportByteLength)];
        Ok(Self { file, caps, info, read: Request::new()?, reading: false, input, other: Request::new()? })
    }

    fn feature(&mut self, code: u32, report: &mut [u8], answer: bool) -> io::Result<usize> {
        let (data, size) = (report.as_mut_ptr().cast::<c_void>(), report.len() as u32);
        let (out, out_size) = if answer { (data, size) } else { (null_mut(), 0) };
        // SAFETY: `finish` returns after the request has ended, so the buffer outlives it
        let started = unsafe { DeviceIoControl(self.file.0, code, data, size, out, out_size, null_mut(), &mut *self.other.over) };
        self.other.finish(&self.file, started, FEATURE_TIME)
    }
}

/// Windows refuses a report shorter than the longest of its kind.
fn filled(report: &[u8], length: u16) -> Vec<u8> {
    let mut all = report.to_vec();
    all.resize(report.len().max(length.into()), 0);
    all
}

fn copy(from: &[u8], into: &mut [u8]) -> usize {
    let n = from.len().min(into.len());
    into[..n].copy_from_slice(&from[..n]);
    n
}

/// A device without report numbers has a 0 in front of its answers that it did not send.
fn without_zero(report: &[u8]) -> &[u8] {
    match report {
        [0, rest @ ..] => rest,
        all => all,
    }
}

impl Hid for Port {
    fn write(&mut self, report: &[u8]) -> io::Result<()> {
        let all = filled(report, self.caps.OutputReportByteLength);
        // SAFETY: `finish` returns after the request has ended, so `all` outlives it
        let started = unsafe { WriteFile(self.file.0, all.as_ptr(), all.len() as u32, null_mut(), &mut *self.other.over) };
        self.other.finish(&self.file, started, WRITE_TIME).map(|_| ())
    }

    fn read(&mut self, into: &mut [u8], wait: Duration) -> io::Result<usize> {
        if !self.reading {
            // SAFETY: `input` and the request stay in place until the read has ended; `drop` sees to that too
            let started =
                unsafe { ReadFile(self.file.0, self.input.as_mut_ptr(), self.input.len() as u32, null_mut(), &mut *self.read.over) };
            under_way(started)?;
            self.reading = true;
        }
        if !self.read.wait(wait) {
            return Ok(0);
        }
        self.reading = false;
        let n = self.read.end(&self.file, false)?;
        Ok(copy(without_zero(&self.input[..n]), into))
    }

    fn send_feature(&mut self, report: &[u8]) -> io::Result<()> {
        let mut all = filled(report, self.caps.FeatureReportByteLength);
        self.feature(SET_FEATURE, &mut all, false).map(|_| ())
    }

    fn get_feature(&mut self, into: &mut [u8]) -> io::Result<usize> {
        let mut all = filled(into, self.caps.FeatureReportByteLength);
        let n = self.feature(GET_FEATURE, &mut all, true)?;
        // number 0 is in the buffer but not in the count
        let n = if all.first() == Some(&0) { n + 1 } else { n };
        Ok(copy(&all[..n.min(all.len())], into))
    }

    fn info(&self) -> Info {
        self.info.clone()
    }
}

impl Drop for Port {
    fn drop(&mut self) {
        if self.reading {
            let _ = self.read.end(&self.file, true);
        }
    }
}

/// Tells when HID devices have come or gone, once for each burst.
pub struct Watch {
    notice: HCMNOTIFICATION,
    /// Owned by the callback until the notice is taken back.
    context: *mut Sender<()>,
    thread: Option<JoinHandle<()>>,
}

// SAFETY: the pointers are only used by `drop`
unsafe impl Send for Watch {}

unsafe extern "system" fn noticed(_: HCMNOTIFICATION, context: *const c_void, action: CM_NOTIFY_ACTION, _: *const CM_NOTIFY_EVENT_DATA, _: u32) -> u32 {
    if matches!(action, CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL | CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL) {
        // SAFETY: `Watch` keeps the sender until Windows has ended the last call
        let _ = unsafe { &*context.cast::<Sender<()>>() }.send(());
    }
    ERROR_SUCCESS
}

impl Watch {
    pub fn start(changed: impl Fn() + Send + 'static) -> io::Result<Self> {
        let (tell, told) = channel();
        let thread = std::thread::Builder::new().name("usb".into()).spawn(move || {
            while told.recv().is_ok() {
                while told.recv_timeout(SETTLED).is_ok() {}
                changed();
            }
        })?;
        let filter = CM_NOTIFY_FILTER {
            cbSize: size_of::<CM_NOTIFY_FILTER>() as u32,
            Flags: 0,
            FilterType: CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
            Reserved: 0,
            u: CM_NOTIFY_FILTER_0 { DeviceInterface: CM_NOTIFY_FILTER_0_0 { ClassGuid: hid_class() } },
        };
        let context = Box::into_raw(Box::new(tell));
        let mut watch = Self { notice: null_mut(), context, thread: Some(thread) };
        // SAFETY: the context lives until `drop` has taken the notice back
        let code = unsafe { CM_Register_Notification(&filter, context.cast(), Some(noticed), &mut watch.notice) };
        if code != CR_SUCCESS {
            watch.notice = null_mut();
            return Err(failed("device notices", code));
        }
        Ok(watch)
    }
}

impl Drop for Watch {
    fn drop(&mut self) {
        // SAFETY: Windows waits for calls under way before it returns; after that nobody else has the context
        unsafe {
            if !self.notice.is_null() {
                CM_Unregister_Notification(self.notice);
            }
            drop(Box::from_raw(self.context));
        }
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reports_are_filled_up_but_never_cut() {
        assert_eq!(filled(&[1, 2], 4), [1, 2, 0, 0]);
        assert_eq!(filled(&[1, 2, 3], 2), [1, 2, 3]);
    }

    #[test]
    fn report_number_zero_is_not_part_of_an_answer() {
        assert_eq!(without_zero(&[0, 5, 0]), [5, 0]);
        assert_eq!(without_zero(&[7, 5]), [7, 5]);
        assert!(without_zero(&[]).is_empty());
    }

    /// Against a file instead of a device: the same calls, waiting times and clean-up.
    #[test]
    fn requests_end_before_their_buffers_do() {
        let path = std::env::temp_dir().join(format!("pathweft-lights-request-{}", std::process::id()));
        std::fs::write(&path, b"").unwrap();
        let file = open_file(path.to_str().unwrap(), GENERIC_READ | GENERIC_WRITE).unwrap();
        let mut request = Request::new().unwrap();
        let data = [1u8, 2, 3];
        let started = unsafe { WriteFile(file.0, data.as_ptr(), 3, null_mut(), &mut *request.over) };
        assert_eq!(request.finish(&file, started, WRITE_TIME).unwrap(), 3);
        drop(file);
        assert_eq!(std::fs::read(&path).unwrap(), data);
        std::fs::remove_file(&path).unwrap();
    }

    #[test]
    fn a_watch_starts_and_ends() {
        drop(Watch::start(|| {}).unwrap());
    }
}
