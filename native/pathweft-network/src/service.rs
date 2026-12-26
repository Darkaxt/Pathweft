//! Service core: the ETW session, the writer (drains the collector into the
//! store every 2 s, records gaps, adapter counters and retention), the pipe,
//! and the SCM entry points.

use crate::collector::{Collector, IfClass, Source};
use crate::config::{self, Config};
use crate::etw::{Consumer, Session};
use crate::ffi::*;
use crate::identity;
use crate::ifaces::{self, Adapter};
use crate::log::{info, warning};
use crate::lru::Lru;
use crate::procs::{self, WinEnv};
use crate::modes::Modes;
use crate::options;
use crate::store::{AdapterDelta, AppRecord, LookupIn, RowIn, Store};
use crate::timeutil::{self, now_unix, LocalDays};
use crate::watch::{self, Live};
use crate::{changes, clear, events, pipe, suspicious, system, wall};
use serde_json::{json, Value};
use std::collections::HashMap;
use std::ffi::c_void;
use std::net::IpAddr;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicPtr, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

pub const SERVICE_NAME: &str = "PathweftNetwork";
pub const SESSION_NAME: &str = "Pathweft-Network";

const WRITE_EVERY: Duration = Duration::from_secs(2);
/// Rows newer than this stay in the collector for late events of the same second.
const SETTLE_S: i64 = 3;
const ADAPTERS_EVERY: Duration = Duration::from_secs(30);
const ADAPTERS_MIN: Duration = Duration::from_secs(5);
const COUNTERS_EVERY: Duration = Duration::from_secs(60);
const RETAIN_EVERY: Duration = Duration::from_secs(3600);
const RESTART_EVERY: Duration = Duration::from_secs(60);
/// NET-75: the delivery lag window.
const LAG_WINDOW: Duration = Duration::from_secs(3600);
/// Sleep or clock jumps larger than this are recorded as gaps.
const JUMP_S: i64 = 5;
/// A previous run that stopped longer ago than this leaves a gap. A crash always
/// leaves one: its last SETTLE_S seconds were never written.
const STOPPED_GAP_S: i64 = 2;
/// An app's identity is re-read after this long (updated binaries).
const IDENTITY_TTL: Duration = Duration::from_secs(600);
/// NET-75: cached ids and identities unused this long are dropped, checked this often.
const CACHE_IDLE_S: u64 = 24 * 3600;
const CACHE_SWEEP_EVERY: Duration = Duration::from_secs(600);
/// NET-75: sources (process images and buckets) cached by the writer.
const SOURCES_CACHED: usize = 1_000;
/// NET-89: an app and address already reported are not reported again for an hour; at most this many are kept.
const REPORTED_MOST: usize = 10_000;

pub struct Options {
    pub data_dir: PathBuf,
    pub pipe: String,
    pub session: String,
}

pub struct Service {
    pub opts: Options,
    pub config: Config,
    pub store_path: PathBuf,
    pub live: Arc<Live>,
    pub connections: AtomicUsize,
    stop: AtomicBool,
    started: Instant,
    started_unix: i64,
    runtime: Mutex<Value>,
    session: Mutex<Option<Session>>,
    collector: Arc<Mutex<Collector>>,
    writer: Mutex<Option<std::thread::JoinHandle<()>>>,
    /// NET-70: when shutdown began stopping the session (0 while running). A clean stop's last_alive.
    stopped_at: std::sync::atomic::AtomicI64,
}

impl Service {
    pub fn stopping(&self) -> bool {
        self.stop.load(Ordering::Relaxed)
    }

    /// Runtime state for the `health` op.
    pub fn runtime(&self) -> Value {
        let mut v = self.runtime.lock().unwrap().clone();
        let mut mem = PROCESS_MEMORY_COUNTERS_EX { cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS_EX>() as u32, ..Default::default() };
        let cb = mem.cb;
        unsafe {
            K32GetProcessMemoryInfo(GetCurrentProcess(), &mut mem, cb);
        }
        if let Value::Object(m) = &mut v {
            m.insert("version".into(), env!("CARGO_PKG_VERSION").into());
            m.insert("pid".into(), unsafe { GetCurrentProcessId() }.into());
            m.insert("started".into(), timeutil::rfc3339(self.started_unix).into());
            m.insert("uptime_s".into(), self.started.elapsed().as_secs().into());
            m.insert("working_set".into(), (mem.WorkingSetSize as u64).into());
            m.insert("private_bytes".into(), (mem.PrivateUsage as u64).into());
            m.insert("pipe_connections".into(), self.connections.load(Ordering::Relaxed).into());
        }
        v
    }
}

fn tick_s() -> i64 {
    (unsafe { GetTickCount64() } / 1000) as i64
}

/// Interrupt time without suspend (seconds).
fn unbiased_s() -> i64 {
    let mut t = 0u64;
    unsafe {
        QueryUnbiasedInterruptTime(&mut t);
    }
    (t / 10_000_000) as i64
}

/// Everything the writer thread owns.
struct Writer {
    svc: Arc<Service>,
    store: Store,
    /// What the owner chose, read again at every step.
    chosen: options::Options,
    reported: HashMap<(i64, IpAddr), i64>,
    days: LocalDays,
    identities: identity::Cache,
    apps: Lru<Source, (i64, Instant)>,
    swept_at: Instant,
    adapters: Vec<Adapter>,
    adapters_at: Instant,
    counters: HashMap<u64, (u64, u64)>,
    /// Host-socket bytes on vEthernet at the last counter read (collector totals).
    vethernet_sockets: Option<(u64, u64)>,
    counters_at: Instant,
    losses: u32,
    /// When the current ETW session started (a loss gap starts no earlier).
    session_since: i64,
    retained_at: Instant,
    restart_at: Instant,
    last_wall: i64,
    last_tick: i64,
    last_unbiased: i64,
    last_write: Option<i64>,
    /// NET-75: the delivery lag is the maximum over the current hour; the previous hour's is kept.
    lag_window_at: Instant,
    lag_window_from: i64,
    lag_previous_hour_ms: Option<u64>,
    rows_written: u64,
    new_apps: u64,
    errors: u64,
    last_error: Option<String>,
}

impl Writer {
    /// The left-out app a record names (NET-91), by its identity or its program file.
    fn left_out(&self, rec: &AppRecord) -> Result<Option<i64>, String> {
        if self.chosen.excluded_apps.is_empty() {
            return Ok(None);
        }
        if let Some(id) = self.store.known_app(rec)?.filter(|id| self.chosen.excluded_apps.contains(id)) {
            return Ok(Some(id));
        }
        let (Some(path), None) = (&rec.path, &rec.service) else { return Ok(None) };
        let mut st = self.store.conn.prepare_cached("SELECT id FROM apps WHERE path = ?1 AND service IS NULL").map_err(|e| e.to_string())?;
        let ids = st.query_map([path], |r| r.get::<_, i64>(0)).map_err(|e| e.to_string())?.collect::<Result<Vec<_>, _>>().map_err(|e| e.to_string())?;
        Ok(ids.into_iter().find(|id| self.chosen.excluded_apps.contains(id)))
    }

    /// None: the owner left this app out, and nothing of it is written.
    fn app_id(&mut self, src: &Source, t: i64) -> Result<Option<i64>, String> {
        if let Some((id, at)) = self.apps.get(src) {
            if at.elapsed() < IDENTITY_TTL {
                return Ok((!self.chosen.excluded_apps.contains(id)).then_some(*id));
            }
        }
        let info = match src {
            Source::Image { path, service: None } => Some(self.identities.get(path)),
            _ => None,
        };
        let rec = identity::record(src, info.as_ref());
        if let Some(id) = self.left_out(&rec)? {
            self.apps.insert(src.clone(), (id, Instant::now()));
            return Ok(None);
        }
        // Compared before the store takes the new facts.
        let changed = if self.chosen.on("app_changed") && info.is_some() { changes::changed(&self.store.conn, &rec, t)? } else { None };
        if self.apps.contains(src) {
            self.store.forget_app(&rec.key);
        }
        let (id, new) = self.store.app(&rec, t)?;
        let appeared = if new && self.chosen.on("app_new") { changes::appeared(&self.store.conn, &rec, t)? } else { None };
        for mut e in changed.into_iter().chain(appeared) {
            e.app = Some(id);
            watch::note(&self.store.conn, &self.chosen, &*self.svc.live.log, &e);
        }
        if new {
            self.svc.live.modes.appeared(id);
            self.new_apps += 1;
            info!("new app {} ({}){}", rec.name, rec.key, rec.path.as_deref().map(|p| format!(": {p}")).unwrap_or_default());
        }
        self.apps.insert(src.clone(), (id, Instant::now()));
        Ok(Some(id))
    }

    /// NET-89: an address of the list the owner turned on.
    fn compare(&mut self, list: &suspicious::List, app: i64, ip: IpAddr, host: Option<&str>, t: i64) {
        if !list.has(ip) || self.reported.get(&(app, ip)).is_some_and(|last| (0..events::REPEAT_S).contains(&(t - last))) {
            return;
        }
        if self.reported.len() >= REPORTED_MOST {
            self.reported.clear();
        }
        self.reported.insert((app, ip), t);
        let name: String = self.store.conn.query_row("SELECT name FROM apps WHERE id = ?1", [app], |r| r.get(0)).unwrap_or_default();
        watch::note(&self.store.conn, &self.chosen, &*self.svc.live.log, &list.event(app, &name, ip, host, t));
    }

    fn refresh_adapters(&mut self) {
        match ifaces::snapshot() {
            Ok(list) => {
                self.svc.collector.lock().unwrap().set_locals(ifaces::locals(&list));
                self.adapters = list;
            }
            Err(e) => warning!("{e}"),
        }
        self.adapters_at = Instant::now();
    }

    /// Adapter byte counter deltas since the last read; a counter that went
    /// backwards (adapter reset) starts over without a delta.
    fn read_counters(&mut self, now: i64) -> Result<(), String> {
        let mut deltas = Vec::new();
        let mut seen = HashMap::new();
        let sockets = { let b = self.svc.collector.lock().unwrap().stats.bytes[IfClass::VEthernet as usize]; (b[0], b[1]) };
        let (mut veth_rx, mut veth_tx, mut veth_measured) = (0u64, 0u64, false);
        for a in &self.adapters {
            let Some((rx, tx)) = ifaces::counters(a.luid) else { continue };
            seen.insert(a.luid, (rx, tx));
            if let Some(&(prx, ptx)) = self.counters.get(&a.luid) {
                if rx >= prx && tx >= ptx {
                    if a.class == IfClass::VEthernet {
                        veth_measured = true;
                        veth_rx += rx - prx;
                        veth_tx += tx - ptx;
                    }
                    if rx > prx || tx > ptx {
                        deltas.push(AdapterDelta { t: now, luid: a.luid, alias: a.alias.clone(), class: a.class, rx: rx - prx, tx: tx - ptx });
                    }
                }
            }
        }
        self.counters = seen;
        self.counters_at = Instant::now();
        let previous = self.vethernet_sockets.replace(sockets);
        self.store.write_adapters(&deltas, &mut self.days)?;
        // Guests: the host adapter's bytes minus what host sockets sent and received on it.
        // The adapter sends what the guests receive, so its tx is the guests' "in".
        if let (true, Some((prx, ptx))) = (veth_measured, previous) {
            let guests_in = veth_tx.saturating_sub(sockets.1.saturating_sub(ptx));
            let guests_out = veth_rx.saturating_sub(sockets.0.saturating_sub(prx));
            if guests_in > 0 || guests_out > 0 {
                if let Some(app) = self.app_id(&Source::Guests, now)? {
                    self.store.write_totals(now, app, IfClass::VEthernet, guests_in, guests_out, &mut self.days)?;
                }
            }
        }
        Ok(())
    }

    fn check_session(&mut self, now: i64) {
        let alive = self.svc.session.lock().unwrap().as_ref().is_some_and(|s| s.alive());
        if alive {
            let losses = self.svc.session.lock().unwrap().as_ref().and_then(|s| s.losses());
            if let Some(l) = losses {
                let total = l.events_lost + l.realtime_buffers_lost + l.log_buffers_lost;
                if total > self.losses {
                    warning!(
                        "ETW losses: {} events, {} real-time buffers, {} log buffers; buffers {} (free {}, maximum {})",
                        l.events_lost, l.realtime_buffers_lost, l.log_buffers_lost, l.buffers, l.free_buffers, l.maximum_buffers
                    );
                    let from = (now - COUNTERS_EVERY.as_secs() as i64).max(self.session_since);
                    let _ = self.store.add_gap(from, now, "lost_events");
                }
                self.losses = total;
            }
            return;
        }
        if self.restart_at.elapsed() < RESTART_EVERY || self.svc.stopping() {
            return;
        }
        self.restart_at = Instant::now();
        warning!("the ETW session is not running; restarting it");
        let consumer = Arc::new(Consumer::new(self.svc.collector.clone()));
        let mut guard = self.svc.session.lock().unwrap();
        if let Some(mut old) = guard.take() {
            old.stop();
        }
        match Session::start(&self.svc.opts.session, consumer) {
            Ok(s) => {
                *guard = Some(s);
                self.losses = 0;
                self.session_since = now;
            }
            Err(e) => warning!("{e}"),
        }
    }

    /// Sleep (tick count advanced more than interrupt time without suspend)
    /// and clock changes (wall clock moved differently from the tick count).
    fn detect_jumps(&mut self, now: i64) {
        let (tick, unbiased) = (tick_s(), unbiased_s());
        let d_tick = tick - self.last_tick;
        let slept = d_tick - (unbiased - self.last_unbiased);
        let d_wall = now - self.last_wall;
        if slept > JUMP_S {
            info!("resumed after {slept} s of sleep");
            // NET-75: events from before the sleep arrive late by design; the lag restarts after the resume.
            self.restart_lag(now, false);
            let _ = self.store.add_gap(now - slept, now, "sleep");
        } else if (d_wall - d_tick).abs() > JUMP_S {
            info!("wall clock moved {} s against the tick count", d_wall - d_tick);
            let _ = self.store.add_gap(self.last_wall.min(now), self.last_wall.max(now), "clock_change");
        }
        self.last_wall = now;
        self.last_tick = tick;
        self.last_unbiased = unbiased;
    }

    fn flush(&mut self, before: i64) -> Result<usize, String> {
        let batch = self.svc.collector.lock().unwrap().take(before);
        if batch.traffic.is_empty() && batch.lookups.is_empty() {
            return Ok(0);
        }
        let list = if self.chosen.on("suspicious_host") { self.svc.live.suspicious.lock().unwrap().clone() } else { None };
        let mut rows = Vec::with_capacity(batch.traffic.len());
        for (k, v) in batch.traffic {
            if self.chosen.exclude_local && matches!(crate::net::scope(&k.remote), "local" | "lan") {
                continue;
            }
            let Some(app) = self.app_id(&k.src, k.t)? else { continue };
            if let Some(list) = &list {
                self.compare(list, app, k.remote, v.dns.as_deref(), k.t);
            }
            rows.push(RowIn { t: k.t, app, remote: k.remote, port: k.port, proto: k.proto, iface: k.iface, rx: v.rx, tx: v.tx, dns: v.dns, dns_match: v.dns_match });
        }
        let mut lookup_rows = Vec::with_capacity(batch.lookups.len());
        for (k, v) in batch.lookups {
            let Some(app) = self.app_id(&k.src, v.first)? else { continue };
            lookup_rows.push(LookupIn { t: k.t, app, name: k.name, qtype: k.qtype, outcome: k.outcome, count: v.count, first: v.first, last: v.last });
        }
        self.store.write_batch(&rows, &lookup_rows, &mut self.days)?;
        self.rows_written += rows.len() as u64;
        self.last_write = Some(now_unix());
        Ok(rows.len() + lookup_rows.len())
    }

    /// NET-75: starts a new lag window at `now`; events stamped earlier no longer count.
    fn restart_lag(&mut self, now: i64, keep_previous: bool) {
        if let Some(s) = self.svc.session.lock().unwrap().as_ref() {
            let c = s.consumer();
            c.lag_from.store(timeutil::now_filetime(), Ordering::Relaxed);
            let last = c.lag_max_ms.swap(0, Ordering::Relaxed);
            if keep_previous {
                self.lag_previous_hour_ms = Some(last);
            }
        }
        self.lag_window_at = Instant::now();
        self.lag_window_from = now;
    }

    fn publish(&self) {
        let session = self.svc.session.lock().unwrap();
        let s = session.as_ref();
        let l = s.and_then(|s| s.losses());
        let c = self.svc.collector.lock().unwrap();
        let v = json!({
            "session": {
                "name": self.svc.opts.session,
                "running": s.is_some_and(|s| s.alive()),
                "replaced_stale": s.is_some_and(|s| s.replaced_stale),
                "losses": l.map(|l| json!({"events": l.events_lost, "realtime_buffers": l.realtime_buffers_lost, "log_buffers": l.log_buffers_lost})),
                "buffers": l.map(|l| json!({"in_use": l.buffers, "free": l.free_buffers, "maximum": l.maximum_buffers, "written": l.buffers_written})),
                "callbacks": s.map(|s| s.consumer().events.load(Ordering::Relaxed)),
                "callback_busy_ms": s.map(|s| s.consumer().busy_ns.load(Ordering::Relaxed) / 1_000_000),
                "callback_max_us": s.map(|s| s.consumer().max_ns.load(Ordering::Relaxed) / 1_000),
                "callback_max_event": s.and_then(|s| crate::etw::slowest_event(s.consumer().max_event.load(Ordering::Relaxed))),
                "delivery_lag_max_ms": s.map(|s| s.consumer().lag_max_ms.load(Ordering::Relaxed)),
                "delivery_lag_since": timeutil::rfc3339(self.lag_window_from),
                "delivery_lag_previous_hour_ms": self.lag_previous_hour_ms,
            },
            "collector": c.stats,
            "pending_rows": c.pending_len(),
            "writer": {
                "last_write": self.last_write.map(timeutil::rfc3339),
                "rows_written": self.rows_written,
                "new_apps": self.new_apps,
                "errors": self.errors,
                "last_error": self.last_error,
            },
            "adapters": self.adapters,
            "sqlite_memory": { "used": crate::store::sqlite_memory().0, "highwater": crate::store::sqlite_memory().1 },
            "maps": {
                "collector": c.map_sizes(),
                "writer_sources": self.apps.len(),
                "identities": self.identities.len(),
                "store_hosts": self.store.cache_sizes().0,
                "store_names": self.store.cache_sizes().1,
                "store_apps": self.store.cache_sizes().2,
                "counters": self.counters.len(),
            },
        });
        *self.svc.runtime.lock().unwrap() = v;
    }

    /// NET-75: stamps the caches with the monotonic clock; every CACHE_SWEEP_EVERY drops idle entries.
    fn tend_caches(&mut self) {
        let mono = self.svc.started.elapsed().as_secs();
        self.apps.set_now(mono);
        self.identities.set_now(mono);
        self.store.set_now(mono);
        if self.swept_at.elapsed() >= CACHE_SWEEP_EVERY {
            self.swept_at = Instant::now();
            self.apps.evict_idle(CACHE_IDLE_S);
            self.identities.evict_idle(CACHE_IDLE_S);
            self.store.evict_idle(CACHE_IDLE_S);
        }
    }

    fn step(&mut self) {
        let now = now_unix();
        self.chosen = options::Options::load(&self.store.conn);
        self.tend_caches();
        self.detect_jumps(now);
        if self.lag_window_at.elapsed() >= LAG_WINDOW {
            self.restart_lag(now, true);
        }
        let refresh = self.svc.session.lock().unwrap().as_ref().is_some_and(|s| s.consumer().refresh_adapters.swap(false, Ordering::Relaxed));
        if self.adapters_at.elapsed() >= ADAPTERS_EVERY || (refresh && self.adapters_at.elapsed() >= ADAPTERS_MIN) {
            self.refresh_adapters();
        }
        let mut result = self.flush(now - SETTLE_S).map(|_| ());
        if self.counters_at.elapsed() >= COUNTERS_EVERY {
            result = result.and(self.read_counters(now));
            self.check_session(now);
        }
        if self.retained_at.elapsed() >= RETAIN_EVERY {
            self.retained_at = Instant::now();
            let ret = self.chosen.retention(&self.svc.live.base);
            if let Err(e) = events::retain(&self.store.conn, now - ret.hour_days * 86_400) {
                warning!("retention of events: {e}");
            }
            match self.store.retain(&ret, now, &mut self.days) {
                Ok(n) if n > 0 => info!("retention removed {n} fine rows"),
                Ok(_) => {}
                Err(e) => warning!("retention: {e}"),
            }
        }
        result = result.and(clear::sweep(&mut self.store));
        result = result.and(self.store.set_meta("last_alive", &now.to_string()));
        if let Err(e) = result {
            self.errors += 1;
            if self.last_error.as_deref() != Some(e.as_str()) {
                warning!("writer: {e}");
            }
            self.last_error = Some(e);
        }
        self.publish();
    }

    fn run(mut self) {
        while !self.svc.stopping() {
            let next = Instant::now() + WRITE_EVERY;
            while !self.svc.stopping() && Instant::now() < next {
                std::thread::sleep(Duration::from_millis(100));
            }
            if self.svc.stopping() {
                break;
            }
            self.step();
        }
        // Final flush: the session is stopped before the writer is told to end.
        match self.flush(i64::MAX) {
            Ok(n) => info!("final flush: {n} rows"),
            Err(e) => warning!("final flush: {e}"),
        }
        // NET-70 (#30): collection ended when the session stopped, not after this flush.
        let stopped = self.svc.stopped_at.load(Ordering::Relaxed);
        let _ = self.store.set_meta("last_alive", &(if stopped > 0 { stopped } else { now_unix() }).to_string());
        let _ = self.store.set_meta("stopped_clean", "1");
        let _ = self.store.conn.execute_batch("PRAGMA wal_checkpoint(TRUNCATE)");
    }
}

/// The time collection was off between the previous run and this one, if it is worth a gap: from the previous
/// run's last_alive (a clean stop: when its session stopped; a crash: SETTLE_S earlier, the rows still in memory)
/// to `resumed`, when this run's session started.
fn stopped_gap(last_alive: i64, clean: bool, resumed: i64) -> Option<(i64, i64)> {
    let from = if clean { last_alive } else { last_alive - SETTLE_S };
    (resumed - from > STOPPED_GAP_S).then_some((from, resumed))
}

/// Starts collection, the writer and the pipe.
pub fn run(opts: Options) -> Result<Arc<Service>, String> {
    std::fs::create_dir_all(&opts.data_dir).map_err(|e| format!("{}: {e}", opts.data_dir.display()))?;
    let config = Config::load(&config::config_path(&opts.data_dir))?;
    let store_path = config::store_path(&opts.data_dir);
    let store = Store::open(&store_path)?;
    let now = now_unix();
    let previous = store.meta("last_alive").and_then(|s| s.parse::<i64>().ok());
    let clean = store.meta("stopped_clean").as_deref() == Some("1");
    store.set_meta("stopped_clean", "0")?;
    let mut days = LocalDays::default();
    let chosen = options::Options::load(&store.conn);
    if let Err(e) = store.retain(&chosen.retention(&config.retention), now, &mut days) {
        warning!("retention: {e}");
    }
    let live = Arc::new(Live {
        base: config.retention.clone(),
        modes: Arc::new(Modes::new(Box::new(wall::SystemWall::default()), crate::modes::kept_programs, ifaces::dns_servers)),
        suspicious: Mutex::new(suspicious::load(&opts.data_dir).map(Arc::new)),
        log: Box::new(system::EventLog),
        problems: Mutex::default(),
    });
    // Before anything is collected, so no program slips past Ask to connect.
    if let Err(e) = live.modes.start(&store.conn, &crate::protect::SystemRunner, now) {
        warning!("Protect's mode: {e}");
    }

    let collector = Arc::new(Mutex::new(Collector::new(Box::new(WinEnv::new()))));
    let adapters = ifaces::snapshot().unwrap_or_else(|e| {
        warning!("{e}");
        Vec::new()
    });
    {
        let mut c = collector.lock().unwrap();
        c.set_locals(ifaces::locals(&adapters));
        let n = procs::rundown(&mut c);
        info!("{n} running processes, {} adapters", adapters.len());
    }
    let session = Session::start(&opts.session, Arc::new(Consumer::new(collector.clone())))?;
    // NET-70 (#30): the gap ends when collection resumes, after the process rundown and the session start.
    if let Some((from, to)) = previous.and_then(|last| stopped_gap(last, clean, now_unix())) {
        store.add_gap(from, to, "service_stopped")?;
        info!(
            "not running from {} to {}{}",
            timeutil::rfc3339(from),
            timeutil::rfc3339(to),
            if clean { "" } else { " (previous run ended without stopping)" }
        );
    }
    let svc = Arc::new(Service {
        store_path,
        live,
        config,
        opts,
        connections: AtomicUsize::new(0),
        stop: AtomicBool::new(false),
        started: Instant::now(),
        started_unix: now,
        runtime: Mutex::new(json!({})),
        session: Mutex::new(Some(session)),
        collector,
        writer: Mutex::new(None),
        stopped_at: std::sync::atomic::AtomicI64::new(0),
    });
    let writer = Writer {
        svc: svc.clone(),
        store,
        chosen,
        reported: HashMap::new(),
        days,
        identities: identity::Cache::default(),
        apps: Lru::new(SOURCES_CACHED),
        swept_at: Instant::now(),
        adapters,
        adapters_at: Instant::now(),
        counters: HashMap::new(),
        vethernet_sockets: None,
        counters_at: Instant::now() - COUNTERS_EVERY,
        losses: 0,
        session_since: now,
        retained_at: Instant::now(),
        restart_at: Instant::now(),
        last_wall: now,
        last_tick: tick_s(),
        last_unbiased: unbiased_s(),
        last_write: None,
        lag_window_at: Instant::now(),
        lag_window_from: now,
        lag_previous_hour_ms: None,
        rows_written: 0,
        new_apps: 0,
        errors: 0,
        last_error: None,
    };
    writer.publish();
    *svc.writer.lock().unwrap() = Some(std::thread::Builder::new().name("writer".into()).spawn(move || writer.run()).map_err(|e| e.to_string())?);
    {
        let svc2 = svc.clone();
        std::thread::Builder::new()
            .name("pipe".into())
            .spawn(move || {
                if let Err(e) = pipe::serve(svc2) {
                    warning!("pipe server stopped: {e}");
                }
            })
            .map_err(|e| e.to_string())?;
    }
    type Job = fn(&Service) -> Result<(), String>;
    let jobs: [(&str, Job); 2] = [("alerts", watch::run), ("clear", |s| crate::store::open_write(&s.store_path).and_then(|c| clear::resume(&c)))];
    for (name, run) in jobs {
        let svc2 = svc.clone();
        std::thread::Builder::new()
            .name(name.into())
            .spawn(move || {
                if let Err(e) = run(&svc2) {
                    warning!("{name}: {e}");
                }
            })
            .map_err(|e| e.to_string())?;
    }
    {
        // Folder blocks (NET-24): new programs in a blocked folder get their rules.
        let svc2 = svc.clone();
        std::thread::Builder::new()
            .name("folder-sync".into())
            .spawn(move || {
                let mut next = Instant::now();
                while !svc2.stopping() {
                    if Instant::now() >= next {
                        next = Instant::now() + Duration::from_secs(crate::folders::SYNC_EVERY_S);
                        if let Err(e) = crate::store::open_write(&svc2.store_path).and_then(|c| crate::folders::sync(&c, &crate::protect::SystemRunner, now_unix())) {
                            warning!("folder sync: {e}");
                        }
                    }
                    std::thread::sleep(Duration::from_millis(500));
                }
            })
            .map_err(|e| e.to_string())?;
    }
    Ok(svc)
}

/// Stops the session, lets the writer flush what was collected, closes the pipe.
pub fn shutdown(svc: &Service) {
    svc.stopped_at.store(now_unix(), Ordering::Relaxed);
    if let Some(mut s) = svc.session.lock().unwrap().take() {
        s.stop();
    }
    svc.stop.store(true, Ordering::Relaxed);
    if let Some(w) = svc.writer.lock().unwrap().take() {
        let _ = w.join();
    }
    pipe::wake(&svc.opts.pipe);
    info!("stopped");
}

pub fn service_options() -> Options {
    Options { data_dir: config::data_dir(), pipe: pipe::PIPE_NAME.into(), session: SESSION_NAME.into() }
}

// ---------------------------------------------------------------- SCM

static STATUS_HANDLE: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
static STOP: Mutex<Option<std::sync::mpsc::Sender<()>>> = Mutex::new(None);

fn report(state: u32, exit: u32, wait_hint: u32) {
    let status = SERVICE_STATUS {
        dwServiceType: SERVICE_WIN32_OWN_PROCESS,
        dwCurrentState: state,
        dwControlsAccepted: if state == SERVICE_RUNNING { SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN } else { 0 },
        dwWin32ExitCode: exit,
        dwServiceSpecificExitCode: 0,
        dwCheckPoint: 0,
        dwWaitHint: wait_hint,
    };
    let h = STATUS_HANDLE.load(Ordering::Relaxed);
    if !h.is_null() {
        unsafe {
            SetServiceStatus(h, &status);
        }
    }
}

unsafe extern "system" fn handler(control: u32, _event: u32, _data: *mut c_void, _context: *mut c_void) -> u32 {
    match control {
        SERVICE_CONTROL_STOP | SERVICE_CONTROL_SHUTDOWN => {
            report(SERVICE_STOP_PENDING, 0, 15_000);
            if let Some(tx) = STOP.lock().unwrap().as_ref() {
                let _ = tx.send(());
            }
            0
        }
        SERVICE_CONTROL_INTERROGATE => 0,
        _ => 120, // ERROR_CALL_NOT_IMPLEMENTED
    }
}

unsafe extern "system" fn service_main(_argc: u32, _argv: *mut *mut u16) {
    let name = wide(SERVICE_NAME);
    let h = RegisterServiceCtrlHandlerExW(name.as_ptr(), handler, std::ptr::null_mut());
    if h.is_null() {
        return;
    }
    STATUS_HANDLE.store(h, Ordering::Relaxed);
    report(SERVICE_START_PENDING, 0, 30_000);
    let (tx, rx) = std::sync::mpsc::channel();
    *STOP.lock().unwrap() = Some(tx);
    match run(service_options()) {
        Ok(svc) => {
            report(SERVICE_RUNNING, 0, 0);
            info!("service running");
            let _ = rx.recv();
            info!("service stopping");
            shutdown(&svc);
            report(SERVICE_STOPPED, 0, 0);
        }
        Err(e) => {
            warning!("service failed to start: {e}");
            report(SERVICE_STOPPED, 1064, 0); // ERROR_EXCEPTION_IN_SERVICE
        }
    }
}

/// Runs under the service control manager.
pub fn dispatch() -> Result<(), String> {
    let _ = std::fs::create_dir_all(config::data_dir());
    crate::log::init(Some(config::data_dir().join("service.log")), false);
    let mut name = wide(SERVICE_NAME);
    let table = [SERVICE_TABLE_ENTRYW { lpServiceName: name.as_mut_ptr(), lpServiceProc: Some(service_main) }, SERVICE_TABLE_ENTRYW { lpServiceName: std::ptr::null_mut(), lpServiceProc: None }];
    if unsafe { StartServiceCtrlDispatcherW(table.as_ptr()) } == 0 {
        return Err(format!("StartServiceCtrlDispatcher failed: error {} (run `console` to start in a terminal)", last_error()));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_short_clean_stop_is_measured_from_the_session_stop_to_the_session_start() {
        // The 1.1.152 update: the session stopped at 19, the new run's session started at 23.
        assert_eq!(stopped_gap(19, true, 23), Some((19, 23)));
        // Within STOPPED_GAP_S: no gap.
        assert_eq!(stopped_gap(19, true, 21), None);
    }

    #[test]
    fn a_crash_keeps_its_unwritten_seconds() {
        assert_eq!(stopped_gap(100, false, 102), Some((100 - SETTLE_S, 102)));
    }
}
