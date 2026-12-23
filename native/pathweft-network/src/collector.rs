//! Attribution and per-second aggregation (NET-03, NET-04, NET-05). Fed by the
//! ETW consumer; drained by the writer. No Windows calls here: process paths,
//! svchost services and device-path conversion come through [`Env`].

use crate::net::{self, Direction, NetEvent};
use std::collections::HashMap;
use std::net::IpAddr;
use std::sync::Arc;

/// Interface class of the local end (stored as its number).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum IfClass {
    Physical = 0,
    Tailscale = 1,
    VEthernet = 2,
    Loopback = 3,
    Other = 4,
}

impl IfClass {
    pub const ALL: [IfClass; 5] = [IfClass::Physical, IfClass::Tailscale, IfClass::VEthernet, IfClass::Loopback, IfClass::Other];
    pub fn name(self) -> &'static str {
        match self {
            IfClass::Physical => "physical",
            IfClass::Tailscale => "tailscale",
            IfClass::VEthernet => "vethernet",
            IfClass::Loopback => "loopback",
            IfClass::Other => "other",
        }
    }
    pub fn from_i64(v: i64) -> IfClass {
        match v {
            0 => IfClass::Physical,
            1 => IfClass::Tailscale,
            2 => IfClass::VEthernet,
            3 => IfClass::Loopback,
            _ => IfClass::Other,
        }
    }
    pub fn parse(s: &str) -> Option<IfClass> {
        IfClass::ALL.into_iter().find(|c| c.name() == s)
    }
}

impl serde::Serialize for IfClass {
    fn serialize<S: serde::Serializer>(&self, s: S) -> Result<S::Ok, S::Error> {
        s.serialize_str(self.name())
    }
}

/// Who the bytes belong to, before the app identity is resolved.
#[derive(Clone, Debug, PartialEq, Eq, Hash)]
pub enum Source {
    /// A process image (Win32 path) and, for svchost, its hosted services.
    Image { path: Arc<str>, service: Option<Arc<str>> },
    /// Only the kernel's process name is known (at most 15 characters): the
    /// image path was not seen and the process could not be opened.
    ImageName(Arc<str>),
    /// PID 4: SMB client, HTTP.sys and other kernel traffic.
    System,
    /// The process could not be identified.
    Unknown,
    /// tailscaled's own traffic to non-tailnet addresses (outer tunnel).
    TunnelOverhead,
    /// WSL and Hyper-V guests behind a vEthernet adapter (NAT): forwarded by
    /// Windows without a host socket, so measured from adapter counters.
    Guests,
    /// Not identified yet at event time; resolved when the second is drained.
    Pending(u32),
}

/// DNS match method recorded on a row (NET-05).
pub const MATCH_NONE: u8 = 0;
/// DNS-Client 3008 in the same process.
pub const MATCH_SAME_PID: u8 = 1;
/// DNS-Client 3018/3020 with ClientPID = the process (no 3008 seen).
pub const MATCH_CLIENT_PID: u8 = 2;

pub fn match_name(m: u8) -> Option<&'static str> {
    match m {
        MATCH_SAME_PID => Some("same-pid-answer"),
        MATCH_CLIENT_PID => Some("client-pid-answer"),
        _ => None,
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Hash)]
pub struct Key {
    pub t: i64,
    pub src: Source,
    pub remote: IpAddr,
    pub port: u16,
    pub proto: u8,
    pub iface: IfClass,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Val {
    pub rx: u64,
    pub tx: u64,
    pub dns: Option<Arc<str>>,
    pub dns_match: u8,
}

/// Outcome of a DNS-Client completion, not a determination that it was blocked.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
#[repr(i64)]
pub enum LookupOutcome {
    Answered = 0,
    Zero = 1,
    Empty = 2,
    NxDomain = 3,
    Refused = 4,
    Timeout = 5,
    Failed = 6,
}

impl LookupOutcome {
    fn classify(status: u32, ips: &[IpAddr]) -> Self {
        match status {
            0 if ips.is_empty() => Self::Empty,
            0 if ips.iter().all(|ip| net::canonical(*ip).is_unspecified()) => Self::Zero,
            0 => Self::Answered,
            9003 => Self::NxDomain,
            9005 => Self::Refused,
            1460 => Self::Timeout,
            _ => Self::Failed,
        }
    }

    pub fn label(value: i64) -> &'static str {
        match value {
            0 => "answered",
            1 => "zero",
            2 => "empty",
            3 => "nxdomain",
            4 => "refused",
            5 => "timeout",
            _ => "failed",
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Hash)]
pub struct LookupKey {
    pub t: i64,
    pub src: Source,
    pub name: Arc<str>,
    pub qtype: u32,
    pub outcome: LookupOutcome,
}

#[derive(Clone, Debug)]
pub struct LookupSpan {
    pub count: u64,
    pub first: i64,
    pub last: i64,
}

pub struct Batch {
    pub traffic: Vec<(Key, Val)>,
    pub lookups: Vec<(LookupKey, LookupSpan)>,
}

/// The Windows lookups the collector needs.
pub trait Env: Send {
    /// Win32 image path of a running process.
    fn image_path(&mut self, pid: u32) -> Option<String>;
    /// Names of the services hosted by a process, sorted and comma-joined.
    fn services(&mut self, pid: u32) -> Option<String>;
    /// `\Device\HarddiskVolumeN\...` to `C:\...`.
    fn dos_path(&mut self, nt_path: &str) -> String;
}

struct Proc {
    /// Kernel process key (EPROCESS address) from the process events; 0 when
    /// the process was found by the rundown or a lookup.
    seq: u64,
    source: Source,
    /// `source` carries the full image path.
    path_known: bool,
    tailscaled: bool,
    svchost: bool,
    services_known: bool,
    exited_at: Option<i64>,
    /// ETW FILETIME of the observed start (not rounded to seconds).
    started_at: Option<i64>,
}

struct Answer {
    name: Arc<str>,
    t: i64,
    method: u8,
}

#[derive(Default)]
struct PidDns {
    answers: HashMap<IpAddr, Answer>,
}

const DNS_PER_PID: usize = 4096;
const PENDING_LOOKUPS_MAX: usize = 32_768;
/// An exited process stays known this long for late network events.
const EXITED_KEEP_S: i64 = 120;
/// Event ordering slack between providers.
const ORDER_SLACK_S: i64 = 2;

#[derive(Clone, Debug, Default, serde::Serialize)]
pub struct Stats {
    pub events: u64,
    pub net_events: u64,
    pub parse_errors: u64,
    pub retransmit_events: u64,
    pub process_starts: u64,
    pub process_stops: u64,
    pub dns_answers: u64,
    pub lookups_dropped: u64,
    pub unresolved_ends: u64,
    pub unknown_process_events: u64,
    pub last_event: i64,
    /// Bytes counted since start per interface class: [rx, tx].
    pub bytes: [[u64; 2]; 5],
    /// NET-75: pending seconds stamped over a minute ahead of the clock, moved to the current second.
    pub restamped_ahead: u64,
}

pub struct Collector {
    procs: HashMap<u32, Proc>,
    dns: HashMap<u32, PidDns>,
    locals: HashMap<IpAddr, IfClass>,
    pending: HashMap<Key, Val>,
    pending_lookups: HashMap<LookupKey, LookupSpan>,
    pub stats: Stats,
    pub dns_max_age: i64,
    env: Box<dyn Env>,
}

fn file_name(path: &str) -> &str {
    path.rsplit(['\\', '/']).next().unwrap_or(path)
}

/// The kernel's process name (truncated to 15 characters) names this source.
fn name_matches(src: &Source, name: &str) -> bool {
    match src {
        Source::Image { path, .. } => {
            let file = file_name(path).to_ascii_lowercase();
            let name = name.to_ascii_lowercase();
            !name.is_empty() && (file == name || (name.len() >= 14 && file.starts_with(&name)))
        }
        _ => false,
    }
}

impl Proc {
    fn set_path(&mut self, path: String) {
        let name = file_name(&path).to_ascii_lowercase();
        self.tailscaled = name == "tailscaled.exe";
        self.svchost = name == "svchost.exe";
        self.services_known = false;
        self.path_known = true;
        self.source = Source::Image { path: path.into(), service: None };
    }
}

impl Collector {
    pub fn new(env: Box<dyn Env>) -> Collector {
        Collector {
            procs: HashMap::new(),
            dns: HashMap::new(),
            locals: HashMap::new(),
            pending: HashMap::new(),
            pending_lookups: HashMap::new(),
            stats: Stats::default(),
            dns_max_age: 6 * 3600,
            env,
        }
    }

    /// Replaces the host's own addresses (from the adapter table).
    pub fn set_locals(&mut self, locals: HashMap<IpAddr, IfClass>) {
        self.locals = locals;
    }

    fn proc_for(path: String, seq: u64) -> Proc {
        let mut p = Collector::proc_named("", seq);
        p.set_path(path);
        p
    }

    /// A process known by its kernel name only, until its image path arrives.
    fn proc_named(name: &str, seq: u64) -> Proc {
        let lower = name.to_ascii_lowercase();
        Proc {
            seq,
            tailscaled: lower == "tailscaled.exe",
            svchost: lower == "svchost.exe",
            services_known: true,
            path_known: false,
            source: if name.is_empty() { Source::Unknown } else { Source::ImageName(name.into()) },
            exited_at: None,
            started_at: None,
        }
    }

    /// Kernel process start (classic process event, opcode 1). `name` is the
    /// kernel's image name (at most 15 characters); the path follows with the
    /// image load of the executable.
    #[cfg(test)]
    fn process_start(&mut self, pid: u32, seq: u64, name: &str) {
        self.process_start_at(pid, seq, name, 0);
    }

    pub fn process_start_at(&mut self, pid: u32, seq: u64, name: &str, stamp: i64) {
        self.stats.process_starts += 1;
        // A new process with this PID: the old one's lookups are not its own.
        self.dns.remove(&pid);
        if let Some(p) = self.procs.get_mut(&pid) {
            // The executable's image load arrived first (no key yet): same process.
            if p.seq == 0 && p.path_known && p.exited_at.is_none() && name_matches(&p.source, name) {
                p.seq = seq;
                p.started_at = Some(stamp);
                return;
            }
        }
        let mut p = Collector::proc_named(name, seq);
        p.started_at = Some(stamp);
        self.procs.insert(pid, p);
    }

    /// A process already running when the session started (opcode 3); the
    /// rundown at start usually knew it with its path already.
    pub fn process_running(&mut self, pid: u32, seq: u64, name: &str) {
        self.procs.entry(pid).or_insert_with(|| Collector::proc_named(name, seq));
    }

    /// Image load of an executable in `pid`: the full path of a process seen
    /// by name only. False when nothing changed.
    pub fn image_exe(&mut self, pid: u32, nt_path: &str) -> bool {
        if self.procs.get(&pid).is_some_and(|p| p.path_known || p.exited_at.is_some()) {
            return false;
        }
        let path = self.env.dos_path(nt_path);
        match self.procs.get_mut(&pid) {
            Some(p) => p.set_path(path),
            None => {
                self.procs.insert(pid, Collector::proc_for(path, 0));
            }
        }
        true
    }

    /// True when `pid` is waiting for its executable's path.
    pub fn wants_image(&self, pid: u32) -> bool {
        self.procs.get(&pid).is_none_or(|p| !p.path_known && p.exited_at.is_none())
    }

    /// Kernel process end (opcode 2).
    pub fn process_stop(&mut self, pid: u32, seq: u64, name: &str, t: i64) {
        self.stats.process_stops += 1;
        match self.procs.get_mut(&pid) {
            Some(p) if p.seq == seq || p.seq == 0 => p.exited_at = Some(t),
            _ => {
                // The start was not seen: the name is all that is known.
                let mut p = Collector::proc_named(name, seq);
                p.exited_at = Some(t);
                self.procs.insert(pid, p);
            }
        }
    }

    /// Process known before the session started (rundown at start).
    pub fn process_existing(&mut self, pid: u32, path: String) {
        self.procs.entry(pid).or_insert_with(|| Collector::proc_for(path, 0));
    }

    /// DNS answer for a process: 3008 (`MATCH_SAME_PID`) or 3018/3020 ClientPID.
    pub fn dns_answer(&mut self, pid: u32, name: &str, ips: &[IpAddr], t: i64, method: u8) {
        if ips.is_empty() || name.is_empty() {
            return;
        }
        self.stats.dns_answers += 1;
        let name: Arc<str> = name.trim_end_matches('.').to_ascii_lowercase().into();
        let table = self.dns.entry(pid).or_default();
        if table.answers.len() >= DNS_PER_PID {
            let mut ts: Vec<i64> = table.answers.values().map(|a| a.t).collect();
            ts.sort_unstable();
            let cut = ts[ts.len() / 2];
            table.answers.retain(|_, a| a.t > cut);
        }
        for ip in ips {
            let ip = net::canonical(*ip);
            let replace = match table.answers.get(&ip) {
                None => true,
                Some(a) => t > a.t || (t == a.t && method < a.method) || (method == MATCH_SAME_PID && a.method != MATCH_SAME_PID && t + ORDER_SLACK_S >= a.t),
            };
            if replace {
                table.answers.insert(ip, Answer { name: name.clone(), t, method });
            }
        }
    }

    /// Save a completion under the observed process identity, never a PID to
    /// be resolved later. Out-of-order completions before a reused PID's
    /// start cannot be assigned to that new process.
    pub fn record_lookup(&mut self, pid: u32, name: &str, qtype: u32, status: u32, ips: &[IpAddr], t: i64, stamp: i64) {
        let name = name.trim_end_matches('.');
        if status == 87 || name.is_empty() {
            return;
        }
        let src = match pid {
            4 => Source::System,
            0 => Source::Unknown,
            _ => self.procs.get(&pid)
                .filter(|p| p.exited_at.is_none() && p.started_at.is_none_or(|start| stamp > start))
                .map_or(Source::Unknown, |p| p.source.clone()),
        };
        let key = LookupKey {
            t: t.div_euclid(60) * 60, src, name: name.to_ascii_lowercase().into(),
            qtype, outcome: LookupOutcome::classify(status, ips),
        };
        if let Some(span) = self.pending_lookups.get_mut(&key) {
            span.count += 1;
            span.first = span.first.min(t);
            span.last = span.last.max(t);
        } else if self.pending_lookups.len() < PENDING_LOOKUPS_MAX {
            self.pending_lookups.insert(key, LookupSpan { count: 1, first: t, last: t });
        } else {
            self.stats.lookups_dropped += 1;
        }
    }

    /// Drained under the same lock as traffic. Keep ahead-of-clock stamps for
    /// correlation, but flush them rather than waiting for the clock to catch up.
    fn take_lookups(&mut self, before: i64) -> Vec<(LookupKey, LookupSpan)> {
        let keys: Vec<_> = self.pending_lookups.iter()
            .filter(|(_, v)| v.last < before || v.last > before.saturating_add(AHEAD_S))
            .map(|(k, _)| k.clone()).collect();
        let rows = keys.into_iter().map(|k| {
            let v = self.pending_lookups.remove(&k).expect("listed");
            (k, v)
        }).collect();
        trim(&mut self.pending_lookups);
        rows
    }

    fn dns_lookup(&self, pid: u32, ip: &IpAddr, t: i64) -> Option<(Arc<str>, u8)> {
        let a = self.dns.get(&pid)?.answers.get(ip)?;
        (a.t <= t + ORDER_SLACK_S && t - a.t <= self.dns_max_age).then(|| (a.name.clone(), a.method))
    }

    /// Counts one Kernel-Network event. Returns true when neither address was
    /// one of the host's own (the caller refreshes the adapter table).
    pub fn network(&mut self, t: i64, ev: &NetEvent) -> bool {
        self.stats.net_events += 1;
        self.stats.last_event = self.stats.last_event.max(t);
        let ends = net::orient(ev, |ip| self.locals.contains_key(ip));
        let iface = if ends.loopback { IfClass::Loopback } else { self.locals.get(&ends.local).copied().unwrap_or(IfClass::Other) };
        if ends.unresolved {
            self.stats.unresolved_ends += 1;
        }
        let src = self.source(ev.pid, &ends.remote, iface);
        let dns = if iface == IfClass::Loopback { None } else { self.dns_lookup(ev.pid, &ends.remote, t) };
        let key = Key { t, src, remote: ends.remote, port: ends.remote_port, proto: ev.proto, iface };
        let v = self.pending.entry(key).or_default();
        let size = ev.size as u64;
        let slot = &mut self.stats.bytes[iface as usize];
        match ev.dir {
            Direction::Receive => {
                v.rx += size;
                slot[0] += size;
            }
            Direction::Send => {
                v.tx += size;
                slot[1] += size;
            }
        }
        if v.dns.is_none() {
            if let Some((name, method)) = dns {
                v.dns = Some(name);
                v.dns_match = method;
            }
        }
        ends.unresolved
    }

    fn source(&mut self, pid: u32, remote: &IpAddr, iface: IfClass) -> Source {
        match pid {
            4 => return Source::System,
            0 => return Source::Unknown,
            _ => {}
        }
        // Known by name only and still running: its path can be read now.
        if self.procs.get(&pid).is_some_and(|p| !p.path_known && p.exited_at.is_none()) {
            if let Some(path) = self.env.image_path(pid) {
                self.procs.get_mut(&pid).expect("checked above").set_path(path);
            }
        }
        if !self.procs.contains_key(&pid) {
            match self.env.image_path(pid) {
                Some(path) => {
                    self.procs.insert(pid, Collector::proc_for(path, 0));
                }
                None => {
                    self.stats.unknown_process_events += 1;
                    return Source::Pending(pid);
                }
            }
        }
        let p = self.procs.get_mut(&pid).expect("inserted above");
        if p.svchost && !p.services_known {
            p.services_known = true;
            if let (Some(svc), Source::Image { path, .. }) = (self.env.services(pid), &p.source) {
                p.source = Source::Image { path: path.clone(), service: Some(svc.into()) };
            }
        }
        if p.tailscaled && iface != IfClass::Loopback && !net::is_tailnet(remote) {
            return Source::TunnelOverhead;
        }
        p.source.clone()
    }

    pub fn take(&mut self, before: i64) -> Batch {
        Batch { traffic: self.take_traffic(before), lookups: self.take_lookups(before) }
    }

    /// Removes and returns the seconds before `before`; unidentified sources
    /// are resolved from what is known now (a late stop event names them).
    fn take_traffic(&mut self, before: i64) -> Vec<(Key, Val)> {
        // NET-75: a second stamped far ahead (the clock moved back) would wait unwritten until the clock
        // caught up; it is written now, at the last second before `before`, keeping its bytes.
        let ahead: Vec<Key> = self.pending.keys().filter(|k| k.t > before.saturating_add(AHEAD_S)).cloned().collect();
        for k in ahead {
            let v = self.pending.remove(&k).expect("listed");
            self.stats.restamped_ahead += 1;
            let e = self.pending.entry(Key { t: before - 1, ..k }).or_default();
            e.rx += v.rx;
            e.tx += v.tx;
            if e.dns.is_none() && v.dns.is_some() {
                e.dns = v.dns;
                e.dns_match = v.dns_match;
            }
        }
        let keys: Vec<Key> = self.pending.keys().filter(|k| k.t < before).cloned().collect();
        let mut out: HashMap<Key, Val> = HashMap::with_capacity(keys.len());
        for k in keys {
            let v = self.pending.remove(&k).expect("listed");
            let mut k = k;
            if let Source::Pending(pid) = k.src {
                k.src = match self.procs.get(&pid) {
                    Some(p) => p.source.clone(),
                    None => Source::Unknown,
                };
            }
            let e = out.entry(k).or_default();
            e.rx += v.rx;
            e.tx += v.tx;
            if e.dns.is_none() && v.dns.is_some() {
                e.dns = v.dns;
                e.dns_match = v.dns_match;
            }
        }
        let horizon = before - EXITED_KEEP_S;
        self.procs.retain(|_, p| p.exited_at.is_none_or(|x| x > horizon));
        let dns_horizon = before - self.dns_max_age;
        for d in self.dns.values_mut() {
            d.answers.retain(|_, a| a.t > dns_horizon);
        }
        self.dns.retain(|_, d| !d.answers.is_empty());
        // NET-75: maps that grew in a burst give their memory back once they are mostly empty.
        trim(&mut self.procs);
        trim(&mut self.dns);
        trim(&mut self.pending);
        for d in self.dns.values_mut() {
            trim(&mut d.answers);
        }
        let mut v: Vec<(Key, Val)> = out.into_iter().collect();
        v.sort_by_key(|(k, _)| k.t);
        v
    }

    /// Number of (second, connection) entries not drained yet.
    pub fn pending_len(&self) -> usize {
        self.pending.len()
    }

    /// NET-75: entries per map, for the health report.
    pub fn map_sizes(&self) -> serde_json::Value {
        serde_json::json!({"procs": self.procs.len(), "dns_pids": self.dns.len(), "dns_answers": self.dns.values().map(|d| d.answers.len()).sum::<usize>(), "locals": self.locals.len(), "pending": self.pending.len(), "pending_lookups": self.pending_lookups.len()})
    }
}

/// A pending second more than this far past the drain point is stamped ahead of the clock.
const AHEAD_S: i64 = 60;

/// Shrinks a map whose capacity is over four times what it holds (and over 1,024 entries).
fn trim<K: std::hash::Hash + Eq, V>(map: &mut HashMap<K, V>) {
    if map.capacity() > 1024 && map.capacity() > map.len() * 4 {
        map.shrink_to(map.len() * 2);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::net::{PROTO_TCP, PROTO_UDP};

    struct FakeEnv {
        paths: HashMap<u32, String>,
    }

    impl Env for FakeEnv {
        fn image_path(&mut self, pid: u32) -> Option<String> {
            self.paths.get(&pid).cloned()
        }
        fn services(&mut self, pid: u32) -> Option<String> {
            (pid == 7102).then(|| "Dnscache".to_string())
        }
        fn dos_path(&mut self, nt: &str) -> String {
            nt.replace(r"\Device\HarddiskVolume3", "C:")
        }
    }

    fn ip(s: &str) -> IpAddr {
        s.parse().unwrap()
    }

    fn collector() -> Collector {
        let mut paths = HashMap::new();
        paths.insert(7101, r"C:\Program Files\Tailscale\tailscaled.exe".to_string());
        paths.insert(7102, r"C:\Windows\System32\svchost.exe".to_string());
        let mut c = Collector::new(Box::new(FakeEnv { paths }));
        let mut locals = HashMap::new();
        locals.insert(ip("192.168.1.10"), IfClass::Physical);
        locals.insert(ip("100.64.0.2"), IfClass::Tailscale);
        locals.insert(ip("172.20.0.1"), IfClass::VEthernet);
        c.set_locals(locals);
        c
    }

    fn ev(pid: u32, size: u32, proto: u8, dir: Direction, d: &str, s: &str, dport: u16, sport: u16) -> NetEvent {
        NetEvent { pid, size, proto, dir, daddr: ip(d), saddr: ip(s), dport, sport }
    }

    #[test]
    fn attributes_by_process_start_with_dns_from_same_process() {
        let mut c = collector();
        c.process_start(7201, 101, "curl.exe");
        assert!(c.wants_image(7201));
        assert!(c.image_exe(7201, r"\Device\HarddiskVolume3\Windows\System32\curl.exe"));
        // Later image loads (other executables mapped) do not replace it.
        assert!(!c.image_exe(7201, r"\Device\HarddiskVolume3\Windows\System32\other.exe"));
        c.dns_answer(7201, "Speed.Cloudflare.com.", &[ip("198.51.100.20")], 100, MATCH_SAME_PID);
        // Another process's lookup of the same IP must not name this row.
        c.dns_answer(999, "other.example", &[ip("198.51.100.20")], 100, MATCH_SAME_PID);
        c.network(101, &ev(7201, 5000, PROTO_TCP, Direction::Send, "198.51.100.20", "192.168.1.10", 443, 50000));
        c.network(101, &ev(7201, 2000, PROTO_TCP, Direction::Receive, "198.51.100.20", "192.168.1.10", 443, 50000));
        let rows = c.take_traffic(102);
        assert_eq!(rows.len(), 1);
        let (k, v) = &rows[0];
        assert_eq!(k.src, Source::Image { path: r"C:\Windows\System32\curl.exe".into(), service: None });
        assert_eq!((k.port, k.iface, v.tx, v.rx), (443, IfClass::Physical, 5000, 2000));
        assert_eq!(v.dns.as_deref(), Some("speed.cloudflare.com"));
        assert_eq!(v.dns_match, MATCH_SAME_PID);
        assert!(c.take_traffic(200).is_empty());
    }

    #[test]
    fn seconds_stamped_ahead_of_the_clock_are_written_now_with_their_bytes() {
        let mut c = collector();
        c.process_start(7201, 101, "curl.exe");
        assert!(c.image_exe(7201, r"\Device\HarddiskVolume3\Windows\System32\curl.exe"));
        // The clock moved back an hour: an event stamped 3,700 s past the drain point.
        c.network(3800, &ev(7201, 900, PROTO_TCP, Direction::Send, "198.51.100.20", "192.168.1.10", 443, 50000));
        c.network(101, &ev(7201, 100, PROTO_TCP, Direction::Send, "198.51.100.20", "192.168.1.10", 443, 50000));
        let rows = c.take_traffic(102);
        assert_eq!(rows.len(), 1);
        assert_eq!((rows[0].0.t, rows[0].1.tx), (101, 1000));
        assert_eq!(c.stats.restamped_ahead, 1);
        assert_eq!(c.pending_len(), 0);
        // Within a minute ahead stays where it is.
        c.network(150, &ev(7201, 10, PROTO_TCP, Direction::Send, "198.51.100.20", "192.168.1.10", 443, 50000));
        assert!(c.take_traffic(102).is_empty());
        assert_eq!(c.pending_len(), 1);
    }

    #[test]
    fn dns_older_than_the_bound_or_from_before_a_pid_reuse_is_not_used() {
        let mut c = collector();
        c.process_start(50, 1, r"\Device\HarddiskVolume3\a.exe");
        c.dns_answer(50, "old.example", &[ip("1.1.1.1")], 0, MATCH_SAME_PID);
        c.network(7 * 3600, &ev(50, 1, PROTO_TCP, Direction::Send, "1.1.1.1", "192.168.1.10", 443, 1));
        c.process_start(50, 2, r"\Device\HarddiskVolume3\b.exe");
        c.dns_answer(51, "x.example", &[ip("1.1.1.1")], 7 * 3600, MATCH_SAME_PID);
        c.network(7 * 3600, &ev(50, 1, PROTO_TCP, Direction::Send, "1.1.1.1", "192.168.1.10", 443, 1));
        let rows = c.take_traffic(i64::MAX);
        assert_eq!(rows.len(), 2);
        assert!(rows.iter().all(|(k, _)| k.t == 7 * 3600), "the final flush keeps the times (NET-78)");
        assert!(rows.iter().all(|(_, v)| v.dns.is_none() && v.dns_match == MATCH_NONE));
    }

    #[test]
    fn buckets_system_tunnel_overhead_svchost_and_loopback() {
        let mut c = collector();
        // PID 4 SMB over Tailscale.
        c.network(10, &ev(4, 4096, PROTO_TCP, Direction::Receive, "100.64.0.10", "100.64.0.2", 445, 50001));
        // tailscaled outer UDP to the internet, and to a tailnet peer.
        c.network(10, &ev(7101, 1200, PROTO_UDP, Direction::Receive, "192.168.1.10", "203.0.113.7", 41641, 3478));
        c.network(10, &ev(7101, 100, PROTO_UDP, Direction::Send, "100.64.0.10", "100.64.0.2", 53, 5353));
        // svchost (Dnscache) split by service.
        c.network(10, &ev(7102, 60, PROTO_UDP, Direction::Send, "100.100.100.100", "100.64.0.2", 53, 60000));
        // Loopback.
        c.network(10, &ev(7101, 70, PROTO_TCP, Direction::Send, "127.0.0.1", "127.0.0.1", 41112, 5000));
        let rows = c.take_traffic(11);
        let find = |src: &Source, iface: IfClass| rows.iter().find(|(k, _)| &k.src == src && k.iface == iface).map(|(_, v)| v.clone());
        assert_eq!(find(&Source::System, IfClass::Tailscale).unwrap().rx, 4096);
        assert_eq!(find(&Source::TunnelOverhead, IfClass::Physical).unwrap().rx, 1200);
        let ts = Source::Image { path: r"C:\Program Files\Tailscale\tailscaled.exe".into(), service: None };
        assert_eq!(find(&ts, IfClass::Tailscale).unwrap().tx, 100);
        assert_eq!(find(&ts, IfClass::Loopback).unwrap().tx, 70);
        let dns = Source::Image { path: r"C:\Windows\System32\svchost.exe".into(), service: Some("Dnscache".into()) };
        assert_eq!(find(&dns, IfClass::Tailscale).unwrap().tx, 60);
        assert_eq!(c.stats.bytes[IfClass::Loopback as usize][1], 70);
    }

    #[test]
    fn unknown_pid_is_named_by_a_late_stop_event() {
        let mut c = collector();
        c.network(20, &ev(7202, 20_000, PROTO_TCP, Direction::Receive, "2001:db8::20", "192.168.1.10", 443, 50000));
        c.network(20, &ev(777, 10, PROTO_TCP, Direction::Receive, "1.2.3.4", "192.168.1.10", 443, 50000));
        c.process_stop(7202, 55, "curl.exe", 21);
        let rows = c.take_traffic(22);
        assert!(rows.iter().any(|(k, v)| k.src == Source::ImageName("curl.exe".into()) && v.rx == 20_000));
        assert!(rows.iter().any(|(k, _)| k.src == Source::Unknown));
        assert_eq!(c.stats.unknown_process_events, 2);
    }

    #[test]
    fn image_load_before_start_and_lookup_fallback_and_truncated_names() {
        let mut c = collector();
        // Image load first, then the start with the 15-character kernel name.
        c.image_exe(800, r"\Device\HarddiskVolume3\Tools\long-name-client.exe");
        c.process_start(800, 9, "long-name-clie");
        // Name only, still running: the lookup supplies the path (tailscaled -> overhead).
        c.process_start(7101, 10, "tailscaled.exe");
        // Name only, exited before any lookup: stays a name.
        c.process_start(900, 11, "short.exe");
        c.process_stop(900, 11, "short.exe", 30);
        for pid in [800, 7101, 900] {
            c.network(30, &ev(pid, 10, PROTO_TCP, Direction::Send, "1.2.3.4", "192.168.1.10", 443, 1));
        }
        let rows = c.take_traffic(31);
        let has = |src: &Source| rows.iter().any(|(k, _)| &k.src == src);
        assert!(has(&Source::Image { path: r"C:\Tools\long-name-client.exe".into(), service: None }));
        assert!(has(&Source::TunnelOverhead));
        assert!(has(&Source::ImageName("short.exe".into())));
        assert_eq!(c.stats.unknown_process_events, 0);
    }

    #[test]
    fn lookups_aggregate_by_type_and_skip_invalid_parameters() {
        let mut c = collector();
        c.process_start_at(60, 1, "example.exe", 10);
        c.record_lookup(60, "Example.COM.", 1, 0, &[ip("192.0.2.1")], 63, 63);
        c.record_lookup(60, "example.com", 1, 0, &[ip("192.0.2.1")], 61, 61);
        c.record_lookup(60, "example.com", 28, 0, &[ip("2001:db8::1")], 62, 62);
        c.record_lookup(60, "example.com", 1, 87, &[], 62, 62);
        c.record_lookup(60, ".", 1, 9003, &[], 62, 62);
        let rows = c.take(65).lookups;
        assert_eq!(rows.len(), 2);
        assert!(rows.iter().all(|(k, _)| k.t == 60 && k.name.as_ref() == "example.com"));
        let (_, a) = rows.iter().find(|(k, _)| k.qtype == 1).unwrap();
        assert_eq!((a.count, a.first, a.last), (2, 61, 63));
        let (_, aaaa) = rows.iter().find(|(k, _)| k.qtype == 28).unwrap();
        assert_eq!(aaaa.count, 1);
    }

    #[test]
    fn lookup_outcome_distinguishes_empty_zero_and_failures() {
        use LookupOutcome::*;
        for (status, results, expected) in [
            (0, "192.0.2.1;::;", Answered), (0, "0.0.0.0;::;", Zero),
            (0, "type: 5 example.com;", Empty), (9003, "", NxDomain),
            (9005, "", Refused), (1460, "", Timeout), (1, "", Failed),
        ] {
            assert_eq!(LookupOutcome::classify(status, &net::parse_query_results(results)), expected);
        }
    }

    #[test]
    fn late_lookups_are_not_attributed_to_a_reused_pid() {
        let mut c = collector();
        c.record_lookup(60, "unknown.example.com", 1, 9003, &[], 40, 100);
        c.process_start_at(60, 1, "first.exe", 101);
        c.record_lookup(60, "first.example.com", 1, 9003, &[], 40, 102);
        c.process_stop(60, 1, "first.exe", 40);
        c.record_lookup(60, "exited.example.com", 1, 9003, &[], 40, 104);
        c.process_start_at(60, 2, "second.exe", 105);
        c.record_lookup(60, "late.example.com", 1, 9003, &[], 40, 103);
        c.record_lookup(60, "second.example.com", 1, 9003, &[], 40, 106);
        let rows = c.take(41).lookups;
        let source = |name| rows.iter().find(|(k, _)| k.name.as_ref() == name).unwrap().0.src.clone();
        assert_eq!(source("unknown.example.com"), Source::Unknown);
        assert_eq!(source("exited.example.com"), Source::Unknown);
        assert_eq!(source("late.example.com"), Source::Unknown);
        assert_eq!(source("first.example.com"), Source::ImageName("first.exe".into()));
        assert_eq!(source("second.example.com"), Source::ImageName("second.exe".into()));
    }

    #[test]
    fn exited_processes_are_forgotten_after_the_keep_window() {
        let mut c = collector();
        c.process_start(60, 1, r"\Device\HarddiskVolume3\x.exe");
        c.process_stop(60, 1, "x.exe", 100);
        c.take_traffic(150);
        assert!(c.procs.contains_key(&60));
        c.take_traffic(100 + EXITED_KEEP_S + 1);
        assert!(!c.procs.contains_key(&60));
    }
}
