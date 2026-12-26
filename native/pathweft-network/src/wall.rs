//! Block all (NET-98): a wall of Windows Filtering Platform filters that lives
//! only as long as this process holds it. Windows removes it by itself when
//! the service stops, crashes or is uninstalled, and no Windows Firewall rule
//! changes. Loopback, DHCP, DNS, IPv6 neighbour discovery, and the programs
//! handed over (Pathweft's and Tailscale's) stay reachable.

use crate::ffi::{last_error, wide};
use std::ffi::c_void;
use std::net::IpAddr;
use std::sync::atomic::{AtomicU32, Ordering};
use std::sync::Mutex;
use windows_sys::core::GUID;
use windows_sys::Win32::Foundation::{ERROR_FILE_NOT_FOUND, ERROR_SUCCESS, HANDLE};
use windows_sys::Win32::NetworkManagement::WindowsFilteringPlatform::*;
use windows_sys::Win32::System::Registry::{RegCloseKey, RegCreateKeyExW, RegDeleteKeyW, RegOpenKeyExW, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WRITE, REG_OPTION_VOLATILE};
use windows_sys::Win32::System::Rpc::RPC_C_AUTHN_WINNT;

/// Tests substitute a recorder.
pub trait Wall: Send + Sync {
    fn raise(&self, programs: &[String], dns: &[IpAddr]) -> Result<(), String>;
    fn lower(&self);
    fn up(&self) -> bool;
    /// A mark that Windows forgets at a restart: block all ends with the restart.
    fn mark(&self, on: bool) -> Result<(), String>;
    fn marked(&self) -> bool;
}

struct Engine(HANDLE);
unsafe impl Send for Engine {}
impl Drop for Engine {
    fn drop(&mut self) {
        // A dynamic session: closing it removes the sublayer and every filter.
        unsafe {
            FwpmEngineClose0(self.0);
        }
    }
}

/// The program's identity as the filtering platform knows it.
struct AppId(*mut FWP_BYTE_BLOB);
impl AppId {
    fn of(path: &str) -> Option<AppId> {
        let mut blob = std::ptr::null_mut();
        let rc = unsafe { FwpmGetAppIdFromFileName0(wide(path).as_ptr(), &mut blob) };
        (rc == 0 && !blob.is_null()).then_some(AppId(blob))
    }
}
impl Drop for AppId {
    fn drop(&mut self) {
        let mut p = self.0 as *mut c_void;
        unsafe { FwpmFreeMemory0(&mut p) }
    }
}

const SUBLAYER: u128 = 0x5c1b_7e0a_42d6_4f0e_9a37_70c2_6d1e_0000;
const MARK: &str = r"SOFTWARE\PathweftNetworkBlockAll";
const V4: [GUID; 2] = [FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4];
const V6: [GUID; 2] = [FWPM_LAYER_ALE_AUTH_CONNECT_V6, FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6];
const TCP: u8 = 6;
const UDP: u8 = 17;
const ICMP6: u8 = 58;

fn condition(field: GUID, kind: FWP_DATA_TYPE, value: FWP_CONDITION_VALUE0_0) -> FWPM_FILTER_CONDITION0 {
    FWPM_FILTER_CONDITION0 { fieldKey: field, matchType: FWP_MATCH_EQUAL, conditionValue: FWP_CONDITION_VALUE0 { r#type: kind, Anonymous: value } }
}

fn protocol(p: u8) -> FWPM_FILTER_CONDITION0 {
    condition(FWPM_CONDITION_IP_PROTOCOL, FWP_UINT8, FWP_CONDITION_VALUE0_0 { uint8: p })
}

fn port(field: GUID, p: u16) -> FWPM_FILTER_CONDITION0 {
    condition(field, FWP_UINT16, FWP_CONDITION_VALUE0_0 { uint16: p })
}

fn app(id: &AppId) -> FWPM_FILTER_CONDITION0 {
    condition(FWPM_CONDITION_ALE_APP_ID, FWP_BYTE_BLOB_TYPE, FWP_CONDITION_VALUE0_0 { byteBlob: id.0 })
}

impl Engine {
    fn build(programs: &[String], dns: &[IpAddr], turn: u32) -> Result<Engine, String> {
        let check = |what: &str, rc: u32| if rc == 0 { Ok(()) } else { Err(format!("Windows refused to block everything ({what}: error 0x{rc:08X})")) };
        let mut name = wide("Pathweft: block everything");
        let label = FWPM_DISPLAY_DATA0 { name: name.as_mut_ptr(), description: std::ptr::null_mut() };
        let session = FWPM_SESSION0 { displayData: label, flags: FWPM_SESSION_FLAG_DYNAMIC, txnWaitTimeoutInMSec: 5_000, ..Default::default() };
        let mut h: HANDLE = std::ptr::null_mut();
        check("open", unsafe { FwpmEngineOpen0(std::ptr::null(), RPC_C_AUTHN_WINNT, std::ptr::null(), &session, &mut h) })?;
        let engine = Engine(h);
        // The old wall stands until the new one is up, so each has a key of its own.
        let key = GUID::from_u128(SUBLAYER + u128::from(turn % 0x1_0000));
        check("begin", unsafe { FwpmTransactionBegin0(h, 0) })?;
        let layer = FWPM_SUBLAYER0 { subLayerKey: key, displayData: label, weight: 0xFFFF, ..Default::default() };
        check("sublayer", unsafe { FwpmSubLayerAdd0(h, &layer, std::ptr::null_mut()) })?;
        let add = |layer: &GUID, permit: bool, conditions: &mut [FWPM_FILTER_CONDITION0]| {
            let filter = FWPM_FILTER0 {
                displayData: label,
                layerKey: *layer,
                subLayerKey: key,
                weight: FWP_VALUE0 { r#type: FWP_UINT8, Anonymous: FWP_VALUE0_0 { uint8: if permit { 15 } else { 0 } } },
                numFilterConditions: conditions.len() as u32,
                filterCondition: if conditions.is_empty() { std::ptr::null_mut() } else { conditions.as_mut_ptr() },
                action: FWPM_ACTION0 { r#type: if permit { FWP_ACTION_PERMIT } else { FWP_ACTION_BLOCK }, ..Default::default() },
                ..Default::default()
            };
            check("filter", unsafe { FwpmFilterAdd0(h, &filter, std::ptr::null_mut(), std::ptr::null_mut()) })
        };
        let ids: Vec<AppId> = programs.iter().filter_map(|p| AppId::of(p)).collect();
        let windows = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into());
        let resolver = AppId::of(&format!(r"{windows}\System32\svchost.exe"));
        for layer in V4.iter().chain(&V6) {
            add(layer, false, &mut [])?;
            let mut loopback = condition(FWPM_CONDITION_FLAGS, FWP_UINT32, FWP_CONDITION_VALUE0_0 { uint32: FWP_CONDITION_FLAG_IS_LOOPBACK });
            loopback.matchType = FWP_MATCH_FLAGS_ALL_SET;
            add(layer, true, &mut [loopback])?;
            for id in &ids {
                add(layer, true, &mut [app(id)])?;
            }
        }
        for layer in [&V4[0], &V6[0]] {
            for (proto, p) in [(UDP, 53), (TCP, 53), (TCP, 853), (UDP, 853)] {
                add(layer, true, &mut [protocol(proto), port(FWPM_CONDITION_IP_REMOTE_PORT, p)])?;
            }
        }
        // DHCP: the client's own port, both ways.
        for (layers, own) in [(&V4, 68), (&V6, 546)] {
            for layer in layers {
                add(layer, true, &mut [protocol(UDP), port(FWPM_CONDITION_IP_LOCAL_PORT, own)])?;
            }
        }
        for layer in &V6 {
            add(layer, true, &mut [protocol(ICMP6)])?;
        }
        // Windows' resolver may ask the configured servers over HTTPS.
        if let Some(id) = &resolver {
            for ip in dns {
                match ip {
                    IpAddr::V4(v) => {
                        let to = condition(FWPM_CONDITION_IP_REMOTE_ADDRESS, FWP_UINT32, FWP_CONDITION_VALUE0_0 { uint32: u32::from(*v) });
                        add(&V4[0], true, &mut [app(id), to])?;
                    }
                    IpAddr::V6(v) => {
                        let mut bytes = FWP_BYTE_ARRAY16 { byteArray16: v.octets() };
                        let to = condition(FWPM_CONDITION_IP_REMOTE_ADDRESS, FWP_BYTE_ARRAY16_TYPE, FWP_CONDITION_VALUE0_0 { byteArray16: &mut bytes });
                        add(&V6[0], true, &mut [app(id), to])?;
                    }
                }
            }
        }
        check("commit", unsafe { FwpmTransactionCommit0(h) })?;
        Ok(engine)
    }
}

#[derive(Default)]
pub struct SystemWall {
    engine: Mutex<Option<Engine>>,
    turn: AtomicU32,
}

impl Wall for SystemWall {
    fn raise(&self, programs: &[String], dns: &[IpAddr]) -> Result<(), String> {
        let new = Engine::build(programs, dns, self.turn.fetch_add(1, Ordering::Relaxed))?;
        *self.engine.lock().unwrap() = Some(new);
        Ok(())
    }

    fn lower(&self) {
        *self.engine.lock().unwrap() = None;
    }

    fn up(&self) -> bool {
        self.engine.lock().unwrap().is_some()
    }

    fn mark(&self, on: bool) -> Result<(), String> {
        let name = wide(MARK);
        unsafe {
            if !on {
                let rc = RegDeleteKeyW(HKEY_LOCAL_MACHINE, name.as_ptr());
                return match rc {
                    ERROR_SUCCESS | ERROR_FILE_NOT_FOUND => Ok(()),
                    _ => Err(format!("the mark for the next restart could not be removed: error {rc}")),
                };
            }
            let mut key = std::ptr::null_mut();
            let rc = RegCreateKeyExW(HKEY_LOCAL_MACHINE, name.as_ptr(), 0, std::ptr::null(), REG_OPTION_VOLATILE, KEY_WRITE, std::ptr::null(), &mut key, std::ptr::null_mut());
            if rc != 0 {
                return Err(format!("the mark for the next restart could not be set: error {rc} ({})", last_error()));
            }
            RegCloseKey(key);
        }
        Ok(())
    }

    fn marked(&self) -> bool {
        let mut key = std::ptr::null_mut();
        let found = unsafe { RegOpenKeyExW(HKEY_LOCAL_MACHINE, wide(MARK).as_ptr(), 0, KEY_READ, &mut key) } == 0;
        if found {
            unsafe {
                RegCloseKey(key);
            }
        }
        found
    }
}

/// Uninstall: the mark goes with the service.
pub fn forget_mark() {
    let _ = SystemWall::default().mark(false);
}
