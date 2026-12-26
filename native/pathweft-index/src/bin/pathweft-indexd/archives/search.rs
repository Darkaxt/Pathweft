//! Reading listings for searches (SPEC IDX-26): from the cache, from their
//! images, or from the packed entries when there is no usable image.

use super::entries::{hex, unhex32, unpack, Item, Sum};
use super::memory::build;
use super::{db, lock, ArchiveStore};
use crate::log::warning;
use pathweft_index::protocol::ArchiveSum;
use pathweft_index::query::{ArchiveDetail, ArchiveInfo, ArchiveReader, ArchiveSource};
use pathweft_index::store::image::{expand, Image};
use pathweft_index::store::Store;
use rusqlite::{params, Connection, OpenFlags, OptionalExtension, Statement};
use std::sync::Arc;
use std::time::{Duration, Instant};

/// Memory of one entry in the cache, implied folders included, rounded up from
/// 71 to 84 measured.
const ENTRY_BYTES: u64 = 90;
const DAMAGED: &str = "damaged entries in the archive index";

pub(super) fn items(conn: &Connection, id: i64) -> Result<Vec<Item>, String> {
    let mut st = conn.prepare("SELECT data FROM rows WHERE archive = ?1 ORDER BY first").map_err(db)?;
    let mut rows = st.query([id]).map_err(db)?;
    let mut out = Vec::new();
    while let Some(r) = rows.next().map_err(db)? {
        let data = r.get_ref(0).map_err(db)?.as_blob().map_err(|e| format!("archive index: {e}"))?;
        out.extend(unpack(data).ok_or(DAMAGED)?);
    }
    Ok(out)
}

pub(super) fn put_image(conn: &Connection, id: i64, image: &Image) -> Result<(), String> {
    conn.execute("INSERT OR REPLACE INTO image_names VALUES(?1, ?2)", params![id, image.names]).map_err(db)?;
    conn.execute("INSERT OR REPLACE INTO image_entries VALUES(?1, ?2)", params![id, image.entries]).map_err(db)?;
    Ok(())
}

pub(super) fn drop_images(conn: &Connection, archive: i64) -> Result<(), String> {
    conn.execute("DELETE FROM image_names WHERE archive = ?1", [archive]).map_err(db)?;
    conn.execute("DELETE FROM image_entries WHERE archive = ?1", [archive]).map_err(db)?;
    Ok(())
}

struct Reader<'a> {
    store: &'a ArchiveStore,
    conn: &'a Connection,
    names: Statement<'a>,
    entries: Statement<'a>,
    keep: bool,
}

impl Reader<'_> {
    /// `None` when `may` rules the names out or there are no entries.
    fn load(&mut self, a: &ArchiveInfo, may: &dyn Fn(&[u8]) -> bool) -> Result<Option<Store>, String> {
        let names: Option<Vec<u8>> = self.names.query_row([a.id], |r| r.get(0)).optional().map_err(db)?;
        if let Some(n) = names.as_deref().and_then(expand) {
            if !may(&n) {
                return Ok(None);
            }
            let entries: Option<Vec<u8>> = self.entries.query_row([a.id], |r| r.get(0)).optional().map_err(db)?;
            if let Some(s) = entries.and_then(|d| Store::from_image(&d, &a.path)) {
                return Ok(Some(s));
            }
        }
        // No image yet, or a damaged one: the packed entries say the same.
        match items(self.conn, a.id) {
            Ok(v) => Ok((!v.is_empty()).then(|| build(&a.path, &v))),
            Err(e) if e == DAMAGED => {
                warning!("{}: {e}; it will be listed again", a.path);
                lock(&self.store.damaged).push(a.id);
                Ok(None)
            }
            Err(e) => Err(e),
        }
    }
}

impl ArchiveReader for Reader<'_> {
    fn read(&mut self, a: &ArchiveInfo, may: &dyn Fn(&[u8]) -> bool) -> Result<Option<Arc<Store>>, String> {
        if let Some(s) = lock(&self.store.cache).get(a.id, self.keep.then(Instant::now)) {
            return Ok(Some(s));
        }
        // A branch is kept whole, also where this search finds nothing.
        let Some(s) = self.load(a, if self.keep { &|_| true } else { may })? else { return Ok(None) };
        let s = Arc::new(s);
        if self.keep {
            // The search holds `mem`, and a new listing takes the old one out
            // of the cache with `mem` locked, so none stays that is outdated.
            lock(&self.store.cache).put(a.id, &s, Instant::now());
        }
        Ok(Some(s))
    }
}

impl ArchiveSource for ArchiveStore {
    fn fits(&self, entries: u64) -> bool {
        entries.saturating_mul(ENTRY_BYTES) <= lock(&self.cache).limit()
    }

    fn read(&self, keep: bool, work: &mut dyn FnMut(&mut dyn ArchiveReader) -> Result<(), String>) -> Result<(), String> {
        let own;
        let shared;
        let conn = match &self.file {
            Some(f) => {
                own = Connection::open_with_flags(f, OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX).map_err(db)?;
                own.busy_timeout(Duration::from_secs(5)).map_err(db)?;
                own.execute_batch("PRAGMA cache_size=-512;").map_err(db)?;
                &own
            }
            // A database in memory (tests) has only this connection.
            None => {
                shared = lock(&self.conn);
                &*shared
            }
        };
        let names = conn.prepare("SELECT data FROM image_names WHERE archive = ?1").map_err(db)?;
        let entries = conn.prepare("SELECT data FROM image_entries WHERE archive = ?1").map_err(db)?;
        let mut reader = Reader { store: self, conn, names, entries, keep };
        work(&mut reader)
    }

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
