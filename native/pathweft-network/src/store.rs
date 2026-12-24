//! The SQLite store (NET-06): fine per-second connection rows, roll-up tiers,
//! daily top hosts, gaps, adapter counters; retention per tier and a hard
//! size cap that trims the oldest fine rows first.
//!
//! Times are Unix seconds (UTC). Minute and hour tiers are keyed by UTC
//! bucket start; day and month tiers by local date (`YYYYMMDD`, `YYYYMM`)
//! computed at write time, so a clock or zone change never resets history.

use crate::collector::{IfClass, LookupOutcome};
use crate::log::info;
use crate::lru::Lru;
use crate::timeutil::{self, LocalDays};
use rusqlite::{params, Connection, OpenFlags, OptionalExtension};
use serde::Serialize;
use std::collections::HashMap;
use std::net::IpAddr;
use std::path::Path;
use std::sync::Arc;

pub const SCHEMA_VERSION: i64 = 1;

/// The last second of the year 9999: no real record is later (NET-78).
const LAST_TIME: i64 = 253_402_300_799;

/// Retention and cap (config.json).
#[derive(Clone, Debug, Serialize, serde::Deserialize)]
pub struct Retention {
    #[serde(default = "d_fine")]
    pub fine_days: i64,
    #[serde(default = "d_minute")]
    pub minute_hours: i64,
    #[serde(default = "d_hour")]
    pub hour_days: i64,
    #[serde(default = "d_day")]
    pub day_days: i64,
    #[serde(default = "d_hosts")]
    pub top_hosts_days: i64,
    #[serde(default = "d_top")]
    pub top_hosts_per_app: i64,
    #[serde(default = "d_cap")]
    pub size_cap_mb: i64,
}

fn d_fine() -> i64 {
    14
}
fn d_minute() -> i64 {
    48
}
fn d_hour() -> i64 {
    90
}
fn d_day() -> i64 {
    730
}
fn d_hosts() -> i64 {
    90
}
fn d_top() -> i64 {
    20
}
fn d_cap() -> i64 {
    1024
}

impl Default for Retention {
    fn default() -> Retention {
        Retention { fine_days: d_fine(), minute_hours: d_minute(), hour_days: d_hour(), day_days: d_day(), top_hosts_days: d_hosts(), top_hosts_per_app: d_top(), size_cap_mb: d_cap() }
    }
}

/// An app identity to intern (NET-03).
#[derive(Clone, Debug, Default, PartialEq)]
pub struct AppRecord {
    /// Stable key: `signed:publisher|product|file`, `service:names`,
    /// `path:...`, `name:...` or `bucket:...`.
    pub key: String,
    /// `app`, `service`, `system`, `unknown`, `tunnel`.
    pub kind: String,
    pub name: String,
    pub path: Option<String>,
    pub publisher: Option<String>,
    pub product: Option<String>,
    pub version: Option<String>,
    pub sha256: Option<String>,
    pub service: Option<String>,
    pub signed: bool,
}

/// One drained (second, connection) row with its app resolved.
#[derive(Clone, Debug)]
pub struct RowIn {
    pub t: i64,
    pub app: i64,
    pub remote: IpAddr,
    pub port: u16,
    pub proto: u8,
    pub iface: IfClass,
    pub rx: u64,
    pub tx: u64,
    pub dns: Option<Arc<str>>,
    pub dns_match: u8,
}

/// A drained DNS lookup span with its app resolved.
pub struct LookupIn {
    pub t: i64,
    pub app: i64,
    pub name: Arc<str>,
    pub qtype: u32,
    pub outcome: LookupOutcome,
    pub count: u64,
    pub first: i64,
    pub last: i64,
}

/// Adapter counter delta for one minute.
#[derive(Clone, Debug)]
pub struct AdapterDelta {
    pub t: i64,
    pub luid: u64,
    pub alias: String,
    pub class: IfClass,
    pub rx: u64,
    pub tx: u64,
}

const TIERS: [&str; 4] = ["minute", "hour", "day", "month"];

const SCHEMA: &str = "
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS apps(
  id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, kind TEXT NOT NULL, name TEXT NOT NULL,
  path TEXT, publisher TEXT, product TEXT, version TEXT, sha256 TEXT, service TEXT,
  signed INTEGER NOT NULL DEFAULT 0, first_seen INTEGER NOT NULL, last_seen INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS images(
  id INTEGER PRIMARY KEY, app INTEGER NOT NULL, path TEXT NOT NULL, sha256 TEXT NOT NULL,
  version TEXT, publisher TEXT, signed INTEGER NOT NULL, first_seen INTEGER NOT NULL,
  UNIQUE(path, sha256));
CREATE TABLE IF NOT EXISTS hosts(id INTEGER PRIMARY KEY, ip TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS names(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS fine(
  id INTEGER PRIMARY KEY AUTOINCREMENT, t INTEGER NOT NULL, app INTEGER NOT NULL,
  host INTEGER NOT NULL, port INTEGER NOT NULL, proto INTEGER NOT NULL, iface INTEGER NOT NULL,
  rx INTEGER NOT NULL, tx INTEGER NOT NULL, name INTEGER, dns_match INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS fine_t ON fine(t);
CREATE TABLE IF NOT EXISTS minute(t INTEGER NOT NULL, app INTEGER NOT NULL, iface INTEGER NOT NULL,
  rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, app, iface)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS hour(t INTEGER NOT NULL, app INTEGER NOT NULL, iface INTEGER NOT NULL,
  rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, app, iface)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS day(t INTEGER NOT NULL, app INTEGER NOT NULL, iface INTEGER NOT NULL,
  rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, app, iface)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS month(t INTEGER NOT NULL, app INTEGER NOT NULL, iface INTEGER NOT NULL,
  rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, app, iface)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS day_hosts(t INTEGER NOT NULL, app INTEGER NOT NULL, host INTEGER NOT NULL,
  name INTEGER NOT NULL DEFAULT 0, rx INTEGER NOT NULL, tx INTEGER NOT NULL,
  PRIMARY KEY(t, app, host)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS lookups(t INTEGER NOT NULL, app INTEGER NOT NULL, name INTEGER NOT NULL,
  qtype INTEGER NOT NULL, outcome INTEGER NOT NULL, count INTEGER NOT NULL, first INTEGER NOT NULL, last INTEGER NOT NULL,
  PRIMARY KEY(t, app, name, qtype, outcome)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS lookups_name_t ON lookups(name, t);
CREATE TABLE IF NOT EXISTS gaps(id INTEGER PRIMARY KEY, start INTEGER NOT NULL, end INTEGER NOT NULL, reason TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS gaps_end ON gaps(end);
CREATE TABLE IF NOT EXISTS adapters(t INTEGER NOT NULL, luid INTEGER NOT NULL, alias TEXT NOT NULL,
  class INTEGER NOT NULL, rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, luid)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS adapters_day(t INTEGER NOT NULL, luid INTEGER NOT NULL, alias TEXT NOT NULL,
  class INTEGER NOT NULL, rx INTEGER NOT NULL, tx INTEGER NOT NULL, PRIMARY KEY(t, luid)) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS protect(app INTEGER NOT NULL, dir TEXT NOT NULL CHECK(dir IN ('in','out')), path TEXT NOT NULL,
  rule TEXT NOT NULL, created INTEGER NOT NULL, PRIMARY KEY(app, dir));
CREATE TABLE IF NOT EXISTS rules(id INTEGER PRIMARY KEY, rule TEXT NOT NULL UNIQUE, path TEXT NOT NULL,
  dir TEXT NOT NULL CHECK(dir IN ('in','out')), action TEXT NOT NULL CHECK(action IN ('block','allow')),
  profiles INTEGER NOT NULL, origin TEXT NOT NULL, created INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS folders(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE,
  dir TEXT NOT NULL CHECK(dir IN ('in','out','both')), created INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS migrations(stamp INTEGER PRIMARY KEY, at INTEGER NOT NULL, removed INTEGER NOT NULL,
  created INTEGER NOT NULL, undone INTEGER NOT NULL DEFAULT 0);
";

fn err(e: rusqlite::Error) -> String {
    e.to_string()
}

pub struct Store {
    pub conn: Connection,
    hosts: Lru<IpAddr, i64>,
    names: Lru<Arc<str>, i64>,
    apps: Lru<String, i64>,
}

/// NET-75: cached row ids, least recently used dropped first over the cap.
pub const HOSTS_CACHED: usize = 4_000;
pub const APPS_CACHED: usize = 1_000;
/// NET-75: SQLite page cache per connection, in KiB (SQLite's default is 2,000).
/// Every connection keeps its own; the writer and each pipe client hold one.
pub const PAGE_CACHE_KIB: i64 = 512;

impl Store {
    /// Entries in the id caches (hosts, names, apps), for the health report.
    pub fn cache_sizes(&self) -> (usize, usize, usize) {
        (self.hosts.len(), self.names.len(), self.apps.len())
    }

    /// The clock (monotonic seconds) that stamps cache entries used from now on.
    pub fn set_now(&mut self, now: u64) {
        self.hosts.set_now(now);
        self.names.set_now(now);
        self.apps.set_now(now);
    }

    /// Drops cached ids unused for `max_idle` seconds; returns how many.
    pub fn evict_idle(&mut self, max_idle: u64) -> usize {
        self.hosts.evict_idle(max_idle) + self.names.evict_idle(max_idle) + self.apps.evict_idle(max_idle)
    }
}

fn bound_page_cache(c: &Connection) -> Result<(), String> {
    c.execute_batch(&format!("PRAGMA cache_size=-{PAGE_CACHE_KIB};")).map_err(err)
}

/// SQLite's heap in this process: (in use, highest since start), bytes.
pub fn sqlite_memory() -> (i64, i64) {
    unsafe { (rusqlite::ffi::sqlite3_memory_used(), rusqlite::ffi::sqlite3_memory_highwater(0)) }
}

/// Opens the database read-only (pipe requests).
pub fn open_read(path: &Path) -> Result<Connection, String> {
    let c = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX).map_err(err)?;
    c.busy_timeout(std::time::Duration::from_secs(5)).map_err(err)?;
    bound_page_cache(&c)?;
    Ok(c)
}

/// Opens the existing database read-write for Protect changes (pipe
/// requests from Pathweft, `protect-reset`); never creates it.
pub fn open_write(path: &Path) -> Result<Connection, String> {
    let c = Connection::open_with_flags(path, OpenFlags::SQLITE_OPEN_READ_WRITE | OpenFlags::SQLITE_OPEN_NO_MUTEX).map_err(err)?;
    c.busy_timeout(std::time::Duration::from_secs(5)).map_err(err)?;
    bound_page_cache(&c)?;
    Ok(c)
}

/// NET-78: 1.1.217 to 1.1.230 stamped the seconds still in memory at a service stop near i64::MAX. Those rows
/// were the newest for ever, so the live rate never moved and the size cap would have cut the whole fine tier.
/// The bound is absolute, not the clock: a PC that starts with a wrong date must not lose its history.
fn remove_impossible_times(conn: &Connection) -> Result<usize, String> {
    let tx = conn.unchecked_transaction().map_err(err)?;
    let mut n = 0;
    for table in ["fine", "minute", "hour"] {
        n += tx.execute(&format!("DELETE FROM {table} WHERE t > ?1"), [LAST_TIME]).map_err(err)?;
    }
    // Day and month keys (YYYYMMDD, YYYYMM) of such a time overflowed to either side.
    for table in ["day", "month", "day_hosts"] {
        n += tx.execute(&format!("DELETE FROM {table} WHERE t < 0 OR t > 99991231"), []).map_err(err)?;
    }
    let now = timeutil::now_unix();
    tx.execute("UPDATE apps SET first_seen=?2 WHERE first_seen > ?1", [LAST_TIME, now]).map_err(err)?;
    tx.execute("UPDATE apps SET last_seen=first_seen WHERE last_seen > ?1", [LAST_TIME]).map_err(err)?;
    tx.commit().map_err(err)?;
    Ok(n)
}

impl Store {
    pub fn open(path: &Path) -> Result<Store, String> {
        let conn = Connection::open(path).map_err(|e| format!("{}: {e}", path.display()))?;
        conn.busy_timeout(std::time::Duration::from_secs(5)).map_err(err)?;
        // auto_vacuum must be set before the first table exists.
        conn.execute_batch("PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;").map_err(err)?;
        conn.execute_batch(SCHEMA).map_err(err)?;
        conn.execute_batch(crate::events::SCHEMA).map_err(err)?;
        conn.execute_batch(crate::modes::SCHEMA).map_err(err)?;
        bound_page_cache(&conn)?;
        let version: Option<String> = conn.query_row("SELECT value FROM meta WHERE key='schema'", [], |r| r.get(0)).optional().map_err(err)?;
        match version.and_then(|v| v.parse::<i64>().ok()) {
            None => {
                conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('schema', ?1)", [SCHEMA_VERSION.to_string()]).map_err(err)?;
            }
            Some(v) if v > SCHEMA_VERSION => return Err(format!("the store has schema {v}, newer than this service ({SCHEMA_VERSION})")),
            Some(_) => {}
        }
        let removed = remove_impossible_times(&conn)?;
        if removed > 0 {
            info!("removed {removed} rows with impossible times");
        }
        Ok(Store { conn, hosts: Lru::new(HOSTS_CACHED), names: Lru::new(HOSTS_CACHED), apps: Lru::new(APPS_CACHED) })
    }

    pub fn meta(&self, key: &str) -> Option<String> {
        self.conn.query_row("SELECT value FROM meta WHERE key=?1", [key], |r| r.get(0)).optional().ok().flatten()
    }

    pub fn set_meta(&self, key: &str, value: &str) -> Result<(), String> {
        self.conn.execute("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)", [key, value]).map_err(err)?;
        Ok(())
    }

    /// Interns an app; returns (id, first time seen).
    pub fn app(&mut self, a: &AppRecord, t: i64) -> Result<(i64, bool), String> {
        if let Some(&id) = self.apps.get(&a.key) {
            return Ok((id, false));
        }
        let existing: Option<i64> = self.conn.query_row("SELECT id FROM apps WHERE key=?1", [&a.key], |r| r.get(0)).optional().map_err(err)?;
        let (id, new) = match existing {
            Some(id) => {
                self.conn
                    .execute(
                        "UPDATE apps SET name=?2, path=COALESCE(?3, path), publisher=COALESCE(?4, publisher), product=COALESCE(?5, product),
                         version=COALESCE(?6, version), sha256=COALESCE(?7, sha256), service=COALESCE(?8, service), signed=?9, last_seen=?10 WHERE id=?1",
                        params![id, a.name, a.path, a.publisher, a.product, a.version, a.sha256, a.service, a.signed, t],
                    )
                    .map_err(err)?;
                (id, false)
            }
            None => {
                self.conn
                    .execute(
                        "INSERT INTO apps(key, kind, name, path, publisher, product, version, sha256, service, signed, first_seen, last_seen)
                         VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?11)",
                        params![a.key, a.kind, a.name, a.path, a.publisher, a.product, a.version, a.sha256, a.service, a.signed, t],
                    )
                    .map_err(err)?;
                (self.conn.last_insert_rowid(), true)
            }
        };
        if let (Some(path), Some(sha)) = (&a.path, &a.sha256) {
            self.conn
                .execute(
                    "INSERT OR IGNORE INTO images(app, path, sha256, version, publisher, signed, first_seen) VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7)",
                    params![id, path, sha, a.version, a.publisher, a.signed, t],
                )
                .map_err(err)?;
        }
        self.apps.insert(a.key.clone(), id);
        Ok((id, new))
    }

    /// The app a record names, without touching what is stored about it.
    pub fn known_app(&self, a: &AppRecord) -> Result<Option<i64>, String> {
        self.conn.query_row("SELECT id FROM apps WHERE key=?1", [&a.key], |r| r.get(0)).optional().map_err(err)
    }

    /// After addresses and names were removed (NET-92).
    pub fn forget_hosts_and_names(&mut self) {
        self.hosts.clear();
        self.names.clear();
    }

    /// Forgets the cached app ids (after an identity changed).
    pub fn forget_app(&mut self, key: &str) {
        self.apps.remove(key);
    }

    fn host(&mut self, ip: IpAddr) -> Result<i64, String> {
        if let Some(&id) = self.hosts.get(&ip) {
            return Ok(id);
        }
        let s = ip.to_string();
        self.conn.execute("INSERT OR IGNORE INTO hosts(ip) VALUES(?1)", [&s]).map_err(err)?;
        let id: i64 = self.conn.query_row("SELECT id FROM hosts WHERE ip=?1", [&s], |r| r.get(0)).map_err(err)?;
        self.hosts.insert(ip, id);
        Ok(id)
    }

    fn name(&mut self, name: &Arc<str>) -> Result<i64, String> {
        if let Some(&id) = self.names.get(name) {
            return Ok(id);
        }
        self.conn.execute("INSERT OR IGNORE INTO names(name) VALUES(?1)", [name.as_ref()]).map_err(err)?;
        let id: i64 = self.conn.query_row("SELECT id FROM names WHERE name=?1", [name.as_ref()], |r| r.get(0)).map_err(err)?;
        self.names.insert(name.clone(), id);
        Ok(id)
    }

    /// Writes drained rows: fine tier (loopback excluded), roll-ups and
    /// daily hosts, in one transaction.
    #[cfg(test)]
    pub fn write(&mut self, rows: &[RowIn], days: &mut LocalDays) -> Result<(), String> {
        self.write_batch(rows, &[], days)
    }

    /// Writes connection and DNS lookup rows in one transaction.
    pub fn write_batch(&mut self, rows: &[RowIn], lookups: &[LookupIn], days: &mut LocalDays) -> Result<(), String> {
        if rows.is_empty() && lookups.is_empty() {
            return Ok(());
        }
        self.conn.execute_batch("BEGIN").map_err(err)?;
        let r = self.write_inner(rows, days)
            .and_then(|()| self.write_lookups(lookups))
            .and_then(|()| self.conn.execute_batch("COMMIT").map_err(err));
        match r {
            Ok(()) => Ok(()),
            Err(e) => {
                let _ = self.conn.execute_batch("ROLLBACK");
                // Cached ids may name rows that were rolled back.
                self.hosts.clear();
                self.names.clear();
                Err(e)
            }
        }
    }

    fn write_lookups(&mut self, rows: &[LookupIn]) -> Result<(), String> {
        for r in rows {
            let name = self.name(&r.name)?;
            self.conn.prepare_cached(
                "INSERT INTO lookups(t, app, name, qtype, outcome, count, first, last) VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)
                 ON CONFLICT(t, app, name, qtype, outcome) DO UPDATE SET
                 count=count+excluded.count, first=MIN(first,excluded.first), last=MAX(last,excluded.last)",
            ).map_err(err)?.execute(params![r.t, r.app, name, r.qtype, r.outcome as i64, r.count as i64, r.first, r.last]).map_err(err)?;
        }
        Ok(())
    }

    fn write_inner(&mut self, rows: &[RowIn], days: &mut LocalDays) -> Result<(), String> {
        let mut rollup: HashMap<(usize, i64, i64, i64), (u64, u64)> = HashMap::new();
        let mut day_hosts: HashMap<(i64, i64, i64), (i64, u64, u64)> = HashMap::new();
        for r in rows {
            let iface = r.iface as i64;
            let day = days.day(r.t);
            for (tier, key) in [(0usize, r.t.div_euclid(60) * 60), (1, r.t.div_euclid(3600) * 3600), (2, day), (3, day / 100)] {
                let e = rollup.entry((tier, key, r.app, iface)).or_default();
                e.0 += r.rx;
                e.1 += r.tx;
            }
            if r.iface == IfClass::Loopback {
                continue;
            }
            let host = self.host(r.remote)?;
            let name = match &r.dns {
                Some(n) => Some(self.name(n)?),
                None => None,
            };
            self.conn
                .prepare_cached("INSERT INTO fine(t, app, host, port, proto, iface, rx, tx, name, dns_match) VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)")
                .map_err(err)?
                .execute(params![r.t, r.app, host, r.port, r.proto, iface, r.rx as i64, r.tx as i64, name, r.dns_match])
                .map_err(err)?;
            let e = day_hosts.entry((day, r.app, host)).or_insert((0, 0, 0));
            if e.0 == 0 {
                e.0 = name.unwrap_or(0);
            }
            e.1 += r.rx;
            e.2 += r.tx;
        }
        for ((tier, key, app, iface), (rx, tx)) in rollup {
            let sql = format!("INSERT INTO {}(t, app, iface, rx, tx) VALUES(?1, ?2, ?3, ?4, ?5) ON CONFLICT(t, app, iface) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx", TIERS[tier]);
            self.conn.prepare_cached(&sql).map_err(err)?.execute(params![key, app, iface, rx as i64, tx as i64]).map_err(err)?;
        }
        for ((day, app, host), (name, rx, tx)) in day_hosts {
            self.conn
                .prepare_cached(
                    "INSERT INTO day_hosts(t, app, host, name, rx, tx) VALUES(?1, ?2, ?3, ?4, ?5, ?6)
                     ON CONFLICT(t, app, host) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx,
                     name=CASE WHEN name=0 THEN excluded.name ELSE name END",
                )
                .map_err(err)?
                .execute(params![day, app, host, name, rx as i64, tx as i64])
                .map_err(err)?;
        }
        Ok(())
    }

    /// Adds bytes without a connection (vEthernet guests) to the minute, hour,
    /// day and month tiers.
    pub fn write_totals(&mut self, t: i64, app: i64, iface: IfClass, rx: u64, tx: u64, days: &mut LocalDays) -> Result<(), String> {
        let day = days.day(t);
        self.conn.execute_batch("BEGIN").map_err(err)?;
        let r = (|| {
            for (tier, key) in TIERS.iter().zip([t.div_euclid(60) * 60, t.div_euclid(3600) * 3600, day, day / 100]) {
                let sql = format!("INSERT INTO {tier}(t, app, iface, rx, tx) VALUES(?1, ?2, ?3, ?4, ?5) ON CONFLICT(t, app, iface) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx");
                self.conn.prepare_cached(&sql).map_err(err)?.execute(params![key, app, iface as i64, rx as i64, tx as i64]).map_err(err)?;
            }
            Ok::<(), String>(())
        })();
        match r {
            Ok(()) => self.conn.execute_batch("COMMIT").map_err(err),
            Err(e) => {
                let _ = self.conn.execute_batch("ROLLBACK");
                Err(e)
            }
        }
    }

    pub fn add_gap(&self, start: i64, end: i64, reason: &str) -> Result<(), String> {
        if end <= start {
            return Ok(());
        }
        self.conn.execute("INSERT INTO gaps(start, end, reason) VALUES(?1, ?2, ?3)", params![start, end, reason]).map_err(err)?;
        Ok(())
    }

    pub fn write_adapters(&mut self, deltas: &[AdapterDelta], days: &mut LocalDays) -> Result<(), String> {
        self.conn.execute_batch("BEGIN").map_err(err)?;
        let r = (|| {
            for a in deltas {
                let class = a.class as i64;
                self.conn
                    .prepare_cached("INSERT INTO adapters(t, luid, alias, class, rx, tx) VALUES(?1, ?2, ?3, ?4, ?5, ?6) ON CONFLICT(t, luid) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx")
                    .map_err(err)?
                    .execute(params![a.t.div_euclid(60) * 60, a.luid as i64, a.alias, class, a.rx as i64, a.tx as i64])
                    .map_err(err)?;
                self.conn
                    .prepare_cached("INSERT INTO adapters_day(t, luid, alias, class, rx, tx) VALUES(?1, ?2, ?3, ?4, ?5, ?6) ON CONFLICT(t, luid) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx, alias=excluded.alias")
                    .map_err(err)?
                    .execute(params![days.day(a.t), a.luid as i64, a.alias, class, a.rx as i64, a.tx as i64])
                    .map_err(err)?;
            }
            Ok::<(), String>(())
        })();
        match r {
            Ok(()) => self.conn.execute_batch("COMMIT").map_err(err),
            Err(e) => {
                let _ = self.conn.execute_batch("ROLLBACK");
                Err(e)
            }
        }
    }

    /// Bytes in use (pages not on the free list).
    pub fn used_bytes(&self) -> i64 {
        let q = |sql: &str| self.conn.query_row(sql, [], |r| r.get::<_, i64>(0)).unwrap_or(0);
        (q("PRAGMA page_count") - q("PRAGMA freelist_count")) * q("PRAGMA page_size")
    }

    fn delete_fine_before(&self, t: i64) -> Result<usize, String> {
        let max: Option<i64> = self.conn.query_row("SELECT MAX(id) FROM fine WHERE t < ?1", [t], |r| r.get(0)).map_err(err)?;
        let Some(max) = max else { return Ok(0) };
        let n = self.conn.execute("DELETE FROM fine WHERE t < ?1", [t]).map_err(err)?;
        let prev: i64 = self.meta("deleted_through").and_then(|v| v.parse().ok()).unwrap_or(0);
        self.set_meta("deleted_through", &prev.max(max).to_string())?;
        Ok(n)
    }

    /// Folds each finished day's hosts beyond the top N per app into host 0.
    fn compact_day_hosts(&self, today: i64, top: i64) -> Result<(), String> {
        let done: i64 = self.meta("hosts_compacted_through").and_then(|v| v.parse().ok()).unwrap_or(0);
        let days: Vec<i64> = {
            let mut st = self.conn.prepare("SELECT DISTINCT t FROM day_hosts WHERE t > ?1 AND t < ?2 ORDER BY t").map_err(err)?;
            let rows = st.query_map([done, today], |r| r.get(0)).map_err(err)?;
            rows.collect::<Result<_, _>>().map_err(err)?
        };
        for d in days {
            self.conn
                .execute_batch(&format!(
                    "CREATE TEMP TABLE IF NOT EXISTS fold(app INTEGER, host INTEGER);
                     DELETE FROM fold;
                     INSERT INTO fold SELECT app, host FROM (
                       SELECT app, host, ROW_NUMBER() OVER (PARTITION BY app ORDER BY rx + tx DESC, host) AS n
                       FROM day_hosts WHERE t = {d} AND host != 0) WHERE n > {top};
                     INSERT INTO day_hosts(t, app, host, name, rx, tx)
                       SELECT {d}, h.app, 0, 0, SUM(h.rx), SUM(h.tx) FROM day_hosts h JOIN fold f ON f.app = h.app AND f.host = h.host
                       WHERE h.t = {d} GROUP BY h.app
                       ON CONFLICT(t, app, host) DO UPDATE SET rx=rx+excluded.rx, tx=tx+excluded.tx;
                     DELETE FROM day_hosts WHERE t = {d} AND EXISTS (SELECT 1 FROM fold f WHERE f.app = day_hosts.app AND f.host = day_hosts.host);"
                ))
                .map_err(err)?;
            self.set_meta("hosts_compacted_through", &d.to_string())?;
        }
        Ok(())
    }

    /// Applies tier expiry, compacts finished days' hosts and enforces the
    /// size cap (oldest fine rows first, then the oldest roll-ups; the month
    /// tier is never trimmed). Returns rows removed from the fine tier.
    pub fn retain(&self, ret: &Retention, now: i64, days: &mut LocalDays) -> Result<usize, String> {
        let today = days.day(now);
        let today_n = timeutil::days_of_key(today);
        self.compact_day_hosts(today, ret.top_hosts_per_app)?;
        let mut removed = self.delete_fine_before(now - ret.fine_days * 86_400)?;
        let x = |sql: &str, v: i64| self.conn.execute(sql, [v]).map_err(err);
        x("DELETE FROM minute WHERE t < ?1", now - ret.minute_hours * 3600)?;
        x("DELETE FROM adapters WHERE t < ?1", now - ret.minute_hours * 3600)?;
        x("DELETE FROM hour WHERE t < ?1", now - ret.hour_days * 86_400)?;
        x("DELETE FROM day WHERE t < ?1", timeutil::day_key(today_n - ret.day_days))?;
        x("DELETE FROM adapters_day WHERE t < ?1", timeutil::day_key(today_n - ret.day_days))?;
        x("DELETE FROM day_hosts WHERE t < ?1", timeutil::day_key(today_n - ret.top_hosts_days))?;
        x("DELETE FROM lookups WHERE t < ?1", (now - ret.top_hosts_days * 86_400).div_euclid(60) * 60)?;
        x("DELETE FROM gaps WHERE end < ?1", now - ret.day_days * 86_400)?;
        let cap = ret.size_cap_mb.max(16) * 1024 * 1024;
        // Trim in steps of one twentieth of what is left of the oldest tier.
        let mut guard = 0;
        while self.used_bytes() > cap && guard < 200 {
            guard += 1;
            let span = |table: &str| -> Option<(i64, i64)> { self.conn.query_row(&format!("SELECT MIN(t), MAX(t) FROM {table}"), [], |r| Ok((r.get::<_, Option<i64>>(0)?, r.get::<_, Option<i64>>(1)?))).ok().and_then(|(a, b)| Some((a?, b?.min(now)))) }; // NET-78: seconds ahead of the clock don't widen a step
            if let Some((lo, hi)) = span("fine") {
                let cut = lo + ((hi - lo) / 20).max(1);
                removed += self.delete_fine_before(cut)?;
                continue;
            }
            let mut trimmed = false;
            for table in ["minute", "hour", "lookups", "day_hosts", "day"] {
                if let Some((lo, hi)) = span(table) {
                    let cut = if lo == hi { hi + 1 } else { lo + ((hi - lo) / 20).max(1) };
                    x(&format!("DELETE FROM {table} WHERE t < ?1"), cut)?;
                    trimmed = true;
                    break;
                }
            }
            if !trimmed {
                break;
            }
        }
        self.conn.execute_batch("PRAGMA incremental_vacuum;").map_err(err)?;
        Ok(removed)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_db(name: &str) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!("pathweft-network-test-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir.join("network.db")
    }

    fn row(t: i64, app: i64, ip: &str, iface: IfClass, rx: u64, tx: u64, dns: Option<&str>) -> RowIn {
        RowIn { t, app, remote: ip.parse().unwrap(), port: 443, proto: 6, iface, rx, tx, dns: dns.map(Into::into), dns_match: dns.map(|_| 1).unwrap_or(0) }
    }

    fn app(key: &str) -> AppRecord {
        AppRecord { key: key.into(), kind: "app".into(), name: key.into(), ..Default::default() }
    }

    #[test]
    fn lookup_upsert_combines_counts_and_extends_the_span() {
        let mut s = Store::open(Path::new(":memory:")).unwrap();
        let (a, _) = s.app(&app("name:example.exe"), 60).unwrap();
        let mut row = LookupIn { t: 60, app: a, name: "example.com".into(), qtype: 1,
            outcome: LookupOutcome::NxDomain, count: 2, first: 63, last: 67 };
        let mut days = LocalDays::default();
        s.write_batch(&[], std::slice::from_ref(&row), &mut days).unwrap();
        row.first = 61;
        row.last = 69;
        row.count = 3;
        s.write_batch(&[], &[row], &mut days).unwrap();
        let values: (i64, i64, i64) = s.conn.query_row("SELECT count, first, last FROM lookups", [], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).unwrap();
        assert_eq!(values, (5, 61, 69));
    }

    #[test]
    fn lookup_retention_expires_old_minutes() {
        let mut s = Store::open(Path::new(":memory:")).unwrap();
        let mut days = LocalDays::default();
        let now = 1_796_205_600;
        let (a, _) = s.app(&app("name:example.exe"), now).unwrap();
        let rows = [now - 91 * 86_400, now - 60].map(|t| LookupIn { t, app: a, name: "example.com".into(),
            qtype: 1, outcome: LookupOutcome::Empty, count: 1, first: t, last: t });
        s.write_batch(&[], &rows, &mut days).unwrap();
        s.retain(&Retention::default(), now, &mut days).unwrap();
        let span: (i64, i64) = s.conn.query_row("SELECT COUNT(*), MIN(t) FROM lookups", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!(span, (1, now - 60));
    }

    #[test]
    fn writes_fine_rows_and_rollups_without_loopback_in_fine() {
        let p = temp_db("write");
        let mut s = Store::open(&p).unwrap();
        let mut days = LocalDays::default();
        let (a, new) = s.app(&app("path:c:\\a.exe"), 100).unwrap();
        assert!(new);
        assert_eq!(s.app(&app("path:c:\\a.exe"), 101).unwrap(), (a, false));
        let t = 1_796_205_601;
        s.write(
            &[
                row(t, a, "1.1.1.1", IfClass::Physical, 100, 10, Some("one.one.one.one")),
                row(t + 1, a, "1.1.1.1", IfClass::Physical, 50, 5, None),
                row(t + 1, a, "127.0.0.1", IfClass::Loopback, 7, 7, None),
            ],
            &mut days,
        )
        .unwrap();
        let fine: i64 = s.conn.query_row("SELECT COUNT(*) FROM fine", [], |r| r.get(0)).unwrap();
        assert_eq!(fine, 2);
        let (rx, tx): (i64, i64) = s.conn.query_row("SELECT SUM(rx), SUM(tx) FROM minute WHERE iface=0", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!((rx, tx), (150, 15));
        let lo: i64 = s.conn.query_row("SELECT SUM(rx) FROM hour WHERE iface=3", [], |r| r.get(0)).unwrap();
        assert_eq!(lo, 7);
        let months: i64 = s.conn.query_row("SELECT COUNT(*) FROM month", [], |r| r.get(0)).unwrap();
        assert_eq!(months, 2); // physical + loopback
        let named: String = s.conn.query_row("SELECT n.name FROM day_hosts d JOIN names n ON n.id = d.name", [], |r| r.get(0)).unwrap();
        assert_eq!(named, "one.one.one.one");
    }

    #[test]
    fn retention_expires_tiers_and_records_the_deleted_cursor() {
        let p = temp_db("retain");
        let mut s = Store::open(&p).unwrap();
        let mut days = LocalDays::default();
        let (a, _) = s.app(&app("k"), 0).unwrap();
        let now = 1_796_205_601;
        s.write(&[row(now - 20 * 86_400, a, "2.2.2.2", IfClass::Physical, 1, 1, None), row(now - 60, a, "2.2.2.2", IfClass::Physical, 1, 1, None)], &mut days).unwrap();
        let first_id: i64 = s.conn.query_row("SELECT MIN(id) FROM fine", [], |r| r.get(0)).unwrap();
        let removed = s.retain(&Retention::default(), now, &mut days).unwrap();
        assert_eq!(removed, 1);
        assert_eq!(s.meta("deleted_through").unwrap(), first_id.to_string());
        let minutes: i64 = s.conn.query_row("SELECT COUNT(*) FROM minute", [], |r| r.get(0)).unwrap();
        assert_eq!(minutes, 1);
        let hours: i64 = s.conn.query_row("SELECT COUNT(*) FROM hour", [], |r| r.get(0)).unwrap();
        assert_eq!(hours, 2);
        // Ids are never reused after deletion.
        s.write(&[row(now, a, "2.2.2.2", IfClass::Physical, 1, 1, None)], &mut days).unwrap();
        let max: i64 = s.conn.query_row("SELECT MAX(id) FROM fine", [], |r| r.get(0)).unwrap();
        assert_eq!(max, first_id + 2);
    }

    #[test]
    fn finished_days_keep_top_hosts_plus_other() {
        let p = temp_db("hosts");
        let mut s = Store::open(&p).unwrap();
        let mut days = LocalDays::default();
        let (a, _) = s.app(&app("k"), 0).unwrap();
        let now = 1_796_205_601;
        let yesterday = now - 86_400;
        let rows: Vec<RowIn> = (1..=25).map(|i| row(yesterday, a, &format!("10.0.0.{i}"), IfClass::Physical, i as u64 * 10, 0, None)).collect();
        s.write(&rows, &mut days).unwrap();
        s.retain(&Retention::default(), now, &mut days).unwrap();
        let n: i64 = s.conn.query_row("SELECT COUNT(*) FROM day_hosts WHERE host != 0", [], |r| r.get(0)).unwrap();
        assert_eq!(n, 20);
        let other: i64 = s.conn.query_row("SELECT rx FROM day_hosts WHERE host = 0", [], |r| r.get(0)).unwrap();
        assert_eq!(other, (1..=5).map(|i| i * 10).sum::<i64>());
        let total: i64 = s.conn.query_row("SELECT SUM(rx) FROM day_hosts", [], |r| r.get(0)).unwrap();
        assert_eq!(total, (1..=25).map(|i| i * 10).sum::<i64>());
    }

    #[test]
    fn size_cap_trims_the_oldest_fine_rows_first() {
        let p = temp_db("cap");
        let mut s = Store::open(&p).unwrap();
        let mut days = LocalDays::default();
        let (a, _) = s.app(&app("k"), 0).unwrap();
        let now = 1_796_205_601;
        let rows: Vec<RowIn> = (0..400_000).map(|i| row(now - 86_400 + (i % 86_400), a, &format!("10.{}.{}.{}", i % 7, i % 251, i % 13), IfClass::Physical, 1000, 1000, None)).collect();
        s.write(&rows, &mut days).unwrap();
        let before = s.used_bytes();
        assert!(before > 16 * 1024 * 1024, "test data too small: {before}");
        let ret = Retention { size_cap_mb: 16, ..Retention::default() };
        let removed = s.retain(&ret, now, &mut days).unwrap();
        assert!(removed > 0);
        assert!(s.used_bytes() <= 16 * 1024 * 1024);
        let oldest: i64 = s.conn.query_row("SELECT MIN(t) FROM fine", [], |r| r.get(0)).unwrap();
        assert!(oldest > now - 86_400);
        let month: i64 = s.conn.query_row("SELECT SUM(rx) FROM month", [], |r| r.get(0)).unwrap();
        assert_eq!(month, 400_000 * 1000);
    }

    #[test]
    fn rows_with_impossible_times_are_removed_at_open_and_real_ones_stay() {
        let p = temp_db("impossible");
        let mut days = LocalDays::default();
        let now = 1_796_205_601;
        let real: Vec<i64> = {
            let mut s = Store::open(&p).unwrap();
            let (a, _) = s.app(&app("k"), i64::MAX - 1).unwrap();
            s.write(&[row(now, a, "2.2.2.2", IfClass::Physical, 7, 1, None)], &mut days).unwrap();
            let count = |table: &str| s.conn.query_row(&format!("SELECT COUNT(*) FROM {table}"), [], |r| r.get(0)).unwrap();
            let real = ["fine", "minute", "hour", "day", "month", "day_hosts"].map(count).to_vec();
            // As 1.1.217 to 1.1.230 left them; the overflowed day key was negative.
            s.conn.execute_batch(&format!(
                "INSERT INTO fine(t, app, host, port, proto, iface, rx, tx, dns_match) SELECT {far}, app, host, port, proto, iface, 5, 5, 0 FROM fine;
                 INSERT INTO minute VALUES({far} / 60 * 60, {a}, 0, 5, 5); INSERT INTO hour VALUES({far} / 3600 * 3600, {a}, 0, 5, 5);
                 INSERT INTO day VALUES(-2922770226569873, {a}, 0, 5, 5); INSERT INTO month VALUES(-29227702265698, {a}, 0, 5, 5);
                 INSERT INTO day_hosts VALUES(-2922770226569873, {a}, 1, 0, 5, 5);", far = i64::MAX - 1)).unwrap();
            real
        };
        let s = Store::open(&p).unwrap();
        let count = |table: &str| s.conn.query_row(&format!("SELECT COUNT(*) FROM {table}"), [], |r| r.get::<_, i64>(0)).unwrap();
        assert_eq!(["fine", "minute", "hour", "day", "month", "day_hosts"].map(count).to_vec(), real);
        let (t, rx): (i64, i64) = s.conn.query_row("SELECT MAX(t), SUM(rx) FROM fine", [], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!((t, rx), (now, 7));
        let seen: i64 = s.conn.query_row("SELECT MAX(last_seen) FROM apps", [], |r| r.get(0)).unwrap();
        assert!(seen <= timeutil::now_unix());
    }

    #[test]
    fn rows_keep_their_ids_after_the_caches_drop_them() {
        let mut s = Store::open(Path::new(":memory:")).unwrap();
        let mut days = LocalDays::default();
        let t = 1_796_205_601;
        s.set_now(0);
        let (a, _) = s.app(&app("path:c:\\a.exe"), t).unwrap();
        let rows = |t: i64, a: i64| vec![row(t, a, "1.1.1.1", IfClass::Physical, 1, 1, Some("one.one.one.one")), row(t, a, "2.2.2.2", IfClass::Physical, 2, 2, Some("two.example"))];
        let ids = |s: &Store, t: i64| -> Vec<(i64, i64, Option<i64>)> {
            let mut st = s.conn.prepare("SELECT app, host, name FROM fine WHERE t=?1 ORDER BY host").unwrap();
            st.query_map([t], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?))).unwrap().collect::<Result<_, _>>().unwrap()
        };
        s.write(&rows(t, a), &mut days).unwrap();
        // A day later nothing was used: idle eviction empties every cache.
        s.set_now(86_400 + 1);
        assert_eq!(s.evict_idle(86_400), 5);
        assert_eq!(s.cache_sizes(), (0, 0, 0));
        let (a2, new) = s.app(&app("path:c:\\a.exe"), t + 1).unwrap();
        assert_eq!((a2, new), (a, false));
        s.write(&rows(t + 1, a2), &mut days).unwrap();
        assert_eq!(ids(&s, t), ids(&s, t + 1));
        assert_eq!(s.cache_sizes(), (2, 2, 1));
        // Over the count cap the least recently used host goes; it comes back with its id.
        let first: i64 = s.conn.query_row("SELECT id FROM hosts WHERE ip='1.1.1.1'", [], |r| r.get(0)).unwrap();
        s.set_now(90_000);
        let many: Vec<RowIn> = (0..HOSTS_CACHED).map(|i| row(t + 2, a, &format!("10.{}.{}.{}", i / 65_536, (i / 256) % 256, i % 256), IfClass::Physical, 1, 1, None)).collect();
        s.write(&many, &mut days).unwrap();
        assert!(s.cache_sizes().0 <= HOSTS_CACHED);
        assert!(!s.hosts.contains(&"1.1.1.1".parse::<IpAddr>().unwrap()));
        s.write(&rows(t + 3, a), &mut days).unwrap();
        assert_eq!(ids(&s, t + 3), ids(&s, t));
        assert_eq!(ids(&s, t + 3)[0].1, first);
    }

    /// NET-75: heap bytes per cached entry, measured with the test allocator.
    /// Run alone: cargo test -- --ignored --test-threads=1 --nocapture
    #[test]
    #[ignore]
    fn measure_bytes_per_cached_entry() {
        use crate::collector::Source;
        use crate::heap_count::held;
        let n = 1_000usize;
        let per = |before: isize| (held() - before) as f64 / n as f64;

        let b = held();
        let mut hosts: Lru<IpAddr, i64> = Lru::new(10 * n);
        for i in 0..n {
            hosts.insert(IpAddr::from([10, (i / 65_536) as u8, (i / 256 % 256) as u8, (i % 256) as u8]), i as i64);
        }
        let host = per(b);

        let b = held();
        let mut names: Lru<Arc<str>, i64> = Lru::new(10 * n);
        for i in 0..n {
            names.insert(format!("edge-{i}.dual-region.cdn.example.net").into(), i as i64);
        }
        let name = per(b);

        let b = held();
        let mut apps: Lru<String, i64> = Lru::new(10 * n);
        for i in 0..n {
            apps.insert(format!("signed:microsoft corporation|microsoft windows operating system|app{i}.exe"), i as i64);
        }
        let app = per(b);

        let b = held();
        let mut sources: Lru<Source, (i64, std::time::Instant)> = Lru::new(10 * n);
        for i in 0..n {
            sources.insert(Source::Image { path: format!("C:\\Program Files\\Vendor\\Product {i}\\bin\\product{i}.exe").into(), service: None }, (i as i64, std::time::Instant::now()));
        }
        let source = per(b);

        let b = held();
        let mut images: Lru<String, (u64, Option<std::time::SystemTime>, crate::identity::ImageInfo)> = Lru::new(10 * n);
        for i in 0..n {
            let info = crate::identity::ImageInfo {
                publisher: Some("Microsoft Corporation".into()),
                product: Some("Microsoft Windows Operating System".into()),
                company: Some("Microsoft Corporation".into()),
                description: Some(format!("Product {i} background service host")),
                version: Some("10.0.26300.1000".into()),
                sha256: Some("0123456789abcdef".repeat(4)),
            };
            images.insert(format!("c:\\program files\\vendor\\product {i}\\bin\\product{i}.exe"), (1, None, info));
        }
        let image = per(b);
        println!("bytes per entry: store_hosts {host:.0}, store_names {name:.0}, store_apps {app:.0}, writer_sources {source:.0}, identities {image:.0}");
        // The live service on 2026-12-17 held 1,109 hosts, 550 names, 288 apps, 295 sources, 273 identities.
        let live = 1_109.0 * host + 550.0 * name + 288.0 * app + 295.0 * source + 273.0 * image;
        println!("the live map sizes of 2026-12-17 cost {:.0} KiB", live / 1024.0);
        assert!(host < 200.0 && name < 300.0 && app < 400.0 && source < 400.0 && image < 1_500.0);
        drop((hosts, names, apps, sources, images));
    }

    /// NET-75: SQLite's page cache per connection, unbounded (SQLite's default) and bounded.
    /// Run alone (sqlite3_memory_used is process-wide): cargo test -- --ignored --test-threads=1 --nocapture
    #[test]
    #[ignore]
    fn measure_sqlite_page_cache_per_connection() {
        let p = temp_db("pagecache");
        {
            let mut s = Store::open(&p).unwrap();
            let mut days = LocalDays::default();
            let (a, _) = s.app(&app("k"), 0).unwrap();
            let now = 1_796_205_601;
            for chunk in 0..6 {
                let rows: Vec<RowIn> = (0..100_000).map(|i| row(now - 86_400 + (chunk * 100_000 + i) % 86_400, a, &format!("10.{}.{}.{}", i % 7, i % 251, i % 13), IfClass::Physical, 1000, 1000, None)).collect();
                s.write(&rows, &mut days).unwrap();
            }
        }
        let size = std::fs::metadata(&p).unwrap().len() + std::fs::metadata(p.with_extension("db-wal")).map(|m| m.len()).unwrap_or(0);
        let read_all = |c: &Connection| {
            let _: i64 = c.query_row("SELECT SUM(rx) FROM fine", [], |r| r.get(0)).unwrap();
            let _: i64 = c.query_row("SELECT COUNT(*) FROM fine WHERE t > 0", [], |r| r.get(0)).unwrap();
        };
        let measure = |c: Connection| {
            let before = sqlite_memory().0;
            read_all(&c);
            let grew = sqlite_memory().0 - before;
            drop(c);
            grew
        };
        let unbounded = measure(Connection::open_with_flags(&p, OpenFlags::SQLITE_OPEN_READ_ONLY).unwrap());
        let bounded = measure(open_read(&p).unwrap());
        println!("store {:.1} MiB; a reader's SQLite heap after reading it: default cache {:.0} KiB, bounded ({PAGE_CACHE_KIB} KiB) {:.0} KiB", size as f64 / 1_048_576.0, unbounded as f64 / 1024.0, bounded as f64 / 1024.0);
        assert!(unbounded > 1_500 * 1024, "the default cache should fill to about 2 MB: {unbounded}");
        assert!(bounded < (PAGE_CACHE_KIB + 256) * 1024, "bounded: {bounded}");
    }
}
