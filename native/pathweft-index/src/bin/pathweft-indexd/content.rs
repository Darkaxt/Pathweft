//! The content index (SPEC IDX-15..19): content scopes, per-file state, and
//! an FTS5 terms table filled by the user's worker over the pipe.
//!
//! The service never reads file contents. Text arrives in `content_put` and
//! only its terms are kept (the FTS5 table is contentless); chunks keep the
//! worker's location objects, which queries return.
//!
//! Scopes never overlap: adding a folder inside a scope is a no-op and adding
//! a parent absorbs the scopes below it, so every file belongs to one scope.

use crate::log::{info, warning};
use crate::security::LocalSd;
use crate::state::{Kind, Service, Slot};
use pathweft_index::ffi::{last_error, wide, CreateDirectoryW};
use pathweft_index::protocol::{ContentChunk, ContentScope, ContentScopeStatus, ContentStatus, Stamp};
use pathweft_index::query::{self, StoreRef};
use pathweft_index::store::{Rec, Store};
use rusqlite::{params, Connection, OptionalExtension, Transaction};
use serde_json::{json, Value};
use std::collections::hash_map::DefaultHasher;
use std::collections::{HashMap, HashSet};
use std::ffi::c_void;
use std::hash::{Hash, Hasher};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock, PoisonError};
use std::time::{Duration, Instant};

pub const PENDING: i64 = 0;
pub const CURRENT: i64 = 1;
pub const STALE: i64 = 2;
pub const FAILED: i64 = 3;
pub const UNSUPPORTED: i64 = 4;
pub const UNAVAILABLE: i64 = 5;

const LEASE: Duration = Duration::from_secs(600);
pub const MAX_CHUNK: usize = 64 << 10;
pub const MAX_FILE_TEXT: u64 = 64 << 20;
/// Serialized bytes of one chunk's location object.
pub const MAX_LOCATION: usize = 4 << 10;
const MAX_NEXT: u32 = 1000;
/// Parent steps followed when looking for a file's scope.
const MAX_WALK: usize = 1024;
const RECONCILE: Duration = Duration::from_secs(60);
/// SYSTEM and Administrators only (SPEC IDX-19).
const CONTENT_SDDL: &str = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)";

const SCHEMA: &str = "
CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value);
CREATE TABLE IF NOT EXISTS scopes(path TEXT PRIMARY KEY COLLATE NOCASE, added INT NOT NULL, reconciled INT NOT NULL DEFAULT 0, error TEXT);
CREATE TABLE IF NOT EXISTS files(
    id INTEGER PRIMARY KEY,
    path TEXT NOT NULL UNIQUE COLLATE NOCASE,
    size INT NOT NULL,
    modified INT NOT NULL,     -- UTC FILETIME, 0 unknown
    state INT NOT NULL,
    prior INT NOT NULL DEFAULT 0,   -- state before it became unavailable
    error TEXT,
    indexed INT NOT NULL DEFAULT 0,
    published INT NOT NULL DEFAULT 0,
    psize INT NOT NULL DEFAULT 0,   -- stamp the published terms were read at
    pmodified INT NOT NULL DEFAULT 0,
    version INT NOT NULL DEFAULT 0  -- extractor version of the last answer
);
CREATE INDEX IF NOT EXISTS files_state ON files(state);
CREATE TABLE IF NOT EXISTS chunks(id INTEGER PRIMARY KEY, file INT NOT NULL, location TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS chunks_file ON chunks(file);
CREATE VIRTUAL TABLE IF NOT EXISTS terms USING fts5(text, content='', contentless_delete=1, tokenize='unicode61 remove_diacritics 2');
INSERT OR IGNORE INTO meta(key, value) VALUES('schema', 1);
";

/// Schema 2 adds `files.key`, the case-folded path (see `fold`), which every
/// path lookup uses. Rows written by an older service (key NULL) are filled
/// in at open; older services ignore the column.
const SCHEMA_VERSION: i64 = 2;

pub fn state_name(s: i64) -> &'static str {
    match s {
        PENDING => "pending",
        CURRENT => "current",
        STALE => "stale",
        FAILED => "failed",
        UNSUPPORTED => "unsupported",
        _ => "unavailable",
    }
}

/// UTC FILETIME now.
pub fn now() -> u64 {
    let d = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap_or_default();
    116_444_736_000_000_000 + d.as_secs() * 10_000_000 + d.subsec_nanos() as u64 / 100
}

fn db(e: rusqlite::Error) -> String {
    format!("content index: {e}")
}

/// `X:\dir\` -> `X:\dir`, `X:\` -> `X:`. Absolute local or UNC paths only.
pub fn normalize(path: &str) -> Result<String, String> {
    let p = path.trim().trim_end_matches('\\');
    let b = p.as_bytes();
    let drive = b.len() >= 2 && b[0].is_ascii_alphabetic() && b[1] == b':' && (b.len() == 2 || b[2] == b'\\');
    let unc = p.starts_with(r"\\") && p[2..].contains('\\');
    if !(drive || unc) || p.split('\\').any(|c| c == "..") {
        return Err(format!("{path}: a content scope must be an absolute folder path (X:\\... or \\\\server\\share\\...)"));
    }
    Ok(if drive { format!("{}{}", p[..1].to_ascii_uppercase(), &p[1..]) } else { p.to_string() })
}

/// The one case fold for paths: Unicode lowercase, character by character
/// (no context rules), so `fold(a + b) == fold(a) + fold(b)` and folding
/// never makes a `\`.
pub fn fold(s: &str) -> String {
    if s.is_ascii() {
        return s.to_ascii_lowercase();
    }
    s.chars().flat_map(char::to_lowercase).collect()
}

/// Whether `path` is strictly below folder `dir` (case-insensitive).
pub fn under(path: &str, dir: &str) -> bool {
    let (p, d) = (fold(path), fold(dir));
    p.len() > d.len() && p.starts_with(d.as_str()) && p.as_bytes()[d.len()] == b'\\'
}

pub fn same(a: &str, b: &str) -> bool {
    a == b || fold(a) == fold(b)
}

/// `[lo, hi)` bounds of the folded keys of everything below `dir`: the keys
/// that start with `fold(dir) + "\"` (`]` follows `\` in byte order).
pub fn below(dir: &str) -> (String, String) {
    let d = fold(dir);
    (format!("{d}\\"), format!("{d}]"))
}

pub fn extension(path: &str) -> String {
    let name = path.rsplit('\\').next().unwrap_or("");
    name.rfind('.').map(|i| name[i + 1..].to_lowercase()).unwrap_or_default()
}

struct Lease {
    until: Instant,
    /// Text bytes staged so far; `None` until the first `content_put`.
    staged: Option<u64>,
}

struct Row {
    id: i64,
    path: String,
    size: u64,
    modified: u64,
    state: i64,
    prior: i64,
}

pub struct ContentStore {
    conn: Mutex<Connection>,
    file: Option<PathBuf>,
    leases: Mutex<HashMap<i64, Lease>>,
}

impl ContentStore {
    /// Opens `dir\content.db`, or an in-memory store for `None` (tests).
    pub fn open(dir: Option<&Path>) -> Result<ContentStore, String> {
        let file = dir.map(|d| d.join("content.db"));
        let mut conn = match &file {
            Some(f) => Connection::open(f).map_err(db)?,
            None => Connection::open_in_memory().map_err(db)?,
        };
        let _: String = conn.query_row("PRAGMA journal_mode=WAL", [], |r| r.get(0)).map_err(db)?;
        conn.execute_batch("PRAGMA synchronous=NORMAL; PRAGMA cache_size=-16000;").map_err(db)?;
        conn.execute_batch(SCHEMA).map_err(db)?;
        Self::migrate(&mut conn)?;
        // Chunks staged by a worker the service did not hear from again.
        conn.execute_batch("DELETE FROM terms WHERE rowid IN (SELECT id FROM chunks WHERE file < 0); DELETE FROM chunks WHERE file < 0;").map_err(db)?;
        Ok(ContentStore { conn: Mutex::new(conn), file, leases: Mutex::new(HashMap::new()) })
    }

    /// Brings a database of any earlier schema up to `SCHEMA_VERSION`.
    fn migrate(conn: &mut Connection) -> Result<(), String> {
        let has_key = conn.prepare("SELECT 1 FROM pragma_table_info('files') WHERE name = 'key'").and_then(|mut s| s.exists([])).map_err(db)?;
        let tx = conn.transaction().map_err(db)?;
        if !has_key {
            tx.execute_batch("ALTER TABLE files ADD COLUMN key TEXT").map_err(db)?;
        }
        // Keys of rows written before schema 2, or by an older service since.
        let missing: Vec<(i64, String)> = {
            let mut st = tx.prepare("SELECT id, path FROM files WHERE key IS NULL").map_err(db)?;
            let v = st.query_map([], |r| Ok((r.get(0)?, r.get(1)?))).map_err(db)?.collect::<Result<Vec<_>, _>>().map_err(db)?;
            v
        };
        let t = Instant::now();
        {
            let mut st = tx.prepare("UPDATE files SET key = ?2 WHERE id = ?1").map_err(db)?;
            for (id, path) in &missing {
                st.execute(params![id, fold(path)]).map_err(db)?;
            }
        }
        if !missing.is_empty() {
            info!("content index: folded keys for {} file(s) in {} ms", missing.len(), t.elapsed().as_millis());
        }
        // Scopes that overlap under the full case fold (an older service
        // compared ASCII only): the outer one absorbs, as in `scope_add`.
        let scopes: Vec<String> = {
            let mut st = tx.prepare("SELECT path FROM scopes ORDER BY added, path").map_err(db)?;
            let v = st.query_map([], |r| r.get(0)).map_err(db)?.collect::<Result<Vec<_>, _>>().map_err(db)?;
            v
        };
        for (i, s) in scopes.iter().enumerate() {
            let covered = scopes.iter().enumerate().any(|(j, t)| j != i && (under(s, t) || (j < i && same(s, t))));
            if covered {
                warning!("content scope {s} overlaps another scope; removed");
                tx.execute("DELETE FROM scopes WHERE path = ?1", [s]).map_err(db)?;
            }
        }
        tx.execute_batch("CREATE INDEX IF NOT EXISTS files_key ON files(key);").map_err(db)?;
        tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('schema', ?1)", [SCHEMA_VERSION]).map_err(db)?;
        tx.commit().map_err(db)
    }

    fn rows_below(conn: &Connection, dir: &str) -> Result<Vec<Row>, String> {
        let (lo, hi) = below(dir);
        let mut st = conn.prepare("SELECT id, path, size, modified, state, prior FROM files WHERE key >= ?1 AND key < ?2").map_err(db)?;
        let rows = st
            .query_map([lo, hi], |r| {
                Ok(Row { id: r.get(0)?, path: r.get(1)?, size: r.get::<_, i64>(2)? as u64, modified: r.get::<_, i64>(3)? as u64, state: r.get(4)?, prior: r.get(5)? })
            })
            .map_err(db)?
            .collect::<Result<Vec<_>, _>>()
            .map_err(db)?;
        Ok(rows)
    }

    fn purge(tx: &Transaction, id: i64) -> Result<(), String> {
        tx.execute("DELETE FROM terms WHERE rowid IN (SELECT id FROM chunks WHERE file = ?1 OR file = -?1)", [id]).map_err(db)?;
        tx.execute("DELETE FROM chunks WHERE file = ?1 OR file = -?1", [id]).map_err(db)?;
        tx.execute("DELETE FROM files WHERE id = ?1", [id]).map_err(db)?;
        Ok(())
    }

    /// The highest file id this database has had (kept in `meta` because
    /// SQLite reuses the top id once its row is deleted).
    fn max_id(conn: &Connection) -> Result<i64, String> {
        let kept: Option<i64> = conn.query_row("SELECT value FROM meta WHERE key = 'max_id'", [], |r| r.get(0)).optional().map_err(db)?;
        let now: i64 = conn.query_row("SELECT COALESCE(MAX(id), 0) FROM files", [], |r| r.get(0)).map_err(db)?;
        Ok(kept.unwrap_or(0).max(now))
    }

    fn drop_staged(conn: &Connection, id: i64) -> Result<(), String> {
        conn.execute("DELETE FROM terms WHERE rowid IN (SELECT id FROM chunks WHERE file = -?1)", [id]).map_err(db)?;
        conn.execute("DELETE FROM chunks WHERE file = -?1", [id]).map_err(db)?;
        Ok(())
    }

    // ------------------------------------------------------------ scopes

    pub fn scopes(&self) -> Result<Vec<ContentScope>, String> {
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        Self::scopes_in(&conn)
    }

    fn scopes_in(conn: &Connection) -> Result<Vec<ContentScope>, String> {
        let mut st = conn.prepare("SELECT path, added, reconciled, error FROM scopes ORDER BY path").map_err(db)?;
        let v = st
            .query_map([], |r| Ok(ContentScope { path: r.get(0)?, added: r.get::<_, i64>(1)? as u64, reconciled: r.get::<_, i64>(2)? as u64, error: r.get(3)?, paused: None }))
            .map_err(db)?
            .collect::<Result<Vec<_>, _>>()
            .map_err(db)?;
        Ok(v)
    }

    /// Adds a scope (IDX-15). Returns what happened, for the reply and log.
    /// The check and the change happen under one lock.
    pub fn scope_add(&self, path: &str) -> Result<String, String> {
        let p = normalize(path)?;
        let mut conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let existing = Self::scopes_in(&conn)?;
        if let Some(s) = existing.iter().find(|s| same(&p, &s.path) || under(&p, &s.path)) {
            return Ok(format!("{p} is already covered by the content scope {}", s.path));
        }
        let tx = conn.transaction().map_err(db)?;
        let absorbed: Vec<&ContentScope> = existing.iter().filter(|s| under(&s.path, &p)).collect();
        for s in &absorbed {
            tx.execute("DELETE FROM scopes WHERE path = ?1", [&s.path]).map_err(db)?;
        }
        tx.execute("INSERT INTO scopes(path, added) VALUES(?1, ?2)", params![p, now() as i64]).map_err(db)?;
        tx.commit().map_err(db)?;
        Ok(if absorbed.is_empty() { format!("{p} added") } else { format!("{p} added; it absorbs {} scope(s) below it", absorbed.len()) })
    }

    /// Removes an exact scope and purges its files (no other scope covers
    /// them, since scopes never overlap). Returns the purged file count.
    pub fn scope_remove(&self, path: &str) -> Result<usize, String> {
        let p = normalize(path)?;
        let mut conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let scope = Self::scopes_in(&conn)?.into_iter().find(|s| same(&s.path, &p)).ok_or_else(|| format!("{p} is not a content scope"))?;
        let rows = Self::rows_below(&conn, &scope.path)?;
        let tx = conn.transaction().map_err(db)?;
        for r in &rows {
            Self::purge(&tx, r.id)?;
        }
        tx.execute("DELETE FROM scopes WHERE path = ?1", [&scope.path]).map_err(db)?;
        tx.commit().map_err(db)?;
        drop(conn);
        let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
        for r in &rows {
            leases.remove(&r.id);
        }
        Ok(rows.len())
    }

    // ------------------------------------------------------------ reconcile

    /// Compares a scope with the name index (IDX-16). `listing` is every file
    /// below the scope with size and modified time, or why the store cannot
    /// say (its files become unavailable and keep their data).
    pub fn reconcile(&self, scope: &str, listing: Result<Vec<(String, u64, u64)>, String>) -> Result<(), String> {
        let mut conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let listing = match listing {
            Ok(l) => l,
            Err(reason) => {
                let rows = Self::rows_below(&conn, scope)?;
                let tx = conn.transaction().map_err(db)?;
                for r in rows.iter().filter(|r| r.state != UNAVAILABLE) {
                    tx.execute("UPDATE files SET prior = state, state = ?2 WHERE id = ?1", params![r.id, UNAVAILABLE]).map_err(db)?;
                }
                tx.execute("UPDATE scopes SET error = ?2 WHERE path = ?1", params![scope, reason]).map_err(db)?;
                return tx.commit().map_err(db);
            }
        };
        let rows = Self::rows_below(&conn, scope)?;
        let mut existing: HashMap<String, Row> = HashMap::with_capacity(rows.len());
        // Rows whose paths fold alike (an older service folded ASCII only).
        let mut doubles: Vec<i64> = Vec::new();
        for r in rows {
            if let Some(old) = existing.insert(fold(&r.path), r) {
                doubles.push(old.id);
            }
        }
        let mut new: Vec<(String, String, u64, u64)> = Vec::new();
        let mut seen: HashSet<String> = HashSet::with_capacity(listing.len());
        let mut skipped = 0usize;
        let tx = conn.transaction().map_err(db)?;
        // File ids are never handed out twice (a worker may still hold a
        // lease on a purged one): new rows continue above the highest id
        // this database has ever had, read before anything is purged.
        let mut next_id = Self::max_id(&tx)? + 1;
        for id in &doubles {
            Self::purge(&tx, *id)?;
        }
        for (path, size, modified) in listing {
            let key = fold(&path);
            // Names that differ only in case (case-sensitive folders): the
            // index keeps the first; paths are compared case-insensitively.
            if !seen.insert(key.clone()) {
                skipped += 1;
                continue;
            }
            let Some(r) = existing.remove(&key) else {
                new.push((path, key, size, modified));
                continue;
            };
            let changed = (size, modified) != (r.size, r.modified);
            let base = if r.state == UNAVAILABLE { r.prior } else { r.state };
            let state = match (changed, base) {
                (true, CURRENT) => STALE,
                (true, FAILED | UNSUPPORTED) => PENDING,
                (_, s) => s,
            };
            if changed {
                tx.execute(
                    "UPDATE files SET path = ?2, size = ?3, modified = ?4, state = ?5, error = NULL WHERE id = ?1",
                    params![r.id, path, size as i64, modified as i64, state],
                )
                .map_err(db)?;
            } else if state != r.state || path != r.path {
                tx.execute("UPDATE files SET path = ?2, state = ?3 WHERE id = ?1", params![r.id, path, state]).map_err(db)?;
            }
        }
        // Moves: a vanished file and a new one with the same extension, size
        // and known modified time, each unique on its side, keep the terms.
        let key = |p: &str, s: u64, m: u64| (extension(p), s, m);
        // Move key -> the vanished rows with it (id, state to keep).
        let mut gone_keys: HashMap<(String, u64, u64), Vec<(i64, i64)>> = HashMap::new();
        for r in existing.values().filter(|r| r.modified != 0) {
            let state = if r.state == UNAVAILABLE { r.prior } else { r.state };
            gone_keys.entry(key(&r.path, r.size, r.modified)).or_default().push((r.id, state));
        }
        let mut new_keys: HashMap<(String, u64, u64), usize> = HashMap::new();
        for (p, _, s, m) in &new {
            *new_keys.entry(key(p, *s, *m)).or_default() += 1;
        }
        let mut moved: HashSet<i64> = HashSet::new();
        let mut fresh: Vec<(String, String, u64, u64)> = Vec::new();
        for (p, k_path, s, m) in new {
            let k = key(&p, s, m);
            match gone_keys.get(&k) {
                Some(ids) if ids.len() == 1 && new_keys.get(&k) == Some(&1) && m != 0 => {
                    let (id, state) = ids[0];
                    tx.execute("UPDATE files SET path = ?2, key = ?3, state = ?4 WHERE id = ?1", params![id, p, k_path, state]).map_err(db)?;
                    moved.insert(id);
                }
                _ => fresh.push((p, k_path, s, m)),
            }
        }
        let gone: Vec<i64> = existing.values().filter(|r| !moved.contains(&r.id)).map(|r| r.id).chain(doubles.iter().copied()).collect();
        for r in existing.values().filter(|r| !moved.contains(&r.id)) {
            Self::purge(&tx, r.id)?;
        }
        {
            let mut ins = tx.prepare("INSERT INTO files(id, path, key, size, modified, state) VALUES(?1, ?2, ?3, ?4, ?5, ?6)").map_err(db)?;
            for (p, k, s, m) in &fresh {
                ins.execute(params![next_id, p, k, *s as i64, *m as i64, PENDING]).map_err(db)?;
                next_id += 1;
            }
        }
        tx.execute("INSERT OR REPLACE INTO meta(key, value) VALUES('max_id', ?1)", [next_id - 1]).map_err(db)?;
        tx.execute("UPDATE scopes SET reconciled = ?2, error = NULL WHERE path = ?1", params![scope, now() as i64]).map_err(db)?;
        tx.commit().map_err(db)?;
        drop(conn);
        if !gone.is_empty() {
            let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
            for id in &gone {
                leases.remove(id);
            }
        }
        let purged = existing.len() - moved.len() + doubles.len();
        if purged > 0 || !fresh.is_empty() || !moved.is_empty() {
            info!("content {scope}: {} new, {} moved, {purged} removed", fresh.len(), moved.len());
        }
        if skipped > 0 {
            info!("content {scope}: {skipped} file(s) skipped: their paths differ from another file's only in case");
        }
        Ok(())
    }

    // ------------------------------------------------------------ worker

    /// Files to read (IDX-17), each leased for 10 minutes.
    pub fn next(&self, count: u32, version: u32) -> Result<Vec<Value>, String> {
        let count = if count == 0 { 50 } else { count.min(MAX_NEXT) } as usize;
        let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
        let t = Instant::now();
        leases.retain(|_, l| l.until > t);
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let mut st = conn
            .prepare(
                "SELECT id, path, size, modified FROM files
                 WHERE state = 0 OR (state = 2 AND (error IS NULL OR version < ?1)) OR (state IN (3, 4) AND version < ?1)
                 ORDER BY id LIMIT ?2",
            )
            .map_err(db)?;
        let limit = (count + leases.len()) as i64;
        let rows = st
            .query_map(params![version as i64, limit], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?, r.get::<_, i64>(2)?, r.get::<_, i64>(3)?)))
            .map_err(db)?
            .collect::<Result<Vec<_>, _>>()
            .map_err(db)?;
        let mut out = Vec::new();
        for (id, path, size, modified) in rows {
            if out.len() == count {
                break;
            }
            if leases.contains_key(&id) {
                continue;
            }
            leases.insert(id, Lease { until: t + LEASE, staged: None });
            out.push(json!({"id": id, "path": path, "size": size, "modified": modified}));
        }
        Ok(out)
    }

    pub fn path_of(&self, id: i64) -> Option<String> {
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        conn.query_row("SELECT path FROM files WHERE id = ?1", [id], |r| r.get(0)).optional().ok().flatten()
    }

    /// Stages chunks; on `last`, publishes them in one transaction (IDX-17).
    /// `present` is the name index's stamp of the file now, if it has one.
    #[allow(clippy::too_many_arguments)]
    pub fn put(&self, id: i64, version: u32, read: Stamp, after: Stamp, chunks: &[ContentChunk], last: bool, present: Option<Stamp>) -> Result<(), String> {
        if let Some(c) = chunks.iter().find(|c| c.text.len() > MAX_CHUNK) {
            return Err(format!("a chunk has {} bytes of text; the limit is {MAX_CHUNK}", c.text.len()));
        }
        let locations: Vec<String> = chunks.iter().map(|c| serde_json::to_string(&c.location).unwrap_or_else(|_| "null".into())).collect();
        if let Some(l) = locations.iter().find(|l| l.len() > MAX_LOCATION) {
            return Err(format!("a chunk's location has {} bytes; the limit is {MAX_LOCATION}", l.len()));
        }
        let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
        let mut conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let state: Option<i64> = conn.query_row("SELECT state FROM files WHERE id = ?1", [id], |r| r.get(0)).optional().map_err(db)?;
        match state {
            None => return Err(format!("content file {id} is unknown (removed from its scope?)")),
            Some(UNAVAILABLE) => return Err(format!("content file {id} is unavailable: its store is not ready")),
            _ => {}
        }
        // Only a file handed out by `content_next` and still leased: after its
        // lease ended (or its row was removed) it is handed out again.
        let Some(lease) = leases.get_mut(&id).filter(|l| l.until > Instant::now()) else {
            return Err(format!("content file {id} is not leased (its lease ended or it was removed); ask content_next again"));
        };
        if lease.staged.is_none() {
            Self::drop_staged(&conn, id)?;
            lease.staged = Some(0);
        }
        let bytes: u64 = chunks.iter().map(|c| c.text.len() as u64).sum();
        if lease.staged.unwrap() + bytes > MAX_FILE_TEXT {
            Self::drop_staged(&conn, id)?;
            leases.remove(&id);
            return Err(format!("more than {MAX_FILE_TEXT} bytes of text for one file; staged chunks were dropped"));
        }
        let tx = conn.transaction().map_err(db)?;
        {
            let mut chunk = tx.prepare("INSERT INTO chunks(file, location) VALUES(?1, ?2)").map_err(db)?;
            let mut term = tx.prepare("INSERT INTO terms(rowid, text) VALUES(?1, ?2)").map_err(db)?;
            for (c, location) in chunks.iter().zip(&locations) {
                chunk.execute(params![-id, location]).map_err(db)?;
                term.execute(params![tx.last_insert_rowid(), c.text]).map_err(db)?;
            }
        }
        if last {
            tx.execute("DELETE FROM terms WHERE rowid IN (SELECT id FROM chunks WHERE file = ?1)", [id]).map_err(db)?;
            tx.execute("DELETE FROM chunks WHERE file = ?1", [id]).map_err(db)?;
            tx.execute("UPDATE chunks SET file = ?1 WHERE file = -?1", [id]).map_err(db)?;
            let state = if read == after && present == Some(read) { CURRENT } else { STALE };
            let (size, modified) = present.map(|p| (Some(p.size as i64), Some(p.modified as i64))).unwrap_or((None, None));
            tx.execute(
                "UPDATE files SET state = ?2, error = NULL, indexed = ?3, published = 1, psize = ?4, pmodified = ?5, version = ?6,
                 size = COALESCE(?7, size), modified = COALESCE(?8, modified) WHERE id = ?1",
                params![id, state, now() as i64, read.size as i64, read.modified as i64, version as i64, size, modified],
            )
            .map_err(db)?;
        }
        tx.commit().map_err(db)?;
        if last {
            leases.remove(&id);
        } else if let Some(l) = leases.get_mut(&id) {
            l.until = Instant::now() + LEASE;
            l.staged = Some(l.staged.unwrap_or(0) + bytes);
        }
        Ok(())
    }

    /// Records a failed read (IDX-17). A file that changed since the worker
    /// read it stays queued.
    pub fn fail(&self, id: i64, version: u32, read: Stamp, error: &str, unsupported: bool) -> Result<(), String> {
        let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
        leases.remove(&id);
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        Self::drop_staged(&conn, id)?;
        let row: Option<(i64, i64, i64, i64)> = conn
            .query_row("SELECT state, size, modified, published FROM files WHERE id = ?1", [id], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)))
            .optional()
            .map_err(db)?;
        let Some((state, size, modified, published)) = row else { return Err(format!("content file {id} is unknown")) };
        if state == UNAVAILABLE || (read.size as i64, read.modified as i64) != (size, modified) {
            return Ok(());
        }
        let state = if published != 0 { STALE } else if unsupported { UNSUPPORTED } else { FAILED };
        let error: String = error.chars().take(1000).collect();
        conn.execute("UPDATE files SET state = ?2, error = ?3, version = ?4 WHERE id = ?1", params![id, state, error, version as i64]).map_err(db)?;
        Ok(())
    }

    // ------------------------------------------------------------ reporting

    /// Badge states of the files directly in `folder`.
    pub fn state(&self, folder: &str) -> Result<Vec<Value>, String> {
        let dir = folder.trim_end_matches('\\');
        let (lo, hi) = below(dir);
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let mut st = conn.prepare("SELECT path, key, state, indexed, error FROM files WHERE key >= ?1 AND key < ?2 ORDER BY path").map_err(db)?;
        let rows = st
            .query_map([&lo, &hi], |r| {
                Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?, r.get::<_, i64>(2)?, r.get::<_, i64>(3)?, r.get::<_, Option<String>>(4)?))
            })
            .map_err(db)?
            .collect::<Result<Vec<_>, _>>()
            .map_err(db)?;
        Ok(rows
            .into_iter()
            .filter(|(_, key, ..)| !key[lo.len()..].contains('\\'))
            .map(|(path, _, state, indexed, error)| json!({"path": path, "state": state_name(state), "indexed": indexed, "error": error}))
            .collect())
    }

    /// Empties the database's page cache; a search fills it again.
    fn release_memory(&self) {
        let _ = self.conn.lock().unwrap_or_else(PoisonError::into_inner).execute_batch("PRAGMA shrink_memory;");
    }

    /// Drops chunks staged under leases that expired (a worker that stopped
    /// part way). Returns how many files' staged chunks were dropped.
    pub fn clean_staged(&self) -> Result<usize, String> {
        let mut leases = self.leases.lock().unwrap_or_else(PoisonError::into_inner);
        let t = Instant::now();
        leases.retain(|_, l| l.until > t);
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let staged: Vec<i64> = {
            let mut st = conn.prepare("SELECT DISTINCT -file FROM chunks WHERE file < 0").map_err(db)?;
            let v = st.query_map([], |r| r.get(0)).map_err(db)?.collect::<Result<Vec<_>, _>>().map_err(db)?;
            v
        };
        let mut n = 0;
        for id in staged.into_iter().filter(|id| !leases.contains_key(id)) {
            Self::drop_staged(&conn, id)?;
            n += 1;
        }
        Ok(n)
    }

    pub fn status(&self) -> Result<ContentStatus, String> {
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let scopes = Self::scopes_in(&conn)?;
        let mut out = ContentStatus::default();
        for s in scopes {
            let mut c = ContentScopeStatus { path: s.path.clone(), reconciled: s.reconciled, error: s.error.clone(), ..Default::default() };
            for r in Self::rows_below(&conn, &s.path)? {
                c.files += 1;
                match r.state {
                    PENDING => c.pending += 1,
                    CURRENT => c.current += 1,
                    STALE => c.stale += 1,
                    FAILED => c.failed += 1,
                    UNSUPPORTED => c.unsupported += 1,
                    _ => c.unavailable += 1,
                }
            }
            out.scopes.push(c);
        }
        let waiting: i64 = conn.query_row("SELECT count(*) FROM files WHERE state = 0 OR (state = 2 AND error IS NULL)", [], |r| r.get(0)).map_err(db)?;
        out.waiting = waiting as u64;
        if let Some(f) = &self.file {
            for suffix in ["", "-wal", "-shm"] {
                let mut p = f.clone().into_os_string();
                p.push(suffix);
                out.store_bytes += std::fs::metadata(&p).map(|m| m.len()).unwrap_or(0);
            }
        }
        Ok(out)
    }
}

impl query::Content for ContentStore {
    fn matching(&self, expr: &str) -> Result<Vec<String>, String> {
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let mut st = conn
            .prepare("SELECT DISTINCT f.path FROM terms JOIN chunks c ON c.id = terms.rowid JOIN files f ON f.id = c.file WHERE terms MATCH ?1 AND f.state IN (1, 2)")
            .map_err(db)?;
        let v = st.query_map([expr], |r| r.get(0)).map_err(db)?.collect::<Result<Vec<String>, _>>().map_err(|e| format!("content search failed: {e}"))?;
        Ok(v)
    }

    fn locations(&self, path: &str, exprs: &[String], limit: u32) -> Vec<Value> {
        let expr = exprs.iter().map(|e| format!("({e})")).collect::<Vec<_>>().join(" OR ");
        let conn = self.conn.lock().unwrap_or_else(PoisonError::into_inner);
        let run = || -> rusqlite::Result<Vec<Value>> {
            let id: Option<i64> = conn.query_row("SELECT id FROM files WHERE key = ?1 AND state IN (1, 2)", [fold(path.trim_end_matches('\\'))], |r| r.get(0)).optional()?;
            let Some(id) = id else {
                return Ok(Vec::new());
            };
            let (lo, hi): (Option<i64>, Option<i64>) = conn.query_row("SELECT min(id), max(id) FROM chunks WHERE file = ?1", [id], |r| Ok((r.get(0)?, r.get(1)?)))?;
            let (Some(lo), Some(hi)) = (lo, hi) else { return Ok(Vec::new()) };
            let mut st = conn.prepare(
                "SELECT location FROM chunks WHERE file = ?1 AND id IN (SELECT rowid FROM terms WHERE terms MATCH ?2 AND rowid BETWEEN ?3 AND ?4) ORDER BY id LIMIT ?5",
            )?;
            let v = st
                .query_map(params![id, expr, lo, hi, limit as i64], |r| r.get::<_, String>(0))?
                .filter_map(|s| s.ok().and_then(|s| serde_json::from_str::<Value>(&s).ok()))
                .collect();
            Ok(v)
        };
        run().unwrap_or_else(|e| {
            warning!("content locations for {path}: {e}");
            Vec::new()
        })
    }
}

// ---------------------------------------------------------------- service side

const SE_FILE_OBJECT: i32 = 1;
const PROTECTED_DACL_SECURITY_INFORMATION: u32 = 0x8000_0000;

#[link(name = "advapi32")]
extern "system" {
    fn GetSecurityDescriptorDacl(sd: *mut c_void, present: *mut i32, dacl: *mut *mut c_void, defaulted: *mut i32) -> i32;
    fn SetNamedSecurityInfoW(name: *const u16, object_type: i32, info: u32, owner: *mut c_void, group: *mut c_void, dacl: *mut c_void, sacl: *mut c_void) -> u32;
}

/// Gives an existing folder the protected content DACL; Windows passes the
/// inherited entries on to the files already in it.
fn protect_existing(dir: &Path, sd: &LocalSd) -> Result<(), String> {
    let (mut present, mut defaulted) = (0i32, 0i32);
    let mut dacl: *mut c_void = std::ptr::null_mut();
    if unsafe { GetSecurityDescriptorDacl(sd.0, &mut present, &mut dacl, &mut defaulted) } == 0 || present == 0 || dacl.is_null() {
        return Err("bad content folder descriptor".into());
    }
    let info = pathweft_index::ffi::DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION;
    let null = std::ptr::null_mut();
    let rc = unsafe { SetNamedSecurityInfoW(wide(&dir.to_string_lossy()).as_ptr(), SE_FILE_OBJECT, info, null, null, dacl, null) };
    if rc != 0 {
        return Err(format!("protecting {} failed: error {rc}", dir.display()));
    }
    Ok(())
}

pub fn open_dir(dir: &Path, protect: bool) -> Result<ContentStore, String> {
    prepare_dir(dir, protect)?;
    ContentStore::open(Some(dir))
}

/// Creates a data folder (protected for the service). With `protect`, a
/// folder that already exists gets the protected DACL too.
pub fn prepare_dir(dir: &Path, protect: bool) -> Result<(), String> {
    let sd = if protect { Some(LocalSd::from_sddl(CONTENT_SDDL).ok_or("bad content folder descriptor")?) } else { None };
    if !dir.exists() {
        if let Some(parent) = dir.parent() {
            std::fs::create_dir_all(parent).map_err(|e| format!("{}: {e}", parent.display()))?;
        }
        match &sd {
            Some(sd) => {
                let sa = sd.attributes();
                if unsafe { CreateDirectoryW(wide(&dir.to_string_lossy()).as_ptr(), &sa) } == 0 {
                    return Err(format!("creating {} failed: error {}", dir.display(), last_error()));
                }
            }
            None => std::fs::create_dir_all(dir).map_err(|e| format!("{}: {e}", dir.display()))?,
        }
    } else if let Some(sd) = &sd {
        protect_existing(dir, sd)?;
    }
    Ok(())
}

/// Whether a slot's store can answer for its files: it has a tree, even if
/// a re-read or rescan is replacing it.
fn ready(slot: &Slot) -> bool {
    matches!(slot.state(), "ready" | "scanning" | "reloading")
}

/// The most specific store whose root is `path` or above it.
pub fn covering<'a>(slots: &'a [Arc<Slot>], path: &str) -> Option<&'a Arc<Slot>> {
    slots.iter().filter(|s| same(path, s.name.trim_end_matches('\\')) || under(path, s.name.trim_end_matches('\\'))).max_by_key(|s| s.name.len())
}

type Listing = Vec<(String, u64, u64)>;
/// Hash of a folded path -> (slot, record) of the file, from the last
/// reconcile; `present` checks a hint before trusting it.
type Hints = HashMap<u64, (usize, u32)>;

fn hints() -> &'static Mutex<Hints> {
    static HINTS: OnceLock<Mutex<Hints>> = OnceLock::new();
    HINTS.get_or_init(|| Mutex::new(HashMap::new()))
}

fn hint_key(path: &str) -> u64 {
    let mut h = DefaultHasher::new();
    fold(path.trim_end_matches('\\')).hash(&mut h);
    h.finish()
}

/// The scope (index into the caller's list) whose folder record is the
/// nearest strict ancestor of `r`, if any.
fn scope_of(st: &Store, r: u32, tops: &HashMap<u32, usize>) -> Option<usize> {
    let mut cur = r;
    for _ in 0..MAX_WALK {
        if cur == st.root {
            return None;
        }
        cur = st.get(cur)?.parent;
        if let Some(&i) = tops.get(&cur) {
            return Some(i);
        }
    }
    None
}

/// Gives `each` every file of one store that is below one of `scopes` and
/// whose name `wanted` accepts, with the scope's position, in one pass over
/// the records (IDX-16). Returns, per scope, why it has no listing.
pub fn visit(sr: &StoreRef, scopes: &[String], wanted: impl Fn(&str) -> bool, mut each: impl FnMut(usize, u32, &Rec, &str)) -> Vec<Result<(), String>> {
    let mut out: Vec<Result<(), String>> = Vec::with_capacity(scopes.len());
    let mut tops: HashMap<u32, usize> = HashMap::new();
    for (i, found) in query::resolve_paths(std::slice::from_ref(sr), scopes, true).into_iter().enumerate() {
        out.push(match found {
            None => Err("the folder is not in the index".into()),
            Some((_, rec)) => match tops.get(&rec) {
                Some(&j) => Err(format!("the same folder as the scope {}", scopes[j])),
                None => {
                    tops.insert(rec, i);
                    Ok(())
                }
            },
        });
    }
    if tops.is_empty() {
        return out;
    }
    let mut path = String::new();
    let len = sr.store.read().unwrap().recs.len();
    let mut start = 0;
    while start < len {
        let st = sr.store.read().unwrap();
        let end = (start + query::CHUNK).min(st.recs.len());
        for r in start as u32..end as u32 {
            let x = &st.recs[r as usize];
            if !x.live() || x.is_dir() || !wanted(st.name(r)) {
                continue;
            }
            let Some(i) = scope_of(&st, r, &tops) else { continue };
            if st.full_path(r, &mut path) {
                each(i, r, x, &path);
            }
        }
        if end <= start {
            break; // the store shrank below this point
        }
        start = end;
    }
    out
}

/// The files of every scope in one store; records each in `hints`.
fn store_listings(sr: &StoreRef, scopes: &[String], hints: &mut Hints) -> Vec<Result<Listing, String>> {
    let mut lists: Vec<Listing> = scopes.iter().map(|_| Vec::new()).collect();
    let tops = visit(sr, scopes, |_| true, |i, r, rec, path| {
        hints.insert(hint_key(path), (sr.slot, r));
        lists[i].push((path.to_string(), rec.size, rec.mtime));
    });
    tops.into_iter().zip(lists).map(|(t, l)| t.map(|()| l)).collect()
}

/// The name index's view of each scope: `list` is called once per store, with
/// all of that store's scopes.
pub fn listings<T>(scopes: &[String], slots: &[Arc<Slot>], refs: &[StoreRef], mut list: impl FnMut(&StoreRef, &[String]) -> Vec<Result<T, String>>) -> Vec<Result<T, String>> {
    let mut out: Vec<Result<T, String>> = scopes.iter().map(|_| Err(String::new())).collect();
    let mut by_store: HashMap<usize, Vec<usize>> = HashMap::new();
    for (i, scope) in scopes.iter().enumerate() {
        let Some(slot) = covering(slots, scope) else {
            out[i] = Err("not on an indexed volume or folder".into());
            continue;
        };
        if !ready(slot) {
            out[i] = Err(format!("{} is {}", slot.name, slot.state()));
        } else if !refs.iter().any(|r| r.slot == slot.id) {
            out[i] = Err(format!("{} is not loaded", slot.name));
        } else {
            by_store.entry(slot.id).or_default().push(i);
        }
    }
    for (slot, idx) in by_store {
        let Some(sr) = refs.iter().find(|r| r.slot == slot) else { continue };
        let paths: Vec<String> = idx.iter().map(|&i| scopes[i].clone()).collect();
        for (i, l) in idx.into_iter().zip(list(sr, &paths)) {
            out[i] = l;
        }
    }
    out
}

pub fn reconcile_all(svc: &Service) {
    let Some(store) = &svc.content else { return };
    let scopes = match store.scopes() {
        Ok(s) => s,
        Err(e) => {
            warning!("{e}");
            return;
        }
    };
    let (slots, refs) = svc.snapshot();
    let paths: Vec<String> = scopes.into_iter().map(|s| s.path).collect();
    let mut fresh = Hints::new();
    let lists = listings(&paths, &slots, &refs, |sr, p| store_listings(sr, p, &mut fresh));
    *hints().lock().unwrap_or_else(PoisonError::into_inner) = fresh;
    for (path, listing) in paths.iter().zip(lists) {
        if let Err(e) = store.reconcile(path, listing) {
            warning!("content {path}: {e}");
        }
    }
}

/// How often the loop looks for a store that has become ready.
const READY_CHECK: Duration = Duration::from_secs(2);

/// The stores that can answer now.
pub fn ready_slots(svc: &Service) -> Vec<usize> {
    svc.all().iter().filter(|s| ready(s)).map(|s| s.id).collect()
}

/// The reconcile loop: every minute, when poked, and as soon as a store
/// becomes ready (after a start, a user's sign-in or a volume's return), so
/// unavailable files come back without waiting for the minute.
pub fn run(svc: Arc<Service>) {
    while !svc.stopping() {
        reconcile_all(&svc);
        if let Some(c) = &svc.content {
            match c.clean_staged() {
                Ok(0) => {}
                Ok(n) => info!("content: dropped the staged chunks of {n} file(s) whose lease expired"),
                Err(e) => warning!("{e}"),
            }
            c.release_memory();
        }
        let seen = ready_slots(&svc);
        let until = Instant::now() + RECONCILE;
        loop {
            let left = until.saturating_duration_since(Instant::now());
            if left.is_zero() || svc.content_wait(left.min(READY_CHECK)) || ready_slots(&svc).iter().any(|id| !seen.contains(id)) {
                break;
            }
        }
    }
}

/// The stamp of file record `r` of `sr` if it is still the file at `path`.
fn stamp_at(sr: &StoreRef, r: u32, path: &str) -> Option<Stamp> {
    let st = sr.store.read().unwrap();
    let rec = st.get(r)?;
    if rec.is_dir() {
        return None;
    }
    let mut full = String::new();
    (st.full_path(r, &mut full) && same(full.trim_end_matches('\\'), path.trim_end_matches('\\'))).then_some(Stamp { size: rec.size, modified: rec.mtime })
}

/// The name index's stamp of a file, for `content_put`. Uses the record the
/// last reconcile listed for the path (one parent-chain walk); only a file
/// whose record moved since then costs a search of the stores.
pub fn present(refs: &[StoreRef], path: &str) -> Option<Stamp> {
    let key = hint_key(path);
    let hint = hints().lock().unwrap_or_else(PoisonError::into_inner).get(&key).copied();
    if let Some((slot, r)) = hint {
        if let Some(stamp) = refs.iter().find(|s| s.slot == slot).and_then(|sr| stamp_at(sr, r, path)) {
            return Some(stamp);
        }
    }
    let (slot, r) = query::resolve_paths(refs, &[path.to_string()], false)[0]?;
    let sr = refs.iter().find(|s| s.slot == slot)?;
    let st = sr.store.read().unwrap();
    let rec = st.get(r).filter(|rec| !rec.is_dir())?;
    hints().lock().unwrap_or_else(PoisonError::into_inner).insert(key, (slot, r));
    Some(Stamp { size: rec.size, modified: rec.mtime })
}

/// Who may see `content_state` for a folder: its folder root's owner, or a
/// caller who may list it.
pub fn may_list(svc: &Service, sid: &str, token: pathweft_index::ffi::HANDLE, folder: &str) -> bool {
    let slots = svc.all();
    let dir = folder.trim_end_matches('\\');
    if let Some(s) = covering(&slots, dir) {
        if let Kind::Folder(f) = &s.kind {
            return f.owner.eq_ignore_ascii_case(sid);
        }
    }
    crate::security::list_access(dir, token) == Some(true)
}

#[cfg(test)]
mod tests {
    use super::*;
    use pathweft_index::query::Content;

    fn st(size: u64, modified: u64) -> Stamp {
        Stamp { size, modified }
    }
    fn files(v: &[(&str, u64, u64)]) -> Result<Vec<(String, u64, u64)>, String> {
        Ok(v.iter().map(|(p, s, m)| (p.to_string(), *s, *m)).collect())
    }
    fn chunk(line: u64, text: &str) -> ContentChunk {
        ContentChunk { location: json!({"line": line, "column": 1, "offset": 0}), text: text.into() }
    }
    fn states(c: &ContentStore, folder: &str) -> Vec<(String, String)> {
        c.state(folder).unwrap().iter().map(|v| (v["path"].as_str().unwrap().to_string(), v["state"].as_str().unwrap().to_string())).collect()
    }
    fn ids(c: &ContentStore, version: u32) -> Vec<(i64, String)> {
        c.next(100, version).unwrap().iter().map(|v| (v["id"].as_i64().unwrap(), v["path"].as_str().unwrap().to_string())).collect()
    }
    fn release(c: &ContentStore) {
        c.leases.lock().unwrap_or_else(PoisonError::into_inner).clear();
    }

    #[test]
    fn scope_paths_normalize_and_compare_by_component() {
        assert_eq!(normalize(r"d:\Docs\").unwrap(), r"D:\Docs");
        assert_eq!(normalize(r"D:\").unwrap(), "D:");
        assert_eq!(normalize(r"\\server\share\x").unwrap(), r"\\server\share\x");
        for bad in ["Docs", r"D:\a\..\b", r"\\server", ""] {
            assert!(normalize(bad).is_err(), "{bad}");
        }
        assert!(under(r"D:\Docs\a.txt", r"d:\docs"));
        assert!(!under(r"D:\Docs2\a.txt", r"D:\Docs"));
        assert!(!under(r"D:\Docs", r"D:\Docs"));
        assert!(under(r"D:\x", "D:"));
        assert_eq!(below(r"D:\Ä_b%"), (r"d:\ä_b%\".to_string(), r"d:\ä_b%]".to_string()));
        // One Unicode fold everywhere.
        assert!(under(r"D:\ÄPFEL\x.txt", r"d:\äpfel"));
        assert!(same(r"D:\Äpfel", r"d:\äPFEL"));
        assert!(!under(r"D:\Äpfelkuchen\x", r"D:\Äpfel"));
        assert_eq!(fold("ΟΔΟΣ\\x"), "οδοσ\\x", "no context rules: a prefix folds like the whole");
    }

    #[test]
    fn non_ascii_case_is_one_scope_and_one_file() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\Äpfel").unwrap();
        assert!(c.scope_add(r"d:\äpfel").unwrap().contains("already covered"));
        assert!(c.scope_add(r"D:\ÄPFEL\Sub").unwrap().contains("already covered"));
        assert_eq!(c.scopes().unwrap().len(), 1);
        c.reconcile(r"D:\Äpfel", files(&[(r"D:\Äpfel\Über.txt", 1, 1)])).unwrap();
        // The same file listed with different non-ASCII case is the same row.
        c.reconcile(r"D:\Äpfel", files(&[(r"D:\äpfel\über.txt", 1, 1)])).unwrap();
        assert_eq!(states(&c, r"d:\ÄPFEL"), vec![(r"D:\äpfel\über.txt".into(), "pending".into())]);
        let id = ids(&c, 1)[0].0;
        c.put(id, 1, st(1, 1), st(1, 1), &[chunk(3, "kuchen")], true, Some(st(1, 1))).unwrap();
        assert_eq!(c.locations(r"D:\ÄPFEL\ÜBER.TXT", &["\"kuchen\"".into()], 5).len(), 1);
        assert_eq!(c.status().unwrap().scopes[0].current, 1);
        assert_eq!(c.scope_remove(r"d:\äPFEL").unwrap(), 1);
        assert!(c.scopes().unwrap().is_empty());
    }

    #[test]
    fn listing_names_that_differ_only_in_case_do_not_abort_reconcile() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\Wsl").unwrap();
        c.reconcile(r"D:\Wsl", files(&[(r"D:\Wsl\make.txt", 1, 1), (r"D:\Wsl\Make.txt", 2, 2), (r"D:\Wsl\ä.txt", 3, 3), (r"D:\Wsl\Ä.txt", 4, 4)])).unwrap();
        let s = states(&c, r"D:\Wsl");
        assert_eq!(s.len(), 2, "{s:?}");
        assert!(c.status().unwrap().scopes[0].reconciled > 0);
    }

    #[test]
    fn many_moves_keep_their_terms() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\Big").unwrap();
        let before: Vec<(String, u64, u64)> = (0..2000u64).map(|i| (format!(r"D:\Big\old\f{i}.txt"), i + 1, 1000 + i)).collect();
        c.reconcile(r"D:\Big", Ok(before)).unwrap();
        let after: Vec<(String, u64, u64)> = (0..2000u64).map(|i| (format!(r"D:\Big\new\f{i}.txt"), i + 1, 1000 + i)).collect();
        c.reconcile(r"D:\Big", Ok(after)).unwrap();
        assert!(states(&c, r"D:\Big\old").is_empty());
        let moved = states(&c, r"D:\Big\new");
        assert_eq!(moved.len(), 2000);
        let got: Vec<i64> = c.next(1000, 1).unwrap().iter().map(|v| v["id"].as_i64().unwrap()).collect();
        assert!(got.iter().all(|&i| i <= 2000), "moved rows keep their ids");
    }

    #[test]
    fn locations_are_bounded_and_expired_staging_is_cleaned() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\L").unwrap();
        c.reconcile(r"D:\L", files(&[(r"D:\L\a.txt", 1, 1)])).unwrap();
        let id = ids(&c, 1)[0].0;
        let fat = ContentChunk { location: json!({"pad": "x".repeat(MAX_LOCATION)}), text: "t".into() };
        assert!(c.put(id, 1, st(1, 1), st(1, 1), &[fat], false, None).unwrap_err().contains("location"));
        c.put(id, 1, st(1, 1), st(1, 1), &[chunk(1, "partial")], false, None).unwrap();
        let staged = |c: &ContentStore| -> i64 { c.conn.lock().unwrap_or_else(PoisonError::into_inner).query_row("SELECT count(*) FROM chunks WHERE file < 0", [], |r| r.get(0)).unwrap() };
        assert_eq!(c.clean_staged().unwrap(), 0, "a live lease keeps its staged chunks");
        assert_eq!(staged(&c), 1);
        release(&c);
        assert_eq!(c.clean_staged().unwrap(), 1);
        assert_eq!(staged(&c), 0);
    }

    #[test]
    fn migration_adds_folded_keys_and_drops_overlapping_scopes() {
        let mut conn = Connection::open_in_memory().unwrap();
        conn.execute_batch(SCHEMA).unwrap();
        conn.execute_batch(
            r"INSERT INTO scopes(path, added) VALUES('D:\Äpfel', 1), ('D:\äpfel', 2), ('D:\ÄPFEL\x', 3), ('E:\Other', 4);
              INSERT INTO files(path, size, modified, state) VALUES('D:\Äpfel\Ü.txt', 1, 1, 0);",
        )
        .unwrap();
        ContentStore::migrate(&mut conn).unwrap();
        ContentStore::migrate(&mut conn).unwrap(); // idempotent
        let key: String = conn.query_row("SELECT key FROM files", [], |r| r.get(0)).unwrap();
        assert_eq!(key, r"d:\äpfel\ü.txt");
        let scopes: Vec<String> = ContentStore::scopes_in(&conn).unwrap().into_iter().map(|s| s.path).collect();
        assert_eq!(scopes, vec![r"D:\Äpfel".to_string(), r"E:\Other".to_string()]);
        let v: i64 = conn.query_row("SELECT value FROM meta WHERE key = 'schema'", [], |r| r.get(0)).unwrap();
        assert_eq!(v, SCHEMA_VERSION);
    }

    fn ent(parent: u32, name: &str, size: u64, dir: bool) -> pathweft_index::store::Entry {
        pathweft_index::store::Entry { parent, name: name.into(), size, mtime: 1, ctime: 1, attrs: if dir { pathweft_index::store::ATTR_DIRECTORY } else { 0x20 }, sec: 0 }
    }

    #[test]
    fn one_pass_lists_every_scope_of_a_store_and_hints_present() {
        let mut s = Store::new(5, "Q:", 16);
        s.set(20, Some(&ent(5, "Docs", 0, true)));
        s.set(30, Some(&ent(20, "a.txt", 100, false)));
        s.set(21, Some(&ent(5, "Other", 0, true)));
        s.set(31, Some(&ent(21, "b.txt", 200, false)));
        s.set(22, Some(&ent(5, "Äpfel", 0, true)));
        s.set(23, Some(&ent(22, "deep", 0, true)));
        s.set(32, Some(&ent(23, "c.txt", 300, false)));
        let sr = StoreRef { slot: 7, store: Arc::new(std::sync::RwLock::new(s)) };
        let mut h = Hints::new();
        let scopes = vec![r"Q:\Docs".to_string(), r"q:\äPFEL".to_string(), r"Q:\Missing".to_string()];
        let out = store_listings(&sr, &scopes, &mut h);
        assert_eq!(out[0], Ok(vec![(r"Q:\Docs\a.txt".to_string(), 100, 1)]));
        assert_eq!(out[1], Ok(vec![(r"Q:\Äpfel\deep\c.txt".to_string(), 300, 1)]));
        assert!(out[2].is_err());
        assert_eq!(h.len(), 2, "only files in scopes are hinted");
        // A scope at the store root sees everything.
        let all = store_listings(&sr, &[r"Q:".to_string()], &mut Hints::new());
        assert_eq!(all[0].as_ref().unwrap().len(), 3);

        let refs = vec![sr.clone()];
        *hints().lock().unwrap_or_else(PoisonError::into_inner) = h;
        assert_eq!(present(&refs, r"q:\DOCS\A.TXT"), Some(st(100, 1)));
        // A wrong hint is checked and corrected by a search.
        let c_rec = sr.store.read().unwrap().index_of(32).unwrap();
        hints().lock().unwrap_or_else(PoisonError::into_inner).insert(hint_key(r"Q:\Other\b.txt"), (7, c_rec));
        assert_eq!(present(&refs, r"Q:\Other\b.txt"), Some(st(200, 1)));
        let b_rec = sr.store.read().unwrap().index_of(31).unwrap();
        assert_eq!(hints().lock().unwrap_or_else(PoisonError::into_inner).get(&hint_key(r"Q:\Other\b.txt")), Some(&(7, b_rec)));
        // A removed file is not present.
        sr.store.write().unwrap().set(30, None);
        assert_eq!(present(&refs, r"Q:\Docs\a.txt"), None);
        assert_eq!(present(&refs, r"Q:\Docs"), None, "folders have no stamp");
    }

    #[test]
    fn scopes_absorb_children_and_ignore_covered_folders() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\Docs\Work").unwrap();
        c.scope_add(r"D:\Docs\Home\").unwrap();
        assert!(c.scope_add(r"d:\docs\work\2026").unwrap().contains("already covered"));
        assert!(c.scope_add(r"D:\Docs\Work").unwrap().contains("already covered"));
        let msg = c.scope_add(r"D:\Docs").unwrap();
        assert!(msg.contains("absorbs 2"), "{msg}");
        let paths: Vec<String> = c.scopes().unwrap().into_iter().map(|s| s.path).collect();
        assert_eq!(paths, vec![r"D:\Docs".to_string()]);
        assert!(c.scope_remove(r"D:\Docs\Work").is_err(), "only exact scopes are removed");
    }

    #[test]
    fn remove_purges_only_the_scope_files() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\A").unwrap();
        c.scope_add(r"D:\AB").unwrap();
        c.reconcile(r"D:\A", files(&[(r"D:\A\1.txt", 1, 1)])).unwrap();
        c.reconcile(r"D:\AB", files(&[(r"D:\AB\2.txt", 2, 2)])).unwrap();
        let (id, _) = ids(&c, 1)[0].clone();
        c.put(id, 1, st(1, 1), st(1, 1), &[chunk(1, "alpha")], true, Some(st(1, 1))).unwrap();
        assert_eq!(c.scope_remove(r"d:\a\").unwrap(), 1);
        assert_eq!(states(&c, r"D:\AB"), vec![(r"D:\AB\2.txt".into(), "pending".into())]);
        assert!(c.matching("\"alpha\"").unwrap().is_empty());
        let left: i64 = c.conn.lock().unwrap_or_else(PoisonError::into_inner).query_row("SELECT count(*) FROM chunks", [], |r| r.get(0)).unwrap();
        assert_eq!(left, 0);
    }

    #[test]
    fn reconcile_tracks_new_changed_moved_gone_and_unavailable_files() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\Docs").unwrap();
        c.reconcile(r"D:\Docs", files(&[(r"D:\Docs\a.txt", 10, 100), (r"D:\Docs\b.txt", 20, 200), (r"D:\Docs\c.md", 30, 300), (r"D:\Docs\sub\d.txt", 40, 400)])).unwrap();
        assert_eq!(c.status().unwrap().scopes[0].pending, 4);
        let work = ids(&c, 1);
        assert_eq!(work.len(), 4);
        assert!(ids(&c, 1).is_empty(), "leased files are not handed out again");
        let id = |p: &str| work.iter().find(|(_, x)| x.ends_with(p)).unwrap().0;
        c.put(id("a.txt"), 1, st(10, 100), st(10, 100), &[chunk(1, "invoice 2026")], true, Some(st(10, 100))).unwrap();
        c.put(id("b.txt"), 1, st(20, 200), st(20, 200), &[chunk(1, "receipt")], true, Some(st(20, 200))).unwrap();
        c.fail(id("c.md"), 1, st(30, 300), "bad encoding", false).unwrap();
        c.fail(id("d.txt"), 1, st(40, 400), "binary", true).unwrap();
        assert_eq!(
            states(&c, r"D:\Docs"),
            vec![(r"D:\Docs\a.txt".into(), "current".into()), (r"D:\Docs\b.txt".into(), "current".into()), (r"D:\Docs\c.md".into(), "failed".into())]
        );
        release(&c);
        // a.txt changes, b.txt moves, c.md changes, d.txt is deleted, e.txt is new.
        c.reconcile(
            r"D:\Docs",
            files(&[(r"D:\Docs\a.txt", 11, 101), (r"D:\Docs\moved\b.txt", 20, 200), (r"D:\Docs\c.md", 31, 301), (r"D:\Docs\e.txt", 50, 500)]),
        )
        .unwrap();
        let s = states(&c, r"D:\Docs");
        assert_eq!(s, vec![(r"D:\Docs\a.txt".into(), "stale".into()), (r"D:\Docs\c.md".into(), "pending".into()), (r"D:\Docs\e.txt".into(), "pending".into())]);
        assert_eq!(states(&c, r"D:\Docs\moved"), vec![(r"D:\Docs\moved\b.txt".into(), "current".into())]);
        assert!(states(&c, r"D:\Docs\sub").is_empty(), "deleted while the store was ready: purged");
        // Stale files keep answering; the moved file keeps its terms.
        assert_eq!(c.matching("\"invoice\"").unwrap(), vec![r"D:\Docs\a.txt".to_string()]);
        assert_eq!(c.matching("\"receipt\"").unwrap(), vec![r"D:\Docs\moved\b.txt".to_string()]);
        // The store goes offline: everything becomes unavailable, nothing is lost.
        c.reconcile(r"D:\Docs", Err("D: is offline".into())).unwrap();
        let st0 = c.status().unwrap();
        assert_eq!((st0.scopes[0].unavailable, st0.scopes[0].files), (4, 4));
        assert_eq!(st0.scopes[0].error.as_deref(), Some("D: is offline"));
        assert!(ids(&c, 1).is_empty(), "unavailable files are not handed out");
        // Back, with c.md changed again: earlier states return.
        c.reconcile(
            r"D:\Docs",
            files(&[(r"D:\Docs\a.txt", 11, 101), (r"D:\Docs\moved\b.txt", 20, 200), (r"D:\Docs\c.md", 32, 302), (r"D:\Docs\e.txt", 50, 500)]),
        )
        .unwrap();
        let s = states(&c, r"D:\Docs");
        assert_eq!(s[0].1, "stale");
        assert_eq!(s[1].1, "pending");
        assert_eq!(states(&c, r"D:\Docs\moved")[0].1, "current");
        assert!(c.status().unwrap().scopes[0].error.is_none());
    }

    #[test]
    fn file_ids_are_never_reused_and_puts_need_a_lease() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\R").unwrap();
        c.reconcile(r"D:\R", files(&[(r"D:\R\a.txt", 1, 1), (r"D:\R\b.txt", 2, 2)])).unwrap();
        let work = ids(&c, 1);
        let top = work.iter().map(|(id, _)| *id).max().unwrap();
        // b.txt (the highest id) goes and c.txt comes in the same pass.
        c.reconcile(r"D:\R", files(&[(r"D:\R\a.txt", 1, 1), (r"D:\R\c.txt", 3, 3)])).unwrap();
        let (fresh, _) = ids(&c, 1).into_iter().find(|(_, p)| p.ends_with("c.txt")).unwrap();
        assert!(fresh > top, "a new file never takes a removed file's id");
        // The worker still holding b.txt's id is refused, and a.txt's lease still works.
        let b = work.iter().find(|(_, p)| p.ends_with("b.txt")).unwrap().0;
        assert!(c.put(b, 1, st(2, 2), st(2, 2), &[chunk(1, "old")], true, Some(st(2, 2))).is_err());
        let a = work.iter().find(|(_, p)| p.ends_with("a.txt")).unwrap().0;
        c.put(a, 1, st(1, 1), st(1, 1), &[chunk(1, "kept")], true, Some(st(1, 1))).unwrap();
        // Without a lease (ended, or never handed out) a put is refused too.
        release(&c);
        assert!(c.put(fresh, 1, st(3, 3), st(3, 3), &[chunk(1, "x")], true, Some(st(3, 3))).is_err());
        // The high-water mark survives the rows themselves.
        c.reconcile(r"D:\R", files(&[])).unwrap();
        c.reconcile(r"D:\R", files(&[(r"D:\R\d.txt", 4, 4)])).unwrap();
        assert!(ids(&c, 1)[0].0 > fresh);
    }

    #[test]
    fn ambiguous_moves_are_new_files() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\M").unwrap();
        c.reconcile(r"D:\M", files(&[(r"D:\M\a.txt", 5, 9), (r"D:\M\b.txt", 5, 9)])).unwrap();
        for (id, _) in ids(&c, 1) {
            c.put(id, 1, st(5, 9), st(5, 9), &[chunk(1, "same")], true, Some(st(5, 9))).unwrap();
        }
        c.reconcile(r"D:\M", files(&[(r"D:\M\x\a.txt", 5, 9), (r"D:\M\x\b.txt", 5, 9)])).unwrap();
        assert!(c.matching("\"same\"").unwrap().is_empty());
        assert_eq!(states(&c, r"D:\M\x").iter().filter(|(_, s)| s == "pending").count(), 2);
    }

    #[test]
    fn staged_chunks_publish_atomically_and_stale_on_change() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\P").unwrap();
        c.reconcile(r"D:\P", files(&[(r"D:\P\big.txt", 100, 7)])).unwrap();
        let id = ids(&c, 1)[0].0;
        c.put(id, 1, st(100, 7), st(100, 7), &[chunk(1, "first version")], true, Some(st(100, 7))).unwrap();
        c.reconcile(r"D:\P", files(&[(r"D:\P\big.txt", 120, 8)])).unwrap();
        let id2 = ids(&c, 1)[0].0;
        assert_eq!(id2, id, "a stale file is queued again");
        c.put(id, 1, st(120, 8), st(120, 8), &[chunk(1, "second part one")], false, Some(st(120, 8))).unwrap();
        assert_eq!(c.matching("\"first\"").unwrap().len(), 1, "staged chunks do not replace the published ones yet");
        assert!(c.matching("\"second\"").unwrap().is_empty(), "staged chunks are not searchable");
        // The file changed again while it was read: published, but stale.
        c.put(id, 1, st(120, 8), st(130, 9), &[chunk(9, "second part two")], true, Some(st(130, 9))).unwrap();
        assert!(c.matching("\"first\"").unwrap().is_empty());
        assert_eq!(c.matching("\"second\"").unwrap().len(), 1);
        assert_eq!(states(&c, r"D:\P")[0].1, "stale");
        let locs = c.locations(r"d:\p\big.txt", &["\"two\"".into()], 5);
        assert_eq!(locs, vec![json!({"line": 9, "column": 1, "offset": 0})]);
        let locs = c.locations(r"D:\P\big.txt", &["\"two\"".into(), "\"one\"".into()], 1);
        assert_eq!(locs, vec![json!({"line": 1, "column": 1, "offset": 0})], "document order, limited");
        // A later stamp check: the published stamp is what was read.
        let (ps, pm): (i64, i64) = c.conn.lock().unwrap_or_else(PoisonError::into_inner).query_row("SELECT psize, pmodified FROM files WHERE id = ?1", [id], |r| Ok((r.get(0)?, r.get(1)?))).unwrap();
        assert_eq!((ps, pm), (120, 8));
        // Limits.
        let huge = ContentChunk { location: json!(null), text: "x".repeat(MAX_CHUNK + 1) };
        assert!(c.put(id, 1, st(130, 9), st(130, 9), &[huge], false, None).is_err());
        assert!(c.put(999, 1, st(1, 1), st(1, 1), &[], true, None).is_err());
    }

    #[test]
    fn failures_retry_by_version_and_keep_published_terms() {
        let c = ContentStore::open(None).unwrap();
        c.scope_add(r"D:\F").unwrap();
        c.reconcile(r"D:\F", files(&[(r"D:\F\a.pdf", 1, 1), (r"D:\F\b.bin", 2, 2), (r"D:\F\c.txt", 3, 3)])).unwrap();
        let w = ids(&c, 1);
        c.fail(w[0].0, 1, st(1, 1), "encrypted", false).unwrap();
        c.fail(w[1].0, 1, st(2, 2), "binary", true).unwrap();
        c.put(w[2].0, 1, st(3, 3), st(3, 3), &[chunk(1, "kept")], true, Some(st(3, 3))).unwrap();
        c.reconcile(r"D:\F", files(&[(r"D:\F\a.pdf", 1, 1), (r"D:\F\b.bin", 2, 2), (r"D:\F\c.txt", 4, 4)])).unwrap();
        release(&c);
        let cid = ids(&c, 1);
        assert_eq!(cid.len(), 1, "same version: only the stale file");
        c.fail(cid[0].0, 1, st(4, 4), "locked", false).unwrap();
        release(&c);
        assert!(ids(&c, 1).is_empty(), "a stale file with an error waits for a change or a new version");
        assert_eq!(c.matching("\"kept\"").unwrap().len(), 1, "a failed re-read keeps the published terms");
        let s = c.status().unwrap();
        assert_eq!((s.scopes[0].failed, s.scopes[0].unsupported, s.scopes[0].stale, s.waiting), (1, 1, 1, 0));
        assert_eq!(ids(&c, 2).len(), 3, "a newer extractor retries failures");
        release(&c);
        // A failure for a file that changed since it was read is ignored.
        c.fail(w[0].0, 2, st(9, 9), "old read", false).unwrap();
        let err: Option<String> = c.conn.lock().unwrap_or_else(PoisonError::into_inner).query_row("SELECT error FROM files WHERE id = ?1", [w[0].0], |r| r.get(0)).unwrap();
        assert_eq!(err.as_deref(), Some("encrypted"));
    }

    #[test]
    fn restart_drops_staged_chunks_and_keeps_data() {
        // Beside the test binary (the build's target folder), not the system temp.
        let dir = std::env::current_exe().unwrap().parent().unwrap().join(format!("pwcontent-test-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        {
            let c = ContentStore::open(Some(&dir)).unwrap();
            c.scope_add(r"D:\R").unwrap();
            c.reconcile(r"D:\R", files(&[(r"D:\R\a.txt", 1, 1), (r"D:\R\b.txt", 2, 2)])).unwrap();
            let w = ids(&c, 1);
            c.put(w[0].0, 1, st(1, 1), st(1, 1), &[chunk(1, "durable")], true, Some(st(1, 1))).unwrap();
            c.put(w[1].0, 1, st(2, 2), st(2, 2), &[chunk(1, "halfway")], false, Some(st(2, 2))).unwrap();
            assert!(c.status().unwrap().store_bytes > 0);
        }
        let c = ContentStore::open(Some(&dir)).unwrap();
        assert_eq!(c.matching("\"durable\"").unwrap().len(), 1);
        let staged: i64 = c.conn.lock().unwrap_or_else(PoisonError::into_inner).query_row("SELECT count(*) FROM chunks WHERE file < 0", [], |r| r.get(0)).unwrap();
        assert_eq!(staged, 0);
        assert_eq!(ids(&c, 1).len(), 1, "the unfinished file is queued again");
        drop(c);
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
