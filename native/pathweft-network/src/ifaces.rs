//! The adapter table: the host's own addresses with their interface class,
//! and 64-bit adapter byte counters (GetIfEntry2) for reconciliation and the
//! per-adapter view (NET-04).

use crate::collector::IfClass;
use crate::ffi::*;
use crate::net;
use std::collections::HashMap;
use std::net::{IpAddr, Ipv4Addr, Ipv6Addr};
use std::sync::atomic::{AtomicU8, Ordering};

// PC-27: 0 = uninitialized, 1 = not present, 2 = present (updated on snapshot and lazily before first snapshot).
static TAILSCALE_PRESENT: AtomicU8 = AtomicU8::new(0);

const HKEY_LOCAL_MACHINE: isize = 0x8000_0002u32 as i32 as isize;
const KEY_READ: u32 = 0x20019;

#[link(name = "advapi32")]
extern "system" {
    fn RegOpenKeyExW(hkey: isize, subkey: *const u16, options: u32, sam: u32, result: *mut isize) -> i32;
    fn RegCloseKey(hkey: isize) -> i32;
}

/// PC-27: true when Tailscale's Windows service key exists, so historical 100.64.0.0/10 rows
/// stay classified as "tailscale" even before the first snapshot or while Tailscale is off.
pub fn tailscale_service_installed() -> bool {
    let subkey: Vec<u16> = "SYSTEM\\CurrentControlSet\\Services\\Tailscale\0".encode_utf16().collect();
    let mut hkey: isize = 0;
    let rc = unsafe { RegOpenKeyExW(HKEY_LOCAL_MACHINE, subkey.as_ptr(), 0, KEY_READ, &mut hkey) };
    if rc == 0 {
        unsafe { RegCloseKey(hkey) };
        true
    } else {
        false
    }
}

pub fn tailscale_present() -> bool {
    match TAILSCALE_PRESENT.load(Ordering::Relaxed) {
        2 => true,
        1 => false,
        _ => {
            let present = tailscale_service_installed();
            TAILSCALE_PRESENT.store(if present { 2 } else { 1 }, Ordering::Relaxed);
            present
        }
    }
}

#[derive(Clone, Debug, serde::Serialize)]
pub struct Adapter {
    pub luid: u64,
    pub alias: String,
    pub description: String,
    pub if_type: u32,
    pub class: IfClass,
    pub has_gateway: bool,
    pub addresses: Vec<IpAddr>,
}

/// Class of an adapter (PC-27). Tailscale is recognised by its adapter
/// description/alias or its own IPv6 ULA on a tunnel interface — never by
/// 100.64.0.0/10 alone, which carriers and other VPNs also use.
pub fn classify(if_type: u32, description: &str, alias: &str, has_gateway: bool, addresses: &[IpAddr]) -> IfClass {
    if if_type == IF_TYPE_SOFTWARE_LOOPBACK {
        return IfClass::Loopback;
    }
    let desc_lc = description.to_ascii_lowercase();
    let alias_lc = alias.to_ascii_lowercase();
    let is_tunnel = matches!(if_type, 53 | 131); // IF_TYPE_PROP_VIRTUAL, IF_TYPE_TUNNEL
    if desc_lc.contains("tailscale")
        || alias_lc.contains("tailscale")
        || (is_tunnel && addresses.iter().any(net::is_tailscale_ula))
    {
        return IfClass::Tailscale;
    }
    let hyperv = description.starts_with("Hyper-V Virtual Ethernet") || alias.starts_with("vEthernet");
    if hyperv && !has_gateway {
        return IfClass::VEthernet;
    }
    match if_type {
        6 | 71 => IfClass::Physical, // Ethernet, 802.11
        _ if hyperv => IfClass::Physical,
        _ => IfClass::Other,
    }
}

unsafe fn sockaddr_ip(p: *const u8) -> Option<IpAddr> {
    if p.is_null() {
        return None;
    }
    let family = u16::from_le_bytes([*p, *p.add(1)]);
    match family {
        AF_INET => {
            let b = std::slice::from_raw_parts(p.add(4), 4);
            Some(IpAddr::V4(Ipv4Addr::new(b[0], b[1], b[2], b[3])))
        }
        AF_INET6 => {
            let b: [u8; 16] = std::slice::from_raw_parts(p.add(8), 16).try_into().ok()?;
            Some(IpAddr::V6(Ipv6Addr::from(b)))
        }
        _ => None,
    }
}

/// Windows' adapter table; the entries point into the buffer.
fn table(flags: u32) -> Result<Vec<u64>, String> {
    let mut size = 32 * 1024u32;
    let mut buf: Vec<u64>;
    loop {
        buf = vec![0u64; (size as usize).div_ceil(8)];
        let rc = unsafe { GetAdaptersAddresses(AF_UNSPEC, flags, std::ptr::null_mut(), buf.as_mut_ptr() as *mut u8, &mut size) };
        match rc {
            ERROR_SUCCESS => return Ok(buf),
            ERROR_BUFFER_OVERFLOW => continue,
            e => return Err(format!("GetAdaptersAddresses failed: error {e}")),
        }
    }
}

const INCLUDE_GATEWAYS: u32 = 0x80;

/// The addresses of one of an adapter's lists; the unicast, gateway and DNS lists begin with the same fields.
unsafe fn listed(first: *const IP_ADAPTER_UNICAST_ADDRESS) -> Vec<IpAddr> {
    let mut out = Vec::new();
    let mut u = first;
    while !u.is_null() {
        out.extend(sockaddr_ip((*u).Address.lpSockaddr));
        u = (*u).Next;
    }
    out
}

/// A connected Ethernet or Wi-Fi adapter with its router (NET-86).
pub struct Gateway {
    pub luid: u64,
    pub alias: String,
    pub gateway: IpAddr,
    pub dns: Vec<IpAddr>,
    pub addresses: Vec<IpAddr>,
}

/// Runs `f` on every adapter that is up.
fn each_up(mut f: impl FnMut(&IP_ADAPTER_ADDRESSES)) -> Result<(), String> {
    let buf = table(GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | INCLUDE_GATEWAYS)?;
    let mut a = buf.as_ptr() as *const IP_ADAPTER_ADDRESSES;
    while !a.is_null() {
        let ad = unsafe { &*a };
        if ad.OperStatus == 1 {
            f(ad);
        }
        a = ad.Next;
    }
    Ok(())
}

pub fn gateways() -> Result<Vec<Gateway>, String> {
    let mut out = Vec::new();
    each_up(|ad| unsafe {
        let routers = listed(ad.FirstGatewayAddress as *const _);
        let Some(gateway) = routers.iter().find(|g| g.is_ipv4()).or(routers.first()).copied() else { return };
        let (alias, addresses) = (from_wide_ptr(ad.FriendlyName), listed(ad.FirstUnicastAddress));
        if classify(ad.IfType, &from_wide_ptr(ad.Description), &alias, true, &addresses) != IfClass::Physical {
            return;
        }
        // IPv6 privacy addresses change by themselves; the IPv4 ones tell one network from the next.
        let addresses = addresses.into_iter().filter(|i| i.is_ipv4()).collect();
        out.push(Gateway { luid: ad.Luid, alias, gateway: net::canonical(gateway), dns: listed(ad.FirstDnsServerAddress as *const _), addresses });
    })?;
    Ok(out)
}

/// The DNS servers of every adapter that is up.
pub fn dns_servers() -> Vec<IpAddr> {
    let mut out = std::collections::BTreeSet::new();
    let _ = each_up(|ad| out.extend(unsafe { listed(ad.FirstDnsServerAddress as *const _) }));
    out.into_iter().filter(|ip| !ip.is_loopback()).collect()
}

pub fn luid_of(guid: &windows_sys::core::GUID) -> Option<u64> {
    let mut luid = windows_sys::Win32::NetworkManagement::Ndis::NET_LUID_LH { Value: 0 };
    unsafe { (windows_sys::Win32::NetworkManagement::IpHelper::ConvertInterfaceGuidToLuid(guid, &mut luid) == 0).then(|| luid.Value) }
}

/// Every adapter with its unicast addresses.
pub fn snapshot() -> Result<Vec<Adapter>, String> {
    let buf = table(GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER | INCLUDE_GATEWAYS)?;
    let mut out = Vec::new();
    unsafe {
        let mut a = buf.as_ptr() as *const IP_ADAPTER_ADDRESSES;
        while !a.is_null() {
            let ad = &*a;
            let addresses = listed(ad.FirstUnicastAddress);
            let description = from_wide_ptr(ad.Description);
            let alias = from_wide_ptr(ad.FriendlyName);
            let has_gateway = !ad.FirstGatewayAddress.is_null();
            let class = classify(ad.IfType, &description, &alias, has_gateway, &addresses);
            out.push(Adapter { luid: ad.Luid, alias, description, if_type: ad.IfType, class, has_gateway, addresses });
            a = ad.Next;
        }
    }
    let present = out.iter().any(|a| a.class == IfClass::Tailscale) || tailscale_service_installed();
    TAILSCALE_PRESENT.store(if present { 2 } else { 1 }, Ordering::Relaxed);
    Ok(out)
}

/// Local address -> class, from a snapshot.
pub fn locals(adapters: &[Adapter]) -> HashMap<IpAddr, IfClass> {
    let mut m = HashMap::new();
    for a in adapters {
        for ip in &a.addresses {
            m.insert(net::canonical(*ip), a.class);
        }
    }
    m
}

/// (in, out) octets of an adapter.
pub fn counters(luid: u64) -> Option<(u64, u64)> {
    let mut row = MIB_IF_ROW2 { raw: [0u8; 1352] };
    row.raw[..8].copy_from_slice(&luid.to_le_bytes());
    if unsafe { GetIfEntry2(&mut row) } != ERROR_SUCCESS {
        return None;
    }
    let rd = |at: usize| u64::from_le_bytes(row.raw[at..at + 8].try_into().unwrap());
    Some((rd(MIB_IF_ROW2_IN_OCTETS), rd(MIB_IF_ROW2_OUT_OCTETS)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classes() {
        let ip = |s: &str| s.parse::<IpAddr>().unwrap();
        assert_eq!(classify(24, "Software Loopback Interface 1", "Loopback", false, &[ip("127.0.0.1")]), IfClass::Loopback);
        assert_eq!(classify(53, "Tailscale Tunnel", "Tailscale", false, &[ip("100.64.0.2")]), IfClass::Tailscale);
        assert_eq!(classify(6, "Hyper-V Virtual Ethernet Adapter", "vEthernet (WSL)", false, &[ip("172.20.0.1")]), IfClass::VEthernet);
        assert_eq!(classify(6, "Hyper-V Virtual Ethernet Adapter #2", "vEthernet (External)", true, &[ip("192.168.1.10")]), IfClass::Physical);
        assert_eq!(classify(6, "Intel(R) Ethernet Controller", "Ethernet", true, &[ip("192.168.1.10")]), IfClass::Physical);
        assert_eq!(classify(53, "Some VPN", "VPN", false, &[ip("10.8.0.2")]), IfClass::Other);
        // PC-27: 100.64.0.0/10 on a carrier or unrelated VPN adapter is NOT Tailscale.
        assert_eq!(classify(6, "Carrier Ethernet", "Ethernet", true, &[ip("100.64.12.34")]), IfClass::Physical);
        assert_eq!(classify(53, "Other VPN Tunnel", "WorkVPN", false, &[ip("100.100.0.5")]), IfClass::Other);
        // Tailscale's own IPv6 ULA on a tunnel adapter still identifies Tailscale even if renamed.
        assert_eq!(classify(53, "Renamed Tunnel", "Mesh", false, &[ip("100.64.0.2"), ip("fd7a:115c:a1e0::1")]), IfClass::Tailscale);
    }

    #[test]
    fn if_row2_offsets() {
        assert_eq!(std::mem::size_of::<MIB_IF_ROW2>(), 1352);
        assert_eq!(MIB_IF_ROW2_OUT_OCTETS - MIB_IF_ROW2_IN_OCTETS, 9 * 8);
    }
}
