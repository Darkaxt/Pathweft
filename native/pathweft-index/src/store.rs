//! One store per NTFS volume or scanned folder root.
//!
//! Records are stored densely. `set` takes an external key (the NTFS file
//! record number, or a synthetic number for scanned trees) and maps it to an
//! internal index through a 4-byte-per-key table, so unused MFT records cost 4
//! bytes instead of a whole record. Every other accessor, and `Rec::parent`,
//! uses internal indices. Each record is 40 bytes; names live in one UTF-8
//! arena as a 2-byte length followed by the bytes, and while a store is being
//! built (until `shrink`) equal names share one arena copy. A folder's `size`
//! is the recursive sum of the file sizes below it, maintained incrementally.
//! COLS-06: so is a folder's newest change, the latest modified time of the
//! folder itself and of everything below it, kept for folders only.
//! COLS-07: and so are a folder's file and folder counts at any depth; a
//! file's content kind (`magic`), once read, is kept until it changes.
//!
//! While a store follows changes, deleted records leave dead slots and
//! replaced names leave unused arena bytes. `reclaim_plan`/`apply_reclaim`
//! return dead slots that nothing points to (for stores whose keys are not
//! their indices, i.e. NTFS), `reclaim_plan`/`recycle_keys` do the same for
//! stores whose keys are their indices (folder roots), and `compacted`
//! rewrites the arena.

pub mod image;

use std::collections::HashMap;

pub const NONE: u32 = u32::MAX;
pub const ATTR_DIRECTORY: u32 = 0x10;
pub const ATTR_REPARSE: u32 = 0x400;
const MAX_DEPTH: usize = 1024;
/// First bytes of an `export` image (format 1).
const SAVED_MAGIC: &[u8] = b"PWFSTORE1\n";
/// FILETIME of 2000-01-01 UTC: newest changes are kept as seconds after it.
const EPOCH_2000: u64 = 125_911_584_000_000_000;

/// COLS-07: what a saved content kind is checked against (size and date).
pub fn kind_check(size: u64, mtime: u64) -> u32 {
    let mut h: u64 = 0xcbf2_9ce4_8422_2325;
    for b in size.to_le_bytes().into_iter().chain(mtime.to_le_bytes()) {
        h = (h ^ b as u64).wrapping_mul(0x0000_0100_0000_01b3);
    }
    (h ^ (h >> 32)) as u32
}

/// A FILETIME as seconds after 2000 (0: unknown or earlier).
fn seconds(filetime: u64) -> u32 {
    (filetime.saturating_sub(EPOCH_2000) / 10_000_000).min(u32::MAX as u64) as u32
}

/// Now plus a day, in the same seconds: later dates (a wrong clock, a bogus
/// file) are not a folder's newest change.
fn future_limit() -> u32 {
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    // 1970 is 946 684 800 s before 2000
    (now.saturating_sub(946_684_800) + 86_400).min(u32::MAX as u64) as u32
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Rec {
    /// File size, or the recursive size of a folder.
    pub size: u64,
    pub mtime: u64,
    pub ctime: u64,
    pub parent: u32,
    /// Arena offset of the name, `NONE` when the record is not in use.
    pub name: u32,
    pub attrs: u32,
    /// NTFS security ID (0 for scanned trees).
    pub sec: u32,
}

/// Grows `v` in small steps (about 1/64 of its length) instead of doubling,
/// so changes after a large load do not double a trimmed vector.
fn room<T>(v: &mut Vec<T>, extra: usize) {
    if v.capacity() - v.len() < extra {
        v.reserve_exact(extra.max(v.len() / 64 + 1024));
    }
}

/// Gives back spare capacity once it is more than about an eighth of `v`
/// (after a burst of changes went away), keeping some room for growth.
fn trim<T>(v: &mut Vec<T>) {
    let spare = v.len() / 16 + 1024;
    if v.capacity() > v.len() + 2 * spare {
        v.shrink_to(v.len() + spare);
    }
}

/// Bytes a `HashMap` table of this capacity takes: hashbrown rounds the
/// buckets up to a power of two (7/8 of them usable) and keeps one control
/// byte per bucket plus a group's worth.
fn table_bytes<K, V>(map: &HashMap<K, V>) -> usize {
    let cap = map.capacity();
    if cap == 0 {
        return 0;
    }
    let buckets = if cap < 8 { (cap + 1).next_power_of_two() } else { (cap / 7 * 8).next_power_of_two() };
    buckets * (std::mem::size_of::<(K, V)>() + 1) + 16
}

/// COLS-06/07: what is kept for a folder besides its record: its newest
/// change (seconds after 2000) and the files and folders below it at any
/// depth, in one table (QA NI2). An entry that is all zero is not kept.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
struct DirMeta {
    newest: u32,
    files: u32,
    dirs: u32,
}

pub const EMPTY: Rec = Rec { size: 0, mtime: 0, ctime: 0, parent: NONE, name: NONE, attrs: 0, sec: 0 };

impl Rec {
    #[inline]
    pub fn live(&self) -> bool {
        self.name != NONE
    }
    #[inline]
    pub fn is_dir(&self) -> bool {
        self.attrs & ATTR_DIRECTORY != 0
    }
}

/// The new state of a record.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Entry {
    pub parent: u32,
    pub name: String,
    /// Ignored for folders, whose size is derived.
    pub size: u64,
    pub mtime: u64,
    pub ctime: u64,
    pub attrs: u32,
    pub sec: u32,
}

pub struct Store {
    /// Indexed by internal index.
    pub recs: Vec<Rec>,
    /// External key -> internal index (`NONE` when unknown).
    keys: Vec<u32>,
    arena: Vec<u8>,
    /// Name hash -> arena offset while the store is being built.
    shared: Option<HashMap<u64, u32>>,
    /// Arena bytes below this offset were written while equal names shared
    /// one copy (the build phase, or the last compaction): a record that
    /// stops using one of them may leave it in use by others.
    shared_end: u32,
    /// Unused name bytes past `shared_end`, each used by one record only:
    /// exact.
    garbage: usize,
    /// Name bytes below `shared_end` that records stopped using, counted
    /// once per record: an upper bound of what became unused there.
    shared_freed: usize,
    /// Internal indices of returned slots, reused for new keys.
    free: Vec<u32>,
    /// Keys of records `recycle_keys` reset (stores whose keys are their
    /// indices), to be given to new entries; some may be in use again.
    idle: Vec<u32>,
    /// Dead slots the last reclaim had to keep (live records still had them
    /// as parent).
    kept_dead: usize,
    pub root: u32,
    pub live: u64,
    pub dirs: u64,
    /// Changes whenever a folder is created, removed, moved, renamed or gets a
    /// different security ID. Caches of folder structure key on it.
    pub dir_gen: u64,
    /// COLS-06/07: internal index of a folder -> its newest change and its
    /// (files, folders) below at any depth, kept like `size` (a dead folder
    /// keeps what its live children still contribute, until they are gone).
    meta: HashMap<u32, DirMeta>,
    /// COLS-07: content kind of each file (`magic::Kind` as u8, 0 not read),
    /// parallel to `recs`; cleared when the file's size or date changes.
    kinds: Vec<u8>,
    future: u32,
}

impl Store {
    /// `root_key` is the external key of the root (internal index 0);
    /// `capacity` is the expected number of keys.
    pub fn new(root_key: u32, root_name: &str, capacity: usize) -> Store {
        Store::with_capacity(root_key, root_name, capacity, capacity)
    }

    /// `new` with separate expectations: about `records` records (and
    /// their names) in a key space of `keys` keys (an NTFS volume has far
    /// fewer records in use than record numbers).
    pub fn with_capacity(root_key: u32, root_name: &str, records: usize, keys: usize) -> Store {
        let mut store = Store {
            recs: Vec::with_capacity(records.max(1)),
            keys: Vec::with_capacity(keys.max(root_key as usize + 1)),
            arena: Vec::with_capacity(records.saturating_mul(16)),
            shared: Some(HashMap::new()),
            shared_end: 0,
            garbage: 0,
            shared_freed: 0,
            free: Vec::new(),
            idle: Vec::new(),
            kept_dead: 0,
            root: 0,
            live: 0,
            dirs: 0,
            dir_gen: 1,
            meta: HashMap::new(),
            kinds: Vec::with_capacity(records.max(1)),
            future: future_limit(),
        };
        let root = store.slot(root_key);
        let name = store.push_name(root_name);
        store.recs[root as usize] = Rec { name, parent: root, attrs: ATTR_DIRECTORY, ..EMPTY };
        store
    }

    /// The internal index of `key`, allocating an empty record if new.
    fn slot(&mut self, key: u32) -> u32 {
        let k = key as usize;
        if self.keys.len() <= k {
            let extra = k + 1 - self.keys.len();
            room(&mut self.keys, extra);
            self.keys.resize(k + 1, NONE);
        }
        let i = self.keys[k];
        if i != NONE {
            return i;
        }
        let i = match self.free.pop() {
            Some(i) => {
                self.kinds[i as usize] = 0;
                if self.free.is_empty() && self.free.capacity() > 4096 {
                    // the burst of deletions that filled it is used up (I4)
                    self.free = Vec::new();
                }
                i
            }
            None => {
                let i = self.recs.len() as u32;
                room(&mut self.recs, 1);
                self.recs.push(EMPTY);
                room(&mut self.kinds, 1);
                self.kinds.push(0);
                i
            }
        };
        self.keys[k] = i;
        i
    }

    /// One more than the highest external key ever used (folder trees use
    /// sequential keys, so this is the next free key).
    #[inline]
    pub fn key_count(&self) -> u32 {
        self.keys.len() as u32
    }

    /// The internal index of an external key, if the key was ever set.
    #[inline]
    pub fn index_of(&self, key: u32) -> Option<u32> {
        self.keys.get(key as usize).copied().filter(|&i| i != NONE)
    }

    fn name_hash(bytes: &[u8]) -> u64 {
        // FNV-1a
        let mut h: u64 = 0xcbf2_9ce4_8422_2325;
        for &b in bytes {
            h = (h ^ b as u64).wrapping_mul(0x0000_0100_0000_01b3);
        }
        h
    }

    fn push_name(&mut self, name: &str) -> u32 {
        let mut bytes = name.as_bytes();
        if bytes.len() > u16::MAX as usize {
            let mut end = u16::MAX as usize;
            while !name.is_char_boundary(end) {
                end -= 1;
            }
            bytes = &bytes[..end];
        }
        let hash = self.shared.as_ref().map(|_| Self::name_hash(bytes));
        if let (Some(map), Some(h)) = (self.shared.as_ref(), hash) {
            if let Some(&o) = map.get(&h) {
                if self.name_bytes_at(o) == bytes {
                    return o;
                }
            }
        }
        let offset = self.arena.len() as u32;
        room(&mut self.arena, 2 + bytes.len());
        self.arena.extend_from_slice(&(bytes.len() as u16).to_le_bytes());
        self.arena.extend_from_slice(bytes);
        if let (Some(map), Some(h)) = (self.shared.as_mut(), hash) {
            map.entry(h).or_insert(offset);
        }
        offset
    }

    #[inline]
    fn name_bytes_at(&self, offset: u32) -> &[u8] {
        let o = offset as usize;
        let len = u16::from_le_bytes([self.arena[o], self.arena[o + 1]]) as usize;
        &self.arena[o + 2..o + 2 + len]
    }

    /// Notes that a record stopped using the name at `offset` (B6: a shared
    /// name may still be used by other records).
    fn free_name(&mut self, offset: u32) {
        let bytes = 2 + self.name_bytes_at(offset).len();
        if self.shared.is_none() && offset >= self.shared_end {
            self.garbage += bytes;
        } else {
            self.shared_freed += bytes;
        }
    }

    #[inline]
    fn name_at(&self, offset: u32) -> &str {
        // Only whole `&str` values are pushed, so every stored slice is UTF-8.
        unsafe { std::str::from_utf8_unchecked(self.name_bytes_at(offset)) }
    }

    /// Name of a live record ("" if not live).
    #[inline]
    pub fn name(&self, r: u32) -> &str {
        match self.recs.get(r as usize) {
            Some(rec) if rec.live() => self.name_at(rec.name),
            _ => "",
        }
    }

    #[inline]
    pub fn get(&self, r: u32) -> Option<&Rec> {
        self.recs.get(r as usize).filter(|rec| rec.live())
    }

    /// Builds the full path of `r` into `out`. False if the parent chain does
    /// not reach the root (an orphan) or loops.
    pub fn full_path(&self, r: u32, out: &mut String) -> bool {
        out.clear();
        let mut chain = [0u32; 64];
        let mut deep: Vec<u32> = Vec::new();
        let mut n = 0usize;
        let mut cur = r;
        loop {
            let Some(rec) = self.get(cur) else { return false };
            if n < chain.len() {
                chain[n] = cur;
            } else {
                if deep.is_empty() {
                    deep.extend_from_slice(&chain);
                }
                deep.push(cur);
            }
            n += 1;
            if cur == self.root {
                break;
            }
            if n > MAX_DEPTH {
                return false;
            }
            cur = rec.parent;
        }
        let items: &[u32] = if deep.is_empty() { &chain[..n] } else { &deep };
        for (i, &c) in items.iter().rev().enumerate() {
            // An unnamed root (the archive store) adds no separator.
            if i > 0 && !out.is_empty() {
                out.push('\\');
            }
            out.push_str(self.name(c));
        }
        if r == self.root && !out.ends_with('\\') && out.len() == 2 {
            out.push('\\');
        }
        true
    }

    /// True if `ancestor` is a strict ancestor of `r`.
    pub fn is_below(&self, r: u32, ancestor: u32) -> bool {
        let mut cur = r;
        for _ in 0..MAX_DEPTH {
            let Some(rec) = self.get(cur) else { return false };
            if cur == self.root {
                return false;
            }
            cur = rec.parent;
            if cur == ancestor {
                return true;
            }
        }
        false
    }

    /// COLS-06: the newest change below folder `r` (its own date included),
    /// as a FILETIME; 0 when unknown.
    pub fn newest(&self, r: u32) -> u64 {
        match self.meta_newest(r) {
            0 => 0,
            t => EPOCH_2000 + t as u64 * 10_000_000,
        }
    }

    #[inline]
    fn meta_newest(&self, r: u32) -> u32 {
        self.meta.get(&r).map_or(0, |m| m.newest)
    }

    /// Forgets the newest change of `r` (its record number starts afresh).
    fn clear_newest(&mut self, r: u32) {
        if let Some(m) = self.meta.get_mut(&r) {
            m.newest = 0;
            if *m == DirMeta::default() {
                self.meta.remove(&r);
            }
        }
    }

    /// Forgets the counts of `r` (a file has none).
    fn clear_counts(&mut self, r: u32) {
        if let Some(m) = self.meta.get_mut(&r) {
            m.files = 0;
            m.dirs = 0;
            if *m == DirMeta::default() {
                self.meta.remove(&r);
            }
        }
    }

    /// Raises the newest change of folder `start` and of its ancestors to `t`,
    /// stopping at the first that already has it. A folder not yet set (MFT
    /// order) keeps it until it is.
    fn bump(&mut self, start: u32, t: u32) {
        if t == 0 || t > self.future {
            return;
        }
        let mut p = start;
        for _ in 0..MAX_DEPTH {
            let Some(rec) = self.recs.get(p as usize).copied() else { return };
            let cur = &mut self.meta.entry(p).or_default().newest;
            if *cur >= t {
                return;
            }
            *cur = t;
            if p == self.root || !rec.live() || rec.parent == p || rec.parent == NONE {
                return;
            }
            p = rec.parent;
        }
    }

    /// COLS-07: (files, folders) below folder `r` at any depth.
    pub fn counts(&self, r: u32) -> (u32, u32) {
        self.meta.get(&r).map_or((0, 0), |m| (m.files, m.dirs))
    }

    /// What record `r` adds to its ancestors' counts: (files, folders).
    fn contribution(&self, r: u32, rec: &Rec) -> (i64, i64) {
        if rec.is_dir() {
            let (f, d) = self.counts(r);
            (f as i64, d as i64 + 1)
        } else {
            (1, 0)
        }
    }

    /// Adds `bytes`, `files` and `dirs` to folder `start` and its ancestors.
    fn add_up(&mut self, start: u32, bytes: i64, files: i64, dirs: i64) {
        if bytes == 0 && files == 0 && dirs == 0 {
            return;
        }
        let mut p = start;
        for _ in 0..MAX_DEPTH {
            let Some(rec) = self.recs.get_mut(p as usize) else { return };
            rec.size = (rec.size as i64).wrapping_add(bytes) as u64;
            let (live, parent) = (rec.live(), rec.parent);
            if files != 0 || dirs != 0 {
                let m = self.meta.entry(p).or_default();
                m.files = (m.files as i64 + files).clamp(0, u32::MAX as i64) as u32;
                m.dirs = (m.dirs as i64 + dirs).clamp(0, u32::MAX as i64) as u32;
                // NB7: a dead folder keeps its entry only while live records
                // below it still count; a live one while anything is set.
                if m.files == 0 && m.dirs == 0 && (m.newest == 0 || !live) {
                    self.meta.remove(&p);
                }
            }
            if p == self.root || !live || parent == p {
                return;
            }
            p = parent;
        }
    }

    /// COLS-07: the content kind read for file `r` (0 not read).
    pub fn kind(&self, r: u32) -> u8 {
        self.kinds.get(r as usize).copied().unwrap_or(0)
    }

    /// COLS-07: records the content kind read for live file `r`, if it is
    /// still the file that was read (same size and modified time).
    pub fn set_kind(&mut self, r: u32, size: u64, mtime: u64, kind: u8) -> bool {
        match self.recs.get(r as usize) {
            Some(rec) if rec.live() && !rec.is_dir() && rec.size == size && rec.mtime == mtime => {
                self.kinds[r as usize] = kind;
                true
            }
            _ => false,
        }
    }

    /// COLS-07: (external key, check of size and date, kind) of every file
    /// whose kind is known, for keeping them across restarts.
    pub fn known_kinds(&self) -> Vec<(u32, u32, u8)> {
        let mut out = Vec::new();
        for (k, &i) in self.keys.iter().enumerate() {
            if i == NONE {
                continue;
            }
            let kind = self.kinds[i as usize];
            let rec = &self.recs[i as usize];
            if kind != 0 && rec.live() && !rec.is_dir() {
                out.push((k as u32, kind_check(rec.size, rec.mtime), kind));
            }
        }
        out
    }

    /// COLS-07: takes back kinds from `known_kinds` for the files that are
    /// unchanged. Returns how many were taken.
    pub fn restore_kinds(&mut self, known: &[(u32, u32, u8)]) -> usize {
        let mut n = 0;
        for &(key, check, kind) in known {
            let Some(r) = self.index_of(key) else { continue };
            let rec = self.recs[r as usize];
            if rec.live() && !rec.is_dir() && kind_check(rec.size, rec.mtime) == check {
                self.kinds[r as usize] = kind;
                n += 1;
            }
        }
        n
    }

    /// Sets (`Some`) or removes (`None`) the record with external key `key`
    /// (`Entry::parent` is an external key too), keeping folder sizes and
    /// counters consistent in any application order.
    pub fn set(&mut self, key: u32, new: Option<&Entry>) {
        match new {
            None => {
                if let Some(r) = self.index_of(key) {
                    self.set_index(r, None, NONE);
                }
            }
            Some(e) => {
                let r = self.slot(key);
                let parent = self.slot(e.parent);
                self.set_index(r, Some(e), parent);
            }
        }
    }

    /// Moves the "later than now" limit for newest changes to the current
    /// time. Call before applying changes to a store that lives long (it is
    /// set when the store is made).
    pub fn refresh_clock(&mut self) {
        self.future = future_limit();
    }

    /// Applies one batch of re-read records (journal order, each record once).
    /// NTFS reuses record numbers: a record deleted as a file and reused as a
    /// folder can come after a new child of that folder, which would add the
    /// child's size to the old file and lose it when the record becomes a
    /// folder. Records whose kind changes (or that are gone) are removed first,
    /// so a child seen early is kept by the dead record, as `set` already does.
    pub fn apply_batch(&mut self, changes: &[(u32, Option<Entry>)]) {
        self.refresh_clock();
        for (key, new) in changes {
            let Some(r) = self.index_of(*key) else { continue };
            let Some(old) = self.get(r) else { continue };
            // A moved record is detached too: its old parent may be one of
            // the records reused in this batch, and taking its size out later
            // would go through the reused record and its new parents.
            let detach = match new {
                None => true,
                Some(e) => (e.attrs & ATTR_DIRECTORY != 0) != old.is_dir() || self.index_of(e.parent) != Some(old.parent),
            };
            if detach {
                // a moved folder keeps the newest change of what it holds
                let moved = new.as_ref().is_some_and(|e| e.attrs & ATTR_DIRECTORY != 0 && old.is_dir());
                let newest = if moved { self.meta_newest(r) } else { 0 };
                self.set_index(r, None, NONE);
                if newest > 0 {
                    self.meta.entry(r).or_default().newest = newest;
                }
            }
        }
        for (key, new) in changes {
            self.set(*key, new.as_ref());
        }
    }

    /// `set` on an internal index; `parent` is the internal index of
    /// `new.parent`.
    fn set_index(&mut self, r: u32, new: Option<&Entry>, parent: u32) {
        if r == self.root {
            if let Some(e) = new {
                let rec = &mut self.recs[r as usize];
                rec.mtime = e.mtime;
                rec.ctime = e.ctime;
                rec.sec = e.sec;
                rec.attrs = e.attrs | ATTR_DIRECTORY;
                self.bump(r, seconds(e.mtime));
            }
            return;
        }
        let old = self.recs[r as usize];
        let was_live = old.live();
        if was_live {
            let (f, d) = self.contribution(r, &old);
            self.add_up(old.parent, -(old.size as i64), -f, -d);
        }
        match new {
            None => {
                if was_live {
                    self.free_name(old.name);
                    let rec = &mut self.recs[r as usize];
                    rec.name = NONE;
                    // A dead record keeps only what live children still
                    // contribute (none for a file): NTFS reuses record
                    // numbers, and a folder created in a reused record starts
                    // from this size.
                    if !old.is_dir() {
                        rec.size = 0;
                    }
                    self.kinds[r as usize] = 0;
                    self.live -= 1;
                    if old.is_dir() {
                        // a reused record number starts afresh
                        self.clear_newest(r);
                        self.dirs -= 1;
                        self.dir_gen += 1;
                    }
                }
            }
            Some(e) => {
                let is_dir = e.attrs & ATTR_DIRECTORY != 0;
                // A folder keeps what its children have already contributed.
                let size = if is_dir {
                    if was_live && !old.is_dir() { 0 } else { old.size }
                } else {
                    e.size
                };
                let name = if was_live && self.name_at(old.name) == e.name {
                    old.name
                } else {
                    if was_live {
                        self.free_name(old.name);
                    }
                    self.push_name(&e.name)
                };
                if is_dir
                    && (!was_live || !old.is_dir() || old.parent != parent || old.name != name || old.sec != e.sec)
                {
                    self.dir_gen += 1;
                }
                if was_live && old.is_dir() && !is_dir {
                    self.dir_gen += 1;
                }
                if !was_live {
                    self.live += 1;
                }
                // COLS-07: a folder keeps its counts as it keeps its size; a
                // record that was a live file, or becomes one, has none.
                if (is_dir && was_live && !old.is_dir()) || !is_dir {
                    self.clear_counts(r);
                }
                if is_dir || !was_live || old.is_dir() || old.size != e.size || old.mtime != e.mtime {
                    self.kinds[r as usize] = 0;
                }
                match (was_live && old.is_dir(), is_dir) {
                    (false, true) => self.dirs += 1,
                    (true, false) => self.dirs -= 1,
                    _ => {}
                }
                self.recs[r as usize] =
                    Rec { size, mtime: e.mtime, ctime: e.ctime, parent, name, attrs: e.attrs, sec: e.sec };
                let (f, d) = self.contribution(r, &self.recs[r as usize]);
                self.add_up(parent, size as i64, f, d);
                // COLS-06: a folder's own date counts, and what it already holds
                // (children seen first, or a moved folder) reaches its new parents
                let mut t = seconds(e.mtime);
                if t > self.future {
                    t = 0;
                }
                if is_dir {
                    if was_live && !old.is_dir() {
                        self.clear_newest(r);
                    }
                    self.bump(r, t);
                    t = t.max(self.meta_newest(r));
                } else {
                    self.meta.remove(&r);
                }
                if parent != r {
                    self.bump(parent, t);
                }
            }
        }
    }

    /// Removes live records whose parent chain does not reach the root (NTFS
    /// metadata under `$Extend`, records of unattached parents). Run once after
    /// a bulk load.
    pub fn drop_orphans(&mut self) -> u64 {
        // 0 unknown, 1 reaches the root, 2 orphan
        let mut state = vec![0u8; self.recs.len()];
        state[self.root as usize] = 1;
        let mut path = Vec::new();
        let mut orphans = Vec::new();
        for r in 0..self.recs.len() as u32 {
            if !self.recs[r as usize].live() || state[r as usize] != 0 {
                continue;
            }
            path.clear();
            let mut cur = r;
            let verdict = loop {
                match self.recs.get(cur as usize) {
                    Some(rec) if rec.live() => {
                        let s = state[cur as usize];
                        if s != 0 {
                            break s;
                        }
                        if path.len() > MAX_DEPTH {
                            break 2;
                        }
                        state[cur as usize] = 3; // on the current path
                        path.push(cur);
                        cur = rec.parent;
                    }
                    _ => break 2,
                }
            };
            let verdict = if verdict == 3 { 2 } else { verdict };
            for &p in &path {
                state[p as usize] = verdict;
                if verdict == 2 {
                    orphans.push(p);
                }
            }
        }
        // Children before parents does not matter: `set` keeps sizes consistent.
        for &r in &orphans {
            self.set_index(r, None, NONE);
        }
        orphans.len() as u64
    }

    /// Name bytes known to be unused (B6: never more than the arena holds;
    /// shared names a record stopped using are not counted, as others may
    /// still use them).
    pub fn garbage(&self) -> usize {
        self.garbage
    }

    /// Bytes of shared names (from the load or the last compaction) that
    /// records stopped using since then: an upper bound of what a compaction
    /// would return from the shared part, as other records may still use some.
    pub fn freed_shared_name_bytes(&self) -> usize {
        self.shared_freed
    }

    /// Unused name bytes are rewritten away once they pass 4 MB and an eighth
    /// of the arena. Shared names (from the load or the last compaction) that
    /// records stopped using may still be used by others, so they count once
    /// the bytes records stopped using pass 4 MB and a quarter of the shared
    /// part: a compaction then always follows deletions in proportion to the
    /// arena, never a few shared names deleted many times (B6).
    pub fn needs_compaction(&self) -> bool {
        let unique = self.garbage > (4 << 20) && self.garbage * 8 > self.arena.len();
        let shared = self.shared_freed > (4 << 20) && self.shared_freed * 4 > self.shared_end as usize;
        unique || shared
    }

    /// Slots of records that are not in use and not free for reuse.
    pub fn dead_slots(&self) -> usize {
        // The root is not counted in `live`.
        self.recs.len().saturating_sub(1 + self.live as usize + self.free_slots())
    }

    /// Slots free for reuse: returned slots, and reset records whose keys
    /// wait to be given out again (`recycle_keys`).
    pub fn free_slots(&self) -> usize {
        self.free.len() + self.idle.iter().filter(|&&k| self.recs.get(k as usize) == Some(&EMPTY)).count()
    }

    /// The keys `recycle_keys` reset that are still unused, lowest last (run
    /// under a read lock). A key handed out stops being idle once it is set.
    pub fn idle_keys(&self) -> Vec<u32> {
        let mut out: Vec<u32> = self.idle.iter().copied().filter(|&k| self.recs.get(k as usize) == Some(&EMPTY)).collect();
        out.sort_unstable_by(|a, b| b.cmp(a));
        out
    }

    /// True once dead slots have grown by 64K or 1/64 of the records since the
    /// last reclaim.
    pub fn needs_reclaim(&self) -> bool {
        self.dead_slots() > self.kept_dead + (64 << 10).max(self.recs.len() / 64)
    }

    /// The (key, index) pairs of dead records that no live record has as its
    /// parent (run under a read lock). Only for stores whose keys are not
    /// their internal indices: a returned slot is reused for another key.
    pub fn reclaim_plan(&self) -> Vec<(u32, u32)> {
        let mut parent = vec![0u64; self.recs.len().div_ceil(64)];
        for rec in &self.recs {
            if rec.live() && (rec.parent as usize) < self.recs.len() {
                parent[rec.parent as usize / 64] |= 1 << (rec.parent % 64);
            }
        }
        let mut plan = Vec::new();
        for (k, &i) in self.keys.iter().enumerate() {
            if i == NONE || i == self.root || self.recs[i as usize].live() {
                continue;
            }
            if parent[i as usize / 64] & (1 << (i % 64)) == 0 {
                plan.push((k as u32, i));
            }
        }
        plan
    }

    /// Applies `reclaim_plan` (under the write lock, with no change applied
    /// since). Returns the number of slots freed.
    pub fn apply_reclaim(&mut self, plan: &[(u32, u32)]) -> usize {
        let before = self.free.len();
        room(&mut self.free, plan.len());
        for &(k, i) in plan {
            if self.keys.get(k as usize) == Some(&i) && !self.recs[i as usize].live() {
                self.keys[k as usize] = NONE;
                self.recs[i as usize] = EMPTY;
                self.kinds[i as usize] = 0;
                self.meta.remove(&i);
                self.free.push(i);
            }
        }
        let freed = self.free.len() - before;
        self.trim_free_tail();
        self.kept_dead = self.dead_slots();
        freed
    }

    /// After a burst of deletions (I4): gives back the free slots at the end
    /// of the records, and spare capacity. The lowest free slots are reused
    /// first, so the end empties over time.
    fn trim_free_tail(&mut self) {
        self.free.sort_unstable_by(|a, b| b.cmp(a));
        self.free.dedup();
        let mut len = self.recs.len();
        let mut n = 0;
        while n < self.free.len() && len > 1 && self.free[n] as usize == len - 1 {
            len -= 1;
            n += 1;
        }
        if n > 0 {
            self.free.drain(..n);
            self.recs.truncate(len);
            self.kinds.truncate(len);
        }
        trim(&mut self.recs);
        trim(&mut self.kinds);
        trim(&mut self.free);
    }

    /// Applies `reclaim_plan` to a store whose keys are their indices (a
    /// folder root, which hands out its keys itself, I4): the records are
    /// reset but keep their keys, which `idle_keys` then offers for new
    /// entries, and the reset records at the end are given back (the next
    /// sequential key, `key_count`, becomes smaller). Run under the write
    /// lock with no change applied since the plan. Returns the number of
    /// records reset; 0 for a store whose keys are not its indices.
    pub fn recycle_keys(&mut self, plan: &[(u32, u32)]) -> usize {
        if !self.free.is_empty() || self.keys.len() != self.recs.len() {
            // not asked again until as many more records are dead
            self.kept_dead = self.dead_slots();
            return 0;
        }
        let mut reset = vec![0u64; self.recs.len().div_ceil(64)];
        let mut n = 0;
        for &(k, i) in plan {
            if k == i && i != self.root && self.keys.get(k as usize) == Some(&i) && !self.recs[i as usize].live() {
                self.recs[i as usize] = EMPTY;
                self.kinds[i as usize] = 0;
                self.meta.remove(&i);
                reset[i as usize / 64] |= 1 << (i % 64);
                n += 1;
            }
        }
        let is_reset = |i: usize| reset[i / 64] & (1 << (i % 64)) != 0;
        let mut len = self.recs.len();
        while len > 1 && is_reset(len - 1) {
            len -= 1;
        }
        self.recs.truncate(len);
        self.kinds.truncate(len);
        self.keys.truncate(len);
        self.idle = (0..len).filter(|&i| is_reset(i)).map(|i| i as u32).collect();
        trim(&mut self.recs);
        trim(&mut self.kinds);
        trim(&mut self.keys);
        self.kept_dead = self.dead_slots();
        n
    }

    /// Builds a compacted arena and the new offset of every record without
    /// modifying the store (run under a read lock).
    pub fn compacted(&self) -> (Vec<u8>, Vec<u32>) {
        // At most what is not known to be unused (B6: never a token amount).
        let estimate = self.arena.len().saturating_sub(self.garbage).max(self.arena.len() / 2);
        let mut arena: Vec<u8> = Vec::with_capacity(estimate + 1024);
        let mut offsets = Vec::with_capacity(self.recs.len());
        // Equal names share one copy, as after a load.
        let mut seen: HashMap<u64, u32> = HashMap::with_capacity(self.live as usize / 2);
        for rec in &self.recs {
            if rec.live() {
                let name = self.name_bytes_at(rec.name);
                let h = Self::name_hash(name);
                let existing = seen.get(&h).copied().filter(|&o| {
                    let o = o as usize;
                    let len = u16::from_le_bytes([arena[o], arena[o + 1]]) as usize;
                    &arena[o + 2..o + 2 + len] == name
                });
                if let Some(o) = existing {
                    offsets.push(o);
                    continue;
                }
                let o = arena.len() as u32;
                seen.entry(h).or_insert(o);
                offsets.push(o);
                arena.extend_from_slice(&(name.len() as u16).to_le_bytes());
                arena.extend_from_slice(name);
            } else {
                offsets.push(NONE);
            }
        }
        arena.shrink_to_fit();
        (arena, offsets)
    }

    /// Installs the result of `compacted` (run under the write lock, with no
    /// change applied since `compacted`).
    pub fn install_compacted(&mut self, arena: Vec<u8>, offsets: Vec<u32>) {
        for (rec, off) in self.recs.iter_mut().zip(offsets) {
            if rec.live() {
                rec.name = off;
            }
        }
        // every name is shared again
        self.shared_end = arena.len() as u32;
        self.arena = arena;
        self.garbage = 0;
        self.shared_freed = 0;
    }

    /// (records, names, key map) bytes.
    pub fn memory_parts(&self) -> (u64, u64, u64) {
        (
            (self.recs.capacity() * std::mem::size_of::<Rec>() + table_bytes(&self.meta) + self.kinds.capacity()) as u64,
            self.arena.capacity() as u64,
            ((self.keys.capacity() + self.free.capacity() + self.idle.capacity()) * 4) as u64,
        )
    }

    pub fn memory_bytes(&self) -> u64 {
        let (r, n, k) = self.memory_parts();
        r + n + k
    }

    /// The live records as a self-contained byte image (IDX-20: a folder
    /// root's saved index). Every record is written with its external key and
    /// its parent's external key; folder sizes are derived again on import.
    pub fn export(&self) -> Vec<u8> {
        let mut external = vec![NONE; self.recs.len()];
        for (k, &i) in self.keys.iter().enumerate() {
            if i != NONE {
                external[i as usize] = k as u32;
            }
        }
        let mut out = Vec::with_capacity(16 + self.live as usize * 48);
        out.extend_from_slice(SAVED_MAGIC);
        out.extend_from_slice(&(self.live as u32).to_le_bytes());
        for (i, rec) in self.recs.iter().enumerate() {
            if !rec.live() || i as u32 == self.root {
                continue;
            }
            out.extend_from_slice(&external[i].to_le_bytes());
            // The root is key 0 in the image, as in every scanned tree.
            out.extend_from_slice(&(if rec.parent == self.root { 0 } else { external[rec.parent as usize] }).to_le_bytes());
            out.extend_from_slice(&(if rec.is_dir() { 0 } else { rec.size }).to_le_bytes());
            out.extend_from_slice(&rec.mtime.to_le_bytes());
            out.extend_from_slice(&rec.ctime.to_le_bytes());
            out.extend_from_slice(&rec.attrs.to_le_bytes());
            let name = self.name_bytes_at(rec.name);
            out.extend_from_slice(&(name.len() as u16).to_le_bytes());
            out.extend_from_slice(name);
        }
        let check = Self::name_hash(&out);
        out.extend_from_slice(&check.to_le_bytes());
        out
    }

    /// Rebuilds a store written by `export` (root key 0 named `root_name`).
    /// `Err` when the image is damaged or from another format.
    ///
    /// Entries get new keys, equal to their indices as in a scanned tree:
    /// `watch` relies on that. The saved keys have gaps where entries were
    /// deleted, and a parent can come after its children.
    pub fn import(root_name: &str, bytes: &[u8]) -> Result<Store, String> {
        let damaged = || "the saved index is damaged".to_string();
        if bytes.len() < SAVED_MAGIC.len() + 12 || !bytes.starts_with(SAVED_MAGIC) {
            return Err("the saved index has another format".into());
        }
        let (body, check) = bytes.split_at(bytes.len() - 8);
        if Self::name_hash(body).to_le_bytes() != check {
            return Err(damaged());
        }
        let mut at = SAVED_MAGIC.len();
        fn cut<'a>(body: &'a [u8], at: &mut usize, n: usize) -> Result<&'a [u8], String> {
            let s = body.get(*at..*at + n).ok_or_else(|| "the saved index is damaged".to_string())?;
            *at += n;
            Ok(s)
        }
        let mut take = |n: usize| cut(body, &mut at, n);
        let u32_at = |s: &[u8]| u32::from_le_bytes(s.try_into().unwrap());
        let u64_at = |s: &[u8]| u64::from_le_bytes(s.try_into().unwrap());
        let live = u32_at(take(4)?) as usize;
        let mut rows = Vec::with_capacity(live);
        let mut new_keys: HashMap<u32, u32> = HashMap::with_capacity(live + 1);
        new_keys.insert(0, 0); // the root
        for n in 1..=live as u32 {
            let key = u32_at(take(4)?);
            if new_keys.insert(key, n).is_some() {
                return Err(damaged());
            }
            let head = take(34)?;
            let len = u16::from_le_bytes(head[32..].try_into().unwrap()) as usize;
            rows.push((head, take(len)?));
        }
        if take(1).is_ok() {
            return Err(damaged());
        }
        let mut store = Store::new(0, root_name, live + 1);
        for n in 1..=live as u32 {
            store.slot(n);
        }
        for (n, (head, name)) in (1u32..).zip(rows) {
            let name = std::str::from_utf8(name).map_err(|_| damaged())?.to_string();
            // Without its parent an entry has no path; the scan finds it again.
            let Some(&parent) = new_keys.get(&u32_at(&head[..4])) else { continue };
            let (size, mtime, ctime, attrs) = (u64_at(&head[4..12]), u64_at(&head[12..20]), u64_at(&head[20..28]), u32_at(&head[28..32]));
            store.set(n, Some(&Entry { parent, name, size, mtime, ctime, attrs, sec: 0 }));
        }
        Ok(store)
    }

    /// Ends the build phase (drops the name-sharing table) and releases spare
    /// capacity. Names set later are appended without sharing.
    pub fn shrink(&mut self) {
        if self.shared.take().is_some() {
            self.shared_end = self.arena.len() as u32;
        }
        self.recs.shrink_to_fit();
        self.kinds.shrink_to_fit();
        self.meta.shrink_to_fit();
        self.keys.shrink_to_fit();
        self.arena.shrink_to_fit();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ix(s: &Store, key: u32) -> u32 {
        s.index_of(key).expect("key was set")
    }

    pub fn entry(parent: u32, name: &str, size: u64, dir: bool) -> Entry {
        Entry {
            parent,
            name: name.into(),
            size,
            mtime: 1,
            ctime: 1,
            attrs: if dir { ATTR_DIRECTORY } else { 0x20 },
            sec: 7,
        }
    }

    fn sample() -> Store {
        let mut s = Store::new(5, "C:", 64);
        // Deliberately children before parents, as in MFT order.
        s.set(30, Some(&entry(20, "b.txt", 100, false)));
        s.set(31, Some(&entry(21, "c.bin", 1000, false)));
        s.set(21, Some(&entry(20, "sub", 0, true)));
        s.set(20, Some(&entry(5, "dir", 0, true)));
        s.set(32, Some(&entry(5, "top.txt", 7, false)));
        s
    }

    #[test]
    fn growth_after_shrink_is_small() {
        let mut s = sample();
        for k in 100..10_000u32 {
            s.set(k, Some(&entry(5, "f.txt", 1, false)));
        }
        s.shrink();
        let (r0, n0, k0) = s.memory_parts();
        s.set(10_500, Some(&entry(5, "new-name.txt", 1, false)));
        let (r1, n1, k1) = s.memory_parts();
        assert!(r1 < r0 * 2 && n1 < n0 + 4096 && k1 < k0 * 2, "{r0}->{r1} {n0}->{n1} {k0}->{k1}");
    }

    fn dated(parent: u32, name: &str, dir: bool, mtime: u64) -> Entry {
        Entry { mtime, ..entry(parent, name, 1, dir) }
    }

    const HOUR: u64 = 3600 * 10_000_000;
    const T0: u64 = EPOCH_2000 + 24 * 365 * 20 * HOUR; // about 2020

    #[test]
    fn newest_change_reaches_every_ancestor_in_any_order() {
        // COLS-06: the owner's case: cutout (own date 14:12) holds a file changed at 15:48
        let mut s = Store::new(5, "D:", 64);
        s.set(40, Some(&dated(21, "pup.move.png", false, T0 + 3 * HOUR))); // child first, as in MFT order
        s.set(21, Some(&dated(20, "cutout", true, T0 + HOUR)));
        s.set(20, Some(&dated(5, "ch01", true, T0)));
        s.set(41, Some(&dated(20, "ch01.mp4", false, T0)));
        let (cutout, ch01, root) = (ix(&s, 21), ix(&s, 20), ix(&s, 5));
        assert_eq!(s.newest(cutout), T0 + 3 * HOUR);
        assert_eq!(s.newest(ch01), T0 + 3 * HOUR);
        assert_eq!(s.newest(root), T0 + 3 * HOUR);
        // a later change inside, and a folder's own later date
        s.set(40, Some(&dated(21, "pup.move.png", false, T0 + 5 * HOUR)));
        assert_eq!(s.newest(ch01), T0 + 5 * HOUR);
        s.set(21, Some(&dated(20, "cutout", true, T0 + 6 * HOUR)));
        assert_eq!(s.newest(cutout), T0 + 6 * HOUR);
        assert_eq!(s.newest(root), T0 + 6 * HOUR);
        // a file has none; a future date does not count
        assert_eq!(s.newest(ix(&s, 40)), 0);
        s.set(42, Some(&dated(20, "bogus", false, EPOCH_2000 + 24 * 365 * 200 * HOUR)));
        assert_eq!(s.newest(ch01), T0 + 6 * HOUR);
    }

    #[test]
    fn newest_change_follows_a_moved_folder_and_a_reused_record() {
        let mut s = Store::new(5, "D:", 64);
        s.set(20, Some(&dated(5, "a", true, T0)));
        s.set(21, Some(&dated(5, "b", true, T0)));
        s.set(22, Some(&dated(20, "inner", true, T0)));
        s.set(30, Some(&dated(22, "new.txt", false, T0 + 2 * HOUR)));
        assert_eq!(s.newest(ix(&s, 21)), T0);
        s.set(22, Some(&dated(21, "inner", true, T0))); // moved into b
        assert_eq!(s.newest(ix(&s, 21)), T0 + 2 * HOUR);
        // a deleted folder's record reused for a new, older folder starts afresh
        s.set(30, None);
        s.set(22, None);
        s.set(22, Some(&dated(5, "fresh", true, T0 + HOUR)));
        assert_eq!(s.newest(ix(&s, 22)), T0 + HOUR);
    }

    #[test]
    fn newest_change_survives_export_and_import() {
        let mut s = Store::new(0, "D:\\x", 64);
        s.set(20, Some(&dated(0, "a", true, T0)));
        s.set(30, Some(&dated(20, "f.txt", false, T0 + 4 * HOUR)));
        let back = Store::import("D:\\x", &s.export()).unwrap();
        assert_eq!(back.newest(1), T0 + 4 * HOUR);
    }

    fn reclaim(s: &mut Store) -> usize {
        let plan = s.reclaim_plan();
        s.apply_reclaim(&plan)
    }

    #[test]
    fn churn_reuses_dead_slots() {
        let mut s = sample();
        let base = s.recs.len();
        for round in 0..50u32 {
            // New record numbers each round, as files come and go.
            let keys: Vec<u32> = (0..1000).map(|i| 1000 + round * 1000 + i).collect();
            for &k in &keys {
                s.set(k, Some(&entry(20, &format!("tmp{k}.o"), 3, false)));
            }
            for &k in &keys {
                s.set(k, None);
            }
            reclaim(&mut s);
        }
        assert!(s.recs.len() <= base + 1000, "{} slots", s.recs.len());
        assert_eq!(s.dead_slots(), 0);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1107);
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 1100);
        assert_eq!(s.live, 5);
        let mut p = String::new();
        assert!(s.full_path(ix(&s, 31), &mut p));
        assert_eq!(p, r"C:\dir\sub\c.bin");
    }

    #[test]
    fn reclaim_keeps_dead_folders_that_live_records_hang_below() {
        let mut s = sample();
        let sub = ix(&s, 21);
        // The folder's removal is applied before its child's.
        s.set(21, None);
        assert_eq!(reclaim(&mut s), 0);
        assert_eq!(s.index_of(21), Some(sub));
        assert_eq!(s.dead_slots(), 1);
        s.set(31, None);
        assert_eq!(reclaim(&mut s), 2);
        assert_eq!(s.index_of(21), None);
        assert_eq!(s.index_of(31), None);
        assert_eq!(s.free_slots(), 2);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 107);
    }

    #[test]
    fn a_reused_slot_starts_clean() {
        let mut s = sample();
        s.set(31, None);
        s.set(21, None);
        reclaim(&mut s);
        let len = s.recs.len();
        s.set(40, Some(&entry(20, "fresh", 0, true)));
        s.set(41, Some(&entry(40, "x.txt", 5, false)));
        assert_eq!(s.recs.len(), len, "both reuse freed slots");
        assert_eq!(s.recs[ix(&s, 40) as usize].size, 5);
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 105);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 112);
        let mut p = String::new();
        assert!(s.full_path(ix(&s, 41), &mut p));
        assert_eq!(p, r"C:\dir\fresh\x.txt");
        // The old record number comes back as a new record.
        s.set(31, Some(&entry(5, "again.bin", 9, false)));
        assert!(s.full_path(ix(&s, 31), &mut p));
        assert_eq!(p, r"C:\again.bin");
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 121);
    }

    #[test]
    fn a_reclaimed_slot_carries_no_counts_dates_or_kinds() {
        let mut s = Store::new(5, "C:", 64);
        s.set(20, Some(&dated(5, "old", true, T0 + 9 * HOUR)));
        s.set(30, Some(&dated(20, "f.bin", false, T0)));
        assert!(s.set_kind(ix(&s, 30), 1, T0, 3));
        s.set(30, None);
        s.set(20, None);
        assert_eq!(reclaim(&mut s), 2);
        s.set(21, Some(&dated(5, "new", true, T0)));
        s.set(31, Some(&dated(5, "g.bin", false, T0)));
        let (d, f) = (ix(&s, 21), ix(&s, 31));
        assert_eq!(s.free_slots(), 0);
        assert_eq!(s.newest(d), T0);
        assert_eq!(s.counts(d), (0, 0));
        assert_eq!(s.kind(f), 0);
        assert_eq!(s.recs[s.root as usize].size, 1);
    }

    #[test]
    fn compaction_shares_names_and_trims_the_arena() {
        let mut s = sample();
        s.shrink();
        for k in 100..20_000u32 {
            s.set(k, Some(&entry(5, "same-name.txt", 1, false)));
        }
        for k in 100..10_000u32 {
            s.set(k, None);
        }
        let before = s.memory_parts().1;
        let (arena, offsets) = s.compacted();
        s.install_compacted(arena, offsets);
        let after = s.memory_parts().1;
        assert!(after < 1024, "{before} -> {after}");
        assert_eq!(s.garbage(), 0);
        assert_eq!(s.freed_shared_name_bytes(), 0);
        assert_eq!(s.name(ix(&s, 15_000)), "same-name.txt");
        assert_eq!(s.name(ix(&s, 32)), "top.txt");
    }

    #[test]
    fn folder_sizes_are_order_independent() {
        let s = sample();
        assert_eq!(s.recs[ix(&s, 21) as usize].size, 1000);
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 1100);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1107);
        assert_eq!(s.live, 5);
        assert_eq!(s.dirs, 2);
        let mut p = String::new();
        assert!(s.full_path(ix(&s, 31), &mut p));
        assert_eq!(p, r"C:\dir\sub\c.bin");
        assert!(s.full_path(ix(&s, 5), &mut p));
        assert_eq!(p, r"C:\");
    }

    #[test]
    fn moves_resizes_and_deletes_keep_sizes() {
        let mut s = sample();
        // Move sub (1000) to the root.
        s.set(21, Some(&entry(5, "sub", 0, true)));
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 100);
        assert_eq!(s.recs[ix(&s, 21) as usize].size, 1000);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1107);
        // Resize b.txt.
        s.set(30, Some(&entry(20, "b.txt", 150, false)));
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 150);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1157);
        // Delete c.bin.
        s.set(31, None);
        assert_eq!(s.recs[ix(&s, 21) as usize].size, 0);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 157);
        assert_eq!(s.live, 4);
        assert!(s.is_below(ix(&s, 30), ix(&s, 20)));
        assert!(s.is_below(ix(&s, 30), ix(&s, 5)));
        assert!(!s.is_below(ix(&s, 20), ix(&s, 20)));
    }

    #[test]
    fn reused_records_do_not_inherit_old_sizes() {
        let mut s = sample();
        let total = s.recs[ix(&s, 5) as usize].size;
        // c.bin (1000 bytes) is deleted and its record number reused for an
        // empty folder, then for a folder that receives a 7-byte file.
        s.set(31, None);
        s.set(31, Some(&entry(5, "neutral", 0, true)));
        assert_eq!(s.recs[ix(&s, 31) as usize].size, 0);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, total - 1000);
        s.set(31, None);
        s.set(40, Some(&entry(31, "one.bin", 7, false))); // child seen first
        s.set(31, Some(&entry(5, "fixture", 0, true)));
        assert_eq!(s.recs[ix(&s, 31) as usize].size, 7);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, total - 1000 + 7);
        // A deleted folder whose child is deleted afterwards ends at 0 too.
        s.set(31, None);
        s.set(40, None);
        s.set(31, Some(&entry(5, "again", 0, true)));
        assert_eq!(s.recs[ix(&s, 31) as usize].size, 0);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, total - 1000);
    }

    #[test]
    fn a_batch_keeps_a_child_seen_before_its_reused_folder() {
        // The 1.1.91 space-scenario loss: c.bin (record 31, 1000 bytes) and
        // record 41 (a 9-byte file) are deleted; 31 is reused for the folder
        // "nested" and 41 for its 6000-byte file. The journal lists 41 first.
        let mut s = sample();
        s.set(41, Some(&entry(5, "old.bin", 9, false)));
        let total = s.recs[ix(&s, 5) as usize].size;
        s.apply_batch(&[(41, Some(entry(31, "item-000.bin", 6000, false))), (31, Some(entry(5, "nested", 0, true)))]);
        assert_eq!(s.recs[ix(&s, 31) as usize].size, 6000);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, total - 1000 - 9 + 6000);
        // A folder reused as a file, its old child deleted later in the batch.
        s.apply_batch(&[(31, Some(entry(5, "file", 3, false))), (41, None)]);
        assert_eq!(s.recs[ix(&s, 31) as usize].size, 3);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, total - 1000 - 9 + 3);
    }

    #[test]
    fn a_batch_moves_a_child_out_of_a_folder_reused_as_a_file() {
        // The live D:\Temp drift: sub's file moves to dir, and sub's record
        // is reused for a file in the same batch, listed first.
        let mut s = sample();
        let (files, dirs) = s.counts(ix(&s, 5));
        s.apply_batch(&[(21, Some(entry(5, "reused.txt", 3, false))), (31, Some(entry(20, "c.bin", 1000, false)))]);
        assert_eq!(s.recs[ix(&s, 21) as usize].size, 3);
        assert_eq!(s.recs[ix(&s, 20) as usize].size, 1100);
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1110);
        assert_eq!(s.counts(ix(&s, 20)), (2, 0));
        assert_eq!(s.counts(ix(&s, 5)), (files + 1, dirs - 1));
    }

    #[test]
    fn a_moved_folder_keeps_its_newest_change_in_a_batch() {
        let mut s = Store::new(5, "D:", 64);
        s.set(20, Some(&dated(5, "a", true, T0)));
        s.set(21, Some(&dated(5, "b", true, T0)));
        s.set(22, Some(&dated(20, "inner", true, T0)));
        s.set(30, Some(&dated(22, "new.txt", false, T0 + 2 * HOUR)));
        s.apply_batch(&[(22, Some(dated(21, "inner", true, T0)))]);
        assert_eq!(s.newest(ix(&s, 22)), T0 + 2 * HOUR);
        assert_eq!(s.newest(ix(&s, 21)), T0 + 2 * HOUR);
    }

    #[test]
    fn orphans_are_dropped_and_compaction_keeps_names() {
        let mut s = sample();
        s.set(40, Some(&entry(11, "$Orphan", 5, false)));
        s.set(41, Some(&entry(40, "deeper", 5, false)));
        assert_eq!(s.drop_orphans(), 2);
        assert!(s.get(ix(&s, 40)).is_none());
        // Names set after the build phase are each used by one record.
        s.shrink();
        for i in 0..2000u32 {
            s.set(30, Some(&entry(20, &format!("renamed-{i}"), 100, false)));
        }
        assert!(s.garbage() > 0);
        let (arena, offsets) = s.compacted();
        s.install_compacted(arena, offsets);
        assert_eq!(s.garbage(), 0);
        assert_eq!(s.name(ix(&s, 30)), "renamed-1999");
        assert_eq!(s.name(ix(&s, 21)), "sub");
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 1107);
    }

    #[test]
    fn sparse_keys_and_shared_names() {
        let mut s = Store::new(5, "C:", 16);
        s.set(2_000_000, Some(&entry(5, "dir", 0, true)));
        s.set(1_500_000, Some(&entry(2_000_000, "index.js", 10, false)));
        s.set(900_000, Some(&entry(5, "index.js", 20, false)));
        // Only the keys that were set have records.
        assert_eq!(s.recs.len(), 4);
        assert_eq!(s.index_of(7), None);
        let (a, b) = (ix(&s, 1_500_000), ix(&s, 900_000));
        // Equal names share one arena copy while the store is built.
        assert_eq!(s.recs[a as usize].name, s.recs[b as usize].name);
        let mut p = String::new();
        assert!(s.full_path(a, &mut p));
        assert_eq!(p, r"C:\dir\index.js");
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 30);
        // After the build phase a rename of one copy leaves the other intact.
        s.shrink();
        s.set(900_000, Some(&entry(5, "main.js", 20, false)));
        assert_eq!(s.name(a), "index.js");
        assert_eq!(s.name(b), "main.js");
        // Compaction shares equal names again.
        s.set(900_000, Some(&entry(5, "index.js", 20, false)));
        assert_ne!(s.recs[a as usize].name, s.recs[b as usize].name);
        let (arena, offsets) = s.compacted();
        s.install_compacted(arena, offsets);
        assert_eq!(s.recs[a as usize].name, s.recs[b as usize].name);
        assert_eq!(s.name(b), "index.js");
        // Removing a key that was never set is a no-op.
        s.set(42, None);
        assert_eq!(s.live, 3);
    }

    #[test]
    fn a_saved_tree_loads_with_the_same_records_and_sizes() {
        // Children before parents and a moved file, as after watcher changes (IDX-20).
        let mut s = Store::new(0, r"\\srv\share", 16);
        s.set(3, Some(&entry(2, "b.txt", 100, false)));
        s.set(2, Some(&entry(1, "sub", 0, true)));
        s.set(1, Some(&entry(0, "dir", 0, true)));
        s.set(4, Some(&entry(0, "top é 子.txt", 7, false)));
        s.set(5, Some(&entry(1, "gone.txt", 9, false)));
        s.set(5, None);
        s.set(6, Some(&entry(0, "new", 0, true)));
        s.set(3, Some(&entry(6, "b.txt", 120, false)));
        let image = s.export();
        let t = Store::import(r"\\srv\share", &image).expect("loads");
        assert_eq!((t.live, t.dirs), (s.live, s.dirs));
        // In saved order, with keys that equal the indices again.
        for (new, key) in (1u32..).zip([3u32, 2, 1, 4, 6]) {
            assert_eq!(t.index_of(new), Some(new));
            let (a, b) = (s.get(ix(&s, key)).unwrap(), t.get(new).unwrap());
            assert_eq!((a.size, a.mtime, a.attrs), (b.size, b.mtime, b.attrs), "key {key}");
            let (mut pa, mut pb) = (String::new(), String::new());
            assert!(s.full_path(ix(&s, key), &mut pa) && t.full_path(new, &mut pb));
            assert_eq!(pa, pb);
        }
        assert_eq!(t.recs[t.root as usize].size, 127);
        assert_eq!((t.key_count(), t.recs.len()), (6, 6), "new keys continue after the saved ones");
        let mut bad = image.clone();
        bad[20] ^= 1;
        assert!(Store::import("x", &bad).is_err());
        assert!(Store::import("x", &image[..image.len() - 1]).is_err());
        assert!(Store::import("x", b"something else entirely").is_err());
    }

    fn counts_of(s: &Store, key: u32) -> (u32, u32) {
        s.counts(ix(s, key))
    }

    #[test]
    fn counts_reach_every_ancestor_in_any_order() {
        // COLS-07: sample() sets children before their parents
        let s = sample();
        assert_eq!(counts_of(&s, 21), (1, 0));
        assert_eq!(counts_of(&s, 20), (2, 1));
        assert_eq!(s.counts(s.root), (3, 2));
    }

    #[test]
    fn counts_follow_removal_move_and_kind_change() {
        let mut s = sample();
        // an empty folder tree: folders, no files
        s.set(40, Some(&entry(5, "empty", 0, true)));
        s.set(41, Some(&entry(40, "deeper", 0, true)));
        s.set(42, Some(&entry(41, "deepest", 0, true)));
        assert_eq!(counts_of(&s, 40), (0, 2));
        assert_eq!(s.counts(s.root), (3, 5));
        // a file moved into it, then removed
        s.set(32, Some(&entry(42, "top.txt", 7, false)));
        assert_eq!((counts_of(&s, 40), counts_of(&s, 41)), ((1, 2), (1, 1)));
        assert_eq!(s.counts(s.root), (3, 5));
        s.set(32, None);
        assert_eq!(counts_of(&s, 40), (0, 2));
        assert_eq!(s.counts(s.root), (2, 5));
        // a folder moved with what it holds
        s.set(21, Some(&entry(41, "sub", 0, true)));
        assert_eq!(counts_of(&s, 20), (1, 0));
        assert_eq!(counts_of(&s, 40), (1, 3));
        assert_eq!(s.counts(s.root), (2, 5));
        // a removed folder takes its tree with it; its record number reused as a file
        s.apply_batch(&[(40, Some(entry(5, "now-a-file", 3, false)))]);
        assert_eq!(counts_of(&s, 40), (0, 0));
        assert_eq!(s.counts(s.root), (2, 1), "only dir is left; the file counts once");
    }

    #[test]
    fn counts_survive_export_and_import() {
        let mut s = Store::new(0, r"\\srv\share", 16);
        s.set(3, Some(&entry(2, "b.txt", 100, false)));
        s.set(2, Some(&entry(1, "sub", 0, true)));
        s.set(1, Some(&entry(0, "dir", 0, true)));
        s.set(4, Some(&entry(1, "empty", 0, true)));
        let t = Store::import(r"\\srv\share", &s.export()).expect("loads");
        // "dir" was saved third and gets key 3.
        for (key, new) in [(1u32, 3u32), (2, 2), (4, 4)] {
            assert_eq!(counts_of(&s, key), counts_of(&t, new), "key {key}");
        }
        assert_eq!(t.counts(t.root), (1, 3));
    }

    #[test]
    fn freed_shared_names_are_not_counted_as_unused() {
        // B6: 40 records share one long name from the load; deleting 39 of
        // them frees nothing, and must not look like 2.3 MB of unused bytes.
        let long = "x".repeat(60_000);
        let mut s = Store::new(5, "C:", 64);
        for k in 100..140u32 {
            s.set(k, Some(&entry(5, &long, 1, false)));
        }
        s.shrink();
        let names = s.memory_parts().1 as usize;
        for k in 100..139u32 {
            s.set(k, None);
        }
        assert_eq!(s.garbage(), 0);
        assert_eq!(s.freed_shared_name_bytes(), 39 * (2 + long.len()));
        assert!(!s.needs_compaction());
        assert_eq!(s.name(ix(&s, 139)), long);
        // A name written after the load is one record's: renaming it away
        // leaves exactly its bytes unused.
        s.set(139, Some(&entry(5, "short.txt", 1, false)));
        s.set(139, Some(&entry(5, "other.txt", 1, false)));
        assert_eq!(s.garbage(), 2 + "short.txt".len());
        assert!(s.garbage() <= names + 64);
        // Many deletions of shared names do lead to a compaction, and its
        // arena is sized from what is known, not from a negative estimate.
        let mut t = Store::new(5, "C:", 64);
        for k in 100..180u32 {
            t.set(k, Some(&entry(5, &format!("{k}{long}"), 1, false)));
        }
        t.shrink();
        for k in 100..175u32 {
            t.set(k, None);
        }
        assert!(t.needs_compaction());
        let (arena, offsets) = t.compacted();
        t.install_compacted(arena, offsets);
        assert!(t.memory_parts().1 < 6 * 60_010, "{}", t.memory_parts().1);
        assert_eq!(t.name(ix(&t, 177)), format!("177{long}"));
        assert!(!t.needs_compaction());
    }

    #[test]
    fn folder_metadata_goes_with_the_folder() {
        // NB7/NI2: no entry stays behind for a removed folder, in either order.
        let mut s = sample();
        let (dir, sub) = (ix(&s, 20), ix(&s, 21));
        assert!(s.meta.contains_key(&sub));
        s.set(31, None);
        s.set(21, None);
        assert!(!s.meta.contains_key(&sub), "child first");
        s.set(41, Some(&entry(20, "late.txt", 1, false)));
        s.set(20, None); // the folder goes first, its file after
        assert_eq!(s.counts(dir), (2, 0), "a dead folder keeps what is still below it");
        s.set(41, None);
        s.set(30, None);
        assert!(!s.meta.contains_key(&dir), "{:?}", s.meta.get(&dir));
        // only the root is left with anything below it
        assert_eq!(s.meta.len(), 1);
        assert_eq!(s.counts(s.root), (1, 0));
        // the table is accounted for as hashbrown sizes it
        let (with_meta, _, _) = s.memory_parts();
        assert!(with_meta as usize >= s.recs.capacity() * std::mem::size_of::<Rec>() + 4 * 13);
    }

    #[test]
    fn a_churn_spike_gives_its_slots_back() {
        // I4: a burst of new records that all go away again.
        let mut s = sample();
        s.shrink();
        let base = s.recs.len();
        for k in 1000..41_000u32 {
            s.set(k, Some(&entry(20, "tmp.o", 3, false)));
        }
        let peak = s.memory_parts().0;
        for k in 1000..41_000u32 {
            s.set(k, None);
        }
        assert_eq!(reclaim(&mut s), 40_000);
        assert_eq!(s.recs.len(), base, "the free slots at the end are gone");
        assert_eq!(s.free_slots(), 0);
        assert_eq!(s.dead_slots(), 0);
        assert!(s.memory_parts().0 * 4 < peak, "{} of {peak}", s.memory_parts().0);
        // the store still works, and new records fill the lowest free slots
        s.set(31, None);
        s.set(21, None);
        assert_eq!(reclaim(&mut s), 2);
        s.set(50, Some(&entry(5, "n.txt", 1, false)));
        assert_eq!(ix(&s, 50), 3, "lowest free slot first");
        assert_eq!(s.recs[ix(&s, 5) as usize].size, 108);
    }

    #[test]
    fn recycled_keys_are_given_out_again() {
        // I4: a folder root's keys are its indices; dead records are reset
        // in place and their keys offered for new entries.
        let mut s = Store::new(0, r"\\srv\share", 16);
        s.set(1, Some(&entry(0, "dir", 0, true)));
        s.set(2, Some(&entry(1, "a.txt", 5, false)));
        s.set(3, Some(&entry(0, "gone", 0, true)));
        s.set(4, Some(&entry(3, "b.txt", 7, false)));
        s.set(5, Some(&entry(0, "keep.txt", 1, false)));
        s.set(6, Some(&entry(0, "tail", 0, true)));
        s.set(7, Some(&entry(6, "c.txt", 9, false)));
        s.shrink();
        for k in [4, 3, 7, 6] {
            s.set(k, None);
        }
        let plan = s.reclaim_plan();
        assert_eq!(s.recycle_keys(&plan), 4);
        assert_eq!(s.key_count(), 6, "the reset records at the end are given back");
        assert_eq!(s.idle_keys(), vec![4, 3]);
        assert_eq!((s.free_slots(), s.dead_slots()), (2, 0));
        // a new folder with a file takes the idle keys, then a new key
        s.set(3, Some(&entry(0, "new", 0, true)));
        s.set(4, Some(&entry(3, "d.txt", 2, false)));
        s.set(6, Some(&entry(3, "e.txt", 1, false)));
        assert_eq!((ix(&s, 3), ix(&s, 4), ix(&s, 6)), (3, 4, 6), "keys stay their indices");
        assert!(s.idle_keys().is_empty());
        assert_eq!(s.counts(3), (2, 0));
        assert_eq!(s.recs[3].size, 3);
        assert_eq!(s.recs[0].size, 5 + 1 + 3);
        let mut p = String::new();
        assert!(s.full_path(4, &mut p));
        assert_eq!(p, r"\\srv\share\new\d.txt");
        // an NTFS-like store (keys not indices) is left alone
        let mut t = sample();
        t.set(32, None);
        let plan = t.reclaim_plan();
        assert_eq!(t.recycle_keys(&plan), 0);
    }

    #[test]
    fn kinds_are_kept_until_the_file_changes() {
        let mut s = sample();
        let r = ix(&s, 30);
        assert_eq!(s.kind(r), 0);
        assert!(!s.set_kind(r, 99, 1, 7), "a different size is another file");
        assert!(s.set_kind(r, 100, 1, 7));
        assert_eq!(s.kind(r), 7);
        // a rename keeps it, a new size clears it
        s.set(30, Some(&entry(20, "renamed.txt", 100, false)));
        assert_eq!(s.kind(r), 7);
        let known = s.known_kinds();
        assert_eq!(known.len(), 1);
        s.set(30, Some(&entry(20, "renamed.txt", 101, false)));
        assert_eq!(s.kind(r), 0);
        // restored only where size and date still match
        assert_eq!(s.restore_kinds(&known), 0);
        s.set(30, Some(&entry(20, "renamed.txt", 100, false)));
        assert_eq!(s.restore_kinds(&known), 1);
        assert_eq!(s.kind(r), 7);
        s.set(30, None);
        assert_eq!(s.kind(r), 0);
        assert!(s.known_kinds().is_empty());
    }
}
