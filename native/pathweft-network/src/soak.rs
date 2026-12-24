//! NET-75 soak measurement: drives the collector and the store through
//! simulated hours of process, connection and DNS churn, with events on one
//! thread and the writer's drain on another (as in the service), and prints
//! the Rust heap, SQLite's heap and the process's private bytes every
//! simulated hour. Growth in private bytes that neither heap shows is heap
//! fragmentation or memory outside both.
//!
//! Run alone: cargo test --release -- --ignored soak --test-threads=1 --nocapture
//! SOAK_HOURS (default 12) and SOAK_EVENTS (events per second, default 1500).

use crate::collector::{Collector, Env, IfClass, Source, MATCH_SAME_PID};
use crate::ffi::*;
use crate::heap_count;
use crate::identity;
use crate::lru::Lru;
use crate::net::{Direction, NetEvent, PROTO_TCP, PROTO_UDP};
use crate::store::{self, LookupIn, Retention, RowIn, Store};
use crate::timeutil::LocalDays;
use std::collections::HashMap;
use std::net::IpAddr;
use std::sync::mpsc::sync_channel;
use std::sync::{Arc, Mutex};
use std::time::Instant;

struct FakeEnv;

impl Env for FakeEnv {
    fn image_path(&mut self, _pid: u32) -> Option<String> {
        None
    }
    fn services(&mut self, _pid: u32) -> Option<String> {
        None
    }
    fn dos_path(&mut self, nt: &str) -> String {
        nt.replace(r"\Device\HarddiskVolume3", "C:")
    }
}

/// xorshift64*: deterministic, no dependency.
struct Rng(u64);

impl Rng {
    fn next(&mut self) -> u64 {
        self.0 ^= self.0 >> 12;
        self.0 ^= self.0 << 25;
        self.0 ^= self.0 >> 27;
        self.0.wrapping_mul(0x2545_F491_4F6C_DD1D)
    }
    fn below(&mut self, n: u64) -> u64 {
        self.next() % n.max(1)
    }
    fn chance(&mut self, percent: u64) -> bool {
        self.below(100) < percent
    }
}

struct Proc {
    pid: u32,
    seq: u64,
    ends: i64,
}

struct Conn {
    pid: u32,
    remote: IpAddr,
    rport: u16,
    lport: u16,
    proto: u8,
}

fn private_bytes() -> i64 {
    let mut mem = PROCESS_MEMORY_COUNTERS_EX { cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS_EX>() as u32, ..Default::default() };
    let cb = mem.cb;
    unsafe {
        K32GetProcessMemoryInfo(GetCurrentProcess(), &mut mem, cb);
    }
    mem.PrivateUsage as i64
}

fn mib(b: i64) -> f64 {
    b as f64 / 1_048_576.0
}

fn env_num(name: &str, default: i64) -> i64 {
    std::env::var(name).ok().and_then(|v| v.parse().ok()).unwrap_or(default)
}

/// The event source: one simulated second of process, DNS and network events.
struct Load {
    rng: Rng,
    procs: Vec<Proc>,
    conns: Vec<Conn>,
    next_pid: u32,
    next_seq: u64,
    fresh_host: u32,
    fresh_name: u64,
    events: u64,
}

impl Load {
    fn ip(n: u32) -> IpAddr {
        IpAddr::from([20 + (n >> 24) as u8 % 200, (n >> 16) as u8, (n >> 8) as u8, n as u8])
    }

    fn start_process(&mut self, c: &mut Collector, t: i64) {
        self.next_pid = if self.next_pid >= 60_000 { 1_000 } else { self.next_pid + 4 };
        self.next_seq += 1;
        let pid = self.next_pid;
        let unique = self.rng.chance(15);
        let path = if unique {
            self.fresh_name += 1;
            format!(r"\Device\HarddiskVolume3\Users\u\AppData\Local\Temp\{}\setup.exe", self.fresh_name)
        } else {
            let k = self.rng.below(400);
            format!(r"\Device\HarddiskVolume3\Program Files\Vendor{k}\App{k}\app{k}.exe")
        };
        let name: String = path.rsplit('\\').next().unwrap_or("x.exe").chars().take(15).collect();
        c.process_start_at(pid, self.next_seq, &name, t * 10_000_000);
        c.image_exe(pid, &path);
        // Most processes are short; one in twenty runs for hours.
        let life = if self.rng.chance(5) { 3_600 + self.rng.below(6 * 3_600) as i64 } else { 1 + self.rng.below(60) as i64 };
        self.procs.push(Proc { pid, seq: self.next_seq, ends: t + life });
    }

    fn open_connection(&mut self, c: &mut Collector, t: i64) {
        if self.procs.is_empty() {
            return;
        }
        let pid = self.procs[self.rng.below(self.procs.len() as u64) as usize].pid;
        let host = if self.rng.chance(10) {
            self.fresh_host += 1;
            100_000 + self.fresh_host
        } else {
            self.rng.below(2_000) as u32
        };
        let remote = Load::ip(host);
        if self.rng.chance(60) {
            let name = if self.rng.chance(20) {
                self.fresh_name += 1;
                format!("n{}.edge.cdn.example.net.", self.fresh_name)
            } else {
                format!("host{}.example.com.", self.rng.below(1_500))
            };
            c.dns_answer(pid, &name, &[remote], t, MATCH_SAME_PID);
            c.record_lookup(pid, &name, 1, 0, &[remote], t, t * 10_000_000 + 1);
        }
        let proto = if self.rng.chance(80) { PROTO_TCP } else { PROTO_UDP };
        let conn = Conn { pid, remote, rport: if proto == PROTO_TCP { 443 } else { 53 }, lport: 49_152 + self.rng.below(16_000) as u16, proto };
        if self.conns.len() < 200 {
            self.conns.push(conn);
        } else {
            let i = self.rng.below(self.conns.len() as u64) as usize;
            self.conns[i] = conn;
        }
    }

    fn second(&mut self, c: &mut Collector, t: i64, per_second: u64) {
        for _ in 0..3 {
            self.start_process(c, t);
        }
        let mut i = 0;
        while i < self.procs.len() {
            if self.procs[i].ends <= t {
                let p = self.procs.swap_remove(i);
                c.process_stop(p.pid, p.seq, "", t);
            } else {
                i += 1;
            }
        }
        self.conns.retain(|k| self.procs.iter().any(|p| p.pid == k.pid));
        for _ in 0..3 {
            self.open_connection(c, t);
        }
        if self.conns.is_empty() {
            return;
        }
        let local: IpAddr = [192, 168, 1, 10].into();
        let busy: Vec<usize> = (0..20).map(|_| self.rng.below(self.conns.len() as u64) as usize).collect();
        for _ in 0..per_second {
            let k = &self.conns[busy[self.rng.below(busy.len() as u64) as usize]];
            let send = self.rng.chance(40);
            let ev = NetEvent {
                pid: k.pid,
                size: 200 + self.rng.below(1_300) as u32,
                proto: k.proto,
                dir: if send { Direction::Send } else { Direction::Receive },
                daddr: if send { k.remote } else { local },
                saddr: if send { local } else { k.remote },
                dport: if send { k.rport } else { k.lport },
                sport: if send { k.lport } else { k.rport },
            };
            c.network(t, &ev);
            self.events += 1;
        }
    }
}

/// The writer's part: drain, resolve sources to app ids, write.
struct Drain {
    store: Store,
    days: LocalDays,
    sources: Lru<Source, i64>,
    rows: u64,
}

impl Drain {
    fn app(&mut self, src: &Source, t: i64) -> i64 {
        if let Some(&id) = self.sources.get(src) {
            return id;
        }
        let (id, _) = self.store.app(&identity::record(src, None), t).unwrap();
        self.sources.insert(src.clone(), id);
        id
    }

    fn flush(&mut self, c: &Mutex<Collector>, before: i64) {
        let batch = c.lock().unwrap().take(before);
        let mut rows = Vec::with_capacity(batch.traffic.len());
        for (k, v) in batch.traffic {
            let app = self.app(&k.src, k.t);
            rows.push(RowIn { t: k.t, app, remote: k.remote, port: k.port, proto: k.proto, iface: k.iface, rx: v.rx, tx: v.tx, dns: v.dns, dns_match: v.dns_match });
        }
        let mut lookups = Vec::with_capacity(batch.lookups.len());
        for (k, v) in batch.lookups {
            let app = self.app(&k.src, v.first);
            lookups.push(LookupIn { t: k.t, app, name: k.name, qtype: k.qtype, outcome: k.outcome, count: v.count, first: v.first, last: v.last });
        }
        self.rows += rows.len() as u64;
        self.store.write_batch(&rows, &lookups, &mut self.days).unwrap();
    }
}

#[test]
#[ignore]
fn soak() {
    let hours = env_num("SOAK_HOURS", 12);
    let per_second = env_num("SOAK_EVENTS", 1_500) as u64;
    let dir = std::env::temp_dir().join(format!("pathweft-network-soak-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).unwrap();
    let db = dir.join("network.db");

    let collector = Arc::new(Mutex::new(Collector::new(Box::new(FakeEnv))));
    let mut locals = HashMap::new();
    locals.insert(IpAddr::from([192, 168, 1, 10]), IfClass::Physical);
    collector.lock().unwrap().set_locals(locals);
    let mut drain = Drain { store: Store::open(&db).unwrap(), days: LocalDays::default(), sources: Lru::new(1_000), rows: 0 };

    let t0: i64 = 1_797_000_000;
    let end = t0 + hours * 3_600;
    let (tx, rx) = sync_channel::<i64>(4);
    let producer = {
        let c = collector.clone();
        std::thread::Builder::new()
            .name("events".into())
            .spawn(move || {
                let mut load = Load { rng: Rng(0x9E37_79B9_7F4A_7C15), procs: Vec::new(), conns: Vec::new(), next_pid: 1_000, next_seq: 0, fresh_host: 0, fresh_name: 0, events: 0 };
                for t in t0..end {
                    load.second(&mut c.lock().unwrap(), t, per_second);
                    if tx.send(t).is_err() {
                        break;
                    }
                }
                load.events
            })
            .unwrap()
    };

    let started = Instant::now();
    let base = (heap_count::total(), store::sqlite_memory().0, private_bytes());
    println!("soak: {hours} h at {per_second} events/s; start: rust heap {:.1} MiB, sqlite {:.1} MiB, private {:.1} MiB", mib(base.0 as i64), mib(base.1), mib(base.2));
    println!("hour  rust_heap  sqlite  private  other(private-rust-sqlite)  rows  maps");
    for t in rx {
        if (t - t0) % 2 == 1 {
            drain.flush(&collector, t - 3);
        }
        let elapsed = (t - t0 + 1) as u64;
        drain.sources.set_now(elapsed);
        drain.store.set_now(elapsed);
        if elapsed % 600 == 0 {
            drain.sources.evict_idle(24 * 3_600);
            drain.store.evict_idle(24 * 3_600);
        }
        if elapsed % 3_600 == 0 {
            drain.store.retain(&Retention::default(), t, &mut drain.days).unwrap();
            let (heap, sqlite, private) = (heap_count::total() as i64, store::sqlite_memory().0, private_bytes());
            let maps = collector.lock().unwrap().map_sizes();
            let (h, n, a) = drain.store.cache_sizes();
            println!(
                "{:>4}  {:>8.1}  {:>6.1}  {:>7.1}  {:>8.1}  {:>8}  collector {} store {h}/{n}/{a} sources {}",
                elapsed / 3_600, mib(heap), mib(sqlite), mib(private), mib(private - heap - sqlite), drain.rows, maps, drain.sources.len()
            );
        }
    }
    let events = producer.join().unwrap();
    drain.flush(&collector, i64::MAX);
    println!("done: {events} events, {} rows, {:.0} s", drain.rows, started.elapsed().as_secs_f64());
    drop(drain);
    let _ = std::fs::remove_dir_all(&dir);
}

/// NET-75: private bytes of the Windows calls the soak does not drive: image identity
/// (version info, WinVerifyTrust and catalogs), adapter snapshots and process lookups.
/// Reads files and system state only.
/// Run alone: cargo test --release -- --ignored windows_calls --test-threads=1 --nocapture
#[test]
#[ignore]
fn windows_calls() {
    let step = |label: &str, f: &mut dyn FnMut() -> usize| {
        let (h0, p0) = (heap_count::total() as i64, private_bytes());
        let n = f();
        let (h1, p1) = (heap_count::total() as i64, private_bytes());
        println!(
            "{label}: {n} calls, private {:+.2} MiB ({:.1} KiB per call), rust heap {:+.2} MiB",
            mib(p1 - p0), (p1 - p0) as f64 / 1024.0 / n.max(1) as f64, mib(h1 - h0)
        );
    };
    let windir = std::env::var("WINDIR").unwrap_or_else(|_| r"C:\Windows".into());
    let mut files: Vec<String> = std::fs::read_dir(format!(r"{windir}\System32"))
        .unwrap()
        .filter_map(|e| e.ok())
        .map(|e| e.path().to_string_lossy().into_owned())
        .filter(|p| { let l = p.to_ascii_lowercase(); l.ends_with(".exe") || l.ends_with(".dll") })
        .collect();
    files.sort();
    files.truncate(2_000);
    println!("start: private {:.1} MiB; {} distinct system files", mib(private_bytes()), files.len());
    for (i, chunk) in files.chunks(500).enumerate() {
        step(&format!("inspect, new files {}..{}", i * 500, i * 500 + chunk.len()), &mut || {
            for f in chunk {
                std::hint::black_box(identity::inspect(f));
            }
            chunk.len()
        });
    }
    step("inspect, the same 500 files again", &mut || {
        for f in &files[..500.min(files.len())] {
            std::hint::black_box(identity::inspect(f));
        }
        500.min(files.len())
    });
    step("publisher only (WinVerifyTrust + catalog), 500 seen files", &mut || {
        for f in &files[..500.min(files.len())] {
            std::hint::black_box(identity::publisher(f));
        }
        500.min(files.len())
    });
    step("version_info only, 500 seen files", &mut || {
        for f in &files[..500.min(files.len())] {
            std::hint::black_box(identity::version_info(f));
        }
        500.min(files.len())
    });
    step("adapter snapshot + counters (30 s each = 25 h)", &mut || {
        for _ in 0..3_000 {
            if let Ok(list) = crate::ifaces::snapshot() {
                for a in &list {
                    std::hint::black_box(crate::ifaces::counters(a.luid));
                }
            }
        }
        3_000
    });
    let pids: Vec<u32> = (1..40_000u32).step_by(4).collect();
    step("process image lookups over the pid range", &mut || {
        for &pid in &pids {
            std::hint::black_box(crate::procs::query_image(pid));
        }
        pids.len()
    });
    let mut env = crate::procs::WinEnv::new();
    step("service lookups (svchost pids), 10 s cache", &mut || {
        let mut n = 0;
        for &pid in pids.iter().take(2_000) {
            std::hint::black_box(env.services(pid));
            n += 1;
        }
        n
    });
    println!("end: private {:.1} MiB", mib(private_bytes()));
}

/// Fills a store with `hours` of simulated load on one thread; returns the end time.
fn fill(db: &std::path::Path, hours: i64, per_second: u64) -> i64 {
    let collector = Mutex::new(Collector::new(Box::new(FakeEnv)));
    let mut locals = HashMap::new();
    locals.insert(IpAddr::from([192, 168, 1, 10]), IfClass::Physical);
    collector.lock().unwrap().set_locals(locals);
    let mut drain = Drain { store: Store::open(db).unwrap(), days: LocalDays::default(), sources: Lru::new(1_000), rows: 0 };
    let mut load = Load { rng: Rng(0x5DEE_CE66_D1CE_4E5B), procs: Vec::new(), conns: Vec::new(), next_pid: 1_000, next_seq: 0, fresh_host: 0, fresh_name: 0, events: 0 };
    let t0: i64 = 1_797_000_000;
    let end = t0 + hours * 3_600;
    for t in t0..end {
        load.second(&mut collector.lock().unwrap(), t, per_second);
        if (t - t0) % 2 == 1 {
            drain.flush(&collector, t - 3);
        }
    }
    drain.flush(&collector, i64::MAX);
    end
}

/// NET-75: private bytes of the pipe API under Pathweft's request mix (series,
/// usage, hosts, ports, lookups, apps, health) on a filled store: one long-lived
/// connection (as Pathweft holds them) and short-lived ones on their own threads.
/// Run alone: cargo test --release -- --ignored api_requests --test-threads=1 --nocapture
#[test]
#[ignore]
fn api_requests() {
    let dir = std::env::temp_dir().join(format!("pathweft-network-api-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).unwrap();
    let db = dir.join("network.db");
    let hours = env_num("SOAK_HOURS", 6);
    let now = fill(&db, hours, env_num("SOAK_EVENTS", 1_500) as u64);
    let size = std::fs::metadata(&db).map(|m| m.len()).unwrap_or(0);
    let requests: Vec<Vec<u8>> = [
        format!(r#"{{"v":1,"op":"series","start":{},"end":{now}}}"#, now - 3 * 3_600),
        format!(r#"{{"v":1,"op":"series","start":{},"end":{now},"step":5}}"#, now - 300),
        format!(r#"{{"v":1,"op":"usage","start":{},"end":{now}}}"#, now - 3 * 3_600),
        format!(r#"{{"v":1,"op":"usage","start":{},"end":{now}}}"#, now - hours * 3_600),
        format!(r#"{{"v":1,"op":"hosts","start":{},"end":{now}}}"#, now - 120),
        format!(r#"{{"v":1,"op":"hosts","start":{},"end":{now},"app":3}}"#, now - hours * 3_600),
        format!(r#"{{"v":1,"op":"ports","start":{},"end":{now}}}"#, now - hours * 3_600),
        format!(r#"{{"v":1,"op":"lookups","start":{},"end":{now}}}"#, now - hours * 3_600),
        r#"{"v":1,"op":"apps"}"#.to_string(),
        r#"{"v":1,"op":"health"}"#.to_string(),
    ]
    .into_iter()
    .map(String::into_bytes)
    .collect();
    let runtime = || serde_json::json!({"pid": 1});
    let retention = Retention::default();
    let ask = |conn: &rusqlite::Connection, rounds: usize| -> usize {
        let ctx = crate::api::Context { retention: &retention, now, runtime: &runtime, caller_allowed: false, store_path: Some(db.as_path()), runner: &crate::protect::SystemRunner, live: None };
        let mut bytes = 0;
        for _ in 0..rounds {
            for r in &requests {
                let v = crate::api::handle(conn, r, &ctx);
                assert!(v.get("ok").and_then(serde_json::Value::as_bool).unwrap_or(false), "{} -> {v}", String::from_utf8_lossy(r));
                bytes += serde_json::to_vec(&v).unwrap().len();
            }
        }
        bytes
    };
    println!("store {:.1} MiB from {hours} simulated hours; start private {:.1} MiB, rust heap {:.1} MiB, sqlite {:.1} MiB", mib(size as i64), mib(private_bytes()), mib(heap_count::total() as i64), mib(store::sqlite_memory().0));
    let long = store::open_read(&db).unwrap();
    for batch in 1..=10 {
        let bytes = ask(&long, 30);
        println!(
            "long-lived connection, batch {batch:>2} (300 requests, {:.1} MiB answered): private {:.1} MiB, rust heap {:.1} MiB, sqlite {:.1} MiB",
            mib(bytes as i64), mib(private_bytes()), mib(heap_count::total() as i64), mib(store::sqlite_memory().0)
        );
    }
    drop(long);
    for batch in 1..=10 {
        for _ in 0..10 {
            std::thread::scope(|s| {
                s.spawn(|| {
                    let c = store::open_read(&db).unwrap();
                    ask(&c, 3);
                });
            });
        }
        println!(
            "short connections, batch {batch:>2} (10 threads x 30 requests): private {:.1} MiB, rust heap {:.1} MiB, sqlite {:.1} MiB",
            mib(private_bytes()), mib(heap_count::total() as i64), mib(store::sqlite_memory().0)
        );
    }
    let _ = std::fs::remove_dir_all(&dir);
}

/// NET-75: private bytes of Protect's firewall readback (`protect_list` runs one
/// `netsh advfirewall firewall show rule` per stored rule through SystemRunner).
/// Read-only: asks for rule names that do not exist.
/// Run alone: cargo test --release -- --ignored protect_readback --test-threads=1 --nocapture
#[test]
#[ignore]
fn protect_readback() {
    use crate::protect::{Runner, SystemRunner, NETSH};
    println!("start: private {:.1} MiB", mib(private_bytes()));
    for batch in 1..=4 {
        let (h0, p0) = (heap_count::total() as i64, private_bytes());
        let mut found = 0;
        for i in 0..250 {
            let args = format!(r#"advfirewall firewall show rule name="Pathweft Soak Missing {batch} {i}""#);
            if matches!(SystemRunner.run(NETSH, &args), Ok(0)) {
                found += 1;
            }
        }
        let (h1, p1) = (heap_count::total() as i64, private_bytes());
        println!(
            "netsh readback batch {batch}: 250 runs ({found} found), private {:+.2} MiB ({:.1} KiB per run), now {:.1} MiB, rust heap {:+.2} MiB",
            mib(p1 - p0), (p1 - p0) as f64 / 1024.0 / 250.0, mib(p1), mib(h1 - h0)
        );
    }
    for batch in 1..=3 {
        let p0 = private_bytes();
        for _ in 0..3_000 {
            if let Ok(list) = crate::ifaces::snapshot() {
                for a in &list {
                    std::hint::black_box(crate::ifaces::counters(a.luid));
                }
            }
        }
        let p1 = private_bytes();
        println!("adapter batch {batch}: 3000 snapshots, private {:+.2} MiB, now {:.1} MiB", mib(p1 - p0), mib(p1));
    }
}

/// NET-75: does private memory follow the largest answer served (heap high-water)
/// rather than the number of requests? Fills SOAK_HOURS (default 24) of load, asks
/// the request mix over growing windows, then over the smallest window again.
/// Run alone: cargo test --release -- --ignored api_peaks --test-threads=1 --nocapture
#[test]
#[ignore]
fn api_peaks() {
    let dir = std::env::temp_dir().join(format!("pathweft-network-peaks-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&dir);
    std::fs::create_dir_all(&dir).unwrap();
    let db = dir.join("network.db");
    let hours = env_num("SOAK_HOURS", 24);
    let now = fill(&db, hours, env_num("SOAK_EVENTS", 1_500) as u64);
    let runtime = || serde_json::json!({"pid": 1});
    let retention = Retention::default();
    let conn = store::open_read(&db).unwrap();
    let ctx = crate::api::Context { retention: &retention, now, runtime: &runtime, caller_allowed: false, store_path: Some(db.as_path()), runner: &crate::protect::SystemRunner, live: None };
    println!("store {:.1} MiB from {hours} simulated hours; start private {:.1} MiB", mib(std::fs::metadata(&db).map(|m| m.len() as i64).unwrap_or(0)), mib(private_bytes()));
    let mut windows: Vec<i64> = [1, 3, 6, 12, 24].into_iter().filter(|h| *h <= hours).collect();
    windows.extend([1, 3]);
    for h in windows {
        let start = now - h * 3_600;
        let reqs = [
            format!(r#"{{"v":1,"op":"series","start":{start},"end":{now}}}"#),
            format!(r#"{{"v":1,"op":"usage","start":{start},"end":{now}}}"#),
            format!(r#"{{"v":1,"op":"hosts","start":{start},"end":{now},"limit":1000}}"#),
            format!(r#"{{"v":1,"op":"ports","start":{start},"end":{now},"limit":500}}"#),
            format!(r#"{{"v":1,"op":"lookups","start":{start},"end":{now},"limit":10000}}"#),
            format!(r#"{{"v":1,"op":"rows_range","start":{start},"end":{now},"limit":10000}}"#),
        ];
        let mut largest = 0usize;
        let mut largest_op = String::new();
        for _ in 0..20 {
            for r in &reqs {
                let v = crate::api::handle(&conn, r.as_bytes(), &ctx);
                assert!(v.get("ok").and_then(serde_json::Value::as_bool).unwrap_or(false), "{r} -> {v}");
                let n = serde_json::to_vec(&v).unwrap().len();
                if n > largest {
                    largest = n;
                    largest_op = r.split('"').nth(5).unwrap_or("").to_string();
                }
            }
        }
        println!("window {h:>2} h: 120 requests, largest answer {:.2} MiB ({largest_op}); private {:.1} MiB, rust heap {:.1} MiB", mib(largest as i64), mib(private_bytes()), mib(heap_count::total() as i64));
    }
    drop(conn);
    let _ = std::fs::remove_dir_all(&dir);
}
