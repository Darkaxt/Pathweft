//! Reading listings for searches (SPEC IDX-26): from the cache, from their
//! images, or from the packed entries when there is no usable image.
//!
//! A search holds `mem` from start to end, and a change to the listings is only
//! published with `mem` locked for writing (`upkeep`), so all that one search
//! reads here is of one state. It never waits for `conn` with `mem` held.

use super::entries::{hex, unhex32, unpack, Item, Sum};
use super::memory::build;
use super::times::Times;
use super::{blocks, db, lock, ArchiveStore};
use crate::log::warning;
use pathweft_index::protocol::ArchiveSum;
use pathweft_index::query::{entry, ArchiveDetail, ArchiveInfo, ArchiveReader, ArchiveSource, Wanted};
use pathweft_index::store::image;
use pathweft_index::store::Store;
use rusqlite::{params, Connection, OpenFlags};
use std::sync::Arc;
use std::time::{Duration, Instant};

pub(super) const DAMAGED: &str = "damaged entries in the archive index";

/// The packed entries of a listing, which has `count` of them. A missing row is
/// damage like one that does not unpack.
pub(super) fn items(conn: &Connection, id: i64, count: u64) -> Result<Vec<Item>, String> {
    let mut st = conn.prepare("SELECT first, data FROM rows WHERE archive = ?1 ORDER BY first").map_err(db)?;
    let mut rows = st.query([id]).map_err(db)?;
    let mut out = Vec::new();
    while let Some(r) = rows.next().map_err(db)? {
        let (first, items) = row(r)?.ok_or(DAMAGED)?;
        if first != out.len() as i64 {
            return Err(DAMAGED.into());
        }
        out.extend(items);
    }
    if out.len() as u64 != count {
        return Err(DAMAGED.into());
    }
    Ok(out)
}

/// A row of packed entries: the number of its first one, and the entries. None
/// when it is damaged.
fn row(r: &rusqlite::Row) -> Result<Option<(i64, Vec<Item>)>, String> {
    let (first, data) = (r.get_ref(0).map_err(db)?.as_i64(), r.get_ref(1).map_err(db)?.as_blob());
    Ok(first.ok().zip(data.ok().and_then(unpack)))
}

/// Whether `item` is the entry the search found in the image, which has a check
/// value: if not, the packed entries are damaged (issue 510). An image holds at
/// most 64 KB of a name (`Store`), so of longer paths the start is compared.
fn is_entry(item: &Item, w: &Wanted) -> bool {
    const NAME: usize = u16::MAX as usize;
    let crc = if let Sum::Crc(c) = item.sum { Some(c) } else { None };
    let same = || item.path.bytes().zip(w.path.bytes()).take_while(|(a, b)| a == b).count();
    crc == w.crc && (item.path == w.path || item.path.len() > NAME && same() > NAME - 4)
}

/// The key of an image: of this archive as listed at this time.
pub(super) fn key(id: i64, indexed: i64) -> u64 {
    (id as u64).wrapping_mul(0xD6E8_FEB8_6659_FD93) ^ indexed as u64
}

/// Images this close to each other are read at once, up to so much.
const GAP: u64 = 64 << 10;
const RUN: u64 = 4 << 20;

struct Reader<'a> {
    images: blocks::Reader<'a>,
    data: Vec<u8>,
    to: Listing<'a>,
}

/// What a reader makes listings in: the memory is used again for each.
struct Listing<'a> {
    store: &'a ArchiveStore,
    keep: bool,
    times: Arc<Times>,
    raw: Vec<u8>,
    own: Store,
}

impl Listing<'_> {
    /// Gives `found` the listing of `a`, whose image is `block`, unless `may`
    /// rules it out.
    fn read(&mut self, a: &ArchiveInfo, block: Option<&[u8]>, may: Option<&dyn Fn(&[u8]) -> bool>, found: impl FnOnce(&Store)) -> Result<(), String> {
        if let Some((names, entries)) = block.and_then(|b| b.split_at_checked(a.image.names as usize)) {
            let mut whole = true;
            if let Some(may) = may {
                match image::names(a.image.key, names, &mut self.raw) {
                    Some(n) if !may(n) => return Ok(()),
                    n => whole = n.is_some(),
                }
            }
            let filled = self.fill(a, entries);
            if !whole || !filled {
                self.store.remake(a);
            }
            if filled {
                self.hand_over(a, found);
                return Ok(());
            }
        } else if !a.image.is_empty() {
            self.store.remake(a);
        }
        // No image yet, or a damaged one: the packed entries say the same.
        match self.store.reading(|conn| items(conn, a.id, a.entries as u64)) {
            Ok(v) if self.fill(a, &build(&v).image(a.image.key).entries) => self.hand_over(a, found),
            Ok(_) => return Err(format!("{}: its listing cannot be searched", a.path)),
            Err(e) if e == DAMAGED => self.store.relist(a.id, &a.path),
            Err(e) => return Err(e),
        }
        Ok(())
    }

    /// Fills `own`; false when the image is damaged.
    fn fill(&mut self, a: &ArchiveInfo, entries: &[u8]) -> bool {
        let times = &self.times;
        self.own.fill(a.image.key, entries, &mut self.raw, &a.path, |attrs, t| if attrs & entry::LOCAL != 0 { times.utc(t) } else { t })
    }

    fn hand_over(&mut self, a: &ArchiveInfo, found: impl FnOnce(&Store)) {
        if self.keep {
            let s = Arc::new(std::mem::replace(&mut self.own, Store::blank()));
            let s = lock(&self.store.cache).put(a.id, s, Instant::now());
            found(&s);
        } else {
            found(&self.own);
        }
    }
}

impl ArchiveReader for Reader<'_> {
    fn read(&mut self, wanted: &[&ArchiveInfo], may: Option<&dyn Fn(usize, &[u8]) -> bool>, found: &mut dyn FnMut(usize, &Store)) -> Result<(), String> {
        let Reader { images, data, to } = self;
        // A branch is kept whole, also where this search finds nothing.
        let may = may.filter(|_| !to.keep);
        let mut absent = Vec::with_capacity(wanted.len());
        for (i, a) in wanted.iter().enumerate() {
            let held = lock(&to.store.cache).get(a.id, to.keep.then(Instant::now));
            match held {
                Some(s) => found(i, &s),
                None => absent.push(i),
            }
        }
        let place = |i: usize| (wanted[i].image.at, wanted[i].image.at + wanted[i].image.len() as u64);
        absent.sort_unstable_by_key(|&i| place(i));
        let mut rest = &absent[..];
        while let Some(&first) = rest.first() {
            let (start, mut end) = place(first);
            let mut n = 1;
            while let Some((_, to)) = rest.get(n).map(|&i| place(i)).filter(|p| start > 0 && p.0 <= end + GAP && p.1 <= start + RUN) {
                end = end.max(to);
                n += 1;
            }
            let (run, after) = rest.split_at(n);
            rest = after;
            let read = start > 0 && images.read(start, (end - start) as usize, data).is_ok();
            for &i in run {
                let (a, (from, len)) = (wanted[i], (place(i).0, wanted[i].image.len()));
                let block = if read {
                    data.get((from - start) as usize..).and_then(|d| d.get(..len))
                } else if from > 0 {
                    images.read(from, len, data).ok()
                } else {
                    None
                };
                let may = may.map(|may| move |n: &[u8]| may(i, n));
                to.read(a, block, may.as_ref().map(|m| m as _), |s| found(i, s))?;
            }
        }
        Ok(())
    }
}

impl ArchiveStore {
    /// Runs `f` on a connection of its own, so that nothing a search reads waits
    /// for a change being written.
    pub(super) fn reading<T>(&self, f: impl FnOnce(&Connection) -> Result<T, String>) -> Result<T, String> {
        // A database in memory (tests) has only the one connection.
        let Some(file) = &self.file else { return f(&lock(&self.conn)) };
        let conn = Connection::open_with_flags(file, OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX).map_err(db)?;
        conn.busy_timeout(Duration::from_secs(5)).map_err(db)?;
        // One transaction for all: otherwise each statement locks the file anew.
        conn.execute_batch("PRAGMA cache_size=-512; BEGIN;").map_err(db)?;
        f(&conn)
    }

    /// The archive's image is damaged: `make_images` makes it again.
    fn remake(&self, a: &ArchiveInfo) {
        if lock(&self.spoiled).insert(a.id) {
            warning!("{}: its search image is damaged and will be made again", a.path);
        }
    }

    /// The archive's packed entries are damaged: `repair` has it listed again.
    fn relist(&self, id: i64, path: &str) {
        if lock(&self.damaged).insert(id) {
            warning!("{path}: {DAMAGED}; it will be listed again");
        }
    }
}

impl ArchiveSource for ArchiveStore {
    fn fits(&self, bytes: u64) -> bool {
        bytes <= lock(&self.cache).limit()
    }

    fn read(&self, keep: bool, work: &mut dyn FnMut(&mut dyn ArchiveReader) -> Result<(), String>) -> Result<(), String> {
        let times = lock(&self.times).clone();
        let to = Listing { store: self, keep, times, raw: Vec::new(), own: Store::blank() };
        work(&mut Reader { images: self.images.reader(), data: Vec::new(), to })
    }

    fn details(&self, wanted: &[Wanted]) -> Vec<Option<ArchiveDetail>> {
        let mut out = vec![None; wanted.len()];
        let mut order: Vec<usize> = (0..wanted.len()).collect();
        order.sort_by_key(|&i| (wanted[i].archive, wanted[i].entry));
        let read = self.reading(|conn| {
            let mut read = conn.prepare("SELECT first, data FROM rows WHERE archive = ?1 AND first <= ?2 ORDER BY first DESC LIMIT 1").map_err(db)?;
            // The row read last: hits of one archive share it.
            let mut last: Option<(i64, i64, Vec<Item>)> = None;
            for i in order {
                let (id, n) = (wanted[i].archive, wanted[i].entry as i64);
                if !last.as_ref().is_some_and(|(a, first, items)| *a == id && (*first..*first + items.len() as i64).contains(&n)) {
                    let mut rows = read.query(params![id, n]).map_err(db)?;
                    let found = rows.next().map_err(db)?.map(row).transpose()?.flatten();
                    last = found.map(|(first, items)| (id, first, items));
                }
                // The search has just found this entry: without it here, its row
                // is damaged or gone.
                let item = last.as_ref().and_then(|(_, first, items)| items.get(usize::try_from(n - first).ok()?)).filter(|x| is_entry(x, &wanted[i]));
                let Some(item) = item else {
                    self.relist(id, &format!("archive {id}"));
                    continue;
                };
                let sum = match &item.sum {
                    Sum::None => None,
                    Sum::Crc(c) => Some(ArchiveSum { algo: "crc32".into(), value: format!("{c:08x}") }),
                    Sum::Blake(b) => Some(ArchiveSum { algo: "blake2sp".into(), value: hex(b) }),
                };
                out[i] = Some(ArchiveDetail { stored: item.stored.clone(), sum });
            }
            Ok(())
        });
        if let Err(e) = read {
            warning!("{e}");
        }
        out
    }

    fn blake2sp(&self, value: &str) -> Result<Vec<(i64, u32)>, String> {
        let v = unhex32(value).ok_or("blake2sp: needs 64 hexadecimal digits.")?;
        self.reading(|conn| {
            let mut st = conn.prepare("SELECT archive, entry FROM blake WHERE value = ?1 AND archive > 0").map_err(db)?;
            let v = st.query_map([&v[..]], |r| Ok((r.get(0)?, r.get(1)?))).map_err(db)?.collect::<Result<_, _>>().map_err(db)?;
            Ok(v)
        })
    }
}
