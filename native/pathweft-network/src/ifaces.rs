//! The adapter table: the host's own addresses with their interface class,
//! and 64-bit adapter byte counters (GetIfEntry2) for reconciliation and the
//! per-adapter view (NET-04).

use crate::collector::IfClass;
use crate::ffi::*;
use crate::net;
use std::collections::HashMap;
use std::net::{IpAddr, Ipv4Addr, Ipv6Addr};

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

/// Class of an adapter. Tailscale is recognised by its addresses (100.64/10,
/// fd7a:115c:a1e0::/48); Hyper-V/WSL virtual adapters by their description
/// unless they carry the default gateway (an external switch is the host's
/// uplink, so it counts as physical).
pub fn classify(if_type: u32, description: &str, alias: &str, has_gateway: bool, addresses: &[IpAddr]) -> IfClass {
    if if_type == IF_TYPE_SOFTWARE_LOOPBACK {
        return IfClass::Loopback;
    }
    if addresses.iter().any(net::is_tailnet) {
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

/// Every adapter with its unicast addresses.
pub fn snapshot() -> Result<Vec<Adapter>, String> {
    let flags = GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER | 0x80; // 0x80: GAA_FLAG_INCLUDE_GATEWAYS
    let mut size = 32 * 1024u32;
    let mut buf: Vec<u64>;
    loop {
        buf = vec![0u64; (size as usize).div_ceil(8)];
        let rc = unsafe { GetAdaptersAddresses(AF_UNSPEC, flags, std::ptr::null_mut(), buf.as_mut_ptr() as *mut u8, &mut size) };
        match rc {
            ERROR_SUCCESS => break,
            ERROR_BUFFER_OVERFLOW => continue,
            e => return Err(format!("GetAdaptersAddresses failed: error {e}")),
        }
    }
    let mut out = Vec::new();
    unsafe {
        let mut a = buf.as_ptr() as *const IP_ADAPTER_ADDRESSES;
        while !a.is_null() {
            let ad = &*a;
            let mut addresses = Vec::new();
            let mut u = ad.FirstUnicastAddress as *const IP_ADAPTER_UNICAST_ADDRESS;
            while !u.is_null() {
                if let Some(ip) = sockaddr_ip((*u).Address.lpSockaddr) {
                    addresses.push(ip);
                }
                u = (*u).Next;
            }
            let description = from_wide_ptr(ad.Description);
            let alias = from_wide_ptr(ad.FriendlyName);
            let has_gateway = !ad.FirstGatewayAddress.is_null();
            let class = classify(ad.IfType, &description, &alias, has_gateway, &addresses);
            out.push(Adapter { luid: ad.Luid, alias, description, if_type: ad.IfType, class, has_gateway, addresses });
            a = ad.Next;
        }
    }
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
    }

    #[test]
    fn if_row2_offsets() {
        assert_eq!(std::mem::size_of::<MIB_IF_ROW2>(), 1352);
        assert_eq!(MIB_IF_ROW2_OUT_OCTETS - MIB_IF_ROW2_IN_OCTETS, 9 * 8);
    }
}
