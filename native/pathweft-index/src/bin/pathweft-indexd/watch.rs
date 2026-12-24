//! Change notifications for folder roots (SPEC IDX-03).
//!
//! A `Watcher` thread follows `ReadDirectoryChangesW` on the whole tree and
//! queues the changed paths. The folder's worker then calls `reconcile`, which
//! re-lists only the folders that contain those paths and applies the
//! difference to the store. A full notification buffer (`overflow`) means
//! changes were lost, and the worker falls back to a full rescan.

use crate::scan::{descend, long_path, Impersonation};
use crate::state::Slot;
use pathweft_index::ffi::*;
use pathweft_index::store::{Entry, Rec, Store, ATTR_DIRECTORY, ATTR_REPARSE};
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, PoisonError, RwLock};
use std::thread::JoinHandle;

const BUFFER_BYTES: usize = 64 * 1024; // the most a network share accepts
const FILTER: u32 = FILE_NOTIFY_CHANGE_FILE_NAME
    | FILE_NOTIFY_CHANGE_DIR_NAME
    | FILE_NOTIFY_CHANGE_ATTRIBUTES
    | FILE_NOTIFY_CHANGE_SIZE
    | FILE_NOTIFY_CHANGE_LAST_WRITE
    | FILE_NOTIFY_CHANGE_CREATION;

/// What the watcher collected since the last `take`.
#[derive(Default)]
pub struct Pending {
    /// Changed paths, relative to the root.
    pub paths: HashSet<String>,
    /// Notifications were lost; only a rescan is reliable.
    pub overflow: bool,
    /// The watcher stopped with this error.
    pub failed: Option<String>,
}

pub struct Watcher {
    stop: Arc<AtomicBool>,
    pending: Arc<Mutex<Pending>>,
    thread: Option<JoinHandle<()>>,
}

impl Watcher {
    /// Opens `root` as the token's user and starts following its changes.
    pub fn start(root: &str, token: &Handle, slot: Arc<Slot>) -> Result<Watcher, String> {
        let path = wide(&format!("{}\\", long_path(root)));
        let dir = {
            let Some(_imp) = Impersonation::begin(token) else {
                return Err(format!("cannot impersonate the folder's owner: error {}", last_error()));
            };
            let h = unsafe {
                CreateFileW(
                    path.as_ptr(),
                    FILE_LIST_DIRECTORY,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    std::ptr::null(),
                    OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OVERLAPPED | FILE_FLAG_OPEN_NO_RECALL,
                    std::ptr::null_mut(),
                )
            };
            Handle::valid(h).ok_or_else(|| format!("cannot open the folder for change notifications: error {}", last_error()))?
        };
        let event = Handle::valid(unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) })
            .ok_or_else(|| format!("cannot create an event: error {}", last_error()))?;
        let stop = Arc::new(AtomicBool::new(false));
        let pending = Arc::new(Mutex::new(Pending::default()));
        let (s, p) = (stop.clone(), pending.clone());
        let thread = std::thread::Builder::new()
            .name(format!("watch {root}"))
            .spawn(move || follow(&dir, &event, &s, &p, &slot))
            .map_err(|e| format!("cannot start the watcher thread: {e}"))?;
        Ok(Watcher { stop, pending, thread: Some(thread) })
    }

    pub fn has_pending(&self) -> bool {
        let p = self.pending.lock().unwrap_or_else(PoisonError::into_inner);
        !p.paths.is_empty() || p.overflow || p.failed.is_some()
    }

    pub fn take(&self) -> Pending {
        std::mem::take(&mut *self.pending.lock().unwrap_or_else(PoisonError::into_inner))
    }
}

impl Drop for Watcher {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

fn follow(dir: &Handle, event: &Handle, stop: &AtomicBool, pending: &Mutex<Pending>, slot: &Slot) {
    // u32 elements keep the buffer DWORD-aligned, as the API requires.
    let mut buf = vec![0u32; BUFFER_BYTES / 4];
    let fail = |e: String| {
        pending.lock().unwrap_or_else(PoisonError::into_inner).failed = Some(e);
        slot.poke();
    };
    loop {
        let mut ov = OVERLAPPED { Internal: 0, InternalHigh: 0, Offset: 0, OffsetHigh: 0, hEvent: event.raw() };
        unsafe {
            ResetEvent(event.raw());
        }
        let ok = unsafe {
            ReadDirectoryChangesW(dir.raw(), buf.as_mut_ptr().cast(), BUFFER_BYTES as u32, 1, FILTER, std::ptr::null_mut(), &mut ov, std::ptr::null())
        };
        if ok == 0 {
            return fail(format!("error {}", last_error()));
        }
        while unsafe { WaitForSingleObject(event.raw(), 1000) } != WAIT_OBJECT_0 {
            if stop.load(Ordering::Relaxed) || slot.stopping() {
                let mut n = 0u32;
                unsafe {
                    CancelIoEx(dir.raw(), &mut ov);
                    // Waits for the cancellation, so `buf` and `ov` outlive the request.
                    GetOverlappedResult(dir.raw(), &mut ov, &mut n, 1);
                }
                return;
            }
        }
        let mut n = 0u32;
        let ok = unsafe { GetOverlappedResult(dir.raw(), &mut ov, &mut n, 0) } != 0;
        let error = if ok { 0 } else { last_error() };
        if !ok && error != ERROR_NOTIFY_ENUM_DIR {
            return fail(format!("error {error}"));
        }
        {
            let mut p = pending.lock().unwrap_or_else(PoisonError::into_inner);
            if !ok || n == 0 {
                p.overflow = true;
            } else {
                let bytes = unsafe { std::slice::from_raw_parts(buf.as_ptr().cast::<u8>(), n as usize) };
                parse(bytes, |name| {
                    p.paths.insert(name);
                });
            }
        }
        slot.poke();
    }
}

/// Reads `FILE_NOTIFY_INFORMATION` records.
fn parse(bytes: &[u8], mut f: impl FnMut(String)) {
    let u32_at = |o: usize| bytes.get(o..o + 4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]));
    let mut o = 0usize;
    loop {
        let (Some(next), Some(len)) = (u32_at(o), u32_at(o + 8)) else { return };
        let start = o + 12;
        let Some(name) = bytes.get(start..start + len as usize) else { return };
        let units: Vec<u16> = name.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).collect();
        f(String::from_utf16_lossy(&units));
        if next == 0 {
            return;
        }
        o += next as usize;
    }
}

#[derive(Default, Debug, PartialEq)]
pub struct Applied {
    pub folders: usize,
    pub added: u64,
    pub removed: u64,
    pub updated: u64,
    /// Folders that were listed, with whether their listing differed.
    pub listed: Vec<(u32, bool)>,
    /// Requested folders that no longer exist in the store.
    pub missing: Vec<u32>,
    /// Requested folders that could not be listed.
    pub unlisted: Vec<u32>,
    /// New folders, with their modified time.
    pub new_dirs: Vec<(u32, u64)>,
    /// Existing subfolders whose own entry changed (for example a new
    /// modified time), so their contents probably changed too.
    pub touched_dirs: Vec<u32>,
    /// Folders where a file changed size (`true`) or was only added
    /// (`false`): a file there may still be growing.
    pub growing: HashMap<u32, bool>,
}

fn is_dir(e: &Entry) -> bool {
    e.attrs & ATTR_DIRECTORY != 0
}

/// True if the stored record (named `name`) already matches the listed entry.
fn same(rec: &Rec, name: &str, e: &Entry) -> bool {
    name == e.name
        && rec.mtime == e.mtime
        && rec.ctime == e.ctime
        && rec.attrs == e.attrs
        && (rec.is_dir() || rec.size == e.size)
}

/// A name folded for case-insensitive comparison, the same way everywhere
/// here (character by character, so a hash of it needs no allocation).
fn fold(name: &str) -> String {
    name.chars().flat_map(char::to_lowercase).collect()
}

/// FNV-1a hash of `fold(name)`, without building it.
fn fold_hash(name: &str) -> u64 {
    let mut h: u64 = 0xcbf2_9ce4_8422_2325;
    for c in name.chars().flat_map(char::to_lowercase) {
        h = (h ^ c as u64).wrapping_mul(0x0000_0100_0000_01b3);
    }
    h
}

/// The stored children of one folder by folded name. A Linux share can hold
/// names that differ only in case, so one folded name can have several.
type Children = HashMap<String, Vec<(u32, Rec, String)>>;

/// Each listed entry with the stored child it stands for: the one with exactly its
/// name, else one left over that differs only in case (a rename). What stays
/// in `old` was not listed.
fn pair(old: &mut Children, listed: Vec<Entry>) -> Vec<(Entry, Option<(u32, Rec, String)>)> {
    let mut exactly = |e: &Entry| {
        let same_name = old.get_mut(&fold(&e.name))?;
        let i = same_name.iter().position(|(_, _, name)| *name == e.name)?;
        Some(same_name.swap_remove(i))
    };
    let mut paired: Vec<_> = listed
        .into_iter()
        .map(|e| {
            let found = exactly(&e);
            (e, found)
        })
        .collect();
    for (e, found) in &mut paired {
        if found.is_none() {
            *found = old.get_mut(&fold(&e.name)).and_then(Vec::pop);
        }
    }
    paired
}

/// Hands out a key for a new entry: one freed by `Store::recycle_keys`
/// first (lowest first), else the next sequential key.
fn take_key(pool: &mut Vec<u32>, next: &mut u32) -> u32 {
    pool.pop().unwrap_or_else(|| {
        let k = *next;
        *next += 1;
        k
    })
}

/// Brings the folders that contain `changed` (paths relative to the root) up
/// to date. `list` lists one folder by full path (`None`: gone or not
/// listable); `walk(key, path, next, sink)` lists a new folder's whole tree
/// with sequential keys. Folder stores use their indices as keys; new
/// entries get keys freed by `Store::recycle_keys` before new ones. The
/// caller is the store's only writer.
pub fn reconcile(
    store: &RwLock<Store>,
    changed: &[String],
    list: &mut dyn FnMut(&str) -> Option<Vec<Entry>>,
    walk: &mut dyn FnMut(u32, &str, &mut u32, &mut dyn FnMut(u32, Entry)),
) -> Applied {
    // The folders to re-list, shallowest first, so that a folder removed or
    // added by its parent's pass is not listed again.
    let mut targets: Vec<&str> = changed
        .iter()
        .map(|p| p.trim_matches('\\'))
        .map(|p| p.rsplit_once('\\').map_or("", |(dir, _)| dir))
        .collect::<HashSet<_>>()
        .into_iter()
        .collect();
    targets.sort_by_key(|t| (t.matches('\\').count() + usize::from(!t.is_empty()), t.to_string()));

    // Resolve the folders under a read lock. Only folders named like a
    // component of a target are mapped (I5): a hash of the folded name picks
    // them without allocating for every folder.
    let resolved: Vec<u32> = {
        let s = store.read().unwrap();
        let wanted: HashSet<u64> = targets.iter().flat_map(|t| t.split('\\')).filter(|p| !p.is_empty()).map(fold_hash).collect();
        let mut dirs: HashMap<(u32, String), Vec<u32>> = HashMap::new();
        if !wanted.is_empty() {
            for (r, rec) in s.recs.iter().enumerate() {
                if rec.live() && rec.is_dir() && r as u32 != s.root {
                    let name = s.name(r as u32);
                    if wanted.contains(&fold_hash(name)) {
                        dirs.entry((rec.parent, fold(name))).or_default().push(r as u32);
                    }
                }
            }
        }
        let mut resolved: Vec<u32> = Vec::new();
        for t in &targets {
            let mut cur = s.root;
            let mut found = true;
            for part in t.split('\\').filter(|p| !p.is_empty()) {
                match dirs.get(&(cur, fold(part))) {
                    // Of names that differ only in case, the one written like this.
                    Some(same_name) => cur = *same_name.iter().find(|&&r| s.name(r) == part).unwrap_or(&same_name[0]),
                    None => {
                        found = false;
                        break;
                    }
                }
            }
            if found {
                resolved.push(cur);
            }
        }
        resolved
    };
    relist(store, &resolved, list, walk)
}

/// Lists the folders `dirs` (store keys) again and applies the difference,
/// shallowest first. Same `list` and `walk` contract as `reconcile`.
pub fn relist(
    store: &RwLock<Store>,
    dirs: &[u32],
    list: &mut dyn FnMut(&str) -> Option<Vec<Entry>>,
    walk: &mut dyn FnMut(u32, &str, &mut u32, &mut dyn FnMut(u32, Entry)),
) -> Applied {
    let mut applied = Applied::default();
    // Resolve paths and collect the current children under a read lock.
    // Each folder comes with its ancestors, so that one below a folder this
    // pass removes is not listed (B12).
    let (resolved, mut children, mut next, mut pool) = {
        let s = store.read().unwrap();
        let mut resolved: Vec<(u32, String, Vec<u32>)> = Vec::new();
        let mut path = String::new();
        for &d in dirs.iter().collect::<HashSet<_>>() {
            if d == s.root {
                // The root's path is the store's name (`H:`, `\\server\share`).
                resolved.push((d, s.name(s.root).to_string(), Vec::new()));
            } else if s.get(d).is_some_and(|r| r.is_dir() && r.attrs & ATTR_REPARSE != 0) {
                // Became a link or junction: not followed, as in the scan.
                continue;
            } else if s.get(d).is_some_and(|r| r.is_dir()) && s.full_path(d, &mut path) {
                // `full_path` succeeded, so the chain reaches the root.
                let mut ancestors = Vec::new();
                let mut cur = d;
                while let Some(rec) = s.get(cur) {
                    if cur == s.root || ancestors.len() >= 1024 {
                        break;
                    }
                    cur = rec.parent;
                    ancestors.push(cur);
                }
                resolved.push((d, path.clone(), ancestors));
            } else {
                applied.missing.push(d);
            }
        }
        resolved.sort_by_key(|(_, p, _)| (p.matches('\\').count(), p.clone()));
        let wanted: HashSet<u32> = resolved.iter().map(|(r, _, _)| *r).collect();
        let mut children: HashMap<u32, Children> = HashMap::new();
        for (r, rec) in s.recs.iter().enumerate() {
            let r = r as u32;
            if rec.live() && r != s.root && wanted.contains(&rec.parent) {
                let name = s.name(r).to_string();
                children.entry(rec.parent).or_default().entry(fold(&name)).or_default().push((r, *rec, name));
            }
        }
        (resolved, children, s.key_count(), s.idle_keys())
    };

    // List the folders without holding the lock.
    let mut removed: Vec<u32> = Vec::new();
    let mut updates: Vec<(u32, Entry)> = Vec::new();
    let mut adds: Vec<(u32, Entry)> = Vec::new();
    let mut gone: HashSet<u32> = HashSet::new();
    // Folders that became links or junctions in this listing are not followed.
    let mut linked: HashSet<u32> = HashSet::new();
    for (dir, path, ancestors) in resolved {
        if gone.contains(&dir) || ancestors.iter().any(|a| gone.contains(a)) {
            applied.missing.push(dir);
            continue;
        }
        if linked.contains(&dir) || ancestors.iter().any(|a| linked.contains(a)) {
            continue;
        }
        let Some(listed) = list(&path) else {
            applied.unlisted.push(dir);
            continue;
        };
        applied.folders += 1;
        let before = applied.added + applied.removed + applied.updated;
        let mut old = children.remove(&dir).unwrap_or_default();
        for (mut e, stored) in pair(&mut old, listed) {
            e.parent = dir;
            match stored {
                Some((r, rec, name)) if rec.is_dir() == is_dir(&e) => {
                    if !same(&rec, &name, &e) {
                        if rec.is_dir() {
                            applied.touched_dirs.push(r);
                            if e.attrs & ATTR_REPARSE != 0 {
                                linked.insert(r);
                            }
                        } else if rec.size != e.size {
                            applied.growing.insert(dir, true);
                        }
                        updates.push((r, e));
                        applied.updated += 1;
                    }
                    continue;
                }
                Some((r, rec, _)) => {
                    // A file replaced by a folder of the same name, or the reverse.
                    removed.push(r);
                    if rec.is_dir() {
                        gone.insert(r);
                    }
                    applied.removed += 1;
                }
                None => {}
            }
            let k = take_key(&mut pool, &mut next);
            let sub = descend(&e).then(|| format!("{path}\\{}", e.name));
            if !is_dir(&e) {
                applied.growing.entry(dir).or_insert(false);
            }
            adds.push((k, e));
            applied.added += 1;
            if let Some(sub) = sub {
                // The walk numbers the subtree from 1, below 0 for the new
                // folder; those numbers are mapped to keys handed out here.
                let mut keys: HashMap<u32, u32> = HashMap::from([(0, k)]);
                let mut numbered = 1u32;
                walk(0, &sub, &mut numbered, &mut |n, mut entry| {
                    let Some(&parent) = keys.get(&entry.parent) else { return };
                    let key = take_key(&mut pool, &mut next);
                    keys.insert(n, key);
                    entry.parent = parent;
                    if !is_dir(&entry) {
                        applied.growing.entry(parent).or_insert(false);
                    }
                    adds.push((key, entry));
                    applied.added += 1;
                });
            }
        }
        for (r, rec, _) in old.into_values().flatten() {
            removed.push(r);
            if rec.is_dir() {
                gone.insert(r);
            }
            applied.removed += 1;
        }
        applied.listed.push((dir, applied.added + applied.removed + applied.updated != before));
    }
    applied.new_dirs = adds.iter().filter(|(_, e)| descend(e)).map(|(k, e)| (*k, e.mtime)).collect();

    if removed.is_empty() && updates.is_empty() && adds.is_empty() {
        return applied;
    }
    if !gone.is_empty() {
        // Everything below a removed folder goes with it. Found under the read
        // lock (I5): this thread is the store's only writer, so nothing
        // changes before the write lock below.
        let below = below_removed(&store.read().unwrap(), &gone);
        applied.removed += below.len() as u64;
        removed.extend(below);
    }
    // Nothing listed in this pass may go under a removed folder (B12).
    let mut dead: HashSet<u32> = removed.iter().copied().collect();
    updates.retain(|(r, e)| !dead.contains(r) && !dead.contains(&e.parent));
    adds.retain(|(k, e)| {
        if dead.contains(&e.parent) {
            dead.insert(*k);
            return false;
        }
        true
    });
    let mut s = store.write().unwrap();
    s.refresh_clock();
    for r in removed {
        s.set(r, None);
    }
    for (r, e) in updates {
        s.set(r, Some(&e));
    }
    for (k, e) in adds {
        debug_assert!(k <= s.key_count(), "folder keys are reused or sequential");
        s.set(k, Some(&e));
    }
    applied
}

/// The live records below the folders `gone` (keys are indices here), with
/// each record's parent chain walked once.
fn below_removed(s: &Store, gone: &HashSet<u32>) -> Vec<u32> {
    const UNKNOWN: u8 = 0;
    const BELOW: u8 = 1;
    const KEPT: u8 = 2;
    const ON_WALK: u8 = 3;
    let mut state = vec![UNKNOWN; s.recs.len()];
    for &g in gone {
        if let Some(x) = state.get_mut(g as usize) {
            *x = BELOW;
        }
    }
    if let Some(x) = state.get_mut(s.root as usize) {
        *x = KEPT;
    }
    let mut out = Vec::new();
    let mut walk: Vec<u32> = Vec::new();
    for r in 0..s.recs.len() as u32 {
        if state[r as usize] != UNKNOWN || !s.recs[r as usize].live() {
            continue;
        }
        let mut cur = r;
        let verdict = loop {
            match state.get(cur as usize) {
                Some(&UNKNOWN) => {}
                Some(&BELOW) => break BELOW,
                // the root, a loop, or a parent outside the store
                _ => break KEPT,
            }
            state[cur as usize] = ON_WALK;
            walk.push(cur);
            // dead folders still holding live children keep their parent
            cur = s.recs[cur as usize].parent;
        };
        for x in walk.drain(..) {
            state[x as usize] = verdict;
            if verdict == BELOW && s.recs[x as usize].live() {
                out.push(x);
            }
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn file(name: &str, size: u64, mtime: u64) -> Entry {
        Entry { parent: 0, name: name.into(), size, mtime, ctime: 1, attrs: 0x20, sec: 0 }
    }

    fn dir(name: &str) -> Entry {
        Entry { parent: 0, name: name.into(), size: 0, mtime: 1, ctime: 1, attrs: ATTR_DIRECTORY, sec: 0 }
    }

    /// A fake file system: full path -> entries.
    type Fs = HashMap<String, Vec<Entry>>;

    fn build(fs: &Fs) -> Store {
        let mut s = Store::new(0, "R:", 16);
        let mut next = 1u32;
        let mut sink = |k: u32, e: Entry| s.set(k, Some(&e));
        fake_walk(fs, 0, "R:", &mut next, &mut sink);
        s
    }

    fn fake_walk(fs: &Fs, start: u32, path: &str, next: &mut u32, sink: &mut dyn FnMut(u32, Entry)) {
        for e in fs.get(path).cloned().unwrap_or_default() {
            let k = *next;
            *next += 1;
            let sub = descend(&e).then(|| format!("{path}\\{}", e.name));
            sink(k, Entry { parent: start, ..e });
            if let Some(sub) = sub {
                fake_walk(fs, k, &sub, next, sink);
            }
        }
    }

    fn run(store: &RwLock<Store>, fs: &Fs, changed: &[&str]) -> Applied {
        let changed: Vec<String> = changed.iter().map(|s| s.to_string()).collect();
        reconcile(store, &changed, &mut |p| fs.get(p).cloned(), &mut |k, p, next, sink| fake_walk(fs, k, p, next, sink))
    }

    /// Path -> (size, mtime) of every live entry, built the same way a scan does.
    fn view(s: &Store) -> Vec<(String, u64, u64)> {
        let mut out = Vec::new();
        let mut p = String::new();
        for r in 0..s.recs.len() as u32 {
            if r != s.root && s.get(r).is_some() && s.full_path(r, &mut p) {
                let rec = s.get(r).unwrap();
                out.push((p.clone(), rec.size, rec.mtime));
            }
        }
        out.sort();
        out
    }

    fn sample() -> Fs {
        let mut fs = Fs::new();
        fs.insert("R:".into(), vec![dir("Docs"), file("top.txt", 10, 1)]);
        fs.insert(r"R:\Docs".into(), vec![dir("Old"), file("a.txt", 100, 1)]);
        fs.insert(r"R:\Docs\Old".into(), vec![file("x.bin", 1000, 1), dir("Deep")]);
        fs.insert(r"R:\Docs\Old\Deep".into(), vec![file("y.bin", 5, 1)]);
        fs
    }

    #[test]
    fn applies_adds_removals_updates_and_renames_like_a_rescan() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        // Edit a file, add one, rename a folder (with its subtree) and add a new folder with content.
        fs.insert(r"R:\Docs".into(), vec![dir("Renamed"), file("a.txt", 150, 2), file("b.txt", 7, 2), dir("New")]);
        let old = fs.remove(r"R:\Docs\Old").unwrap();
        fs.insert(r"R:\Docs\Renamed".into(), old);
        let deep = fs.remove(r"R:\Docs\Old\Deep").unwrap();
        fs.insert(r"R:\Docs\Renamed\Deep".into(), deep);
        fs.insert(r"R:\Docs\New".into(), vec![file("n.txt", 3, 2)]);
        let a = run(&store, &fs, &[r"Docs\a.txt", r"Docs\b.txt", r"Docs\Old", r"Docs\Renamed", r"Docs\New", r"Docs\New\n.txt", r"Docs\Old\x.bin"]);
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
        assert_eq!((a.updated, a.folders), (1, 1));
        // Folder sizes follow.
        let s = store.read().unwrap();
        assert_eq!(s.get(s.root).unwrap().size, 10 + 150 + 7 + 1000 + 5 + 3);
    }

    #[test]
    fn removes_a_deleted_folder_with_everything_below_it() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        fs.insert(r"R:\Docs".into(), vec![file("a.txt", 100, 1)]);
        fs.remove(r"R:\Docs\Old");
        fs.remove(r"R:\Docs\Old\Deep");
        let a = run(&store, &fs, &[r"Docs\Old", r"Docs\Old\Deep\y.bin"]);
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
        assert_eq!(a.removed, 4);
        let s = store.read().unwrap();
        assert_eq!((s.live, s.dirs), (3, 1)); // Docs, top.txt, a.txt; the root is not counted
    }

    #[test]
    fn unchanged_listing_changes_nothing() {
        let fs = sample();
        let store = RwLock::new(build(&fs));
        let gen = store.read().unwrap().dir_gen;
        let a = run(&store, &fs, &[r"Docs\a.txt", "top.txt", r"Docs\Gone\z"]);
        assert_eq!((a.added, a.removed, a.updated), (0, 0, 0));
        assert_eq!(store.read().unwrap().dir_gen, gen);
    }

    #[test]
    fn case_only_rename_updates_the_name() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        fs.insert("R:".into(), vec![dir("Docs"), file("TOP.txt", 10, 1)]);
        let a = run(&store, &fs, &["TOP.txt"]);
        assert_eq!(a.updated, 1);
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
    }

    // IDX-03: a file that grows while it is open produces no notification
    // (Google Drive); the followed folder catches up and is then left alone.
    #[test]
    fn a_growing_file_is_followed_without_notifications() {
        use crate::sched::Growing;
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        let mut hot = Growing::default();
        // The only notification: a new folder with a new, empty file.
        fs.insert("R:".into(), vec![dir("Docs"), file("top.txt", 10, 1), dir("In")]);
        fs.insert(r"R:\In".into(), vec![file("big.part", 0, 1)]);
        let t = 1_000_000u64;
        let a = run(&store, &fs, &["In", r"In\big.part"]);
        hot.learn(&[], &a, t);
        let folder = key(&store.read().unwrap(), "In");
        assert_eq!(a.growing, HashMap::from([(folder, false)]));
        let (mut written, mut listings, mut behind_since) = (0u64, 0, t);
        for now in t + 1..t + 1200 {
            if now <= t + 600 {
                written = (now - t) * 1000;
                fs.insert(r"R:\In".into(), vec![file("big.part", written, now)]);
            }
            let due = hot.due(now, 64);
            if !due.is_empty() {
                assert_eq!(due, vec![folder], "quiet folders are never listed");
                let a = relist_keys(&store, &fs, &due);
                hot.learn(&due, &a, now);
                listings += 1;
            }
            let s = store.read().unwrap();
            assert_eq!(s.get(folder).unwrap().size, s.get(key(&s, "big.part")).unwrap().size);
            if s.get(folder).unwrap().size == written {
                behind_since = now;
            }
            assert!(now - behind_since <= 30, "behind for {} s", now - behind_since);
        }
        assert_eq!(hot.next_due(), None, "given up once quiet");
        assert!(listings <= 30, "{listings} listings in 20 minutes");
    }

    #[test]
    fn only_added_or_resized_files_mark_a_folder_as_growing() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        let (root, docs) = {
            let s = store.read().unwrap();
            (s.root, key(&s, "Docs"))
        };
        // A new date, a removed file and a new empty folder: nothing grows.
        fs.insert("R:".into(), vec![dir("Docs"), dir("Empty")]);
        fs.insert(r"R:\Empty".into(), vec![]);
        fs.insert(r"R:\Docs".into(), vec![dir("Old"), file("a.txt", 100, 5)]);
        assert!(relist_keys(&store, &fs, &[root, docs]).growing.is_empty());
        // A resized file counts more than an added one.
        fs.insert(r"R:\Docs".into(), vec![file("0.txt", 1, 5), dir("Old"), file("a.txt", 101, 5), file("b.txt", 1, 5)]);
        assert_eq!(relist_keys(&store, &fs, &[docs]).growing, HashMap::from([(docs, true)]));
    }

    fn key(s: &Store, name: &str) -> u32 {
        (0..s.recs.len() as u32).find(|&r| r != s.root && s.get(r).is_some() && s.name(r) == name).unwrap()
    }

    fn relist_keys(store: &RwLock<Store>, fs: &Fs, keys: &[u32]) -> Applied {
        relist(store, keys, &mut |p| fs.get(p).cloned(), &mut |k, p, next, sink| fake_walk(fs, k, p, next, sink))
    }

    #[test]
    fn relist_reports_changed_touched_new_and_missing_folders() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        let (root, docs, old, a_txt) = {
            let s = store.read().unwrap();
            (s.root, key(&s, "Docs"), key(&s, "Old"), key(&s, "a.txt"))
        };
        // A change made on the server inside Docs\Old (no notification): the
        // folder's own entry gets a new modified time; a new folder appears too.
        fs.insert(r"R:\Docs".into(), vec![Entry { mtime: 9, ..dir("Old") }, file("a.txt", 100, 1), dir("Fresh")]);
        fs.insert(r"R:\Docs\Fresh".into(), vec![]);
        fs.insert(r"R:\Docs\Old".into(), vec![file("x.bin", 1000, 1), dir("Deep"), file("srv.log", 4, 9)]);
        let a = relist_keys(&store, &fs, &[docs, root, a_txt]);
        assert_eq!(a.listed, vec![(root, false), (docs, true)], "shallowest first");
        assert_eq!(a.missing, vec![a_txt], "a file is not a folder");
        assert_eq!(a.touched_dirs, vec![old]);
        assert_eq!(a.new_dirs.len(), 1);
        // The touched folder's own check finds the server-side file.
        let b = relist_keys(&store, &fs, &[old]);
        assert_eq!(b.listed, vec![(old, true)]);
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
        // A removed folder is reported missing on its next check.
        fs.insert(r"R:\Docs".into(), vec![file("a.txt", 100, 1), dir("Fresh")]);
        relist_keys(&store, &fs, &[docs]);
        assert_eq!(relist_keys(&store, &fs, &[old]).missing, vec![old]);
    }

    #[test]
    fn folders_below_a_removed_folder_are_not_listed() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        let (root, docs, old, deep) = {
            let s = store.read().unwrap();
            (s.root, key(&s, "Docs"), key(&s, "Old"), key(&s, "Deep"))
        };
        fs.insert("R:".into(), vec![file("top.txt", 10, 1)]);
        let mut calls: Vec<String> = Vec::new();
        let a = relist(
            &store,
            &[deep, old, docs, root],
            &mut |p| {
                calls.push(p.to_string());
                fs.get(p).cloned()
            },
            &mut |k, p, next, sink| fake_walk(&fs, k, p, next, sink),
        );
        assert_eq!(calls, vec!["R:".to_string()]);
        assert_eq!(a.missing, vec![docs, old, deep]);
        assert!(a.unlisted.is_empty());
        assert_eq!(a.removed, 6);
        let mut now = Fs::new();
        now.insert("R:".into(), vec![file("top.txt", 10, 1)]);
        assert_eq!(view(&store.read().unwrap()), view(&build(&now)));
    }

    #[test]
    fn non_ascii_folder_names_match_in_any_case() {
        let mut fs = Fs::new();
        fs.insert("R:".into(), vec![dir("Ärger")]);
        fs.insert("R:\\Ärger".into(), vec![file("x.txt", 1, 1)]);
        let store = RwLock::new(build(&fs));
        fs.insert("R:\\Ärger".into(), vec![file("x.txt", 2, 2)]);
        let a = run(&store, &fs, &["ärger\\x.txt"]);
        assert_eq!((a.folders, a.updated), (1, 1));
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
    }

    /// Found on the installed service (2026-12-24): while the scan at start
    /// ran, a folder of the saved tree got the same files again and again.
    #[test]
    fn a_loaded_tree_takes_changes_in_the_right_places() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        // Deleted entries leave gaps in the keys of the saved tree.
        fs.insert(r"R:\Docs\Old".into(), vec![]);
        fs.insert(r"R:".into(), vec![dir("Docs"), file("top.txt", 10, 1), dir("Pictures"), dir("Music")]);
        fs.insert(r"R:\Music".into(), vec![file("m.mp3", 9, 1)]);
        run(&store, &fs, &[r"Docs\Old\x.bin", "Music"]);
        let image = store.read().unwrap().export();
        let store = RwLock::new(Store::import("R:", &image).unwrap());
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));

        fs.insert(r"R:\Music".into(), vec![file("m.mp3", 12, 2), file("new.mp3", 5, 2), dir("Live")]);
        fs.insert(r"R:\Music\Live".into(), vec![file("l.mp3", 7, 2)]);
        fs.insert(r"R:\Pictures".into(), vec![file("p.jpg", 3, 2)]);
        let changed = [r"Music\m.mp3", r"Pictures\p.jpg"];
        let a = run(&store, &fs, &changed);
        assert_eq!((a.added, a.removed, a.updated), (4, 0, 1));
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
        let a = run(&store, &fs, &changed);
        assert_eq!((a.added, a.removed, a.updated), (0, 0, 0), "listed again, nothing is new");
    }

    /// Found on the installed service (2026-12-24): on a Linux share, one of
    /// two names that differ only in case was added again at every look.
    #[test]
    fn names_that_differ_only_in_case_are_separate_entries() {
        let mut fs = Fs::new();
        fs.insert("R:".into(), vec![dir("Lib"), dir("lib"), file("Makefile", 1, 1), file("makefile", 2, 1)]);
        fs.insert(r"R:\Lib".into(), vec![file("upper.txt", 3, 1)]);
        fs.insert(r"R:\lib".into(), vec![file("lower.txt", 4, 1)]);
        let store = RwLock::new(build(&fs));
        let a = run(&store, &fs, &["Makefile"]);
        assert_eq!((a.added, a.removed, a.updated), (0, 0, 0), "nothing changed");

        // Each folder of the pair is found by its own name.
        fs.insert(r"R:\Lib".into(), vec![file("upper.txt", 30, 2)]);
        fs.insert(r"R:\lib".into(), vec![file("lower.txt", 40, 2)]);
        for changed in [r"Lib\upper.txt", r"lib\lower.txt"] {
            let a = run(&store, &fs, &[changed]);
            assert_eq!((a.added, a.removed, a.updated), (0, 0, 1), "{changed}");
        }
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));

        // A new name beside its twin, listed before it, leaves the twin alone.
        fs.insert("R:".into(), vec![dir("Lib"), dir("lib"), file("MAKEFILE", 9, 3), file("Makefile", 1, 1)]);
        let a = run(&store, &fs, &["MAKEFILE"]);
        assert_eq!((a.added, a.removed, a.updated), (0, 0, 1), "makefile became MAKEFILE");
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));

        // Copies left in a saved index by the earlier service go away.
        let copy = store.read().unwrap().key_count();
        store.write().unwrap().set(copy, Some(&file("Makefile", 1, 1)));
        let a = run(&store, &fs, &["Makefile"]);
        assert_eq!((a.added, a.removed, a.updated), (0, 1, 0));
        assert_eq!(view(&store.read().unwrap()), view(&build(&fs)));
    }

    #[test]
    fn keys_of_deleted_entries_are_given_out_again() {
        let mut fs = sample();
        let store = RwLock::new(build(&fs));
        // Docs\Old goes with its three entries.
        fs.insert(r"R:\Docs".into(), vec![file("a.txt", 100, 1)]);
        fs.remove(r"R:\Docs\Old");
        fs.remove(r"R:\Docs\Old\Deep");
        run(&store, &fs, &[r"Docs\Old"]);
        let len = store.read().unwrap().recs.len();
        let plan = store.read().unwrap().reclaim_plan();
        assert_eq!(store.write().unwrap().recycle_keys(&plan), 4);
        // Four new entries take the four freed keys; nothing grows.
        fs.insert(r"R:\Docs".into(), vec![file("a.txt", 100, 1), dir("New")]);
        fs.insert(r"R:\Docs\New".into(), vec![file("n.txt", 3, 2), dir("Sub")]);
        fs.insert(r"R:\Docs\New\Sub".into(), vec![file("z.txt", 4, 2)]);
        let a = run(&store, &fs, &[r"Docs\New"]);
        assert_eq!(a.added, 4);
        let s = store.read().unwrap();
        assert_eq!((s.recs.len(), s.key_count() as usize), (len, len));
        assert_eq!(view(&s), view(&build(&fs)));
        assert_eq!(s.get(s.root).unwrap().size, 10 + 100 + 3 + 4);
    }

    #[test]
    fn parses_notify_records() {
        let mut b = Vec::new();
        for (i, name) in ["a.txt", r"Docs\b"].iter().enumerate() {
            let units: Vec<u16> = name.encode_utf16().collect();
            let len = (units.len() * 2) as u32;
            let size = (12 + len as usize + 3) & !3;
            let next = if i == 0 { size as u32 } else { 0 };
            b.extend_from_slice(&next.to_le_bytes());
            b.extend_from_slice(&1u32.to_le_bytes());
            b.extend_from_slice(&len.to_le_bytes());
            for u in units {
                b.extend_from_slice(&u.to_le_bytes());
            }
            b.resize(b.len() + (size - 12 - len as usize), 0);
        }
        let mut got = Vec::new();
        parse(&b, |n| got.push(n));
        assert_eq!(got, vec!["a.txt".to_string(), r"Docs\b".to_string()]);
    }
}
