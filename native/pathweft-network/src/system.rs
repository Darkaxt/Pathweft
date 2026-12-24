//! What Windows says now, for the alerts (docs/NETWORK-PARITY.md): entries of
//! its logs, the adapters' gateways and DNS servers, the hosts file, internet
//! access and the Wi-Fi in use; and the Windows event log Pathweft writes to
//! (NET-82). Everything here only reads, except `EventLog`. No request leaves the PC.

use crate::ffi::{from_wide, last_error, wide};
use crate::net;
use serde::{Deserialize, Serialize};
use std::ffi::c_void;
use std::net::IpAddr;
use windows_sys::Win32::Foundation::FreeLibrary;
use windows_sys::Win32::NetworkManagement::IpHelper::{FreeMibTable, GetIpNetTable2, GetNetworkConnectivityHint, MIB_IPNET_TABLE2};
use windows_sys::Win32::NetworkManagement::WiFi::{
    wlan_interface_state_connected, wlan_intf_opcode_current_connection, DOT11_AUTH_ALGO_80211_OPEN, DOT11_AUTH_ALGO_80211_SHARED_KEY, DOT11_AUTH_ALGO_WPA, DOT11_AUTH_ALGO_WPA_NONE, DOT11_AUTH_ALGO_WPA_PSK, DOT11_AUTH_ALGO_RSNA,
    DOT11_AUTH_ALGO_RSNA_PSK, WLAN_CONNECTION_ATTRIBUTES, WLAN_INTERFACE_INFO_LIST,
};
use windows_sys::Win32::Networking::WinSock::{
    NetworkConnectivityLevelHintConstrainedInternetAccess, NetworkConnectivityLevelHintInternetAccess, NetworkConnectivityLevelHintLocalAccess, NetworkConnectivityLevelHintNone, NlnsProbe, AF_INET, AF_INET6, AF_UNSPEC, NL_NETWORK_CONNECTIVITY_HINT,
    SOCKADDR_INET,
};
use windows_sys::Win32::System::EventLog::{
    DeregisterEventSource, EvtClose, EvtNext, EvtQuery, EvtQueryChannelPath, EvtQueryForwardDirection, EvtQueryReverseDirection, EvtRender, EvtRenderEventXml, RegisterEventSourceW, ReportEventW, EVENTLOG_INFORMATION_TYPE, EVENTLOG_WARNING_TYPE,
};
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_SYSTEM32};
use windows_sys::Win32::System::Registry::{RegDeleteKeyW, RegSetKeyValueW, HKEY_LOCAL_MACHINE, REG_DWORD, REG_EXPAND_SZ};

// ---------------------------------------------------------------- Windows' logs

/// One entry of a Windows log: its number, its time and its named values.
#[derive(Clone, Debug, PartialEq)]
pub struct Entry {
    pub record: u64,
    pub id: u32,
    pub t: i64,
    pub fields: Vec<(String, String)>,
}

impl Entry {
    pub fn field(&self, name: &str) -> Option<String> {
        self.fields.iter().find(|(n, _)| n == name).map(|(_, v)| v.clone())
    }
}

fn unescape(s: &str) -> String {
    if !s.contains('&') {
        return s.to_string();
    }
    let mut out = String::with_capacity(s.len());
    let mut rest = s;
    while let Some(at) = rest.find('&') {
        out.push_str(&rest[..at]);
        rest = &rest[at..];
        let end = rest.find(';').filter(|e| *e <= 10);
        let c = end.and_then(|e| match &rest[1..e] {
            "lt" => Some('<'),
            "gt" => Some('>'),
            "amp" => Some('&'),
            "quot" => Some('"'),
            "apos" => Some('\''),
            n => n.strip_prefix("#x").and_then(|h| u32::from_str_radix(h, 16).ok()).or_else(|| n.strip_prefix('#').and_then(|d| d.parse().ok())).and_then(char::from_u32),
        });
        match (c, end) {
            (Some(c), Some(e)) => {
                out.push(c);
                rest = &rest[e + 1..];
            }
            _ => {
                out.push('&');
                rest = &rest[1..];
            }
        }
    }
    out.push_str(rest);
    out
}

/// Text of the first `<tag ...>text</tag>` in `xml`.
fn element<'a>(xml: &'a str, tag: &str) -> Option<&'a str> {
    let mut from = 0;
    loop {
        let open = from + xml[from..].find(&format!("<{tag}"))? + tag.len() + 1;
        let next = xml[open..].chars().next()?;
        if next == '>' || next.is_whitespace() {
            let start = open + xml[open..].find('>')? + 1;
            let end = start + xml[start..].find(&format!("</{tag}>"))?;
            return Some(&xml[start..end]);
        }
        from = open;
    }
}

/// `<Data Name='x'>value</Data>` of EventData, or `<x>value</x>` of UserData.
fn fields(xml: &str) -> Vec<(String, String)> {
    let mut out = Vec::new();
    if let Some(data) = element(xml, "EventData") {
        for part in data.split("<Data ").skip(1) {
            let Some(rest) = part.strip_prefix("Name=") else { continue };
            let Some(quote) = rest.chars().next().filter(|c| matches!(c, '\'' | '"')) else { continue };
            let Some((name, rest)) = rest[1..].split_once(quote) else { continue };
            // An empty value is written <Data Name='x'/>.
            let Some((head, rest)) = rest.split_once('>') else { continue };
            let value = if head.ends_with('/') { "" } else { rest.split("</Data>").next().unwrap_or("") };
            out.push((unescape(name), unescape(value)));
        }
    } else if let Some(data) = element(xml, "UserData") {
        // <EventXML xmlns=...><User>..</User>...</EventXML>
        let mut rest = data;
        while let Some(at) = rest.find('<') {
            rest = &rest[at + 1..];
            let Some((head, after)) = rest.split_once('>') else { break };
            let name = head.split([' ', '/']).next().unwrap_or("");
            if !name.is_empty() && !head.ends_with('/') && !head.contains("xmlns") {
                if let Some((value, _)) = after.split_once('<') {
                    out.push((name.to_string(), unescape(value)));
                }
            }
            rest = after;
        }
    }
    out
}

pub fn parse_entry(xml: &str) -> Option<Entry> {
    let system = element(xml, "System")?;
    let created = system.split("SystemTime=").nth(1)?;
    let stamp = created[1..].split(['\'', '"']).next()?;
    // Seven digits of a second; the parser of the pipe takes whole seconds.
    let stamp = format!("{}Z", stamp.split(['.', 'Z']).next()?);
    Some(Entry { record: element(system, "EventRecordID")?.trim().parse().ok()?, id: element(system, "EventID")?.trim().parse().ok()?, t: crate::timeutil::parse_rfc3339(&stamp)?, fields: fields(xml) })
}

struct EvtHandle(isize);
impl Drop for EvtHandle {
    fn drop(&mut self) {
        unsafe {
            EvtClose(self.0);
        }
    }
}

fn query(log: &str, xpath: &str, newest_first: bool, most: usize) -> Result<Vec<Entry>, String> {
    let direction = if newest_first { EvtQueryReverseDirection } else { EvtQueryForwardDirection };
    let h = unsafe { EvtQuery(0, wide(log).as_ptr(), wide(xpath).as_ptr(), EvtQueryChannelPath | direction) };
    if h == 0 {
        return Err(format!("{log}: error {}", last_error()));
    }
    let set = EvtHandle(h);
    let mut out = Vec::new();
    let mut buf = vec![0u16; 8 * 1024];
    while out.len() < most {
        let mut events = [0isize; 16];
        let mut n = 0u32;
        let want = (most - out.len()).min(events.len()) as u32;
        if unsafe { EvtNext(set.0, want, events.as_mut_ptr(), 2_000, 0, &mut n) } == 0 {
            break; // no more entries
        }
        let events: Vec<EvtHandle> = events[..n as usize].iter().map(|h| EvtHandle(*h)).collect();
        for e in &events {
            // Whether it fitted, and the bytes it needs.
            let render = |buf: &mut Vec<u16>| {
                let (mut used, mut count) = (0u32, 0u32);
                let ok = unsafe { EvtRender(0, e.0, EvtRenderEventXml, (buf.len() * 2) as u32, buf.as_mut_ptr() as *mut c_void, &mut used, &mut count) != 0 };
                (ok, used)
            };
            let (mut ok, used) = render(&mut buf);
            if !ok && used as usize > buf.len() * 2 && used < 4 << 20 {
                buf.resize(used as usize / 2 + 1, 0);
                ok = render(&mut buf).0;
            }
            if ok {
                out.extend(parse_entry(&from_wide(&buf)));
            }
        }
    }
    Ok(out)
}

/// Entries with one of `ids` after record `after`, oldest first, and the record
/// to go on from. Without `after`, or when the log was emptied since, only the newest record.
pub fn entries_after(log: &str, ids: &[u32], after: Option<u64>, most: usize) -> Result<(Vec<Entry>, u64), String> {
    let newest = query(log, "*", true, 1)?.first().map_or(0, |e| e.record);
    let Some(after) = after.filter(|a| *a <= newest) else { return Ok((Vec::new(), newest)) };
    if after == newest {
        return Ok((Vec::new(), newest));
    }
    let any = ids.iter().map(|i| format!("EventID={i}")).collect::<Vec<_>>().join(" or ");
    let found = query(log, &format!("*[System[({any}) and EventRecordID>{after} and EventRecordID<={newest}]]"), false, most)?;
    let next = if found.len() < most { newest } else { found.last().map_or(newest, |e| e.record) };
    Ok((found, next))
}

// ---------------------------------------------------------------- Adapters

/// A connected adapter with a gateway.
#[derive(Clone, Debug, PartialEq)]
pub struct Link {
    pub luid: u64,
    pub alias: String,
    pub gateway: Option<IpAddr>,
    /// The gateway's hardware address, from Windows' own neighbour table.
    pub mac: Option<String>,
    pub dns: Vec<IpAddr>,
    pub addresses: Vec<IpAddr>,
    pub ssid: Option<String>,
}

unsafe fn inet(a: &SOCKADDR_INET) -> Option<IpAddr> {
    match a.si_family {
        AF_INET => Some(IpAddr::V4(a.Ipv4.sin_addr.S_un.S_addr.to_ne_bytes().into())),
        AF_INET6 => Some(IpAddr::V6(a.Ipv6.sin6_addr.u.Byte.into())),
        _ => None,
    }
}

/// The neighbours Windows knows now: (adapter, address, hardware address).
fn neighbours() -> Vec<(u64, IpAddr, String)> {
    let mut table: *mut MIB_IPNET_TABLE2 = std::ptr::null_mut();
    let mut out = Vec::new();
    unsafe {
        if GetIpNetTable2(AF_UNSPEC, &mut table) != 0 || table.is_null() {
            return out;
        }
        let rows = std::slice::from_raw_parts((*table).Table.as_ptr(), (*table).NumEntries as usize);
        for r in rows {
            let len = r.PhysicalAddressLength as usize;
            if r.State < NlnsProbe || len != 6 || r.PhysicalAddress[..6] == [0; 6] {
                continue;
            }
            if let Some(ip) = inet(&r.Address) {
                let mac = r.PhysicalAddress[..6].iter().map(|b| format!("{b:02X}")).collect::<Vec<_>>().join("-");
                out.push((r.InterfaceLuid.Value, net::canonical(ip), mac));
            }
        }
        FreeMibTable(table as *const c_void);
    }
    out
}

pub fn links(wifi: &[(u64, Wifi)]) -> Result<Vec<Link>, String> {
    let near = neighbours();
    Ok(crate::ifaces::gateways()?
        .into_iter()
        .map(|g| {
            let mac = near.iter().find(|(l, ip, _)| *l == g.luid && *ip == g.gateway).map(|n| n.2.clone());
            let ssid = wifi.iter().find(|(l, _)| *l == g.luid).map(|w| w.1.name.clone());
            Link { luid: g.luid, alias: g.alias, gateway: Some(g.gateway), mac, dns: g.dns, addresses: g.addresses, ssid }
        })
        .collect())
}

/// Whether the internet is reachable, as Windows judges it; None when it does not say.
pub fn online() -> Option<bool> {
    let mut hint = NL_NETWORK_CONNECTIVITY_HINT::default();
    if unsafe { GetNetworkConnectivityHint(&mut hint) } != 0 {
        return None;
    }
    match hint.ConnectivityLevel {
        l if l == NetworkConnectivityLevelHintInternetAccess => Some(true),
        l if l == NetworkConnectivityLevelHintNone || l == NetworkConnectivityLevelHintLocalAccess || l == NetworkConnectivityLevelHintConstrainedInternetAccess => Some(false),
        _ => None,
    }
}

// ---------------------------------------------------------------- Hosts file

const HOSTS_LINES: usize = 500;
const HOSTS_MOST: u64 = 32 << 20;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct HostsFile {
    pub hash: String,
    pub count: usize,
    /// Every line is in `lines`; a long list keeps only its number of lines.
    pub whole: bool,
    pub lines: Vec<String>,
}

impl HostsFile {
    /// Lines that do something, with single spaces and without their comments.
    pub fn of(bytes: &[u8]) -> HostsFile {
        let text = String::from_utf8_lossy(bytes);
        let mut hash = 0xcbf2_9ce4_8422_2325u64; // FNV-1a: only tells one state from the next
        let (mut count, mut lines) = (0, Vec::new());
        for line in text.lines() {
            let line = line.trim_start_matches('\u{feff}').split('#').next().unwrap_or("").split_whitespace().collect::<Vec<_>>().join(" ");
            if line.is_empty() {
                continue;
            }
            for b in line.bytes().chain([b'\n']) {
                hash = (hash ^ u64::from(b)).wrapping_mul(0x100_0000_01b3);
            }
            count += 1;
            if count <= HOSTS_LINES {
                lines.push(line.chars().take(200).collect());
            }
        }
        let whole = count <= HOSTS_LINES;
        HostsFile { hash: format!("{hash:016x}"), count, whole, lines: if whole { lines } else { Vec::new() } }
    }
}

fn hosts_path() -> std::path::PathBuf {
    let windows = std::env::var_os("SystemRoot").unwrap_or_else(|| r"C:\Windows".into());
    std::path::Path::new(&windows).join(r"System32\drivers\etc\hosts")
}

/// When the file was written and its length; None without a file.
pub fn hosts_stamp() -> Option<(std::time::SystemTime, u64)> {
    let m = std::fs::metadata(hosts_path()).ok()?;
    Some((m.modified().ok()?, m.len()))
}

/// None when it cannot be read now. A missing file is an empty one.
pub fn hosts_file() -> Option<HostsFile> {
    let path = hosts_path();
    match std::fs::metadata(&path) {
        Ok(m) if m.len() > HOSTS_MOST => None,
        Ok(_) => std::fs::read(&path).ok().map(|b| HostsFile::of(&b)),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Some(HostsFile::of(b"")),
        Err(_) => None,
    }
}

// ---------------------------------------------------------------- Wi-Fi

/// `protection`: 0 none, 1 WEP, 2 WPA, 3 WPA2, 4 WPA3 or Enhanced Open.
#[derive(Clone, Debug, PartialEq, Serialize)]
pub struct Wifi {
    pub name: String,
    pub protection: u8,
}

impl Wifi {
    pub fn label(protection: u8) -> &'static str {
        ["none", "WEP", "WPA", "WPA2", "WPA3"][usize::from(protection.min(4))]
    }

    fn protection(enabled: bool, auth: i32) -> u8 {
        match auth {
            _ if !enabled => 0,
            DOT11_AUTH_ALGO_80211_OPEN | DOT11_AUTH_ALGO_80211_SHARED_KEY => 1,
            DOT11_AUTH_ALGO_WPA | DOT11_AUTH_ALGO_WPA_PSK | DOT11_AUTH_ALGO_WPA_NONE => 2,
            DOT11_AUTH_ALGO_RSNA | DOT11_AUTH_ALGO_RSNA_PSK => 3,
            _ => 4,
        }
    }
}

type OpenHandle = unsafe extern "system" fn(u32, *const c_void, *mut u32, *mut *mut c_void) -> u32;
type CloseWlan = unsafe extern "system" fn(*mut c_void, *const c_void) -> u32;
type EnumInterfaces = unsafe extern "system" fn(*mut c_void, *const c_void, *mut *mut WLAN_INTERFACE_INFO_LIST) -> u32;
type QueryInterface = unsafe extern "system" fn(*mut c_void, *const windows_sys::core::GUID, i32, *const c_void, *mut u32, *mut *mut c_void, *mut i32) -> u32;
type FreeMemory = unsafe extern "system" fn(*const c_void);

/// The Wi-Fi networks in use, by adapter. wlanapi.dll is loaded on demand: Windows Server may not have it.
pub fn wifi() -> Result<Vec<(u64, Wifi)>, String> {
    unsafe {
        let dll = LoadLibraryExW(wide("wlanapi.dll").as_ptr(), std::ptr::null_mut(), LOAD_LIBRARY_SEARCH_SYSTEM32);
        if dll.is_null() {
            return Ok(Vec::new());
        }
        let result = wifi_from(dll);
        FreeLibrary(dll);
        result
    }
}

unsafe fn wifi_from(dll: *mut c_void) -> Result<Vec<(u64, Wifi)>, String> {
    macro_rules! entry {
        ($name:literal, $t:ty) => {
            std::mem::transmute::<unsafe extern "system" fn() -> isize, $t>(GetProcAddress(dll, concat!($name, "\0").as_ptr()).ok_or(concat!($name, " is missing"))?)
        };
    }
    let (open, close, list, ask, free) =
        (entry!("WlanOpenHandle", OpenHandle), entry!("WlanCloseHandle", CloseWlan), entry!("WlanEnumInterfaces", EnumInterfaces), entry!("WlanQueryInterface", QueryInterface), entry!("WlanFreeMemory", FreeMemory));
    let (mut version, mut client) = (0u32, std::ptr::null_mut());
    let rc = open(2, std::ptr::null(), &mut version, &mut client);
    if rc != 0 {
        // The WLAN service does not run: there is no Wi-Fi.
        return if rc == 1062 { Ok(Vec::new()) } else { Err(format!("Wi-Fi: error {rc}")) };
    }
    let mut out = Ok(Vec::new());
    let mut found: *mut WLAN_INTERFACE_INFO_LIST = std::ptr::null_mut();
    if list(client, std::ptr::null(), &mut found) == 0 && !found.is_null() {
        let first = std::ptr::addr_of!((*found).InterfaceInfo) as *const windows_sys::Win32::NetworkManagement::WiFi::WLAN_INTERFACE_INFO;
        for i in 0..(*found).dwNumberOfItems as usize {
            let info = &*first.add(i);
            if info.isState != wlan_interface_state_connected {
                continue;
            }
            let (mut size, mut data) = (0u32, std::ptr::null_mut());
            let rc = ask(client, &info.InterfaceGuid, wlan_intf_opcode_current_connection, std::ptr::null(), &mut size, &mut data, std::ptr::null_mut());
            if rc != 0 {
                out = Err(format!("Windows does not tell which Wi-Fi is in use (error {rc})"));
                break;
            }
            if !data.is_null() && size as usize >= std::mem::size_of::<WLAN_CONNECTION_ATTRIBUTES>() {
                let c = &*(data as *const WLAN_CONNECTION_ATTRIBUTES);
                let ssid = &c.wlanAssociationAttributes.dot11Ssid;
                let name = String::from_utf8_lossy(&ssid.ucSSID[..(ssid.uSSIDLength as usize).min(32)]).into_owned();
                let s = &c.wlanSecurityAttributes;
                if let (Ok(v), Some(luid)) = (&mut out, crate::ifaces::luid_of(&info.InterfaceGuid)) {
                    v.push((luid, Wifi { name, protection: Wifi::protection(s.bSecurityEnabled != 0, s.dot11AuthAlgorithm) }));
                }
            }
            if !data.is_null() {
                free(data);
            }
        }
        free(found as *const c_void);
    }
    close(client, std::ptr::null());
    out
}

// ---------------------------------------------------------------- The Windows event log

/// Where an alert is also written while the owner has that on (NET-82).
pub trait Log: Send + Sync {
    fn write(&self, warning: bool, text: &str);
}

/// The Application log, source "Pathweft".
pub struct EventLog;

const SOURCE: &str = "Pathweft";
const SOURCE_KEY: &str = r"SYSTEM\CurrentControlSet\Services\EventLog\Application\Pathweft";
/// Windows' own eventcreate.exe holds the message "%1" for the numbers 1 to 1000.
const MESSAGES: &str = r"%SystemRoot%\System32\EventCreate.exe";
const EVENT_NUMBER: u32 = 100;

impl Log for EventLog {
    fn write(&self, warning: bool, text: &str) {
        let file = wide(MESSAGES);
        let types = 7u32;
        let text = wide(&text.chars().take(8_000).collect::<String>());
        unsafe {
            // The source is made at the first use, and taken away with the service.
            let key = wide(SOURCE_KEY);
            RegSetKeyValueW(HKEY_LOCAL_MACHINE, key.as_ptr(), wide("EventMessageFile").as_ptr(), REG_EXPAND_SZ, file.as_ptr() as *const c_void, (file.len() * 2) as u32);
            RegSetKeyValueW(HKEY_LOCAL_MACHINE, key.as_ptr(), wide("TypesSupported").as_ptr(), REG_DWORD, &types as *const u32 as *const c_void, 4);
            let h = RegisterEventSourceW(std::ptr::null(), wide(SOURCE).as_ptr());
            if h.is_null() {
                crate::log::warning!("event log: error {}", last_error());
                return;
            }
            let kind = if warning { EVENTLOG_WARNING_TYPE } else { EVENTLOG_INFORMATION_TYPE };
            let strings = [text.as_ptr()];
            if ReportEventW(h, kind, 0, EVENT_NUMBER, std::ptr::null_mut(), 1, 0, strings.as_ptr(), std::ptr::null()) == 0 {
                crate::log::warning!("event log: error {}", last_error());
            }
            DeregisterEventSource(h);
        }
    }
}

/// Uninstall: the source goes, what was written stays.
pub fn remove_event_source() {
    unsafe {
        RegDeleteKeyW(HKEY_LOCAL_MACHINE, wide(SOURCE_KEY).as_ptr());
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn entries_of_both_layouts() {
        let xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='P' Guid='{1}'/><EventID>2097</EventID><Version>0</Version><TimeCreated SystemTime='2026-12-24T10:00:05.1234567Z'/><EventRecordID>77</EventRecordID></System><EventData><Data Name='RuleId'>{A}</Data><Data Name='RuleName'>Tom &amp; &#x41;&lt;b&gt;</Data><Data Name='ServiceName'></Data><Data Name='Ports'/><Data Name='ModifyingApplication'>C:\\x.exe</Data></EventData></Event>";
        let e = parse_entry(xml).unwrap();
        assert_eq!((e.record, e.id, e.t), (77, 2097, crate::timeutil::parse_rfc3339("2026-12-24T10:00:05Z").unwrap()));
        assert_eq!(e.field("RuleName").as_deref(), Some("Tom & A<b>"));
        assert_eq!(e.field("Ports").as_deref(), Some(""));
        assert_eq!(e.field("ModifyingApplication").as_deref(), Some(r"C:\x.exe"));
        let xml = "<Event><System><EventID>21</EventID><TimeCreated SystemTime=\"2026-12-24T10:00:05Z\"/><EventRecordID>5</EventRecordID></System><UserData><EventXML xmlns=\"Event_NS\"><User>PC\\me</User><SessionID>2</SessionID><Address>192.0.2.5</Address></EventXML></UserData></Event>";
        let e = parse_entry(xml).unwrap();
        assert_eq!((e.field("User").as_deref(), e.field("Address").as_deref()), (Some(r"PC\me"), Some("192.0.2.5")));
        assert!(parse_entry("<Event/>").is_none());
    }

    #[test]
    fn protection_of_wifi() {
        let p = Wifi::protection;
        assert_eq!([p(false, 1), p(true, 1), p(true, 4), p(true, 7), p(true, 9), p(true, 10)], [0, 1, 2, 3, 4, 4]);
        assert_eq!(Wifi::label(3), "WPA2");
    }

    #[test]
    fn a_long_hosts_file_keeps_its_number_of_lines() {
        let text: String = (0..600).map(|i| format!("0.0.0.0 h{i} # c\n")).collect();
        let h = HostsFile::of(text.as_bytes());
        assert_eq!((h.count, h.whole, h.lines.len()), (600, false, 0));
    }

    /// Reads this PC's own state; prints nothing of it.
    #[test]
    fn reads_the_real_state_without_an_error() {
        let _ = online();
        let w = wifi().unwrap_or_default();
        links(&w).unwrap();
        hosts_file().unwrap();
        let (none, newest) = entries_after("Application", &[1], None, 10).unwrap();
        assert!(none.is_empty());
        assert!(entries_after("Application", &[1], Some(newest), 10).unwrap().0.len() <= 10);
    }
}
