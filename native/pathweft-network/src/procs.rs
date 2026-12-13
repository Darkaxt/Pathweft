//! Windows side of process attribution: image paths of running processes,
//! svchost-hosted services, NT device paths to drive letters, and the
//! start-time rundown of processes already running.

use crate::collector::{Collector, Env};
use crate::ffi::*;
use std::collections::HashMap;
use std::time::{Duration, Instant};

pub struct WinEnv {
    services: HashMap<u32, String>,
    services_at: Option<Instant>,
    devices: Vec<(String, String)>,
    devices_at: Option<Instant>,
    misses: HashMap<u32, Instant>,
}

const SERVICES_TTL: Duration = Duration::from_secs(10);
const RETRY: Duration = Duration::from_secs(5);

impl WinEnv {
    pub fn new() -> WinEnv {
        let mut e = WinEnv { services: HashMap::new(), services_at: None, devices: Vec::new(), devices_at: None, misses: HashMap::new() };
        e.load_devices();
        e
    }

    fn load_devices(&mut self) {
        let mut out = Vec::new();
        for letter in b'A'..=b'Z' {
            let drive = format!("{}:", letter as char);
            let mut buf = vec![0u16; 1024];
            let n = unsafe { QueryDosDeviceW(wide(&drive).as_ptr(), buf.as_mut_ptr(), buf.len() as u32) };
            if n > 0 {
                let target = from_wide(&buf);
                if !target.is_empty() {
                    out.push((target, drive));
                }
            }
        }
        // Longest device names first so \Device\HarddiskVolume1 never matches ...Volume10.
        out.sort_by_key(|(d, _)| std::cmp::Reverse(d.len()));
        self.devices = out;
        self.devices_at = Some(Instant::now());
    }

    fn load_services(&mut self) {
        self.services_at = Some(Instant::now());
        let mut map: HashMap<u32, Vec<String>> = HashMap::new();
        unsafe {
            let scm = OpenSCManagerW(std::ptr::null(), std::ptr::null(), SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
            if scm.is_null() {
                return;
            }
            let scm = ScHandle(scm);
            let mut needed = 0u32;
            let mut count = 0u32;
            let mut resume = 0u32;
            EnumServicesStatusExW(scm.0, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_ACTIVE, std::ptr::null_mut(), 0, &mut needed, &mut count, &mut resume, std::ptr::null());
            if needed == 0 {
                return;
            }
            let mut buf = vec![0u64; (needed as usize).div_ceil(8) + 64];
            resume = 0;
            if EnumServicesStatusExW(scm.0, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_ACTIVE, buf.as_mut_ptr() as *mut u8, (buf.len() * 8) as u32, &mut needed, &mut count, &mut resume, std::ptr::null()) == 0 {
                return;
            }
            let entries = std::slice::from_raw_parts(buf.as_ptr() as *const ENUM_SERVICE_STATUS_PROCESSW, count as usize);
            for e in entries {
                let pid = e.ServiceStatusProcess.dwProcessId;
                if pid != 0 {
                    map.entry(pid).or_default().push(from_wide_ptr(e.lpServiceName));
                }
            }
        }
        self.services = map
            .into_iter()
            .map(|(pid, mut names)| {
                names.sort_by_key(|n| n.to_ascii_lowercase());
                (pid, names.join(","))
            })
            .collect();
    }
}

impl Default for WinEnv {
    fn default() -> WinEnv {
        WinEnv::new()
    }
}

/// Win32 image path of a running process, or None.
pub fn query_image(pid: u32) -> Option<String> {
    unsafe {
        let h = Handle::valid(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid))?;
        let mut buf = vec![0u16; 32_768];
        let mut size = buf.len() as u32;
        if QueryFullProcessImageNameW(h.raw(), 0, buf.as_mut_ptr(), &mut size) == 0 {
            return None;
        }
        Some(String::from_utf16_lossy(&buf[..size as usize]))
    }
}

impl Env for WinEnv {
    fn image_path(&mut self, pid: u32) -> Option<String> {
        if self.misses.get(&pid).is_some_and(|t| t.elapsed() < RETRY) {
            return None;
        }
        let r = query_image(pid);
        if r.is_none() {
            if self.misses.len() > 4096 {
                self.misses.retain(|_, t| t.elapsed() < RETRY);
                // NET-75: still full after dropping the expired ones: start again.
                if self.misses.len() > 4096 {
                    self.misses = HashMap::new();
                }
            }
            self.misses.insert(pid, Instant::now());
        }
        r
    }

    fn services(&mut self, pid: u32) -> Option<String> {
        let stale = self.services_at.is_none_or(|t| t.elapsed() > SERVICES_TTL);
        if stale || (!self.services.contains_key(&pid) && self.services_at.is_none_or(|t| t.elapsed() > Duration::from_secs(2))) {
            self.load_services();
        }
        self.services.get(&pid).cloned()
    }

    fn dos_path(&mut self, nt: &str) -> String {
        let convert = |devices: &[(String, String)]| {
            devices.iter().find_map(|(dev, drive)| {
                let (head, rest) = (nt.get(..dev.len())?, nt.get(dev.len()..)?);
                (head.eq_ignore_ascii_case(dev) && rest.starts_with('\\')).then(|| format!("{drive}{rest}"))
            })
        };
        if let Some(p) = convert(&self.devices) {
            return p;
        }
        if self.devices_at.is_none_or(|t| t.elapsed() > Duration::from_secs(30)) {
            self.load_devices();
            if let Some(p) = convert(&self.devices) {
                return p;
            }
        }
        nt.to_string()
    }
}

/// Registers every running process (the session only reports starts after it began).
pub fn rundown(collector: &mut Collector) -> usize {
    let mut n = 0;
    unsafe {
        let Some(snap) = Handle::valid(CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)) else { return 0 };
        let mut e: PROCESSENTRY32W = std::mem::zeroed();
        e.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
        let mut ok = Process32FirstW(snap.raw(), &mut e);
        while ok != 0 {
            let pid = e.th32ProcessID;
            if pid > 4 {
                if let Some(path) = query_image(pid) {
                    collector.process_existing(pid, path);
                    n += 1;
                }
            }
            ok = Process32NextW(snap.raw(), &mut e);
        }
    }
    n
}
