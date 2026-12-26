//! Archive contents (SPEC IDX-22..25): which archives to list, the listings
//! the user's worker sends, and the store queries search them in.
//!
//! The service never opens an archive. Listings arrive in batches under a
//! lease and are kept packed in SQLite; a committed listing replaces the
//! previous one in one transaction. For searching each listing also has an
//! image (`store::image`), made right after; until then it is read from the
//! packed entries. Queries read listings through connections of their own and
//! keep only those of the branch they are limited to (`Mem`).
//!
//! Locks, in the order they are taken: `changes` (every change to published
//! entries), `leases`, `conn`. A query holds `mem` and may take `conn`, so
//! `mem` is only locked for writing while `conn` is free, except to read the
//! list of archives, which takes `conn` itself.

use crate::content::{self, below, extension, fold, normalize, now, same, under};
use crate::log::{info, warning};
use crate::config::FolderRoot;
use crate::scan::Impersonation;
use crate::state::{Kind, Service, Slot};
use pathweft_index::ffi::{wide, GetDriveTypeW, Handle, DRIVE_FIXED, DRIVE_REMOVABLE};
use pathweft_index::protocol::{ArchiveCommit, ArchiveEntry, ContentScope, Stamp};
use pathweft_index::query::ArchiveInfo;
use rusqlite::{params, Connection, OptionalExtension, Transaction};
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use std::hash::{BuildHasher, Hasher};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock, RwLockReadGuard};
use std::time::{Duration, Instant};

mod entries;
mod memory;
mod search;

use entries::{check, pack, Sum};
use memory::{build, Cache, Mem, Place};
use search::{drop_images, items, put_image};

const PENDING: i64 = 0;
const CURRENT: i64 = 1;
const STALE: i64 = 2;
const ONLINE_ONLY: i64 = 3;
const UNAVAILABLE: i64 = 4;

const LEASE: Duration = Duration::from_secs(600);
const RECONCILE: Duration = Duration::from_secs(60);
/// Shortest time between reconciles that a search asks for.
const MISPLACED: Duration = Duration::from_secs(5);
/// An archive in use by another program is handed out again after this.
const BUSY_SECS: u64 = 3600;
/// So is one whose listing did not match the name index, unless the index
/// sees it change first: one such file must not hold up those behind it.
const STALE_SECS: u64 = 600;
const FILETIME_SEC: u64 = 10_000_000;

pub const MAX_ENTRIES: u64 = 200_000;
pub const MAX_PATH_BYTES: u64 = 64 << 20;
pub const MAX_BATCH: usize = 5_000;
pub const MAX_PATH_CHARS: usize = 32_767;
/// Entries per stored row: a hit's details cost decoding one row.
const ROW: usize = 512;
pub const EXTENSIONS: [&str; 6] = ["zip", "7z", "rar", "cbz", "cb7", "cbr"];
/// OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS: reading would fetch the file.
const ONLINE_ATTRS: u32 = 0x1000 | 0x4_0000 | 0x40_0000;

const SCHEMA: &str = "
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value);
CREATE TABLE IF NOT EXISTS scopes(path TEXT PRIMARY KEY, added INT NOT NULL, reconciled INT NOT NULL DEFAULT 0, error TEXT, paused INT NOT NULL DEFAULT 0);
CREATE TABLE IF NOT EXISTS archives(
    id INTEGER PRIMARY KEY,
    path TEXT NOT NULL,
    key TEXT NOT NULL UNIQUE,        -- case-folded path
    size INT NOT NULL,
    modified INT NOT NULL,
    state INT NOT NULL,
    cloud INT NOT NULL DEFAULT 0,    -- on a folder root: reading may download
    paused INT NOT NULL DEFAULT 0,
    retry INT NOT NULL DEFAULT 0,    -- not handed out before this FILETIME
    outcome TEXT,                    -- of the listing below; NULL: never listed
    lsize INT NOT NULL DEFAULT 0,    -- stamp the listing was read at (-1: it changed meanwhile)
    lmodified INT NOT NULL DEFAULT 0,
    entries INT NOT NULL DEFAULT 0,
    skipped INT NOT NULL DEFAULT 0,
    error TEXT,
    indexed INT NOT NULL DEFAULT 0,
    version INT NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS archives_state ON archives(state);
-- Entries, packed; `first` is the number of the first. A listing in progress has the negative archive id.
CREATE TABLE IF NOT EXISTS rows(archive INT NOT NULL, first INT NOT NULL, data BLOB NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS rows_at ON rows(archive, first);
-- BLAKE2sp checksums (CRC32s are in the images).
CREATE TABLE IF NOT EXISTS blake(value BLOB NOT NULL, archive INT NOT NULL, entry INT NOT NULL);
CREATE INDEX IF NOT EXISTS blake_value ON blake(value);
CREATE INDEX IF NOT EXISTS blake_archive ON blake(archive);
-- For searching (`store::image`): the lowercase names alone, and the rest. A listing without them is read from `rows`.
CREATE TABLE IF NOT EXISTS image_names(archive INTEGER PRIMARY KEY, data BLOB NOT NULL);
CREATE TABLE IF NOT EXISTS image_entries(archive INTEGER PRIMARY KEY, data BLOB NOT NULL);
INSERT OR IGNORE INTO meta(key, value) VALUES('schema', 1);
";

fn db(e: rusqlite::Error) -> String {
    format!("archive index: {e}")
}

fn state_name(s: i64) -> &'static str {
    match s {
        PENDING => "pending",
        CURRENT => "current",
        STALE => "stale",
        ONLINE_ONLY => "online_only",
        _ => "unavailable",
    }
}

/// Whether a file of this name is an archive to list: a known extension, or
/// the first volume of a set (IDX-22).
pub fn is_archive(name: &str) -> bool {
    let Some(dot) = name.rfind('.') else { return false };
    let (stem, ext) = (&name[..dot], &name[dot + 1..]);
    if ext == "001" {
        let e = stem.rfind('.').map_or("", |i| &stem[i + 1..]);
        return e.eq_ignore_ascii_case("zip") || e.eq_ignore_ascii_case("7z");
    }
    if ext.eq_ignore_ascii_case("rar") {
        if let Some(part) = stem.rfind('.').and_then(|i| stem.get(i + 1..)).filter(|p| p.len() > 4 && p.is_char_boundary(4) && p[..4].eq_ignore_ascii_case("part")) {
            let digits = &part[4..];
            if digits.bytes().all(|b| b.is_ascii_digit()) {
                return digits.trim_start_matches('0') == "1";
            }
        }
    }
    EXTENSIONS.iter().any(|e| ext.eq_ignore_ascii_case(e))
}

// ---------------------------------------------------------------- the store on disk

struct Lease {
    token: String,
    until: Instant,
    listing: Option<Listing>,
}

/// A listing in progress.
struct Listing {
    version: u32,
    read: Stamp,
    seq: u32,
    entries: u64,
    bytes: u64,
}

struct Row {
    id: i64,
    path: String,
    size: u64,
    modified: u64,
    state: i64,
    listed: bool,
    at: (i64, i64),
    entries: u64,
}

/// An archive as the name index has it.
#[derive(Debug, Clone, PartialEq)]
pub struct Found {
    pub path: String,
    pub size: u64,
    pub modified: u64,
    pub attrs: u32,
    pub place: Place,
    pub cloud: bool,
}

pub struct ArchiveStore {
    changes: Mutex<()>,
    leases: Mutex<HashMap<i64, Lease>>,
    conn: Mutex<Connection>,
    mem: RwLock<Mem>,
    cache: Arc<Mutex<Cache>>,
    /// Listings a search could not read.
    damaged: Mutex<Vec<i64>>,
    file: Option<PathBuf>,
    loaded: AtomicBool,
}

/// The state an archive has by its listing and what the name index shows.
fn state_of(r: Option<&Row>, size: u64, modified: u64, attrs: u32) -> i64 {
    match r {
        _ if attrs & ONLINE_ATTRS != 0 => ONLINE_ONLY,
        Some(r) if r.listed && r.at == (size as i64, modified as i64) => CURRENT,
        Some(r) if r.entries > 0 => STALE,
        _ => PENDING,
    }
}

fn lock<T>(m: &Mutex<T>) -> MutexGuard<'_, T> {
    m.lock().unwrap_or_else(PoisonError::into_inner)
}

fn token() -> String {
    // Each `RandomState` is keyed from the system's random source.
    let half = || std::collections::hash_map::RandomState::new().build_hasher().finish();
    format!("{:016x}{:016x}", half(), half())
}

fn ended(id: i64) -> String {
    format!("the lease on archive {id} has ended")
}

/// Opens the store in `dir` (IDX-25). A database that cannot be read is set
/// aside and started again: the worker can send everything in it once more.
pub fn open_dir(dir: &Path, protect: bool) -> Result<ArchiveStore, String> {
    content::prepare_dir(dir, protect)?;
    let file = dir.join("archives.db");
    match ArchiveStore::open(Some(&file)) {
        Ok(s) => Ok(s),
        Err(e) => {
            warning!("{e}; setting {} aside and starting a new one", file.display());
            for suffix in ["", "-wal", "-shm"] {
                let mut from = file.clone().into_os_string();
                from.push(suffix);
                let mut to = dir.join("damaged.db").into_os_string();
                to.push(suffix);
                let _ = std::fs::remove_file(&to);
                if Path::new(&from).exists() {
                    std::fs::rename(&from, &to).map_err(|e| format!("archive index: {e}"))?;
                }
            }
            ArchiveStore::open(Some(&file))
        }
    }
}

/// The archives for a worker of version ?1: those not listed as they are now, and
/// those an older worker could not read or not wholly.
const WANTED: &str = "paused = 0 AND (state IN (0, 2) OR (state = 1 AND outcome IN ('partial', 'unreadable') AND version < ?1))";

/// The stamp of a listing from its columns `lsize` and `lmodified`.
fn listed_at(size: i64, modified: i64) -> Option<Stamp> {
    Some(Stamp { size: size.try_into().ok()?, modified: modified.try_into().ok()? })
}

impl ArchiveStore {
    /// `None`: in memory (tests).
    pub fn open(file: Option<&Path>) -> Result<ArchiveStore, String> {
        let conn = match file {
            Some(f) => Connection::open(f),
            None => Connection::open_in_memory(),
        }
        .map_err(db)?;
        let _: String = conn.query_row("PRAGMA journal_mode=WAL", [], |r| r.get(0)).map_err(db)?;
        conn.execute_batch("PRAGMA synchronous=NORMAL; PRAGMA cache_size=-4000;").map_err(db)?;
        conn.execute_batch(SCHEMA).map_err(db)?;
        // Listings of workers the service did not hear from again.
        conn.execute_batch("DELETE FROM rows WHERE archive < 0; DELETE FROM blake WHERE archive < 0;").map_err(db)?;
        conn.prepare("SELECT id, path, key, size, modified, state, cloud, paused, retry, outcome, lsize, lmodified, entries, skipped, error, indexed, version FROM archives LIMIT 1").map_err(db)?;
        let cache = Arc::new(Mutex::new(Cache::new(memory::LIMIT)));
        Ok(ArchiveStore {
            changes: Mutex::new(()),
            leases: Mutex::new(HashMap::new()),
            conn: Mutex::new(conn),
            mem: RwLock::new(Mem::new(cache.clone())),
            cache,
            damaged: Mutex::new(Vec::new()),
            file: file.map(Path::to_path_buf),
            loaded: AtomicBool::new(false),
        })
    }

    pub fn mem(&self) -> RwLockReadGuard<'_, Mem> {
        self.mem.read().unwrap_or_else(PoisonError::into_inner)
    }

    fn change_mem(&self, f: impl FnOnce(&mut Mem)) {
        f(&mut self.mem.write().unwrap_or_else(PoisonError::into_inner));
    }

    /// `mem` with the list of archives, for a search in them.
    pub fn searchable(&self) -> Result<RwLockReadGuard<'_, Mem>, String> {
        loop {
            let m = self.mem();
            *lock(&m.used) = Instant::now();
            if m.list.is_some() {
                return Ok(m);
            }
            drop(m);
            let mut m = self.mem.write().unwrap_or_else(PoisonError::into_inner);
            if m.list.is_none() {
                m.list = Some(self.list()?);
            }
        }
    }

    fn list(&self) -> Result<Vec<ArchiveInfo>, String> {
        let conn = lock(&self.conn);
        let mut st = conn.prepare("SELECT id, path, lsize, lmodified, entries FROM archives WHERE entries > 0 ORDER BY id").map_err(db)?;
        let v = st.query_map([], |r| Ok(ArchiveInfo { id: r.get(0)?, path: r.get(1)?, read: listed_at(r.get(2)?, r.get(3)?), entries: r.get(4)? })).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
        Ok(v)
    }

    /// Whether every listing on disk is searchable yet: matched with the name
    /// index once.
    pub fn loaded(&self) -> bool {
        self.loaded.load(Ordering::Relaxed)
    }

    /// Makes the images still missing: of listings from before there were any,
    /// and of one whose commit was the last thing before a stop. A listing that
    /// cannot be read is asked for again.
    pub fn make_images(&self, stopping: impl Fn() -> bool) -> Result<(), String> {
        let ids: Vec<i64> = {
            let conn = lock(&self.conn);
            let mut st = conn.prepare("SELECT id FROM archives WHERE entries > 0 AND id NOT IN (SELECT archive FROM image_names)").map_err(db)?;
            let v = st.query_map([], |r| r.get(0)).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            v
        };
        let t = Instant::now();
        for part in ids.chunks(50) {
            if stopping() {
                return Ok(());
            }
            let _c = lock(&self.changes);
            let mut made = Vec::new();
            for &id in part {
                match items(&lock(&self.conn), id) {
                    Ok(v) if v.is_empty() => self.list_again(id)?,
                    Ok(v) => made.push((id, build("", &v).image())),
                    Err(e) => {
                        warning!("archive {id}: {e}; it will be listed again");
                        self.list_again(id)?;
                    }
                }
            }
            let mut conn = lock(&self.conn);
            let tx = conn.transaction().map_err(db)?;
            for (id, image) in made {
                put_image(&tx, id, &image)?;
            }
            tx.commit().map_err(db)?;
        }
        if ids.len() > 1 {
            info!("archives: prepared {} listing(s) for searching in {} ms", ids.len(), t.elapsed().as_millis());
        }
        Ok(())
    }

    /// Forgets the damaged listing of an archive, so the worker is handed it.
    fn list_again(&self, id: i64) -> Result<(), String> {
        {
            let conn = lock(&self.conn);
            conn.execute("UPDATE archives SET outcome = NULL, entries = 0, state = ?2 WHERE id = ?1 AND entries > 0", params![id, PENDING]).map_err(db)?;
            drop_images(&conn, id)?;
        }
        self.change_mem(|m| m.remove(id));
        Ok(())
    }

    /// Listings a search found damaged are asked for again.
    fn repair(&self) -> Result<(), String> {
        let ids = std::mem::take(&mut *lock(&self.damaged));
        let _c = lock(&self.changes);
        ids.into_iter().try_for_each(|id| self.list_again(id))
    }

    /// Lets go of memory nobody needed lately.
    pub fn expire(&self, now: Instant) {
        self.change_mem(|m| m.expire(now));
        let _ = lock(&self.conn).execute_batch("PRAGMA shrink_memory;");
    }

    // ------------------------------------------------------------ scopes

    pub fn scopes(&self) -> Result<Vec<ContentScope>, String> {
        Self::scopes_in(&lock(&self.conn))
    }

    fn scopes_in(conn: &Connection) -> Result<Vec<ContentScope>, String> {
        let mut st = conn.prepare("SELECT path, added, reconciled, error, paused FROM scopes ORDER BY path").map_err(db)?;
        let v = st
            .query_map([], |r| {
                Ok(ContentScope { path: r.get(0)?, added: r.get::<_, i64>(1)? as u64, reconciled: r.get::<_, i64>(2)? as u64, error: r.get(3)?, paused: Some(r.get(4)?) })
            })
            .map_err(db)?
            .collect::<Result<_, _>>()
            .map_err(db)?;
        Ok(v)
    }

    pub fn scope_add(&self, path: &str) -> Result<String, String> {
        let p = normalize(path)?;
        let mut conn = lock(&self.conn);
        let existing = Self::scopes_in(&conn)?;
        if let Some(s) = existing.iter().find(|s| same(&p, &s.path) || under(&p, &s.path)) {
            return Ok(format!("{p} is already covered by the archive scope {}", s.path));
        }
        let tx = conn.transaction().map_err(db)?;
        let absorbed: Vec<&ContentScope> = existing.iter().filter(|s| under(&s.path, &p)).collect();
        for s in &absorbed {
            tx.execute("DELETE FROM scopes WHERE path = ?1", [&s.path]).map_err(db)?;
        }
        tx.execute("INSERT INTO scopes(path, added) VALUES(?1, ?2)", params![p, now() as i64]).map_err(db)?;
        let (lo, hi) = below(&p);
        tx.execute("UPDATE archives SET paused = 0 WHERE key >= ?1 AND key < ?2", [lo, hi]).map_err(db)?;
        tx.commit().map_err(db)?;
        Ok(if absorbed.is_empty() { format!("{p} added") } else { format!("{p} added; it absorbs {} scope(s) below it", absorbed.len()) })
    }

    fn scope_named(conn: &Connection, path: &str) -> Result<String, String> {
        let p = normalize(path)?;
        Self::scopes_in(conn)?.into_iter().find(|s| same(&s.path, &p)).map(|s| s.path).ok_or_else(|| format!("{p} is not an archive scope"))
    }

    pub fn scope_pause(&self, path: &str, paused: bool) -> Result<(), String> {
        let mut conn = lock(&self.conn);
        let scope = Self::scope_named(&conn, path)?;
        let (lo, hi) = below(&scope);
        let tx = conn.transaction().map_err(db)?;
        tx.execute("UPDATE scopes SET paused = ?2 WHERE path = ?1", params![scope, paused]).map_err(db)?;
        tx.execute("UPDATE archives SET paused = ?3 WHERE key >= ?1 AND key < ?2", params![lo, hi, paused]).map_err(db)?;
        tx.commit().map_err(db)
    }

    /// Removes a scope and everything known about its archives.
    pub fn scope_remove(&self, path: &str) -> Result<usize, String> {
        let _c = lock(&self.changes);
        let gone: Vec<i64> = {
            let mut conn = lock(&self.conn);
            let scope = Self::scope_named(&conn, path)?;
            let gone: Vec<i64> = Self::rows_below(&conn, &scope)?.into_iter().map(|r| r.id).collect();
            let tx = conn.transaction().map_err(db)?;
            for &id in &gone {
                Self::purge(&tx, id)?;
            }
            tx.execute("DELETE FROM scopes WHERE path = ?1", [&scope]).map_err(db)?;
            tx.commit().map_err(db)?;
            gone
        };
        self.forget(&gone);
        Ok(gone.len())
    }

    /// Drops leases and searchable entries of purged archives.
    fn forget(&self, gone: &[i64]) {
        if gone.is_empty() {
            return;
        }
        lock(&self.leases).retain(|id, _| !gone.contains(id));
        self.change_mem(|m| {
            for &id in gone {
                m.remove(id);
                m.places.remove(&id);
            }
        });
    }

    fn purge(tx: &Transaction, id: i64) -> Result<(), String> {
        Self::drop_rows(tx, id)?;
        Self::drop_rows(tx, -id)?;
        tx.prepare("DELETE FROM archives WHERE id = ?1").and_then(|mut s| s.execute([id])).map_err(db)?;
        Ok(())
    }

    /// Drops the entries of a listing in every form.
    fn drop_rows(conn: &Connection, archive: i64) -> Result<(), String> {
        drop_images(conn, archive)?;
        conn.prepare("DELETE FROM rows WHERE archive = ?1").and_then(|mut s| s.execute([archive])).map_err(db)?;
        conn.prepare("DELETE FROM blake WHERE archive = ?1").and_then(|mut s| s.execute([archive])).map_err(db)?;
        Ok(())
    }

    fn rows_below(conn: &Connection, dir: &str) -> Result<Vec<Row>, String> {
        let (lo, hi) = below(dir);
        let mut st = conn
            .prepare("SELECT id, path, size, modified, state, outcome IS NOT NULL, lsize, lmodified, entries FROM archives WHERE key >= ?1 AND key < ?2")
            .map_err(db)?;
        let v = st
            .query_map([lo, hi], |r| {
                Ok(Row {
                    id: r.get(0)?,
                    path: r.get(1)?,
                    size: r.get::<_, i64>(2)? as u64,
                    modified: r.get::<_, i64>(3)? as u64,
                    state: r.get(4)?,
                    listed: r.get(5)?,
                    at: (r.get(6)?, r.get(7)?),
                    entries: r.get::<_, i64>(8)? as u64,
                })
            })
            .map_err(db)?
            .collect::<Result<_, _>>()
            .map_err(db)?;
        Ok(v)
    }

    // ------------------------------------------------------------ reconcile

    /// Compares a scope with the archives the name index has below it, or
    /// with the reason it cannot say (they become unavailable and keep their
    /// entries, which do not answer meanwhile).
    pub fn reconcile(&self, scope: &str, found: Result<Vec<Found>, String>) -> Result<(), String> {
        let _c = lock(&self.changes);
        let mut conn = lock(&self.conn);
        let rows = Self::rows_below(&conn, scope)?;
        let found = match found {
            Ok(f) => f,
            Err(reason) => {
                let tx = conn.transaction().map_err(db)?;
                for r in rows.iter().filter(|r| r.state != UNAVAILABLE) {
                    tx.execute("UPDATE archives SET state = ?2 WHERE id = ?1", params![r.id, UNAVAILABLE]).map_err(db)?;
                }
                tx.execute("UPDATE scopes SET error = ?2 WHERE path = ?1", params![scope, reason]).map_err(db)?;
                tx.commit().map_err(db)?;
                drop(conn);
                let mut m = self.mem.write().unwrap_or_else(PoisonError::into_inner);
                for r in &rows {
                    m.places.remove(&r.id);
                }
                return Ok(());
            }
        };
        let paused: bool = conn.query_row("SELECT paused FROM scopes WHERE path = ?1", [scope], |r| r.get(0)).optional().map_err(db)?.unwrap_or(false);
        let tx = conn.transaction().map_err(db)?;
        // Ids are never given out twice: a worker may still hold a lease.
        let kept: Option<i64> = tx.query_row("SELECT value FROM meta WHERE key = 'max_id'", [], |r| r.get(0)).optional().map_err(db)?;
        let top: i64 = tx.query_row("SELECT COALESCE(MAX(id), 0) FROM archives", [], |r| r.get(0)).map_err(db)?;
        let mut next_id = kept.unwrap_or(0).max(top) + 1;

        let mut old: HashMap<String, Row> = rows.into_iter().map(|r| (fold(&r.path), r)).collect();
        let mut seen: HashSet<String> = HashSet::with_capacity(found.len());
        let mut places: Vec<(i64, Place)> = Vec::with_capacity(found.len());
        let mut renamed: Vec<(i64, String)> = Vec::new();
        let mut new: Vec<(String, Found)> = Vec::new();
        {
            // A changed archive need not wait for a retry set for its old state.
            let mut update = tx
                .prepare("UPDATE archives SET path = ?2, key = ?3, retry = CASE WHEN size = ?4 AND modified = ?5 THEN retry ELSE 0 END, size = ?4, modified = ?5, state = ?6, cloud = ?7 WHERE id = ?1")
                .map_err(db)?;
            for f in found {
                let key = fold(&f.path);
                if !seen.insert(key.clone()) {
                    continue; // differs from another only in case
                }
                let Some(r) = old.remove(&key) else {
                    new.push((key, f));
                    continue;
                };
                let state = state_of(Some(&r), f.size, f.modified, f.attrs);
                if (f.size, f.modified, state) != (r.size, r.modified, r.state) || f.path != r.path {
                    update.execute(params![r.id, f.path, key, f.size as i64, f.modified as i64, state, f.cloud]).map_err(db)?;
                    if f.path != r.path {
                        renamed.push((r.id, f.path));
                    }
                }
                places.push((r.id, f.place));
            }
            // Moves: a vanished archive and a new one with the same extension,
            // size and known time, each unique on its side, are the same.
            type Same = (String, u64, u64);
            let mut gone: HashMap<Same, Vec<String>> = HashMap::new();
            for (k, r) in old.iter().filter(|(_, r)| r.modified != 0) {
                gone.entry((extension(&r.path), r.size, r.modified)).or_default().push(k.clone());
            }
            let mut fresh: HashMap<Same, usize> = HashMap::new();
            for (_, f) in &new {
                *fresh.entry((extension(&f.path), f.size, f.modified)).or_default() += 1;
            }
            // Rows whose archive is gone leave first, so a path is free again.
            let mut moved: Vec<(Row, String, Found)> = Vec::new();
            new.retain(|(key, f)| {
                let id = (extension(&f.path), f.size, f.modified);
                match gone.get(&id) {
                    Some(k) if k.len() == 1 && fresh.get(&id) == Some(&1) => {
                        moved.push((old.remove(&k[0]).expect("listed above"), key.clone(), f.clone()));
                        false
                    }
                    _ => true,
                }
            });
            for r in old.values() {
                Self::purge(&tx, r.id)?;
            }
            for (r, key, f) in moved {
                update.execute(params![r.id, f.path, key, f.size as i64, f.modified as i64, state_of(Some(&r), f.size, f.modified, f.attrs), f.cloud]).map_err(db)?;
                places.push((r.id, f.place));
                renamed.push((r.id, f.path));
            }
            let mut add = tx.prepare("INSERT INTO archives(id, path, key, size, modified, state, cloud, paused) VALUES(?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)").map_err(db)?;
            for (key, f) in &new {
                add.execute(params![next_id, f.path, key, f.size as i64, f.modified as i64, state_of(None, f.size, f.modified, f.attrs), f.cloud, paused]).map_err(db)?;
                places.push((next_id, f.place));
                next_id += 1;
            }
        }
        tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('max_id', ?1)", [next_id - 1]).map_err(db)?;
        tx.execute("UPDATE scopes SET reconciled = ?2, error = NULL WHERE path = ?1", params![scope, now() as i64]).map_err(db)?;
        tx.commit().map_err(db)?;
        drop(conn);
        if !new.is_empty() || !old.is_empty() || !renamed.is_empty() {
            info!("archives {scope}: {} new, {} moved, {} removed", new.len(), renamed.len(), old.len());
        }
        self.forget(&old.values().map(|r| r.id).collect::<Vec<_>>());
        self.change_mem(|m| {
            for (id, path) in &renamed {
                m.rename(*id, path);
            }
            m.places.extend(places);
        });
        Ok(())
    }

    // ------------------------------------------------------------ worker

    /// Archives to list, each leased, and with none the seconds until one is due.
    pub fn next(&self, count: u32, version: u32) -> Result<(Vec<Value>, Option<u64>), String> {
        let count = if count == 0 { 20 } else { count.min(200) } as usize;
        let mut leases = lock(&self.leases);
        let t = Instant::now();
        leases.retain(|_, l| l.until > t);
        let conn = lock(&self.conn);
        let time = now();
        let mut st = conn
            .prepare(&format!("SELECT id, path, size, modified, cloud FROM archives WHERE {WANTED} AND retry <= ?2 ORDER BY cloud, size, id LIMIT ?3"))
            .map_err(db)?;
        let rows: Vec<(i64, String, i64, i64, bool)> = st
            .query_map(params![version, time as i64, (count + leases.len()) as i64], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?, r.get(4)?)))
            .map_err(db)?
            .collect::<Result<_, _>>()
            .map_err(db)?;
        let mut out = Vec::new();
        for (id, path, size, modified, cloud) in rows {
            if out.len() == count {
                break;
            }
            if leases.contains_key(&id) {
                continue;
            }
            let token = token();
            out.push(json!({"id": id, "lease": token, "path": path, "size": size, "modified": modified, "cloud": cloud}));
            leases.insert(id, Lease { token, until: t + LEASE, listing: None });
        }
        if !out.is_empty() {
            return Ok((out, None));
        }
        let busy: Option<i64> = conn.query_row(&format!("SELECT MIN(retry) FROM archives WHERE {WANTED} AND retry > ?2"), params![version, time as i64], |r| r.get(0)).map_err(db)?;
        let busy = busy.map(|b| (b as u64).saturating_sub(time).div_ceil(FILETIME_SEC));
        let leased = leases.values().map(|l| l.until.saturating_duration_since(t).as_secs() + 1).min();
        Ok((out, busy.into_iter().chain(leased).min()))
    }

    /// The caller's lease, or why there is none.
    fn leased<'a>(leases: &'a mut HashMap<i64, Lease>, id: i64, lease: &str) -> Result<&'a mut Lease, String> {
        leases.get_mut(&id).filter(|l| l.token == lease && l.until > Instant::now()).ok_or_else(|| ended(id))
    }

    pub fn begin(&self, id: i64, lease: &str, version: u32, read: Stamp) -> Result<Value, String> {
        let mut leases = lock(&self.leases);
        let l = Self::leased(&mut leases, id, lease)?;
        Self::drop_rows(&lock(&self.conn), -id)?;
        l.listing = Some(Listing { version, read, seq: 0, entries: 0, bytes: 0 });
        l.until = Instant::now() + LEASE;
        Ok(json!({"entries": MAX_ENTRIES, "path_bytes": MAX_PATH_BYTES, "batch": MAX_BATCH, "path_chars": MAX_PATH_CHARS}))
    }

    /// Adds batch `seq`; a refused batch changes nothing. Returns the entries so far.
    pub fn put(&self, id: i64, lease: &str, seq: u32, entries: Vec<ArchiveEntry>) -> Result<u64, String> {
        let mut leases = lock(&self.leases);
        let l = Self::leased(&mut leases, id, lease)?;
        let Some(b) = &mut l.listing else { return Err(format!("archive {id}: call archive_begin first")) };
        if seq != b.seq {
            return Err(format!("archive {id}: batch {seq} does not follow; {} is next", b.seq));
        }
        if entries.len() > MAX_BATCH {
            return Err(format!("a batch has at most {MAX_BATCH} entries"));
        }
        if b.entries + entries.len() as u64 > MAX_ENTRIES {
            return Err(format!("an archive has at most {MAX_ENTRIES} entries; commit it as truncated"));
        }
        let mut items = Vec::with_capacity(entries.len());
        for (n, e) in (b.entries..).zip(entries) {
            items.push(check(e, n)?);
        }
        let bytes: u64 = items.iter().map(|i| (i.stored.len() + i.path.len()) as u64).sum();
        // Both paths together, counted once when one follows from the other.
        if b.bytes + bytes / 2 > MAX_PATH_BYTES {
            return Err(format!("an archive has at most {MAX_PATH_BYTES} bytes of paths; commit it as truncated"));
        }
        let mut conn = lock(&self.conn);
        let tx = conn.transaction().map_err(db)?;
        let mut add_row = tx.prepare("INSERT INTO rows(archive, first, data) VALUES(?1, ?2, ?3)").map_err(db)?;
        let mut add_sum = tx.prepare("INSERT INTO blake(value, archive, entry) VALUES(?1, ?2, ?3)").map_err(db)?;
        for (i, part) in items.chunks(ROW).enumerate() {
            let first = b.entries as i64 + (i * ROW) as i64;
            add_row.execute(params![-id, first, pack(part)]).map_err(db)?;
            for (n, item) in (first..).zip(part) {
                if let Sum::Blake(v) = &item.sum {
                    add_sum.execute(params![&v[..], -id, n]).map_err(db)?;
                }
            }
        }
        drop((add_row, add_sum));
        tx.commit().map_err(db)?;
        b.seq += 1;
        b.entries += items.len() as u64;
        b.bytes += bytes / 2;
        l.until = Instant::now() + LEASE;
        Ok(b.entries)
    }

    pub fn path_of(&self, id: i64) -> Option<String> {
        lock(&self.conn).query_row("SELECT path FROM archives WHERE id = ?1", [id], |r| r.get(0)).optional().ok().flatten()
    }

    /// Ends a listing (IDX-23). `present` is the name index's stamp now.
    pub fn commit(&self, c: &ArchiveCommit, present: Option<Stamp>) -> Result<&'static str, String> {
        let id = c.id;
        let empty = match c.outcome.as_str() {
            "complete" | "partial" | "truncated" => false,
            "names_encrypted" | "unreadable" | "busy" => true,
            o => return Err(format!("unknown outcome '{o}'")),
        };
        let error: Option<String> = c.error.as_ref().map(|e| e.chars().take(1000).collect());
        let _c = lock(&self.changes);
        let (state, read) = {
            let mut leases = lock(&self.leases);
            let l = Self::leased(&mut leases, id, &c.lease)?;
            let Some(b) = &l.listing else { return Err(format!("archive {id}: call archive_begin first")) };
            if c.batches != b.seq || (empty && b.seq != 0) {
                return Err(format!("archive {id}: {} batches were received; the commit names {} with the outcome {}", b.seq, c.batches, c.outcome));
            }
            // Read while it changed: no stamp it could match later.
            let read = (b.read == c.after).then_some(b.read);
            let mut conn = lock(&self.conn);
            let tx = conn.transaction().map_err(db)?;
            let state: Option<i64> = tx.query_row("SELECT state FROM archives WHERE id = ?1", [id], |r| r.get(0)).optional().map_err(db)?;
            let Some(old) = state else { return Err(format!("archive {id} is unknown (removed from its scope?)")) };
            let state = if c.outcome == "busy" {
                tx.execute("UPDATE archives SET retry = ?2, error = ?3 WHERE id = ?1", params![id, (now() + BUSY_SECS * FILETIME_SEC) as i64, error]).map_err(db)?;
                old
            } else {
                Self::drop_rows(&tx, id)?;
                tx.execute("UPDATE rows SET archive = ?1 WHERE archive = -?1", [id]).map_err(db)?;
                tx.execute("UPDATE blake SET archive = ?1 WHERE archive = -?1", [id]).map_err(db)?;
                let state = match present {
                    None if old == UNAVAILABLE => UNAVAILABLE,
                    p if read.is_some() && p == read => CURRENT,
                    _ => STALE,
                };
                let retry = if state == STALE { now() + STALE_SECS * FILETIME_SEC } else { 0 };
                let at = read.map_or((-1, -1), |s| (s.size as i64, s.modified as i64));
                tx.execute(
                    "UPDATE archives SET state = ?2, outcome = ?3, lsize = ?4, lmodified = ?5, entries = ?6, skipped = ?7, error = ?8, indexed = ?9, version = ?10, retry = ?11 WHERE id = ?1",
                    params![id, state, c.outcome, at.0, at.1, b.entries as i64, c.skipped as i64, error, now() as i64, b.version, retry as i64],
                )
                .map_err(db)?;
                state
            };
            tx.commit().map_err(db)?;
            leases.remove(&id);
            (state, read)
        };
        if c.outcome != "busy" {
            let items = items(&lock(&self.conn), id)?;
            let info = (!items.is_empty()).then(|| ArchiveInfo { id, path: self.path_of(id).unwrap_or_default(), entries: items.len() as u32, read });
            self.change_mem(|m| m.listed(id, info));
            if !items.is_empty() {
                let image = build("", &items).image();
                // Without it searches read the packed entries.
                if let Err(e) = put_image(&lock(&self.conn), id, &image) {
                    warning!("{e}");
                }
            }
        }
        Ok(state_name(state))
    }

    /// Drops the batches of listings whose lease ended.
    pub fn clean(&self) -> Result<(), String> {
        let mut leases = lock(&self.leases);
        let t = Instant::now();
        leases.retain(|_, l| l.until > t);
        let conn = lock(&self.conn);
        let staged: Vec<i64> = {
            let mut st = conn.prepare("SELECT DISTINCT -archive FROM rows WHERE archive < 0").map_err(db)?;
            let v = st.query_map([], |r| r.get(0)).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            v
        };
        for id in staged.into_iter().filter(|id| !leases.contains_key(id)) {
            Self::drop_rows(&conn, -id)?;
        }
        Ok(())
    }

    // ------------------------------------------------------------ reporting

    /// The archives directly in `folder`.
    pub fn state(&self, folder: &str) -> Result<Value, String> {
        let (lo, hi) = below(folder.trim_end_matches('\\'));
        let conn = lock(&self.conn);
        let mut st = conn.prepare("SELECT key, path, state, outcome, entries, skipped, indexed, error FROM archives WHERE key >= ?1 AND key < ?2 ORDER BY key").map_err(db)?;
        let mut rows = st.query([&lo, &hi]).map_err(db)?;
        let mut out = Vec::new();
        while let Some(r) = rows.next().map_err(db)? {
            let get = || -> rusqlite::Result<Option<Value>> {
                if r.get::<_, String>(0)?[lo.len()..].contains('\\') {
                    return Ok(None);
                }
                Ok(Some(json!({"path": r.get::<_, String>(1)?, "state": state_name(r.get(2)?), "outcome": r.get::<_, Option<String>>(3)?, "entries": r.get::<_, i64>(4)?,
                    "skipped": r.get::<_, i64>(5)?, "indexed": r.get::<_, i64>(6)?, "error": r.get::<_, Option<String>>(7)?})))
            };
            out.extend(get().map_err(db)?);
        }
        Ok(out.into())
    }

    /// `waiting` counts what a worker of `version` is handed, now or once due.
    pub fn status(&self, version: u32) -> Result<Value, String> {
        let (cached, memory, held) = {
            let m = self.mem();
            let ((cached, all), held) = (m.memory_bytes(), lock(&self.cache).len());
            (cached, all, held)
        };
        let conn = lock(&self.conn);
        let mut scopes = Vec::new();
        for s in Self::scopes_in(&conn)? {
            let rows = Self::rows_below(&conn, &s.path)?;
            let mut o = json!({"path": s.path, "archives": rows.len(), "entries": rows.iter().map(|r| r.entries).sum::<u64>(), "paused": s.paused, "reconciled": s.reconciled, "error": s.error});
            for state in [PENDING, CURRENT, STALE, ONLINE_ONLY, UNAVAILABLE] {
                o[state_name(state)] = rows.iter().filter(|r| r.state == state).count().into();
            }
            scopes.push(o);
        }
        let mut outcomes = json!({"complete": 0, "partial": 0, "truncated": 0, "names_encrypted": 0, "unreadable": 0});
        let mut st = conn.prepare("SELECT outcome, count(*) FROM archives WHERE outcome IS NOT NULL GROUP BY outcome").map_err(db)?;
        let mut rows = st.query([]).map_err(db)?;
        while let Some(r) = rows.next().map_err(db)? {
            outcomes[r.get::<_, String>(0).map_err(db)?] = r.get::<_, i64>(1).map_err(db)?.into();
        }
        let waiting: i64 = conn.query_row(&format!("SELECT count(*) FROM archives WHERE {WANTED}"), [version], |r| r.get(0)).map_err(db)?;
        let mut bytes = 0;
        for suffix in ["", "-wal", "-shm"] {
            if let Some(f) = &self.file {
                let mut p = f.clone().into_os_string();
                p.push(suffix);
                bytes += std::fs::metadata(&p).map(|m| m.len()).unwrap_or(0);
            }
        }
        Ok(json!({"scopes": scopes, "outcomes": outcomes, "store_bytes": bytes, "memory_bytes": memory, "cache": {"listings": held, "bytes": cached, "limit": memory::LIMIT, "expiry_seconds": memory::EXPIRY.as_secs()}, "waiting": waiting, "extensions": EXTENSIONS}))
    }
}

// ---------------------------------------------------------------- service side

/// Whether archives on the folder root at `path` may be listed (IDX-22): only
/// a drive that Windows gives its owner as a local disk, as Google Drive is.
/// Network shares and Tresorit, whose drive is a network one, are left out.
pub fn local_root(token: &Handle, path: &str) -> bool {
    let b = path.as_bytes();
    if b.len() < 2 || b[1] != b':' {
        return false;
    }
    let Some(_imp) = Impersonation::begin(token) else { return false };
    matches!(unsafe { GetDriveTypeW(wide(&format!("{}\\", &path[..2])).as_ptr()) }, DRIVE_FIXED | DRIVE_REMOVABLE)
}

/// Gives every indexed volume and local folder root its scope: what is inside
/// archives follows the name index. `local` says whether a folder root is on
/// a local disk; one whose owner has not signed in yet waits.
fn follow_index(store: &ArchiveStore, slots: &[Arc<Slot>], local: impl Fn(&FolderRoot) -> bool) -> Result<(), String> {
    let known = store.scopes()?;
    for slot in slots {
        let covered = known.iter().any(|s| same(&slot.name, &s.path) || under(&slot.name, &s.path));
        let wanted = !covered
            && match &slot.kind {
                Kind::Ntfs => true,
                Kind::Folder(root) => local(root),
            };
        if wanted {
            info!("archives: {}", store.scope_add(&slot.name)?);
        }
    }
    Ok(())
}

/// Compares every scope with the name index.
pub fn reconcile_all(svc: &Service, store: &ArchiveStore) {
    let local = |root: &FolderRoot| svc.tokens.get(&root.owner).is_some_and(|t| local_root(&t, &root.path));
    if let Err(e) = follow_index(store, &svc.all(), local) {
        warning!("{e}");
    }
    let scopes: Vec<String> = match store.scopes() {
        Ok(s) => s.into_iter().map(|s| s.path).collect(),
        Err(e) => return warning!("{e}"),
    };
    if scopes.is_empty() {
        return;
    }
    let (slots, refs) = svc.snapshot();
    let lists = content::listings(&scopes, &slots, &refs, |sr, paths| {
        let cloud = slots.iter().any(|s| s.id == sr.slot && matches!(s.kind, Kind::Folder(_)));
        let mut out: Vec<Vec<Found>> = paths.iter().map(|_| Vec::new()).collect();
        let tops = content::visit(sr, paths, is_archive, |i, r, rec, path| {
            out[i].push(Found { path: path.to_string(), size: rec.size, modified: rec.mtime, attrs: rec.attrs, place: (sr.slot, r), cloud });
        });
        tops.into_iter().zip(out).map(|(t, v)| t.map(|()| v)).collect()
    });
    for (scope, found) in scopes.iter().zip(lists) {
        if let Err(e) = store.reconcile(scope, found) {
            warning!("archives {scope}: {e}");
        }
    }
}

/// Reconciles every minute and as soon as a store becomes ready, then sees to
/// missing images, damaged listings and memory nobody uses.
pub fn run(svc: Arc<Service>) {
    let Some(store) = &svc.archives else { return };
    let mut last: Option<Instant> = None;
    let mut seen: Vec<usize> = Vec::new();
    while !svc.stopping() {
        let ready = content::ready_slots(&svc);
        let misplaced = last.is_none_or(|t| t.elapsed() >= MISPLACED) && store.mem().misplaced.swap(false, Ordering::Relaxed);
        if misplaced || last.is_none_or(|t| t.elapsed() >= RECONCILE) || ready.iter().any(|id| !seen.contains(id)) {
            reconcile_all(&svc, store);
            store.loaded.store(true, Ordering::Relaxed);
            for done in [store.clean(), store.repair(), store.make_images(|| svc.stopping())] {
                if let Err(e) = done {
                    warning!("{e}");
                }
            }
            store.expire(Instant::now());
            pathweft_index::ffi::release_free_memory();
            last = Some(Instant::now());
        }
        seen = ready;
        std::thread::sleep(Duration::from_millis(250));
    }
}

#[cfg(test)]
#[path = "archives_tests.rs"]
mod tests;
