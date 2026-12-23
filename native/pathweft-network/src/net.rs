//! Kernel-Network event payloads and address rules (NET-02 record,
//! docs/verification/2026-12-03-s106-net02-etw-measurement.md).
//!
//! Layout, by position, for the counted events: PID u32, size u32, daddr,
//! saddr, dport u16, sport u16, then fields not read. IPv4 addresses are four
//! bytes in network order (read as a little-endian UInt32 by TDH), IPv6
//! addresses sixteen; ports are in network byte order.

use std::net::{IpAddr, Ipv4Addr, Ipv6Addr};

pub const PROTO_TCP: u8 = 6;
pub const PROTO_UDP: u8 = 17;

/// Kernel-Network event IDs the session lets through. 18/34 (receive
/// duplicates) are filtered out; 14/30 (retransmits) are counted, not added.
pub const COUNTED_IDS: [u16; 8] = [10, 11, 26, 27, 42, 43, 58, 59];
pub const RETRANSMIT_IDS: [u16; 2] = [14, 30];

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Direction {
    Send,
    Receive,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NetEvent {
    pub pid: u32,
    pub size: u32,
    pub proto: u8,
    pub dir: Direction,
    pub daddr: IpAddr,
    pub saddr: IpAddr,
    pub dport: u16,
    pub sport: u16,
}

/// (protocol, direction, IPv6) for a counted event ID.
fn kind(id: u16) -> Option<(u8, Direction, bool)> {
    Some(match id {
        10 => (PROTO_TCP, Direction::Send, false),
        11 => (PROTO_TCP, Direction::Receive, false),
        26 => (PROTO_TCP, Direction::Send, true),
        27 => (PROTO_TCP, Direction::Receive, true),
        42 => (PROTO_UDP, Direction::Send, false),
        43 => (PROTO_UDP, Direction::Receive, false),
        58 => (PROTO_UDP, Direction::Send, true),
        59 => (PROTO_UDP, Direction::Receive, true),
        _ => return None,
    })
}

fn u32_at(d: &[u8], at: usize) -> Option<u32> {
    Some(u32::from_le_bytes(d.get(at..at + 4)?.try_into().ok()?))
}

fn port_at(d: &[u8], at: usize) -> Option<u16> {
    Some(u16::from_be_bytes(d.get(at..at + 2)?.try_into().ok()?))
}

/// Parses a counted Kernel-Network event. `None`: not a counted ID, or the
/// payload is shorter than the layout (counted as a parse error by the caller).
pub fn parse(id: u16, d: &[u8]) -> Option<NetEvent> {
    let (proto, dir, v6) = kind(id)?;
    let pid = u32_at(d, 0)?;
    let size = u32_at(d, 4)?;
    let (daddr, saddr, ports) = if v6 {
        let da: [u8; 16] = d.get(8..24)?.try_into().ok()?;
        let sa: [u8; 16] = d.get(24..40)?.try_into().ok()?;
        (IpAddr::V6(Ipv6Addr::from(da)), IpAddr::V6(Ipv6Addr::from(sa)), 40)
    } else {
        let da: [u8; 4] = d.get(8..12)?.try_into().ok()?;
        let sa: [u8; 4] = d.get(12..16)?.try_into().ok()?;
        (IpAddr::V4(Ipv4Addr::from(da)), IpAddr::V4(Ipv4Addr::from(sa)), 16)
    };
    Some(NetEvent { pid, size, proto, dir, daddr, saddr, dport: port_at(d, ports)?, sport: port_at(d, ports + 2)? })
}

/// Maps `::ffff:a.b.c.d` to its IPv4 address.
pub fn canonical(ip: IpAddr) -> IpAddr {
    match ip {
        IpAddr::V6(v6) => match v6.to_ipv4_mapped() {
            Some(v4) => IpAddr::V4(v4),
            None => ip,
        },
        v4 => v4,
    }
}

pub fn is_loopback(ip: &IpAddr) -> bool {
    canonical(*ip).is_loopback()
}

/// Shared CGNAT IPv4 range 100.64.0.0/10 (RFC 6598).
pub fn is_cgnat(ip: &IpAddr) -> bool {
    match canonical(*ip) {
        IpAddr::V4(v4) => {
            let o = v4.octets();
            o[0] == 100 && (64..=127).contains(&o[1])
        }
        IpAddr::V6(_) => false,
    }
}

/// Tailscale's own ULA IPv6 prefix fd7a:115c:a1e0::/48.
pub fn is_tailscale_ula(ip: &IpAddr) -> bool {
    match canonical(*ip) {
        IpAddr::V6(v6) => {
            let s = v6.segments();
            s[0] == 0xfd7a && s[1] == 0x115c && s[2] == 0xa1e0
        }
        IpAddr::V4(_) => false,
    }
}

/// Tailscale's CGNAT range 100.64.0.0/10 and ULA prefix fd7a:115c:a1e0::/48.
pub fn is_tailnet(ip: &IpAddr) -> bool {
    is_cgnat(ip) || is_tailscale_ula(ip)
}

/// Multicast, broadcast or unspecified: never a host's own unicast address,
/// so the other side of the event is the local one.
pub fn is_group(ip: &IpAddr) -> bool {
    match canonical(*ip) {
        IpAddr::V4(v4) => v4.is_multicast() || v4.is_broadcast() || v4.is_unspecified() || v4.octets()[3] == 255,
        IpAddr::V6(v6) => v6.is_multicast() || v6.is_unspecified(),
    }
}

/// Scope of a remote address for the Local/LAN/Internet/Tailscale/Shared split (NET-10, PC-27).
pub fn scope(ip: &IpAddr) -> &'static str {
    scope_with_tailscale(ip, crate::ifaces::tailscale_present())
}

/// PC-27: 100.64.0.0/10 is "tailscale" only when a Tailscale adapter is present;
/// otherwise it is "shared" (carrier-grade NAT or another VPN).
pub fn scope_with_tailscale(ip: &IpAddr, tailscale_present: bool) -> &'static str {
    let ip = canonical(*ip);
    if ip.is_loopback() {
        return "local";
    }
    if is_tailscale_ula(&ip) {
        return "tailscale";
    }
    if is_cgnat(&ip) {
        return if tailscale_present { "tailscale" } else { "shared" };
    }
    match ip {
        IpAddr::V4(v4) => {
            if v4.is_private() || v4.is_link_local() || v4.is_multicast() || v4.is_broadcast() {
                "lan"
            } else {
                "internet"
            }
        }
        IpAddr::V6(v6) => {
            let s0 = v6.segments()[0];
            if (s0 & 0xfe00) == 0xfc00 || (s0 & 0xffc0) == 0xfe80 || v6.is_multicast() {
                "lan"
            } else {
                "internet"
            }
        }
    }
}

/// The local and remote ends of an event.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Ends {
    pub local: IpAddr,
    pub remote: IpAddr,
    pub remote_port: u16,
    /// Both ends are this host (loopback or the host's own address).
    pub loopback: bool,
    /// Neither address was one of the host's own (decided by convention).
    pub unresolved: bool,
}

/// Decides which end is local by matching the host's own addresses, not by
/// field name: UDP receive puts the local address in `daddr` (NET-02 finding 4).
pub fn orient(ev: &NetEvent, is_local: impl Fn(&IpAddr) -> bool) -> Ends {
    let (d, s) = (canonical(ev.daddr), canonical(ev.saddr));
    let d_local = is_loopback(&d) || is_local(&d);
    let s_local = is_loopback(&s) || is_local(&s);
    let as_saddr_local = Ends { local: s, remote: d, remote_port: ev.dport, loopback: false, unresolved: false };
    let as_daddr_local = Ends { local: d, remote: s, remote_port: ev.sport, loopback: false, unresolved: false };
    match (s_local, d_local) {
        (true, true) => Ends { loopback: true, ..as_saddr_local },
        (true, false) => as_saddr_local,
        (false, true) => as_daddr_local,
        (false, false) => {
            // Group addresses are never the local end.
            if is_group(&d) {
                Ends { unresolved: true, ..as_daddr_local }
            } else if is_group(&s) || ev.dir == Direction::Send || ev.proto == PROTO_TCP {
                Ends { unresolved: true, ..as_saddr_local }
            } else {
                // UDP receive: the convention observed for id 43.
                Ends { unresolved: true, ..as_daddr_local }
            }
        }
    }
}

/// Parses DNS-Client `QueryResults` (`198.51.100.21;198.51.100.20;`,
/// `type: 5 cname;`, `::ffff:1.2.3.4;`): the IP addresses only.
pub fn parse_query_results(s: &str) -> Vec<IpAddr> {
    s.split(';').filter_map(|p| p.trim().parse::<IpAddr>().ok()).map(canonical).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn v4_payload(pid: u32, size: u32, d: [u8; 4], s: [u8; 4], dport: u16, sport: u16) -> Vec<u8> {
        let mut v = Vec::new();
        v.extend_from_slice(&pid.to_le_bytes());
        v.extend_from_slice(&size.to_le_bytes());
        v.extend_from_slice(&d);
        v.extend_from_slice(&s);
        v.extend_from_slice(&dport.to_be_bytes());
        v.extend_from_slice(&sport.to_be_bytes());
        v.extend_from_slice(&[0u8; 12]); // trailing fields
        v
    }

    #[test]
    fn parses_ipv4_tcp_send_with_network_order_ports() {
        let p = v4_payload(7201, 1460, [198, 51, 100, 20], [192, 168, 1, 10], 443, 50123);
        let e = parse(10, &p).unwrap();
        assert_eq!(e.pid, 7201);
        assert_eq!(e.size, 1460);
        assert_eq!(e.proto, PROTO_TCP);
        assert_eq!(e.dir, Direction::Send);
        assert_eq!(e.daddr, "198.51.100.20".parse::<IpAddr>().unwrap());
        assert_eq!(e.dport, 443);
        assert_eq!(e.sport, 50123);
        // The NET-02 probe read 127.0.0.1 as UInt32 16777343 and port 443 as 47873.
        assert_eq!(u32::from_le_bytes([127, 0, 0, 1]), 16_777_343);
        assert_eq!(u16::from_le_bytes(443u16.to_be_bytes()), 47_873);
    }

    #[test]
    fn parses_ipv6_and_rejects_short_or_uncounted() {
        let mut p = Vec::new();
        p.extend_from_slice(&7202u32.to_le_bytes());
        p.extend_from_slice(&9000u32.to_le_bytes());
        let remote: Ipv6Addr = "2001:db8::20".parse().unwrap();
        let local: Ipv6Addr = "2001:db8::10".parse().unwrap();
        p.extend_from_slice(&local.octets()); // daddr
        p.extend_from_slice(&remote.octets());
        p.extend_from_slice(&50000u16.to_be_bytes());
        p.extend_from_slice(&443u16.to_be_bytes());
        let e = parse(27, &p).unwrap();
        assert_eq!(e.dir, Direction::Receive);
        assert_eq!(e.daddr, IpAddr::V6(local));
        assert_eq!(e.sport, 443);
        assert!(parse(27, &p[..30]).is_none());
        assert!(parse(18, &p).is_none());
        assert!(parse(34, &p).is_none());
    }

    #[test]
    fn orient_uses_host_addresses_not_field_names() {
        let me: IpAddr = "192.168.1.10".parse().unwrap();
        let local = |ip: &IpAddr| *ip == me;
        // UDP receive (43): daddr local.
        let e = parse(43, &v4_payload(7101, 1200, [192, 168, 1, 10], [203, 0, 113, 7], 41641, 3478)).unwrap();
        let ends = orient(&e, local);
        assert_eq!(ends.remote, "203.0.113.7".parse::<IpAddr>().unwrap());
        assert_eq!(ends.remote_port, 3478);
        assert!(!ends.loopback && !ends.unresolved);
        // TCP receive (11): saddr local.
        let e = parse(11, &v4_payload(4, 4096, [100, 64, 0, 10], [192, 168, 1, 10], 445, 51000)).unwrap();
        let ends = orient(&e, local);
        assert_eq!(ends.remote, "100.64.0.10".parse::<IpAddr>().unwrap());
        assert_eq!(ends.remote_port, 445);
        // Loopback.
        let e = parse(42, &v4_payload(1, 1000, [127, 0, 0, 1], [127, 0, 0, 1], 5000, 5001)).unwrap();
        assert!(orient(&e, local).loopback);
        // Neither local, group destination.
        let e = parse(43, &v4_payload(1, 10, [239, 255, 255, 250], [10, 0, 0, 7], 1900, 1900)).unwrap();
        let ends = orient(&e, local);
        assert!(ends.unresolved);
        assert_eq!(ends.remote, "10.0.0.7".parse::<IpAddr>().unwrap());
    }

    #[test]
    fn address_classes() {
        let ip = |s: &str| s.parse::<IpAddr>().unwrap();
        assert!(is_tailnet(&ip("100.100.100.100")));
        assert!(is_tailnet(&ip("fd7a:115c:a1e0::53")));
        assert!(!is_tailnet(&ip("100.128.0.1")));
        assert_eq!(scope_with_tailscale(&ip("192.168.1.1"), false), "lan");
        assert_eq!(scope_with_tailscale(&ip("fe80::1"), false), "lan");
        assert_eq!(scope_with_tailscale(&ip("::ffff:8.8.8.8"), false), "internet");
        // PC-27: 100.64.0.0/10 is tailscale only when a Tailscale adapter is confirmed.
        assert_eq!(scope_with_tailscale(&ip("100.64.0.10"), true), "tailscale");
        assert_eq!(scope_with_tailscale(&ip("100.64.0.10"), false), "shared");
        assert_eq!(scope_with_tailscale(&ip("fd7a:115c:a1e0::53"), false), "tailscale");
        assert_eq!(scope_with_tailscale(&ip("::1"), false), "local");
    }

    #[test]
    fn query_results() {
        let r = parse_query_results("198.51.100.21;198.51.100.20;");
        assert_eq!(r.len(), 2);
        assert!(parse_query_results("type: 5 cname;").is_empty());
        assert_eq!(parse_query_results("::ffff:1.2.3.4;"), vec!["1.2.3.4".parse::<IpAddr>().unwrap()]);
    }
}
