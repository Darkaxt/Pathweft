//! COLS-07: content kinds. A background worker reads the first block of each
//! indexed file on NTFS volumes and keeps what it is (`magic::detect`), slowly
//! and only while the machine is quiet. Kinds are saved per volume so a restart
//! does not read everything again; a saved kind is used only while the file's
//! size and modified time are unchanged.

use crate::log::{info, warning};
use crate::scan::{long_path, saved_dir, Background};
use crate::state::{Kind, Service, Slot};
use pathweft_index::ffi::*;
use pathweft_index::magic;
use pathweft_index::store::Store;
use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::{Arc, Mutex, PoisonError, RwLock, Weak};
use std::time::{Duration, Instant};

/// Files read per batch, and the pace (about 300 files a second at most).
const BATCH: usize = 64;
const BATCH_TIME: Duration = Duration::from_millis(BATCH as u64 * 1000 / 300);
/// Records looked at per read lock while finding files to read.
const SCAN_STEP: u32 = 50_000;
/// Above this share of CPU in use, the worker waits `BUSY_PAUSE`.
const BUSY: f64 = 0.28;
const BUSY_PAUSE: Duration = Duration::from_secs(10);
/// After a full pass, how long before looking for new files again.
const PASS_PAUSE: Duration = Duration::from_secs(60);
const SAVE_EVERY: Duration = Duration::from_secs(15 * 60);
/// Reparse points, offline, recall on open, recall on data access: reading
/// them could follow a link or download a cloud file.
const SKIP_ATTRS: u32 = 0x400 | 0x1000 | 0x40000 | 0x400000;
const SAVED_MAGIC: &[u8] = b"PWKINDS2";
/// Kinds saved before 1.1.198, when UTF-16 text was taken for MP3 audio:
/// their MP3 kinds are read again.
const SAVED_MAGIC_1: &[u8] = b"PWKINDS1";

/// Stores whose saved kinds were taken back, by slot name: only those are
/// saved, so an early stop never overwrites a saved file with an empty one.
/// NB6: a `Weak` keeps the store's allocation, so a later store can never
/// reuse its address and pass for it (a raw address could, once freed).
static RESTORED: Mutex<Option<HashMap<String, Weak<RwLock<Store>>>>> = Mutex::new(None);

/// Whether `store` is the one whose kinds were taken back for `name`.
fn restored(name: &str, store: &Arc<RwLock<Store>>) -> bool {
    RESTORED.lock().unwrap_or_else(PoisonError::into_inner).as_ref().and_then(|m| m.get(name)).is_some_and(|w| std::ptr::eq(w.as_ptr(), Arc::as_ptr(store)))
}

/// Reads up to `magic::HEAD` bytes of `path`, keeping its last access time
/// when the handle allows it. `None` when it cannot be opened or read.
pub fn read_head(path: &str) -> Option<Vec<u8>> {
    let name = wide(&long_path(path));
    let share = FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
    // a file that became a link since it was chosen is not followed
    let flags = FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_NO_RECALL | FILE_FLAG_OPEN_REPARSE_POINT;
    let open = |access: u32| unsafe { Handle::valid(CreateFileW(name.as_ptr(), access, share, std::ptr::null(), OPEN_EXISTING, flags, std::ptr::null_mut())) };
    let h = match open(FILE_READ_DATA | FILE_WRITE_ATTRIBUTES) {
        Some(h) => {
            // -1: this handle does not change the last access time
            let keep = FILETIME { low: u32::MAX, high: u32::MAX };
            unsafe {
                SetFileTime(h.raw(), std::ptr::null(), &keep, std::ptr::null());
            }
            h
        }
        None => open(FILE_READ_DATA)?,
    };
    let mut buf = vec![0u8; magic::HEAD];
    let mut got = 0u32;
    let ok = unsafe { ReadFile(h.raw(), buf.as_mut_ptr(), buf.len() as u32, &mut got, std::ptr::null_mut()) } != 0;
    if !ok {
        return None;
    }
    buf.truncate(got as usize);
    Some(buf)
}

/// CPU share in use since the previous call, from `GetSystemTimes`.
struct Cpu {
    last: Option<(u64, u64)>,
}

impl Cpu {
    fn busy(&mut self) -> f64 {
        let (mut idle, mut kernel, mut user) = (FILETIME::default(), FILETIME::default(), FILETIME::default());
        if unsafe { GetSystemTimes(&mut idle, &mut kernel, &mut user) } == 0 {
            return 0.0;
        }
        let v = |t: FILETIME| (t.high as u64) << 32 | t.low as u64;
        // kernel time includes idle time
        let now = (v(idle), v(kernel) + v(user));
        let share = match self.last {
            Some((i0, t0)) if now.1 > t0 => 1.0 - (now.0.saturating_sub(i0)) as f64 / (now.1 - t0) as f64,
            _ => 0.0,
        };
        self.last = Some(now);
        share
    }
}

/// Where the kinds of volume `name` (`C:`) are saved.
fn saved_path(svc: &Service, name: &str) -> Option<PathBuf> {
    let dir = svc.opts.kinds_cache.as_ref()?;
    Some(dir.join(format!("{}.pwkinds", name.trim_end_matches(':').to_ascii_uppercase())))
}

fn load(path: &PathBuf) -> Vec<(u32, u32, u8)> {
    let Ok(bytes) = std::fs::read(path) else { return Vec::new() };
    let (body, stale) = if let Some(body) = bytes.strip_prefix(SAVED_MAGIC) {
        (body, 0)
    } else if let Some(body) = bytes.strip_prefix(SAVED_MAGIC_1) {
        (body, magic::kind("mp3"))
    } else {
        return Vec::new();
    };
    body.chunks_exact(9)
        .map(|c| (u32::from_le_bytes(c[0..4].try_into().unwrap()), u32::from_le_bytes(c[4..8].try_into().unwrap()), c[8]))
        .filter(|e| stale == 0 || e.2 != stale)
        .collect()
}

/// Saves the kinds of every NTFS volume whose saved kinds were taken back.
pub fn save_all(svc: &Service) {
    for slot in svc.all() {
        save(svc, &slot);
    }
}

fn save(svc: &Service, slot: &Slot) {
    if slot.kind != Kind::Ntfs {
        return;
    }
    let store = slot.store();
    if !restored(&slot.name, &store) {
        return;
    }
    let Some(path) = saved_path(svc, &slot.name) else { return };
    let known = store.read().unwrap().known_kinds();
    let mut image = Vec::with_capacity(SAVED_MAGIC.len() + known.len() * 9);
    image.extend_from_slice(SAVED_MAGIC);
    for (key, check, kind) in &known {
        image.extend_from_slice(&key.to_le_bytes());
        image.extend_from_slice(&check.to_le_bytes());
        image.push(*kind);
    }
    let temporary = path.with_extension("pwkinds.tmp");
    let written = path
        .parent()
        .map_or(Ok(()), |dir| saved_dir(svc, dir))
        .and_then(|_| std::fs::write(&temporary, &image).map_err(|e| format!("{}: {e}", temporary.display())))
        .and_then(|_| std::fs::rename(&temporary, &path).map_err(|e| format!("{}: {e}", path.display())));
    match written {
        Ok(()) => info!("{}: saved {} content kinds", slot.name, known.len()),
        Err(e) => {
            let _ = std::fs::remove_file(&temporary);
            warning!("{}: content kinds were not saved: {e}", slot.name);
        }
    }
}

/// Per volume: the store being worked on and where the pass is.
struct Progress {
    store: Arc<RwLock<Store>>,
    cursor: u32,
    /// Files that could not be read in this store, with the size and date
    /// they had: tried again only once either changes (a locked file that
    /// was written, or the slot reused for another file).
    failed: HashMap<u32, (u64, u64)>,
    resting_until: Option<Instant>,
}

/// A file to read: record, path, size and modified time when chosen.
type Job = (u32, String, u64, u64);

/// The next files of `p`'s store without a kind, from the cursor on.
fn next_jobs(p: &mut Progress) -> Vec<Job> {
    let st = p.store.read().unwrap();
    let len = st.recs.len() as u32;
    let mut jobs = Vec::new();
    let end = p.cursor.saturating_add(SCAN_STEP).min(len);
    let mut path = String::new();
    let mut r = p.cursor;
    while r < end && jobs.len() < BATCH {
        let rec = &st.recs[r as usize];
        if rec.live() && !rec.is_dir() && r != st.root && rec.attrs & SKIP_ATTRS == 0 && st.kind(r) == 0 && p.failed.get(&r) != Some(&(rec.size, rec.mtime)) && st.full_path(r, &mut path) {
            jobs.push((r, path.clone(), rec.size, rec.mtime));
        }
        r += 1;
    }
    p.cursor = r;
    jobs
}

/// Forgets unreadable files that are gone, changed (they are tried again
/// anyway) or have a kind by now, so the list does not grow with every file
/// that ever failed. Run once per pass.
fn forget_gone(p: &mut Progress) {
    let st = p.store.read().unwrap();
    p.failed.retain(|&r, &mut (size, mtime)| st.kind(r) == 0 && st.get(r).is_some_and(|rec| !rec.is_dir() && (rec.size, rec.mtime) == (size, mtime)));
    if p.failed.capacity() > 4 * p.failed.len() + 1024 {
        p.failed.shrink_to_fit();
    }
}

/// Reads `jobs` and records their kinds. Empty files need no read.
fn read_jobs(store: &Arc<RwLock<Store>>, jobs: &[Job], failed: &mut HashMap<u32, (u64, u64)>) -> usize {
    let found: Vec<(u32, u64, u64, u8)> = jobs
        .iter()
        .filter_map(|(r, path, size, mtime)| {
            let kind = if *size == 0 {
                magic::detect(&[], 0)
            } else {
                match read_head(path) {
                    Some(head) => magic::detect(&head, *size),
                    None => {
                        failed.insert(*r, (*size, *mtime));
                        return None;
                    }
                }
            };
            Some((*r, *size, *mtime, kind))
        })
        .collect();
    let mut st = store.write().unwrap();
    found.iter().filter(|(r, size, mtime, kind)| st.set_kind(*r, *size, *mtime, *kind)).count()
}

/// Sleeps `d` in short steps, returning early when the service stops.
fn rest(svc: &Service, d: Duration) {
    let until = Instant::now() + d;
    while !svc.stopping() {
        let left = until.saturating_duration_since(Instant::now());
        if left.is_zero() {
            return;
        }
        std::thread::sleep(left.min(Duration::from_millis(500)));
    }
}

pub fn run(svc: Arc<Service>) {
    let _background = Background::begin();
    let mut progress: HashMap<String, Progress> = HashMap::new();
    let mut cpu = Cpu { last: None };
    cpu.busy();
    let mut last_save = Instant::now();
    // Kinds found per volume since its last save: only those are saved.
    let mut read_since_save: HashMap<String, usize> = HashMap::new();
    while !svc.stopping() {
        let slots: Vec<Arc<Slot>> = svc.all().into_iter().filter(|s| s.kind == Kind::Ntfs && s.state() == "ready").collect();
        let mut worked = false;
        for slot in &slots {
            if svc.stopping() {
                break;
            }
            let store = slot.store();
            let p = progress.entry(slot.name.clone()).or_insert_with(|| Progress { store: store.clone(), cursor: 0, failed: HashMap::new(), resting_until: None });
            let first = RESTORED.lock().unwrap_or_else(PoisonError::into_inner).as_ref().and_then(|m| m.get(&slot.name)).is_none();
            if first || !Arc::ptr_eq(&p.store, &store) {
                // a new store: take back the kinds the old one (or the saved file) knew
                let known = if first { saved_path(&svc, &slot.name).map(|f| load(&f)).unwrap_or_default() } else { p.store.read().unwrap().known_kinds() };
                let taken = store.write().unwrap().restore_kinds(&known);
                if first && !known.is_empty() {
                    info!("{}: {taken} of {} saved content kinds still apply", slot.name, known.len());
                }
                RESTORED.lock().unwrap_or_else(PoisonError::into_inner).get_or_insert_with(HashMap::new).insert(slot.name.clone(), Arc::downgrade(&store));
                *p = Progress { store, cursor: 0, failed: HashMap::new(), resting_until: None };
            }
            if p.resting_until.is_some_and(|t| Instant::now() < t) {
                continue;
            }
            p.resting_until = None;
            let jobs = next_jobs(p);
            if jobs.is_empty() {
                if p.cursor >= p.store.read().unwrap().recs.len() as u32 {
                    p.cursor = 0;
                    forget_gone(p);
                    p.resting_until = Some(Instant::now() + PASS_PAUSE);
                }
                continue;
            }
            worked = true;
            let t = Instant::now();
            let store = p.store.clone();
            *read_since_save.entry(slot.name.clone()).or_default() += read_jobs(&store, &jobs, &mut p.failed);
            rest(&svc, BATCH_TIME.saturating_sub(t.elapsed()));
            if cpu.busy() > BUSY {
                rest(&svc, BUSY_PAUSE);
                cpu.busy();
            }
        }
        if last_save.elapsed() >= SAVE_EVERY {
            for slot in &slots {
                if read_since_save.get(&slot.name).is_some_and(|&n| n > 0) {
                    save(&svc, slot);
                    read_since_save.remove(&slot.name);
                }
            }
            last_save = Instant::now();
        }
        if !worked {
            rest(&svc, Duration::from_secs(2));
        }
    }
}

/// COLS-07, `file_kinds`: reads file `r` now, as the caller (`token`), when
/// `deadline` has not passed, and records its kind.
pub fn read_now(token: &Handle, store: &Arc<RwLock<Store>>, r: u32, deadline: Instant) -> Option<u8> {
    if Instant::now() >= deadline {
        return None;
    }
    let (path, size, mtime) = {
        let st = store.read().unwrap();
        let rec = st.get(r)?;
        if rec.is_dir() || rec.attrs & SKIP_ATTRS != 0 {
            return None;
        }
        let mut path = String::new();
        st.full_path(r, &mut path).then_some(())?;
        (path, rec.size, rec.mtime)
    };
    let kind = if size == 0 {
        magic::detect(&[], 0)
    } else {
        let _as_caller = crate::scan::Impersonation::begin(token)?;
        magic::detect(&read_head(&path)?, size)
    };
    store.write().unwrap().set_kind(r, size, mtime, kind);
    Some(kind)
}

/// The worker's pass over one store, for `memory_tests`.
#[cfg(test)]
pub struct FailedPass(Progress);

#[cfg(test)]
impl FailedPass {
    pub fn new(store: Arc<RwLock<Store>>) -> FailedPass {
        FailedPass(Progress { store, cursor: 0, failed: HashMap::new(), resting_until: None })
    }

    /// One full pass; returns how many files are kept as unreadable.
    pub fn run(&mut self) -> usize {
        self.0.cursor = 0;
        loop {
            let jobs = next_jobs(&mut self.0);
            let store = self.0.store.clone();
            read_jobs(&store, &jobs, &mut self.0.failed);
            if self.0.cursor >= store.read().unwrap().recs.len() as u32 {
                forget_gone(&mut self.0);
                return self.0.failed.len();
            }
        }
    }

    pub fn kept(&self) -> usize {
        self.0.failed.len()
    }

    /// Bytes of the list's table (a power of two of buckets, 7/8 usable).
    pub fn table_bytes(&self) -> usize {
        (self.0.failed.capacity() / 7 * 8).next_power_of_two() * (std::mem::size_of::<(u32, (u64, u64))>() + 1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn saved(magic_bytes: &[u8], entries: &[(u32, u32, u8)]) -> PathBuf {
        let path = std::env::temp_dir().join(format!("pathweft-kinds-test-{}-{}.pwkinds", std::process::id(), magic_bytes[7]));
        let mut image = magic_bytes.to_vec();
        for (key, check, kind) in entries {
            image.extend_from_slice(&key.to_le_bytes());
            image.extend_from_slice(&check.to_le_bytes());
            image.push(*kind);
        }
        std::fs::write(&path, image).unwrap();
        path
    }

    #[test]
    fn kinds_saved_before_the_utf16_fix_lose_their_mp3_kinds() {
        let (mp3, text) = (magic::kind("mp3"), magic::kind("text"));
        let entries = [(1, 10, mp3), (2, 20, text)];
        let old = saved(SAVED_MAGIC_1, &entries);
        assert_eq!(load(&old), vec![(2, 20, text)], "MP3 kinds from PWKINDS1 are read again");
        let new = saved(SAVED_MAGIC, &entries);
        assert_eq!(load(&new), entries.to_vec(), "PWKINDS2 keeps every kind");
        assert!(load(&PathBuf::from("Z:/no/such/file.pwkinds")).is_empty());
        let _ = std::fs::remove_file(old);
        let _ = std::fs::remove_file(new);
    }

    #[test]
    fn unreadable_files_are_forgotten_once_they_are_gone_or_changed() {
        use pathweft_index::store::Entry;
        let file = |name: &str, size: u64| Entry { parent: 5, name: name.into(), size, mtime: 7, ctime: 1, attrs: 0x20, sec: 0 };
        let mut st = Store::new(5, "Q:", 8);
        for (key, name) in [(100, "kept.bin"), (101, "deleted.bin"), (102, "changed.bin"), (103, "known.bin")] {
            st.set(key, Some(&file(name, 10)));
        }
        let at = |st: &Store, key: u32| st.index_of(key).unwrap();
        let mut p = Progress { cursor: 0, failed: HashMap::new(), resting_until: None, store: Arc::new(RwLock::new(st)) };
        {
            let mut st = p.store.write().unwrap();
            for key in 100..104 {
                p.failed.insert(at(&st, key), (10, 7));
            }
            st.set(101, None);
            st.set(102, Some(&file("changed.bin", 11)));
            let known = at(&st, 103);
            assert!(st.set_kind(known, 10, 7, magic::kind("text")));
        }
        forget_gone(&mut p);
        let kept = at(&p.store.read().unwrap(), 100);
        assert_eq!(p.failed.into_iter().collect::<Vec<_>>(), vec![(kept, (10, 7))], "only the file that is still there and unchanged");
    }

    #[test]
    fn a_replaced_store_never_passes_for_the_restored_one() {
        let name = "Q: restored-identity test";
        let first = Arc::new(RwLock::new(Store::new(0, "Q:", 1)));
        RESTORED.lock().unwrap_or_else(PoisonError::into_inner).get_or_insert_with(HashMap::new).insert(name.into(), Arc::downgrade(&first));
        assert!(restored(name, &first));
        drop(first);
        for _ in 0..64 {
            let next = Arc::new(RwLock::new(Store::new(0, "Q:", 1)));
            assert!(!restored(name, &next), "a new store is not the restored one, even at a reused address");
        }
        RESTORED.lock().unwrap_or_else(PoisonError::into_inner).as_mut().unwrap().remove(name);
    }
}
