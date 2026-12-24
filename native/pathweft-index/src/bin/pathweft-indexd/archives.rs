//! Archive contents (SPEC IDX-22..25): which archives to list, the listings
//! the user's worker sends, and the store queries search them in.
//!
//! The service never opens an archive. Listings arrive in batches under a
//! lease and are kept packed in SQLite; a committed listing replaces the
//! previous one in one transaction and then in `Mem`, one more name store
//! whose records are the entries (see `query::entry`).
//!
//! Locks, in the order they are taken: `changes` (every change to published
//! entries), `leases`, `conn`. A query holds `mem` and may take `conn`, so
//! `mem` is only locked for writing while `conn` is free.

use crate::content::{self, below, extension, fold, normalize, now, same, under};
use crate::log::{info, warning};
use crate::state::{Kind, Service};
use pathweft_index::protocol::{ArchiveCommit, ArchiveEntry, ArchiveSum, ContentScope, Stamp};
use pathweft_index::query::{self, entry, Access, ArchiveDetail, ArchiveDetails, ArchiveInfo, ArchiveView, Outcome, StoreRef, Unknown, ARCHIVE_SLOT};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY};
use rusqlite::{params, Connection, OptionalExtension, Transaction};
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};
use std::hash::{BuildHasher, Hasher};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, PoisonError, RwLock, RwLockReadGuard};
use std::time::{Duration, Instant};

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
const FILETIME_SEC: u64 = 10_000_000;

pub const MAX_ENTRIES: u64 = 200_000;
pub const MAX_PATH_BYTES: u64 = 64 << 20;
pub const MAX_BATCH: usize = 5_000;
pub const MAX_PATH_CHARS: usize = 32_767;
/// Entries per stored row: a hit's details cost decoding one row.
const ROW: usize = 512;
/// Folders deeper than this, or more implied ones than this per archive, are
/// not split further: the rest of the path becomes the entry's name.
const MAX_DEPTH: usize = 200;
const MAX_IMPLIED: usize = 200_000;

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
-- BLAKE2sp checksums (CRC32s are searched in memory).
CREATE TABLE IF NOT EXISTS blake(value BLOB NOT NULL, archive INT NOT NULL, entry INT NOT NULL);
CREATE INDEX IF NOT EXISTS blake_value ON blake(value);
CREATE INDEX IF NOT EXISTS blake_archive ON blake(archive);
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

// ---------------------------------------------------------------- entries

#[derive(Debug, Clone, PartialEq)]
enum Sum {
    None,
    Crc(u32),
    Blake([u8; 32]),
}

/// One entry as kept: checked, its search path without empty components.
#[derive(Debug, Clone, PartialEq)]
struct Item {
    stored: String,
    path: String,
    folder: bool,
    size: u64,
    packed: Option<u64>,
    sum: Sum,
    /// As sent; local wall-clock time when `flags` has `LOCAL`.
    modified: u64,
    flags: u32,
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

fn unhex32(s: &str) -> Option<[u8; 32]> {
    if s.len() != 64 || !s.bytes().all(|b| b.is_ascii_hexdigit()) {
        return None;
    }
    let mut out = [0; 32];
    for (i, o) in out.iter_mut().enumerate() {
        *o = u8::from_str_radix(&s[2 * i..2 * i + 2], 16).ok()?;
    }
    Some(out)
}

fn search_path(stored: &str) -> String {
    stored.split(['/', '\\']).filter(|c| !c.is_empty()).collect::<Vec<_>>().join("\\")
}

fn check(e: ArchiveEntry, n: u64) -> Result<Item, String> {
    let bad = |why: &str| format!("entry {n}: {why}");
    for p in std::iter::once(&e.stored).chain(&e.path) {
        if p.contains('\0') {
            return Err(bad("its path contains a NUL character"));
        }
        if p.chars().count() > MAX_PATH_CHARS {
            return Err(bad(&format!("its path is longer than {MAX_PATH_CHARS} characters")));
        }
    }
    let path = match &e.path {
        Some(p) => p.split('\\').filter(|c| !c.is_empty()).collect::<Vec<_>>().join("\\"),
        None => search_path(&e.stored),
    };
    if path.is_empty() {
        return Err(bad("its path is empty"));
    }
    let mut flags = 0;
    for f in &e.flags {
        flags |= entry::FLAGS.iter().find(|(_, name)| name == f).ok_or_else(|| bad(&format!("unknown flag '{f}'")))?.0;
    }
    match e.zone.as_deref() {
        None | Some("utc") => {}
        Some("local") => flags |= entry::LOCAL,
        Some(z) => return Err(bad(&format!("unknown zone '{z}'"))),
    }
    let sum = match e.sum {
        None => Sum::None,
        Some(s) => match s.algo.as_str() {
            "crc32" if s.value.len() == 8 && s.value.bytes().all(|b| b.is_ascii_hexdigit()) => Sum::Crc(u32::from_str_radix(&s.value, 16).unwrap_or(0)),
            "blake2sp" => Sum::Blake(unhex32(&s.value).ok_or_else(|| bad("blake2sp needs 64 hexadecimal digits"))?),
            "crc32" => return Err(bad("crc32 needs 8 hexadecimal digits")),
            other => return Err(bad(&format!("unknown checksum '{other}'"))),
        },
    };
    Ok(Item { stored: e.stored, path, folder: e.folder, size: e.size, packed: e.packed, sum, modified: e.modified, flags })
}

fn put_num(out: &mut Vec<u8>, mut v: u64) {
    while v >= 0x80 {
        out.push(v as u8 | 0x80);
        v >>= 7;
    }
    out.push(v as u8);
}

/// Packed entry: a byte of what follows, the flags, numbers as varints, then
/// the paths (the search path only when it does not follow from `stored`).
fn pack(items: &[Item]) -> Vec<u8> {
    let mut out = Vec::new();
    for i in items {
        let derived = search_path(&i.stored) == i.path;
        let sum = match i.sum {
            Sum::None => 0,
            Sum::Crc(_) => 1,
            Sum::Blake(_) => 2,
        };
        out.push(u8::from(i.folder) | u8::from(!derived) << 1 | u8::from(i.packed.is_some()) << 2 | sum << 3);
        put_num(&mut out, (i.flags >> 16) as u64);
        put_num(&mut out, i.size);
        if let Some(p) = i.packed {
            put_num(&mut out, p);
        }
        out.extend_from_slice(&i.modified.to_le_bytes());
        match &i.sum {
            Sum::None => {}
            Sum::Crc(c) => out.extend_from_slice(&c.to_le_bytes()),
            Sum::Blake(b) => out.extend_from_slice(b),
        }
        for p in std::iter::once(&i.stored).chain((!derived).then_some(&i.path)) {
            put_num(&mut out, p.len() as u64);
            out.extend_from_slice(p.as_bytes());
        }
    }
    out
}

/// `None` for damaged data.
fn unpack(data: &[u8]) -> Option<Vec<Item>> {
    struct R<'a>(&'a [u8]);
    impl<'a> R<'a> {
        fn take(&mut self, n: usize) -> Option<&'a [u8]> {
            let (a, b) = self.0.split_at_checked(n)?;
            self.0 = b;
            Some(a)
        }
        fn num(&mut self) -> Option<u64> {
            let mut v = 0u64;
            for shift in (0..64).step_by(7) {
                let b = self.take(1)?[0];
                v |= ((b & 0x7f) as u64) << shift;
                if b & 0x80 == 0 {
                    return Some(v);
                }
            }
            None
        }
        fn text(&mut self) -> Option<String> {
            let n = usize::try_from(self.num()?).ok()?;
            Some(std::str::from_utf8(self.take(n)?).ok()?.to_string())
        }
    }
    let mut r = R(data);
    let mut out = Vec::new();
    while !r.0.is_empty() {
        let what = r.take(1)?[0];
        let flags = u32::try_from(r.num()?).ok()?.checked_shl(16)?;
        let size = r.num()?;
        let packed = if what & 4 != 0 { Some(r.num()?) } else { None };
        let modified = u64::from_le_bytes(r.take(8)?.try_into().ok()?);
        let sum = match what >> 3 {
            0 => Sum::None,
            1 => Sum::Crc(u32::from_le_bytes(r.take(4)?.try_into().ok()?)),
            2 => Sum::Blake(r.take(32)?.try_into().ok()?),
            _ => return None,
        };
        let stored = r.text()?;
        let path = if what & 2 != 0 { r.text()? } else { search_path(&stored) };
        out.push(Item { stored, path, folder: what & 1 != 0, size, packed, sum, modified, flags });
    }
    Some(out)
}

// ---------------------------------------------------------------- the search store

/// Where the name index has an archive: its store's slot and record.
type Place = (usize, u32);

pub struct Mem {
    store: Arc<RwLock<Store>>,
    list: Vec<Option<ArchiveInfo>>,
    /// Archive id -> position in `list`.
    at: HashMap<i64, u32>,
    /// Keys of each archive's records, parents before children.
    keys: HashMap<i64, Vec<u32>>,
    /// Keys of removed records, and the next new one. Keys are indices.
    free: Vec<u32>,
    next: u32,
    /// Set by each reconcile; an archive without a place does not answer.
    places: HashMap<i64, Place>,
    /// A search found an archive not at its place: time to reconcile.
    misplaced: AtomicBool,
}

impl Mem {
    fn new() -> Mem {
        Mem { store: Arc::new(RwLock::new(Store::new(0, "", 1))), list: Vec::new(), at: HashMap::new(), keys: HashMap::new(), free: Vec::new(), next: 1, places: HashMap::new(), misplaced: AtomicBool::new(false) }
    }

    fn remove(&mut self, id: i64) {
        let mut s = self.store.write().unwrap();
        // Children first: a removed folder keeps what its children still count.
        for k in self.keys.remove(&id).unwrap_or_default().into_iter().rev() {
            s.set(k, None);
            self.free.push(k);
        }
        if let Some(at) = self.at.remove(&id) {
            self.list[at as usize] = None;
        }
    }

    fn insert(&mut self, id: i64, path: &str, items: &[Item]) {
        self.remove(id);
        if items.is_empty() {
            return;
        }
        let at = self.list.iter().position(Option::is_none).filter(|_| self.at.len() < self.list.len()).unwrap_or(self.list.len()) as u32;
        let mut s = self.store.write().unwrap();
        let (free, next) = (&mut self.free, &mut self.next);
        let mut keys: Vec<u32> = Vec::with_capacity(items.len() + 1);
        let mut add = |s: &mut Store, parent: u32, name: &str, size: u64, mtime: u64, ctime: u64, attrs: u32| {
            let k = free.pop().unwrap_or_else(|| {
                *next += 1;
                *next - 1
            });
            s.set(k, Some(&Entry { parent, name: name.to_string(), size, mtime, ctime, attrs, sec: at }));
            debug_assert_eq!(s.index_of(k), Some(k));
            keys.push(k);
            k
        };
        let rec = add(&mut s, 0, path, 0, 0, 0, ATTR_DIRECTORY);
        // Folders made so far: (parent, name) -> key.
        let mut folders: HashMap<(u32, &str), u32> = HashMap::new();
        let mut implied: HashSet<u32> = HashSet::new();
        for (n, i) in items.iter().enumerate() {
            let (mut parent, mut rest) = (rec, i.path.as_str());
            let mut depth = 0;
            while let Some((dir, below)) = rest.split_once('\\') {
                let k = match folders.get(&(parent, dir)) {
                    Some(&k) => k,
                    None if depth >= MAX_DEPTH || implied.len() >= MAX_IMPLIED => break,
                    None => {
                        let k = add(&mut s, parent, dir, 0, 0, 0, ATTR_DIRECTORY | entry::IMPLIED);
                        folders.insert((parent, dir), k);
                        implied.insert(k);
                        k
                    }
                };
                (parent, rest, depth) = (k, below, depth + 1);
            }
            let mtime = if i.flags & entry::LOCAL != 0 { query::local_to_utc(i.modified) } else { i.modified };
            let (mut attrs, mut ctime) = (i.flags, n as u64);
            if let Sum::Crc(c) = i.sum {
                attrs |= entry::CRC;
                ctime |= (c as u64) << 32;
            }
            if i.folder {
                attrs |= ATTR_DIRECTORY;
                // The archive lists a folder that an earlier entry implied.
                if let Some(&k) = folders.get(&(parent, rest)).filter(|&&k| implied.contains(&k)) {
                    implied.remove(&k);
                    s.set(k, Some(&Entry { parent, name: rest.to_string(), size: 0, mtime, ctime, attrs, sec: at }));
                    continue;
                }
            }
            let k = add(&mut s, parent, rest, i.size, mtime, ctime, attrs);
            if i.folder {
                folders.entry((parent, rest)).or_insert(k);
            }
        }
        drop(s);
        let info = Some(ArchiveInfo { id, path: path.to_string(), rec }); // a key is also its record
        if at as usize == self.list.len() {
            self.list.push(info);
        } else {
            self.list[at as usize] = info;
        }
        self.at.insert(id, at);
        self.keys.insert(id, keys);
    }

    fn rename(&mut self, id: i64, path: &str) {
        let Some(&at) = self.at.get(&id) else { return };
        let Some(a) = &mut self.list[at as usize] else { return };
        a.path = path.to_string();
        self.store.write().unwrap().set(a.rec, Some(&Entry { parent: 0, name: path.to_string(), size: 0, mtime: 0, ctime: 0, attrs: ATTR_DIRECTORY, sec: at }));
    }

    fn compact(&mut self) {
        let mut s = self.store.write().unwrap();
        if s.needs_compaction() {
            let (arena, offsets) = s.compacted();
            s.install_compacted(arena, offsets);
        }
    }

    fn memory_bytes(&self) -> u64 {
        let keys: usize = self.keys.values().map(|k| k.capacity() * 4 + 48).sum();
        self.store.read().unwrap().memory_bytes() + (keys + self.free.capacity() * 4 + self.list.capacity() * std::mem::size_of::<Option<ArchiveInfo>>()) as u64
    }

    /// The store as this caller may search it, or the security IDs whose
    /// verdict is missing. An archive answers only while the name index has
    /// it at its path and the caller may read the file.
    pub fn view<'a>(&'a self, refs: &[StoreRef], access: &dyn Access, details: &'a dyn ArchiveDetails) -> Outcome<ArchiveView<'a>> {
        let mut allowed = vec![false; self.list.len()];
        let mut unknown: HashMap<(usize, u32), u32> = HashMap::new();
        let mut full = String::new();
        for sr in refs {
            let st = sr.store.read().unwrap();
            for (i, a) in self.list.iter().enumerate() {
                let Some(a) = a else { continue };
                let Some(&(_, r)) = self.places.get(&a.id).filter(|p| p.0 == sr.slot) else { continue };
                let rec = st.get(r).filter(|x| !x.is_dir() && st.full_path(r, &mut full) && same(&full, &a.path));
                let Some(rec) = rec else {
                    self.misplaced.store(true, Ordering::Relaxed);
                    continue;
                };
                match access.listable(sr.slot, rec.sec) {
                    Some(v) => allowed[i] = v,
                    None => {
                        unknown.entry((sr.slot, rec.sec)).or_insert(r);
                    }
                }
            }
        }
        if !unknown.is_empty() {
            return Outcome::NeedAccess(unknown.into_iter().map(|((slot, sec), dir)| Unknown { slot, sec, dir }).collect());
        }
        Outcome::Done(ArchiveView { store: StoreRef { slot: ARCHIVE_SLOT, store: self.store.clone() }, list: &self.list, allowed, details })
    }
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
    file: Option<PathBuf>,
    loaded: AtomicBool,
    poke: AtomicBool,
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

impl ArchiveStore {
    /// `None`: in memory (tests).
    pub fn open(file: Option<&Path>) -> Result<ArchiveStore, String> {
        let conn = match file {
            Some(f) => Connection::open(f),
            None => Connection::open_in_memory(),
        }
        .map_err(db)?;
        let _: String = conn.query_row("PRAGMA journal_mode=WAL", [], |r| r.get(0)).map_err(db)?;
        conn.execute_batch("PRAGMA synchronous=NORMAL; PRAGMA cache_size=-16000;").map_err(db)?;
        conn.execute_batch(SCHEMA).map_err(db)?;
        // Listings of workers the service did not hear from again.
        conn.execute_batch("DELETE FROM rows WHERE archive < 0; DELETE FROM blake WHERE archive < 0;").map_err(db)?;
        conn.prepare("SELECT id, path, key, size, modified, state, cloud, paused, retry, outcome, lsize, lmodified, entries, skipped, error, indexed, version FROM archives LIMIT 1").map_err(db)?;
        Ok(ArchiveStore {
            changes: Mutex::new(()),
            leases: Mutex::new(HashMap::new()),
            conn: Mutex::new(conn),
            mem: RwLock::new(Mem::new()),
            file: file.map(Path::to_path_buf),
            loaded: AtomicBool::new(false),
            poke: AtomicBool::new(true),
        })
    }

    pub fn mem(&self) -> RwLockReadGuard<'_, Mem> {
        self.mem.read().unwrap_or_else(PoisonError::into_inner)
    }

    fn change_mem(&self, f: impl FnOnce(&mut Mem)) {
        let mut m = self.mem.write().unwrap_or_else(PoisonError::into_inner);
        f(&mut m);
        m.compact();
    }

    /// Whether every listing on disk is searchable yet: loaded, and matched
    /// with the name index once.
    pub fn loaded(&self) -> bool {
        self.loaded.load(Ordering::Relaxed)
    }

    pub fn poke(&self) {
        self.poke.store(true, Ordering::Relaxed);
    }

    /// Fills `mem` from the database at start.
    pub fn load(&self, stopping: impl Fn() -> bool) -> Result<(), String> {
        let _c = lock(&self.changes);
        let t = Instant::now();
        let all: Vec<(i64, String)> = {
            let conn = lock(&self.conn);
            let mut st = conn.prepare("SELECT id, path FROM archives WHERE entries > 0 ORDER BY id").map_err(db)?;
            let v = st.query_map([], |r| Ok((r.get(0)?, r.get(1)?))).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            v
        };
        let mut total = 0;
        for (id, path) in &all {
            if stopping() {
                return Ok(());
            }
            let items = self.items(*id);
            match items {
                Ok(items) => {
                    total += items.len();
                    self.mem.write().unwrap_or_else(PoisonError::into_inner).insert(*id, path, &items);
                }
                Err(e) => {
                    warning!("{path}: {e}; it will be listed again");
                    lock(&self.conn).execute("UPDATE archives SET outcome = NULL, entries = 0, state = ?2 WHERE id = ?1", params![id, PENDING]).map_err(db)?;
                }
            }
        }
        self.mem().store.write().unwrap().shrink();
        if !all.is_empty() {
            info!("archives: loaded {total} entries of {} archive(s) in {} ms", all.len(), t.elapsed().as_millis());
        }
        Ok(())
    }

    fn items(&self, id: i64) -> Result<Vec<Item>, String> {
        let conn = lock(&self.conn);
        let mut st = conn.prepare("SELECT data FROM rows WHERE archive = ?1 ORDER BY first").map_err(db)?;
        let mut rows = st.query([id]).map_err(db)?;
        let mut out = Vec::new();
        while let Some(r) = rows.next().map_err(db)? {
            let data = r.get_ref(0).map_err(db)?.as_blob().map_err(|e| format!("archive index: {e}"))?;
            out.extend(unpack(data).ok_or("damaged entries in the archive index")?);
        }
        Ok(out)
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

    fn drop_rows(conn: &Connection, archive: i64) -> Result<(), String> {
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
        const WANTED: &str = "paused = 0 AND (state IN (0, 2) OR (state = 1 AND outcome IN ('partial', 'unreadable') AND version < ?1))";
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
        let state = {
            let mut leases = lock(&self.leases);
            let l = Self::leased(&mut leases, id, &c.lease)?;
            let Some(b) = &l.listing else { return Err(format!("archive {id}: call archive_begin first")) };
            if c.batches != b.seq || (empty && b.seq != 0) {
                return Err(format!("archive {id}: {} batches were received; the commit names {} with the outcome {}", b.seq, c.batches, c.outcome));
            }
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
                let steady = b.read == c.after;
                let state = match present {
                    None if old == UNAVAILABLE => UNAVAILABLE,
                    p if steady && p == Some(b.read) => CURRENT,
                    _ => STALE,
                };
                // Read while it changed: no stamp it could match later.
                let at = if steady { (b.read.size as i64, b.read.modified as i64) } else { (-1, -1) };
                tx.execute(
                    "UPDATE archives SET state = ?2, outcome = ?3, lsize = ?4, lmodified = ?5, entries = ?6, skipped = ?7, error = ?8, indexed = ?9, version = ?10, retry = 0 WHERE id = ?1",
                    params![id, state, c.outcome, at.0, at.1, b.entries as i64, c.skipped as i64, error, now() as i64, b.version],
                )
                .map_err(db)?;
                state
            };
            tx.commit().map_err(db)?;
            leases.remove(&id);
            state
        };
        if c.outcome != "busy" {
            let (path, items) = (self.path_of(id).unwrap_or_default(), self.items(id)?);
            // Until `load` has run it may still bring this archive in itself,
            // but it holds `changes` for that, so the result is the same.
            self.change_mem(|m| m.insert(id, &path, &items));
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

    pub fn status(&self) -> Result<Value, String> {
        let memory = self.mem().memory_bytes();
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
        let waiting: i64 = conn.query_row("SELECT count(*) FROM archives WHERE state IN (0, 2) AND paused = 0", [], |r| r.get(0)).map_err(db)?;
        let mut bytes = 0;
        for suffix in ["", "-wal", "-shm"] {
            if let Some(f) = &self.file {
                let mut p = f.clone().into_os_string();
                p.push(suffix);
                bytes += std::fs::metadata(&p).map(|m| m.len()).unwrap_or(0);
            }
        }
        Ok(json!({"scopes": scopes, "outcomes": outcomes, "store_bytes": bytes, "memory_bytes": memory, "waiting": waiting, "extensions": EXTENSIONS}))
    }
}

impl ArchiveDetails for ArchiveStore {
    fn details(&self, wanted: &[(i64, u32)]) -> Vec<Option<ArchiveDetail>> {
        let mut out = vec![None; wanted.len()];
        let mut order: Vec<usize> = (0..wanted.len()).collect();
        order.sort_by_key(|&i| wanted[i]);
        let conn = lock(&self.conn);
        let Ok(mut read) = conn.prepare("SELECT first, data FROM rows WHERE archive = ?1 AND first <= ?2 ORDER BY first DESC LIMIT 1") else { return out };
        // The row read last: hits of one archive share it.
        let mut row: Option<(i64, u32, Vec<Item>)> = None;
        for i in order {
            let (id, n) = wanted[i];
            if !row.as_ref().is_some_and(|(a, first, items)| *a == id && (*first..*first + items.len() as u32).contains(&n)) {
                let found: rusqlite::Result<Option<(u32, Vec<u8>)>> = read.query_row(params![id, n], |r| Ok((r.get(0)?, r.get(1)?))).optional();
                row = found.ok().flatten().and_then(|(first, data)| Some((id, first, unpack(&data)?)));
            }
            let Some((_, first, items)) = &row else { continue };
            let Some(item) = n.checked_sub(*first).and_then(|k| items.get(k as usize)) else { continue };
            let sum = match &item.sum {
                Sum::None => None,
                Sum::Crc(c) => Some(ArchiveSum { algo: "crc32".into(), value: format!("{c:08x}") }),
                Sum::Blake(b) => Some(ArchiveSum { algo: "blake2sp".into(), value: hex(b) }),
            };
            out[i] = Some(ArchiveDetail { path: item.path.clone(), stored: item.stored.clone(), sum });
        }
        out
    }

    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String> {
        let v = unhex32(value).ok_or("blake2sp: needs 64 hexadecimal digits.")?;
        let conn = lock(&self.conn);
        let mut st = conn.prepare("SELECT archive, entry FROM blake WHERE value = ?1 AND archive > 0").map_err(db)?;
        let v = st.query_map([&v[..]], |r| Ok((r.get(0)?, r.get(1)?))).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
        Ok(v)
    }
}

// ---------------------------------------------------------------- service side

/// Compares every scope with the name index.
pub fn reconcile_all(svc: &Service, store: &ArchiveStore) {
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

/// Loads the entries, then reconciles every minute, when asked and as soon as
/// a store becomes ready.
pub fn run(svc: Arc<Service>) {
    let Some(store) = &svc.archives else { return };
    if let Err(e) = store.load(|| svc.stopping()) {
        warning!("{e}");
    }
    let mut last: Option<Instant> = None;
    let mut seen: Vec<usize> = Vec::new();
    while !svc.stopping() {
        let ready = content::ready_slots(&svc);
        let misplaced = last.is_none_or(|t| t.elapsed() >= MISPLACED) && store.mem().misplaced.swap(false, Ordering::Relaxed);
        if store.poke.swap(false, Ordering::Relaxed) || misplaced || last.is_none_or(|t| t.elapsed() >= RECONCILE) || ready.iter().any(|id| !seen.contains(id)) {
            reconcile_all(&svc, store);
            if let Err(e) = store.clean() {
                warning!("{e}");
            }
            store.loaded.store(true, Ordering::Relaxed);
            last = Some(Instant::now());
        }
        seen = ready;
        std::thread::sleep(Duration::from_millis(250));
    }
}

#[cfg(test)]
#[path = "archives_tests.rs"]
mod tests;
