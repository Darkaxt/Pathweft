//! NTFS volumes: one MFT read, then the USN journal (SPEC IDX-02).
//!
//! Only MFT records are read from the volume (IDX-11). The write lock of the
//! slot's store is held only to apply one journal buffer's changes or to swap
//! in a re-read store (IDX-04).

use crate::log::{info, warning};
use crate::state::{Service, Slot};
use pathweft_index::ffi::*;
use pathweft_index::mft::{self, AttrList, RecordInfo, Run};
use pathweft_index::store::{Entry, Store, ATTR_DIRECTORY, ATTR_REPARSE};
use std::collections::{HashMap, HashSet};
use std::ffi::c_void;
use std::sync::atomic::Ordering;
use std::sync::{Arc, PoisonError};
use std::time::{Duration, Instant};

const READ_CHUNK: usize = 4 << 20;
const USN_BUFFER: usize = 64 << 10;
const POLL: Duration = Duration::from_millis(250);
const JOURNAL_CHECK: Duration = Duration::from_secs(30);
/// Attribute bits kept from $STANDARD_INFORMATION (drops NTFS-internal flags).
const ATTR_MASK: u32 = 0x00FF_FFFF & !ATTR_DIRECTORY;

/// A buffer aligned for unbuffered volume I/O.
struct Aligned {
    raw: Vec<u8>,
    off: usize,
    len: usize,
}

impl Aligned {
    fn new(len: usize) -> Aligned {
        let raw = vec![0u8; len + 4096];
        let off = raw.as_ptr().align_offset(4096);
        Aligned { raw, off, len }
    }
    fn buf(&mut self) -> &mut [u8] {
        &mut self.raw[self.off..self.off + self.len]
    }
}

pub struct Volume {
    pub letter: String,
    h: Handle,
    pub record_size: usize,
    pub cluster: u64,
    pub sector: u64,
    mft_start_lcn: i64,
    mft_valid: u64,
}

#[derive(Clone, Copy, Debug)]
pub struct Journal {
    pub id: u64,
    pub next: i64,
}

pub enum JournalError {
    /// Wrapped, deleted, replaced or inactive: re-read the volume.
    Reset(String),
    /// The volume is gone or failing.
    Io(String),
}

impl Volume {
    pub fn open(letter: &str) -> Result<Volume, String> {
        let path = wide(&format!(r"\\.\{letter}"));
        let h = unsafe {
            CreateFileW(path.as_ptr(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, std::ptr::null(), OPEN_EXISTING, 0, std::ptr::null_mut())
        };
        let h = Handle::valid(h).ok_or_else(|| format!("open {letter}: error {}", last_error()))?;
        let mut data = [0u8; 128];
        let mut n = 0u32;
        let ok = unsafe {
            DeviceIoControl(h.raw(), FSCTL_GET_NTFS_VOLUME_DATA, std::ptr::null(), 0, data.as_mut_ptr() as *mut c_void, data.len() as u32, &mut n, std::ptr::null_mut())
        };
        if ok == 0 {
            return Err(format!("FSCTL_GET_NTFS_VOLUME_DATA {letter}: error {}", last_error()));
        }
        let u32_at = |o: usize| u32::from_le_bytes(data[o..o + 4].try_into().unwrap());
        let i64_at = |o: usize| i64::from_le_bytes(data[o..o + 8].try_into().unwrap());
        Ok(Volume {
            letter: letter.to_string(),
            h,
            sector: u32_at(40) as u64,
            cluster: u32_at(44) as u64,
            record_size: u32_at(48) as usize,
            mft_valid: i64_at(56) as u64,
            mft_start_lcn: i64_at(64),
        })
    }

    fn read_at(&self, offset: u64, buf: &mut [u8]) -> Result<(), String> {
        let mut ov = OVERLAPPED { Internal: 0, InternalHigh: 0, Offset: offset as u32, OffsetHigh: (offset >> 32) as u32, hEvent: std::ptr::null_mut() };
        let mut n = 0u32;
        let ok = unsafe { ReadFile(self.h.raw(), buf.as_mut_ptr(), buf.len() as u32, &mut n, &mut ov) };
        if ok == 0 || n as usize != buf.len() {
            return Err(format!("read {} at {offset}: error {} ({n} bytes)", self.letter, last_error()));
        }
        Ok(())
    }

    /// Reads whole sectors covering `len` bytes at `offset`.
    fn read_bytes(&self, offset: u64, len: usize) -> Result<Vec<u8>, String> {
        let start = offset - offset % self.sector;
        let end = (offset + len as u64).div_ceil(self.sector) * self.sector;
        let mut a = Aligned::new((end - start) as usize);
        self.read_at(start, a.buf())?;
        let skip = (offset - start) as usize;
        Ok(a.buf()[skip..skip + len].to_vec())
    }

    fn read_runs(&self, runs: &[Run], size: u64) -> Result<Vec<u8>, String> {
        let mut out = Vec::with_capacity(size as usize);
        for run in runs {
            if out.len() as u64 >= size {
                break;
            }
            let bytes = run.clusters * self.cluster;
            let take = bytes.min(size - out.len() as u64) as usize;
            match run.lcn {
                Some(lcn) => out.extend(self.read_bytes(lcn as u64 * self.cluster, take)?),
                None => out.resize(out.len() + take, 0),
            }
        }
        Ok(out)
    }

    pub fn query_journal(&self) -> Result<Option<Journal>, String> {
        let mut data = [0u8; 80];
        let mut n = 0u32;
        let ok = unsafe {
            DeviceIoControl(self.h.raw(), FSCTL_QUERY_USN_JOURNAL, std::ptr::null(), 0, data.as_mut_ptr() as *mut c_void, data.len() as u32, &mut n, std::ptr::null_mut())
        };
        if ok == 0 {
            let e = last_error();
            if e == ERROR_JOURNAL_NOT_ACTIVE || e == ERROR_JOURNAL_DELETE_IN_PROGRESS {
                return Ok(None);
            }
            return Err(format!("FSCTL_QUERY_USN_JOURNAL {}: error {e}", self.letter));
        }
        Ok(Some(Journal { id: u64::from_le_bytes(data[0..8].try_into().unwrap()), next: i64::from_le_bytes(data[16..24].try_into().unwrap()) }))
    }

    pub fn create_journal(&self) -> Result<(), String> {
        let input: [u64; 2] = [32 << 20, 8 << 20];
        let mut n = 0u32;
        let ok = unsafe {
            DeviceIoControl(self.h.raw(), FSCTL_CREATE_USN_JOURNAL, input.as_ptr() as *const c_void, 16, std::ptr::null_mut(), 0, &mut n, std::ptr::null_mut())
        };
        if ok == 0 {
            return Err(format!("FSCTL_CREATE_USN_JOURNAL {}: error {}", self.letter, last_error()));
        }
        Ok(())
    }

    /// Reads journal records from `journal.next`. Returns the next USN and the
    /// changed file record numbers.
    pub fn read_journal(&self, journal: Journal, buf: &mut [u8]) -> Result<(i64, Vec<u64>), JournalError> {
        #[repr(C)]
        struct ReadData {
            start: i64,
            reason_mask: u32,
            only_on_close: u32,
            timeout: u64,
            bytes_to_wait: u64,
            journal_id: u64,
        }
        let input = ReadData { start: journal.next, reason_mask: u32::MAX, only_on_close: 0, timeout: 0, bytes_to_wait: 0, journal_id: journal.id };
        let mut n = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                self.h.raw(),
                FSCTL_READ_USN_JOURNAL,
                &input as *const ReadData as *const c_void,
                std::mem::size_of::<ReadData>() as u32,
                buf.as_mut_ptr() as *mut c_void,
                buf.len() as u32,
                &mut n,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            let e = last_error();
            return Err(match e {
                ERROR_JOURNAL_ENTRY_DELETED | ERROR_JOURNAL_NOT_ACTIVE | ERROR_JOURNAL_DELETE_IN_PROGRESS | ERROR_INVALID_PARAMETER => {
                    JournalError::Reset(format!("journal read error {e}"))
                }
                _ => JournalError::Io(format!("FSCTL_READ_USN_JOURNAL {}: error {e}", self.letter)),
            });
        }
        let Some((next, records)) = mft::parse_usn_buffer(&buf[..n as usize]) else {
            return Ok((journal.next, Vec::new()));
        };
        Ok((next, records.into_iter().map(|r| r.frn).collect()))
    }

    /// The current state of one file record. `None` when it is not in use.
    fn fetch_record(&self, frn: u64, buf: &mut Vec<u8>) -> Result<Option<RecordInfo>, String> {
        buf.resize(self.record_size + 16, 0);
        let input = frn as i64;
        let mut n = 0u32;
        let ok = unsafe {
            DeviceIoControl(
                self.h.raw(),
                FSCTL_GET_NTFS_FILE_RECORD,
                &input as *const i64 as *const c_void,
                8,
                buf.as_mut_ptr() as *mut c_void,
                buf.len() as u32,
                &mut n,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            return Err(format!("FSCTL_GET_NTFS_FILE_RECORD {} {frn}: error {}", self.letter, last_error()));
        }
        let got = u64::from_le_bytes(buf[0..8].try_into().unwrap()) & mft::FRN_MASK;
        if got != frn {
            return Ok(None); // the nearest lower record in use was returned
        }
        let len = (u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize).min((n as usize).saturating_sub(12));
        let rec = &mut buf[12..12 + len];
        if !mft::apply_fixups(rec) {
            return Ok(None);
        }
        Ok(mft::parse_record(rec).filter(|i| i.in_use && i.base == 0))
    }

    /// Adds the names and data size held in extension records.
    fn complete(&self, frn: u64, info: &mut RecordInfo, buf: &mut Vec<u8>) -> Result<(), String> {
        if is_complete(info) {
            return Ok(());
        }
        let list = match info.attr_list.take() {
            Some(AttrList::Resident(v)) => v,
            Some(AttrList::NonResident { runs, size }) => self.read_runs(&runs, size)?,
            None => return Ok(()),
        };
        for ext in mft::extension_records(&mft::parse_attr_list(&list), frn) {
            buf.resize(self.record_size + 16, 0);
            let input = ext as i64;
            let mut n = 0u32;
            let ok = unsafe {
                DeviceIoControl(self.h.raw(), FSCTL_GET_NTFS_FILE_RECORD, &input as *const i64 as *const c_void, 8, buf.as_mut_ptr() as *mut c_void, buf.len() as u32, &mut n, std::ptr::null_mut())
            };
            if ok == 0 || u64::from_le_bytes(buf[0..8].try_into().unwrap()) & mft::FRN_MASK != ext {
                continue;
            }
            let len = (u32::from_le_bytes(buf[8..12].try_into().unwrap()) as usize).min((n as usize).saturating_sub(12));
            let rec = &mut buf[12..12 + len];
            if mft::apply_fixups(rec) {
                if let Some(e) = mft::parse_record(rec) {
                    info.merge_extension(frn, e);
                }
            }
        }
        Ok(())
    }
}

fn is_complete(info: &RecordInfo) -> bool {
    info.primary_name().is_some() && (info.directory || info.data_size.is_some())
}

fn entry_of(info: &RecordInfo) -> Option<Entry> {
    let name = info.primary_name()?;
    let std = info.std.unwrap_or_default();
    Some(Entry {
        parent: name.parent as u32,
        name: name.name.clone(),
        size: if info.directory { 0 } else { info.data_size.unwrap_or(0) },
        mtime: std.mtime,
        ctime: std.ctime,
        attrs: (std.attrs & ATTR_MASK) | if info.directory { ATTR_DIRECTORY } else { 0 },
        sec: std.sec,
    })
}

/// Whether a record belongs in the index (user files and the root).
fn indexed(frn: u64) -> bool {
    frn == mft::ROOT_RECORD || frn >= mft::FIRST_USER_RECORD
}

/// Reads the whole MFT into a new store.
pub fn load(vol: &Volume, slot: &Slot) -> Result<Store, String> {
    let rs = vol.record_size;
    if rs == 0 || vol.cluster == 0 || vol.sector == 0 {
        return Err("bad NTFS geometry".into());
    }
    // $MFT's own record gives the runs of the MFT.
    let mut first = vol.read_bytes(vol.mft_start_lcn as u64 * vol.cluster, rs)?;
    if !mft::apply_fixups(&mut first) {
        return Err("bad $MFT record".into());
    }
    let mft_rec = mft::parse_record(&first).ok_or("bad $MFT record")?;
    let mut extents: Vec<(u64, Vec<Run>)> = mft_rec.data_runs.clone().into_iter().collect();
    if let Some(list) = &mft_rec.attr_list {
        let bytes = match list {
            AttrList::Resident(v) => v.clone(),
            AttrList::NonResident { runs, size } => vol.read_runs(runs, *size)?,
        };
        // An extension record can lie in an extent held by another extension
        // record, in any order of record numbers (B11): resolve what the
        // known extents cover until nothing more resolves.
        let mut todo = mft::data_extension_records(&mft::parse_attr_list(&bytes), 0);
        while !todo.is_empty() {
            let mut left = Vec::new();
            let before = todo.len();
            for ext in todo {
                let Some(off) = record_offset(&extents, ext, rs as u64, vol.cluster) else {
                    left.push(ext);
                    continue;
                };
                let mut rec = vol.read_bytes(off, rs)?;
                if mft::apply_fixups(&mut rec) {
                    // `$MFT` is record 0, so an extension's base is 0 like a
                    // base record's: only whether it is in use can be checked.
                    if let Some(info) = mft::parse_record(&rec).filter(|i| i.in_use) {
                        if let Some(dr) = info.data_runs {
                            extents.push(dr);
                        }
                    }
                }
            }
            if left.len() == before {
                return Err("$MFT extension outside known runs".into());
            }
            todo = left;
        }
    }
    extents.sort_by_key(|(vcn, _)| *vcn);
    let runs: Vec<Run> = extents.into_iter().flat_map(|(_, r)| r).collect();
    let total_records = (vol.mft_valid / rs as u64) as usize;
    // Size the store by the records in use, not every record number (I4):
    // a volume often has far more records than files.
    let in_use = match &mft_rec.bitmap {
        Some(AttrList::Resident(v)) => Some(mft::count_in_use(v, total_records)),
        Some(AttrList::NonResident { runs, size }) => vol.read_runs(runs, *size).ok().map(|b| mft::count_in_use(&b, total_records)),
        None => None,
    }
    .unwrap_or(total_records);
    let expected = in_use.saturating_add(in_use / 64 + 1024).min(total_records);

    let mut store = Store::with_capacity(mft::ROOT_RECORD as u32, &vol.letter, expected, total_records);
    let mut pending: HashMap<u64, RecordInfo> = HashMap::new();
    let mut exts: HashMap<u64, Vec<RecordInfo>> = HashMap::new();
    let mut chunk = Aligned::new(READ_CHUNK);
    let mut vcn_bytes: u64 = 0; // byte offset within the MFT
    let mft_bytes = total_records as u64 * rs as u64;
    for run in &runs {
        let run_bytes = run.clusters * vol.cluster;
        let mut done = 0u64;
        while done < run_bytes && vcn_bytes + done < mft_bytes {
            if slot.stopping() {
                return Err("stopped".into());
            }
            // Whole clusters are read; records past the valid length are ignored.
            let take = (run_bytes - done).min(READ_CHUNK as u64) as usize;
            let first_record = (vcn_bytes + done) / rs as u64;
            match run.lcn {
                None => {} // sparse: no records
                Some(lcn) => {
                    let buf = &mut chunk.buf()[..take];
                    vol.read_at(lcn as u64 * vol.cluster + done, buf)?;
                    for (i, rec) in buf.chunks_exact_mut(rs).enumerate() {
                        let frn = first_record + i as u64;
                        if frn >= total_records as u64 {
                            break;
                        }
                        if !indexed(frn) || !mft::apply_fixups(rec) {
                            continue;
                        }
                        let Some(info) = mft::parse_record(rec) else { continue };
                        if !info.in_use {
                            continue;
                        }
                        if info.base != 0 {
                            if !info.names.is_empty() || info.data_size.is_some() {
                                exts.entry(info.base).or_default().push(info);
                            }
                            continue;
                        }
                        if is_complete(&info) {
                            if let Some(e) = entry_of(&info) {
                                store.set(frn as u32, Some(&e));
                            }
                        } else {
                            pending.insert(frn, info);
                        }
                    }
                }
            }
            done += take as u64;
        }
        vcn_bytes += run_bytes;
    }
    for (frn, mut info) in pending {
        for e in exts.remove(&frn).unwrap_or_default() {
            info.merge(e);
        }
        if let Some(e) = entry_of(&info) {
            store.set(frn as u32, Some(&e));
        }
    }
    let dropped = store.drop_orphans();
    info!("{}: {} records, {} folders, {dropped} unattached dropped", vol.letter, store.live, store.dirs);
    Ok(store)
}

/// Volume byte offset of MFT record `record`, from `$MFT` extents given as
/// (lowest VCN, runs) in any order. `None` when no known run covers it.
fn record_offset(extents: &[(u64, Vec<Run>)], record: u64, rs: u64, cluster: u64) -> Option<u64> {
    let target = record.checked_mul(rs)?;
    for (vcn, runs) in extents {
        let mut pos = vcn.checked_mul(cluster)?;
        for run in runs {
            let len = run.clusters.checked_mul(cluster)?;
            if target >= pos && target - pos < len {
                return run.lcn.map(|l| l as u64 * cluster + (target - pos));
            }
            pos = pos.checked_add(len)?;
        }
    }
    None
}

/// How long a changed record may stay without a path to the root before it is
/// removed. A folder moved into a folder created in a later journal buffer is
/// re-read with its new parent before that parent arrives, and its children get
/// no journal entry of their own, so removing it at once would lose the whole
/// subtree.
const UNATTACHED_GRACE: Duration = Duration::from_secs(30);

/// When a changed file whose record read as empty or incomplete is read again.
const LOOKS: [Duration; 2] = [Duration::from_secs(10), Duration::from_secs(120)];
const MAX_LOOKS: usize = 50_000;

/// Changed files whose record had no size, or no name, when it was read. Most
/// are empty, but a finished download of 7 GB was once left at 0 bytes, and
/// no further journal record comes to correct that (2026-12-25).
#[derive(Default)]
struct Doubtful(HashMap<u64, (Instant, usize)>);

impl Doubtful {
    /// Notes a changed record as read now, or lets it go.
    fn note(&mut self, frn: u64, entry: Option<&Entry>, now: Instant) {
        if entry.is_some_and(|e| e.size > 0 || e.attrs & (ATTR_DIRECTORY | ATTR_REPARSE) != 0) {
            self.0.remove(&frn);
        } else if self.0.len() < MAX_LOOKS {
            self.0.insert(frn, (now + LOOKS[0], 1));
        }
    }

    /// The records due for another look; each comes up `LOOKS.len()` times.
    fn due(&mut self, now: Instant) -> Vec<u64> {
        let mut out = Vec::new();
        self.0.retain(|&frn, (at, next)| {
            if *at > now {
                return true;
            }
            out.push(frn);
            let again = LOOKS.get(*next).map(|d| now + *d);
            *next += 1;
            *at = again.unwrap_or(*at);
            again.is_some()
        });
        out
    }
}

/// Re-reads changed records and applies them in one write-locked batch.
/// Records left without a path to the root are noted in `unattached`.
fn apply(vol: &Volume, slot: &Slot, frns: &[u64], buf: &mut Vec<u8>, unattached: &mut HashMap<u32, Instant>, mut doubtful: Option<&mut Doubtful>) -> Result<u64, String> {
    let mut seen = HashSet::new();
    let mut changes: Vec<(u32, Option<Entry>)> = Vec::new();
    for &frn in frns {
        if !indexed(frn) || frn > u32::MAX as u64 || !seen.insert(frn) {
            continue;
        }
        let entry = match vol.fetch_record(frn, buf)? {
            Some(mut info) => {
                vol.complete(frn, &mut info, buf)?;
                let entry = entry_of(&info);
                if let Some(d) = &mut doubtful {
                    d.note(frn, entry.as_ref(), Instant::now());
                }
                entry
            }
            None => None,
        };
        changes.push((frn as u32, entry));
    }
    if changes.is_empty() {
        return Ok(0);
    }
    let store = slot.store();
    let mut st = store.write().unwrap();
    st.apply_batch(&changes);
    let mut path = String::new();
    let now = Instant::now();
    for (r, e) in &changes {
        let Some(i) = st.index_of(*r) else { continue };
        if e.is_some() && i != st.root && !st.full_path(i, &mut path) {
            unattached.entry(*r).or_insert(now);
        }
    }
    Ok(changes.len() as u64)
}

/// Removes the records noted by `apply` that still have no path to the root
/// after `UNATTACHED_GRACE` ($Extend metadata, folders whose parent never came).
fn drop_unattached(slot: &Slot, unattached: &mut HashMap<u32, Instant>) {
    if unattached.is_empty() {
        return;
    }
    let store = slot.store();
    let mut st = store.write().unwrap();
    let mut path = String::new();
    unattached.retain(|&r, since| {
        let Some(i) = st.index_of(r) else { return false };
        if i == st.root || !st.recs[i as usize].live() || st.full_path(i, &mut path) {
            return false;
        }
        if since.elapsed() < UNATTACHED_GRACE {
            return true;
        }
        st.set(r, None);
        false
    });
}

/// Returns dead record slots for reuse and rewrites the name arena when
/// enough of either has built up. This thread is the store's only writer, so
/// nothing changes between the read-locked planning and the write.
fn compact(slot: &Slot) {
    let store = slot.store();
    let (names, records) = {
        let st = store.read().unwrap();
        (st.needs_compaction(), st.needs_reclaim())
    };
    if records {
        let t = Instant::now();
        let plan = store.read().unwrap().reclaim_plan();
        let mut st = store.write().unwrap();
        let freed = st.apply_reclaim(&plan);
        info!("{}: returned {} dead record slots for reuse ({} free, {} kept as parents) in {} ms", slot.name, freed, st.free_slots(), st.dead_slots(), t.elapsed().as_millis());
    }
    if names {
        let t = Instant::now();
        let before = store.read().unwrap().memory_parts().1;
        let (arena, offsets) = store.read().unwrap().compacted();
        let mut st = store.write().unwrap();
        st.install_compacted(arena, offsets);
        info!("{}: names compacted from {:.1} MB to {:.1} MB in {} ms", slot.name, before as f64 / 1048576.0, st.memory_parts().1 as f64 / 1048576.0, t.elapsed().as_millis());
    }
}

/// Opens, loads and follows one volume until stopped. Errors mean the volume
/// went away or failed; the caller retries.
fn follow(svc: &Service, slot: &Slot, loaded: &mut bool) -> Result<(), String> {
    let mut first = true;
    loop {
        // Opened for every read: the valid MFT size is taken at open and the
        // MFT may have grown since the last read.
        let vol = Volume::open(&slot.name)?;
        // Record the position, read the MFT, then replay from that position.
        let journal = match vol.query_journal()? {
            Some(j) => j,
            None => {
                if !svc.config.lock().unwrap_or_else(PoisonError::into_inner).create_journals {
                    return Err("no USN journal (create_journals is off)".into());
                }
                vol.create_journal()?;
                vol.query_journal()?.ok_or("USN journal did not start")?
            }
        };
        slot.set_state(if first { "loading" } else { "reloading" });
        slot.refresh.store(false, Ordering::Relaxed);
        let t = Instant::now();
        let store = load(&vol, slot)?;
        let load_ms = t.elapsed().as_millis() as u64;
        slot.install(store);
        *loaded = true;
        {
            let mut h = slot.health.lock().unwrap_or_else(PoisonError::into_inner);
            h.load_ms = load_ms;
            if h.journal_id != journal.id {
                // Another volume (or a new journal) under this letter: its
                // security IDs mean other descriptors.
                svc.access.forget_slot(slot.id);
            }
            h.journal_id = journal.id;
            h.next_usn = journal.next;
            h.error = None;
            if !first {
                h.reloads += 1;
            }
        }
        info!("{}: loaded in {load_ms} ms, journal {:#x} from USN {}", slot.name, journal.id, journal.next);
        first = false;
        let mut j = journal;
        let mut buf = vec![0u8; USN_BUFFER];
        let mut rec_buf = Vec::new();
        let mut unattached: HashMap<u32, Instant> = HashMap::new();
        let mut doubtful = Doubtful::default();
        let mut checked = Instant::now();
        let mut ready = false;
        let reason = loop {
            if slot.stopping() || svc.stopping() {
                return Ok(());
            }
            if slot.refresh.load(Ordering::Relaxed) {
                break "re-read requested".to_string();
            }
            match vol.read_journal(j, &mut buf) {
                Ok((next, frns)) => {
                    let applied = apply(&vol, slot, &frns, &mut rec_buf, &mut unattached, Some(&mut doubtful))?;
                    let idle = next == j.next;
                    j.next = next;
                    {
                        let mut h = slot.health.lock().unwrap_or_else(PoisonError::into_inner);
                        h.next_usn = next;
                        h.applied += applied;
                    }
                    if idle {
                        if !ready {
                            // Caught up with the changes made during the read.
                            slot.set_state("ready");
                            ready = true;
                        }
                        apply(&vol, slot, &doubtful.due(Instant::now()), &mut rec_buf, &mut unattached, None)?;
                        drop_unattached(slot, &mut unattached);
                        compact(slot);
                        slot.wait(POLL);
                    }
                }
                Err(JournalError::Reset(e)) => break e,
                Err(JournalError::Io(e)) => return Err(e),
            }
            if checked.elapsed() > JOURNAL_CHECK {
                checked = Instant::now();
                match vol.query_journal()? {
                    Some(now) if now.id == j.id => {}
                    _ => break "journal replaced".to_string(),
                }
            }
        };
        warning!("{}: re-reading the volume ({reason})", slot.name);
    }
}

/// First and longest wait before retrying a volume that failed.
const RETRY_MIN: Duration = Duration::from_secs(15);
const RETRY_MAX: Duration = Duration::from_secs(60);

/// Worker thread body for one NTFS slot. A volume that stays away (an
/// unplugged removable drive) is retried with a growing wait, logged again
/// only when the error changes, and given one empty store, not one per retry
/// (B18).
pub fn run(svc: Arc<Service>, slot: Arc<Slot>) {
    let mut offline = false;
    let mut last_error = String::new();
    let mut wait = RETRY_MIN;
    while !slot.stopping() && !svc.stopping() {
        let mut loaded = false;
        match follow(&svc, &slot, &mut loaded) {
            Ok(()) => return,
            Err(e) => {
                if slot.stopping() || svc.stopping() {
                    return;
                }
                if loaded {
                    offline = false;
                    wait = RETRY_MIN;
                }
                if !offline || e != last_error {
                    warning!("{}: {e}", slot.name);
                }
                slot.fail("offline", e.clone());
                if !offline {
                    // Its entries are no longer reachable; answer with nothing.
                    slot.install(Store::new(0, &slot.name, 1));
                    offline = true;
                }
                last_error = e;
                slot.wait(wait);
                wait = (wait * 2).min(RETRY_MAX);
                slot.refresh.store(false, Ordering::Relaxed);
            }
        }
    }
}

/// Local NTFS volumes with a drive letter (fixed or removable).
pub fn local_ntfs_letters() -> Vec<String> {
    let mask = unsafe { GetLogicalDrives() };
    let mut out = Vec::new();
    for i in 0..26u32 {
        if mask & (1 << i) == 0 {
            continue;
        }
        let letter = format!("{}:", (b'A' + i as u8) as char);
        let root = wide(&format!("{letter}\\"));
        let ty = unsafe { GetDriveTypeW(root.as_ptr()) };
        if ty != DRIVE_FIXED && ty != DRIVE_REMOVABLE {
            continue;
        }
        let mut fs = [0u16; 32];
        let ok = unsafe {
            GetVolumeInformationW(root.as_ptr(), std::ptr::null_mut(), 0, std::ptr::null_mut(), std::ptr::null_mut(), std::ptr::null_mut(), fs.as_mut_ptr(), fs.len() as u32)
        };
        if ok != 0 && from_wide(&fs) == "NTFS" {
            out.push(letter);
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_changed_file_that_reads_as_empty_is_read_again() {
        let entry = |size, attrs| Entry { parent: 5, name: "a.rar".into(), size, mtime: 1, ctime: 1, attrs, sec: 0 };
        let (mut d, t) = (Doubtful::default(), Instant::now());
        d.note(1, Some(&entry(0, 0x20)), t);
        d.note(2, None, t);
        d.note(3, Some(&entry(9, 0x20)), t);
        d.note(4, Some(&entry(0, ATTR_DIRECTORY)), t);
        d.note(5, Some(&entry(0, ATTR_REPARSE)), t);
        assert!(d.due(t).is_empty());
        let mut first = d.due(t + LOOKS[0]);
        first.sort();
        assert_eq!(first, [1, 2]);
        assert!(d.due(t + LOOKS[0]).is_empty());
        // A later journal record showed its size.
        d.note(2, Some(&entry(7, 0x20)), t);
        assert_eq!(d.due(t + LOOKS[0] + LOOKS[1]), [1]);
        assert!(d.0.is_empty(), "an empty file is not read for ever");
    }

    #[test]
    fn record_offsets_follow_vcns_not_extent_order() {
        let cluster = 4096;
        let rs = 1024;
        // VCN 0-1 at LCN 100, VCN 2-3 at LCN 500 (listed first), VCN 4 sparse
        // then VCN 5 at LCN 900.
        let extents = vec![
            (2, vec![Run { lcn: Some(500), clusters: 2 }]),
            (0, vec![Run { lcn: Some(100), clusters: 2 }]),
            (4, vec![Run { lcn: None, clusters: 1 }, Run { lcn: Some(900), clusters: 1 }]),
        ];
        assert_eq!(record_offset(&extents, 0, rs, cluster), Some(100 * cluster));
        assert_eq!(record_offset(&extents, 5, rs, cluster), Some(100 * cluster + 5 * rs));
        assert_eq!(record_offset(&extents, 8, rs, cluster), Some(500 * cluster));
        assert_eq!(record_offset(&extents, 9, rs, cluster), Some(500 * cluster + rs));
        assert_eq!(record_offset(&extents, 17, rs, cluster), None); // sparse
        assert_eq!(record_offset(&extents, 21, rs, cluster), Some(900 * cluster + rs));
        assert_eq!(record_offset(&extents, 24, rs, cluster), None); // past the runs
    }
}
