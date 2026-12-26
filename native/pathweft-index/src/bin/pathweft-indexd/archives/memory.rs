//! The entries of every listing as one more name store, which queries search.

use super::entries::{Item, Sum};
use crate::content::same;
use pathweft_index::protocol::Stamp;
use pathweft_index::query::{self, entry, Access, ArchiveDetails, ArchiveInfo, ArchiveView, Outcome, StoreRef, Unknown, ARCHIVE_SLOT};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY};
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, RwLock};

/// Folders deeper than this, or more implied ones than this per archive, are
/// not split further: the rest of the path becomes the entry's name.
const MAX_DEPTH: usize = 200;
const MAX_IMPLIED: usize = 200_000;

/// Where the name index has an archive: its store's slot and record.
pub(super) type Place = (usize, u32);

pub struct Mem {
    pub(super) store: Arc<RwLock<Store>>,
    list: Vec<Option<ArchiveInfo>>,
    /// Archive id -> position in `list`.
    at: HashMap<i64, u32>,
    /// Keys of each archive's records, parents before children.
    keys: HashMap<i64, Vec<u32>>,
    /// Keys of removed records, and the next new one. Keys are indices.
    free: Vec<u32>,
    pub(super) next: u32,
    /// Set by each reconcile; an archive without a place does not answer.
    pub(super) places: HashMap<i64, Place>,
    /// A search found an archive not at its place: time to reconcile.
    pub(super) misplaced: AtomicBool,
}

impl Mem {
    pub(super) fn new() -> Mem {
        Mem { store: Arc::new(RwLock::new(Store::new(0, "", 1))), list: Vec::new(), at: HashMap::new(), keys: HashMap::new(), free: Vec::new(), next: 1, places: HashMap::new(), misplaced: AtomicBool::new(false) }
    }

    pub(super) fn remove(&mut self, id: i64) {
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

    pub(super) fn insert(&mut self, id: i64, path: &str, read: Option<Stamp>, items: &[Item]) {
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
        let info = Some(ArchiveInfo { id, path: path.to_string(), read, rec }); // a key is also its record
        if at as usize == self.list.len() {
            self.list.push(info);
        } else {
            self.list[at as usize] = info;
        }
        self.at.insert(id, at);
        self.keys.insert(id, keys);
    }

    pub(super) fn rename(&mut self, id: i64, path: &str) {
        let Some(&at) = self.at.get(&id) else { return };
        let Some(a) = &mut self.list[at as usize] else { return };
        a.path = path.to_string();
        self.store.write().unwrap().set(a.rec, Some(&Entry { parent: 0, name: path.to_string(), size: 0, mtime: 0, ctime: 0, attrs: ATTR_DIRECTORY, sec: at }));
    }

    pub(super) fn compact(&mut self) {
        let mut s = self.store.write().unwrap();
        if s.needs_compaction() {
            let (arena, offsets) = s.compacted();
            s.install_compacted(arena, offsets);
        }
    }

    pub(super) fn memory_bytes(&self) -> u64 {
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
