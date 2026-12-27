//! What a search in archives holds in memory (SPEC IDX-25, IDX-26): the list of
//! archives, where the name index has each, and the listings in use. Listings
//! are read from the database and go again when nobody asks for them.

use super::entries::{Item, Sum};
use crate::content::same;
use pathweft_index::query::{entry, Access, ArchiveInfo, ArchiveSource, ArchiveView, ImageAt, Outcome, StoreRef, Unknown};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY};
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

/// Folders deeper than this, or more implied ones than this per archive, are
/// not split further: the rest of the path becomes the entry's name.
const MAX_DEPTH: usize = 200;
const MAX_IMPLIED: usize = 200_000;

/// A listing stays this long after the last search that was limited to it, and
/// the list of archives after the last search in archives.
pub(super) const EXPIRY: Duration = Duration::from_secs(600);
/// All cached listings together; past it the one unused longest goes first.
pub(super) const LIMIT: u64 = 64 << 20;

/// Where the name index has an archive: its store's slot and record.
pub(super) type Place = (usize, u32);

struct Held {
    store: Arc<Store>,
    bytes: u64,
    used: Instant,
}

/// The listings of branches that searches are limited to.
pub(super) struct Cache {
    held: HashMap<i64, Held>,
    pub(super) bytes: u64,
    limit: u64,
}

impl Cache {
    pub(super) fn new(limit: u64) -> Cache {
        Cache { held: HashMap::new(), bytes: 0, limit }
    }

    pub(super) fn limit(&self) -> u64 {
        self.limit
    }

    #[cfg(test)]
    pub(super) fn set_limit(&mut self, limit: u64) {
        self.limit = limit;
    }

    pub(super) fn clear(&mut self) {
        self.held.clear();
        self.bytes = 0;
    }

    /// `now` for a search limited to the branch: only that keeps it longer.
    pub(super) fn get(&mut self, id: i64, now: Option<Instant>) -> Option<Arc<Store>> {
        let h = self.held.get_mut(&id)?;
        h.used = now.unwrap_or(h.used);
        Some(h.store.clone())
    }

    /// Keeps a listing and returns it, or the one another search put there
    /// first. Listings in use stay: letting go of them would free nothing. One
    /// for which there is no room without them is not kept, nor does it cost
    /// another its place.
    pub(super) fn put(&mut self, id: i64, store: Arc<Store>, now: Instant) -> Arc<Store> {
        if let Some(h) = self.held.get_mut(&id) {
            h.used = h.used.max(now);
            return h.store.clone();
        }
        let bytes = store.memory_bytes();
        let mut idle: Vec<(Instant, i64, u64)> = Vec::new();
        if self.bytes + bytes > self.limit {
            idle.extend(self.held.iter().filter(|(_, h)| Arc::strong_count(&h.store) == 1).map(|(id, h)| (h.used, *id, h.bytes)));
            if self.bytes - idle.iter().map(|x| x.2).sum::<u64>() + bytes > self.limit {
                return store;
            }
            idle.sort_unstable();
        }
        for (_, old, _) in idle {
            if self.bytes + bytes <= self.limit {
                break;
            }
            self.remove(old);
        }
        self.bytes += bytes;
        self.held.insert(id, Held { store: store.clone(), bytes, used: now });
        store
    }

    pub(super) fn remove(&mut self, id: i64) {
        if let Some(h) = self.held.remove(&id) {
            self.bytes -= h.bytes;
        }
    }

    pub(super) fn expire(&mut self, now: Instant) {
        self.held.retain(|_, h| now.duration_since(h.used) < EXPIRY);
        self.bytes = self.held.values().map(|h| h.bytes).sum();
        if self.held.is_empty() {
            self.held = HashMap::new();
        }
    }

    #[cfg(test)]
    pub(super) fn holds(&self, id: i64) -> bool {
        self.held.contains_key(&id)
    }

    pub(super) fn len(&self) -> usize {
        self.held.len()
    }
}

pub struct Mem {
    /// Archives with entries, by id; none while nobody searches in archives.
    pub(super) list: Option<Vec<ArchiveInfo>>,
    pub(super) used: Mutex<Instant>,
    /// Also reached without `mem` by a search, which holds it already.
    cache: Arc<Mutex<Cache>>,
    /// Set by each reconcile; an archive without a place does not answer.
    pub(super) places: HashMap<i64, Place>,
    /// A search found an archive not at its place: time to reconcile.
    pub(super) misplaced: AtomicBool,
}

impl Mem {
    pub(super) fn new(cache: Arc<Mutex<Cache>>) -> Mem {
        Mem { list: None, used: Mutex::new(Instant::now()), cache, places: HashMap::new(), misplaced: AtomicBool::new(false) }
    }

    fn cache(&self) -> std::sync::MutexGuard<'_, Cache> {
        super::lock(&self.cache)
    }

    pub(super) fn remove(&mut self, id: i64) {
        self.cache().remove(id);
        if let Some(l) = &mut self.list {
            if let Ok(i) = l.binary_search_by_key(&id, |a| a.id) {
                l.remove(i);
            }
        }
    }

    /// The archive is gone.
    pub(super) fn forget(&mut self, id: i64) {
        self.remove(id);
        self.places.remove(&id);
    }

    /// The archive has a new listing; none when `info` is none.
    pub(super) fn listed(&mut self, id: i64, info: Option<ArchiveInfo>) {
        self.remove(id);
        if let (Some(l), Some(a)) = (&mut self.list, info) {
            let i = l.partition_point(|x| x.id < id);
            l.insert(i, a);
        }
    }

    /// Where the archive's image is, and what it takes in the cache.
    pub(super) fn imaged(&mut self, id: i64, image: ImageAt, bytes: Option<u64>) {
        if let Some(l) = &mut self.list {
            if let Ok(i) = l.binary_search_by_key(&id, |a| a.id) {
                l[i].image = image;
                l[i].bytes = bytes.unwrap_or(l[i].bytes);
            }
        }
    }

    pub(super) fn rename(&mut self, id: i64, path: &str) {
        self.cache().remove(id); // it names its archive
        if let Some(l) = &mut self.list {
            if let Ok(i) = l.binary_search_by_key(&id, |a| a.id) {
                l[i].path = path.to_string();
            }
        }
    }

    /// Lets go of what nobody asked for lately.
    pub(super) fn expire(&mut self, now: Instant) {
        self.cache().expire(now);
        if now.duration_since(*super::lock(&self.used)) >= EXPIRY {
            self.list = None;
        }
    }

    /// Bytes of the cached listings, and of everything held for searches.
    pub(super) fn memory_bytes(&self) -> (u64, u64) {
        let list = self.list.as_ref().map_or(0, |l| l.capacity() * std::mem::size_of::<ArchiveInfo>() + l.iter().map(|a| a.path.capacity()).sum::<usize>());
        let places = self.places.capacity() * (std::mem::size_of::<(i64, Place)>() + 1);
        let cached = self.cache().bytes;
        (cached, cached + (list + places) as u64)
    }

    /// The archives as this caller may search them, or the security IDs whose
    /// verdict is missing. An archive answers only while the name index has
    /// it at its path and the caller may read the file.
    pub fn view<'a>(&'a self, refs: &[StoreRef], access: &dyn Access, source: &'a dyn ArchiveSource) -> Outcome<ArchiveView<'a>> {
        let list = self.list.as_deref().unwrap_or_default();
        let mut allowed = vec![false; list.len()];
        let mut unknown: HashMap<(usize, u32), u32> = HashMap::new();
        let mut full = String::new();
        for sr in refs {
            let st = sr.store.read().unwrap();
            for (i, a) in list.iter().enumerate() {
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
        Outcome::Done(ArchiveView { list, allowed, source })
    }
}

/// The entries of a listing as a store, to make its image of: record 1 is the
/// archive, and local times are as stored.
pub(super) fn build(items: &[Item]) -> Store {
    let mut s = Store::with_capacity(0, "", items.len() + 2, items.len() + 2);
    let mut next = 1;
    let mut add = |s: &mut Store, parent: u32, name: &str, size: u64, mtime: u64, ctime: u64, attrs: u32| {
        s.set(next, Some(&Entry { parent, name: name.to_string(), size, mtime, ctime, attrs, sec: 0 }));
        next += 1;
        next - 1
    };
    let rec = add(&mut s, 0, "", 0, 0, 0, ATTR_DIRECTORY);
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
        let (mtime, mut attrs, mut ctime) = (i.modified, i.flags, n as u64);
        if let Sum::Crc(c) = i.sum {
            attrs |= entry::CRC;
            ctime |= (c as u64) << 32;
        }
        if i.folder {
            attrs |= ATTR_DIRECTORY;
            // The archive lists a folder that an earlier entry implied.
            if let Some(&k) = folders.get(&(parent, rest)).filter(|&&k| implied.contains(&k)) {
                implied.remove(&k);
                s.set(k, Some(&Entry { parent, name: rest.to_string(), size: 0, mtime, ctime, attrs, sec: 0 }));
                continue;
            }
        }
        let k = add(&mut s, parent, rest, i.size, mtime, ctime, attrs);
        if i.folder {
            folders.entry((parent, rest)).or_insert(k);
        }
    }
    s
}
