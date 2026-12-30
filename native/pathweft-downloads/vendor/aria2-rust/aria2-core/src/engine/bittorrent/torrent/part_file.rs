//! Per-torrent part file storing bytes of unselected or failed files that share
//! pieces with selected files.
//!
//! Inspired by libtorrent's `part_file` (`https://github.com/arvidn/libtorrent`):
//! fixed header mapping `piece_index -> slot_index`, followed by fixed-stride
//! slots. Each slot stores `piece_length` payload bytes plus a crash-safe
//! written-range table of up to `SLOT_RANGE_CAP` (128) merged `[start, end)`
//! byte intervals. Data is written and synced before its range table and header
//! entry are persisted, so a crash leaves at most an unreferenced slot or
//! unwritten range.
//!
//! Adjacent unselected files coalesce into a single interval; if a single piece
//! ever contains more than 128 disjoint, non-adjacent unselected runs, ranges
//! beyond the cap are not recorded in the range table (so they safely read as
//! "not there" and are re-fetched if later selected, never returning unwritten
//! bytes).

use std::collections::{HashMap, HashSet};
use std::io::SeekFrom;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, OnceLock, Weak};

use tokio::fs::{File, OpenOptions};
use tokio::io::{AsyncReadExt, AsyncSeekExt, AsyncWriteExt};
use tokio::sync::Mutex;

use crate::filesystem::open_file_budget::OpenFileBudget;

const MAGIC: [u8; 8] = *b"PWPART02";
const VERSION: u32 = 2;
const HEADER_PREFIX_LEN: usize = 24;
const UNASSIGNED_SLOT: u32 = u32::MAX;

/// Maximum number of disjoint, non-adjacent written `[start, end)` byte
/// intervals tracked per slot on disk.
pub const SLOT_RANGE_CAP: usize = 128;
/// 4-byte count + `SLOT_RANGE_CAP` * 8-byte `(start, end)` pairs.
const SLOT_META_LEN: usize = 4 + SLOT_RANGE_CAP * 8;

static PART_FILE_REGISTRY: OnceLock<std::sync::Mutex<HashMap<PathBuf, Weak<PartFile>>>> =
    OnceLock::new();

fn registry() -> &'static std::sync::Mutex<HashMap<PathBuf, Weak<PartFile>>> {
    PART_FILE_REGISTRY.get_or_init(|| std::sync::Mutex::new(HashMap::new()))
}

fn registry_key(path: &Path) -> PathBuf {
    if cfg!(windows) {
        PathBuf::from(path.to_string_lossy().replace('/', "\\").to_lowercase())
    } else {
        path.to_path_buf()
    }
}

struct PartFileState {
    loaded: bool,
    header_on_disk: bool,
    piece_to_slot: Vec<u32>,
    slot_ranges: Vec<Vec<(u32, u32)>>,
    pending_slots: HashMap<u32, u32>,
    pending_ranges: HashMap<u32, Vec<(u32, u32)>>,
}

pub struct PartFile {
    path: PathBuf,
    piece_length: u32,
    num_pieces: u32,
    state: Mutex<PartFileState>,
    sync_count: AtomicU64,
}

impl PartFile {
    pub fn new(path: PathBuf, piece_length: u32, num_pieces: u32) -> Self {
        Self {
            path,
            piece_length,
            num_pieces,
            state: Mutex::new(PartFileState {
                loaded: false,
                header_on_disk: false,
                piece_to_slot: vec![UNASSIGNED_SLOT; num_pieces as usize],
                slot_ranges: vec![Vec::new(); num_pieces as usize],
                pending_slots: HashMap::new(),
                pending_ranges: HashMap::new(),
            }),
            sync_count: AtomicU64::new(0),
        }
    }

    pub fn sync_count(&self) -> u64 {
        self.sync_count.load(Ordering::Relaxed)
    }

    /// Return the process-wide shared `Arc<PartFile>` for `path`, creating one
    /// if none is currently live. Two downloads of the same info hash share one
    /// `PartFile` instance so their slot tables never diverge.
    pub fn open_shared(path: PathBuf, piece_length: u32, num_pieces: u32) -> Arc<Self> {
        let key = registry_key(&path);
        let mut map = registry()
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        if let Some(existing) = map.get(&key).and_then(Weak::upgrade)
            && existing.piece_length == piece_length
            && existing.num_pieces == num_pieces
        {
            return existing;
        }
        let pf = Arc::new(Self::new(path, piece_length, num_pieces));
        map.insert(key, Arc::downgrade(&pf));
        pf
    }

    /// Remove `path` from disk only when no live `Arc<PartFile>` in this
    /// process references it (after dropping `owned_handle`, if any).
    pub fn remove_if_unused(path: &Path, owned_handle: Option<Arc<Self>>) -> std::io::Result<bool> {
        let key = registry_key(path);
        let mut map = registry()
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        drop(owned_handle);
        if let Some(weak) = map.get(&key) {
            if weak.upgrade().is_some() {
                return Ok(false);
            }
            map.remove(&key);
        }
        match std::fs::remove_file(path) {
            Ok(()) => Ok(true),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(true),
            Err(e) => Err(e),
        }
    }

    pub fn path(&self) -> &Path {
        &self.path
    }

    pub fn piece_length(&self) -> u32 {
        self.piece_length
    }

    pub fn num_pieces(&self) -> u32 {
        self.num_pieces
    }

    fn header_size(&self) -> u64 {
        HEADER_PREFIX_LEN as u64 + u64::from(self.num_pieces) * 4
    }

    fn slot_stride(&self) -> u64 {
        u64::from(self.piece_length) + SLOT_META_LEN as u64
    }

    fn slot_data_offset(&self, slot: u32) -> u64 {
        self.header_size() + u64::from(slot) * self.slot_stride()
    }

    fn slot_meta_offset(&self, slot: u32) -> u64 {
        self.slot_data_offset(slot) + u64::from(self.piece_length)
    }

    fn encode_header(&self, piece_to_slot: &[u32]) -> Vec<u8> {
        let mut buf = Vec::with_capacity(self.header_size() as usize);
        buf.extend_from_slice(&MAGIC);
        buf.extend_from_slice(&VERSION.to_le_bytes());
        buf.extend_from_slice(&self.piece_length.to_le_bytes());
        buf.extend_from_slice(&self.num_pieces.to_le_bytes());
        buf.extend_from_slice(&(SLOT_RANGE_CAP as u32).to_le_bytes());
        for &slot in piece_to_slot {
            buf.extend_from_slice(&slot.to_le_bytes());
        }
        buf
    }

    fn encode_slot_meta(ranges: &[(u32, u32)]) -> [u8; SLOT_META_LEN] {
        let mut buf = [0u8; SLOT_META_LEN];
        let count = ranges.len().min(SLOT_RANGE_CAP);
        buf[0..4].copy_from_slice(&(count as u32).to_le_bytes());
        for (i, &(start, end)) in ranges.iter().take(count).enumerate() {
            let off = 4 + i * 8;
            buf[off..off + 4].copy_from_slice(&start.to_le_bytes());
            buf[off + 4..off + 8].copy_from_slice(&end.to_le_bytes());
        }
        buf
    }

    fn decode_slot_meta(buf: &[u8; SLOT_META_LEN], piece_length: u32) -> Option<Vec<(u32, u32)>> {
        let count = u32::from_le_bytes(buf[0..4].try_into().unwrap()) as usize;
        if count > SLOT_RANGE_CAP {
            return None;
        }
        let mut ranges = Vec::with_capacity(count);
        let mut prev_end = 0u32;
        for i in 0..count {
            let off = 4 + i * 8;
            let start = u32::from_le_bytes(buf[off..off + 4].try_into().unwrap());
            let end = u32::from_le_bytes(buf[off + 4..off + 8].try_into().unwrap());
            if start >= end || end > piece_length || (i > 0 && start < prev_end) {
                return None;
            }
            prev_end = end;
            ranges.push((start, end));
        }
        Some(ranges)
    }

    /// Merge `[start, end)` into `ranges`. Returns `true` if the merged list
    /// fits within `SLOT_RANGE_CAP`; returns `false` (leaving `ranges`
    /// unchanged) if adding it would exceed the cap.
    fn merge_range(ranges: &mut Vec<(u32, u32)>, start: u32, end: u32) -> bool {
        if start >= end {
            return true;
        }
        let mut next = Vec::with_capacity(ranges.len() + 1);
        let mut inserted = false;
        let mut cur_start = start;
        let mut cur_end = end;
        for &(s, e) in ranges.iter() {
            if e < cur_start {
                next.push((s, e));
            } else if cur_end < s {
                if !inserted {
                    next.push((cur_start, cur_end));
                    inserted = true;
                }
                next.push((s, e));
            } else {
                cur_start = cur_start.min(s);
                cur_end = cur_end.max(e);
            }
        }
        if !inserted {
            next.push((cur_start, cur_end));
        }
        if next.len() > SLOT_RANGE_CAP {
            return false;
        }
        *ranges = next;
        true
    }

    fn range_is_covered(ranges: &[(u32, u32)], start: u32, end: u32) -> bool {
        if start >= end {
            return true;
        }
        ranges.iter().any(|&(s, e)| s <= start && end <= e)
    }

    fn reset_empty(state: &mut PartFileState) {
        state.loaded = true;
        state.header_on_disk = false;
        state.piece_to_slot.fill(UNASSIGNED_SLOT);
        for r in &mut state.slot_ranges {
            r.clear();
        }
        state.pending_slots.clear();
        state.pending_ranges.clear();
    }

    async fn load_header_locked(&self, state: &mut PartFileState) -> std::io::Result<()> {
        if state.loaded {
            return Ok(());
        }
        let mut file = match File::open(&self.path).await {
            Ok(f) => f,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                Self::reset_empty(state);
                return Ok(());
            }
            Err(e) => return Err(e),
        };
        let expected_len = self.header_size() as usize;
        let mut header = vec![0u8; expected_len];
        if file.read_exact(&mut header).await.is_err() {
            Self::reset_empty(state);
            return Ok(());
        }
        let magic = &header[0..8];
        let version = u32::from_le_bytes(header[8..12].try_into().unwrap());
        let piece_length = u32::from_le_bytes(header[12..16].try_into().unwrap());
        let num_pieces = u32::from_le_bytes(header[16..20].try_into().unwrap());
        let range_cap = u32::from_le_bytes(header[20..24].try_into().unwrap()) as usize;
        if magic != MAGIC
            || version != VERSION
            || piece_length != self.piece_length
            || num_pieces != self.num_pieces
            || range_cap != SLOT_RANGE_CAP
        {
            Self::reset_empty(state);
            return Ok(());
        }

        let file_len = file.metadata().await?.len();
        let mut seen_slots = HashSet::new();
        for (i, chunk) in header[HEADER_PREFIX_LEN..].chunks_exact(4).enumerate() {
            let slot = u32::from_le_bytes(chunk.try_into().unwrap());
            if slot == UNASSIGNED_SLOT {
                state.piece_to_slot[i] = UNASSIGNED_SLOT;
                state.slot_ranges[i].clear();
                continue;
            }
            // Point 10: a slot number >= num_pieces or used twice is damage.
            if slot >= self.num_pieces || !seen_slots.insert(slot) {
                state.piece_to_slot[i] = UNASSIGNED_SLOT;
                state.slot_ranges[i].clear();
                continue;
            }
            let meta_pos = self.slot_meta_offset(slot);
            if file_len < meta_pos + SLOT_META_LEN as u64 {
                state.piece_to_slot[i] = UNASSIGNED_SLOT;
                state.slot_ranges[i].clear();
                continue;
            }
            let mut meta_buf = [0u8; SLOT_META_LEN];
            if file.seek(SeekFrom::Start(meta_pos)).await.is_ok()
                && file.read_exact(&mut meta_buf).await.is_ok()
                && let Some(ranges) = Self::decode_slot_meta(&meta_buf, self.piece_length)
            {
                state.piece_to_slot[i] = slot;
                state.slot_ranges[i] = ranges;
            } else {
                state.piece_to_slot[i] = UNASSIGNED_SLOT;
                state.slot_ranges[i].clear();
            }
        }
        state.loaded = true;
        state.header_on_disk = true;
        Ok(())
    }

    fn allocate_free_slot(piece_to_slot: &[u32], pending_slots: &HashMap<u32, u32>) -> u32 {
        let mut used = vec![false; piece_to_slot.len()];
        for &slot in piece_to_slot {
            if slot != UNASSIGNED_SLOT && (slot as usize) < used.len() {
                used[slot as usize] = true;
            }
        }
        for &slot in pending_slots.values() {
            if (slot as usize) < used.len() {
                used[slot as usize] = true;
            }
        }
        used.iter()
            .position(|&is_used| !is_used)
            .unwrap_or(piece_to_slot.len()) as u32
    }

    fn effective_slot(state: &PartFileState, piece_idx: u32) -> Option<u32> {
        let committed = state.piece_to_slot[piece_idx as usize];
        if committed != UNASSIGNED_SLOT {
            Some(committed)
        } else {
            state.pending_slots.get(&piece_idx).copied()
        }
    }

    fn effective_range_covered(
        state: &PartFileState,
        piece_idx: u32,
        start: u32,
        end: u32,
    ) -> bool {
        if Self::range_is_covered(&state.slot_ranges[piece_idx as usize], start, end) {
            return true;
        }
        if let Some(pending) = state.pending_ranges.get(&piece_idx) {
            if Self::range_is_covered(pending, start, end) {
                return true;
            }
            let mut combined = state.slot_ranges[piece_idx as usize].clone();
            for &(s, e) in pending {
                let _ = Self::merge_range(&mut combined, s, e);
            }
            return Self::range_is_covered(&combined, start, end);
        }
        false
    }

    /// Returns whether `piece_idx` has an assigned slot with at least one
    /// written range (uses the cached header loaded once).
    pub async fn has_piece(&self, piece_idx: u32) -> bool {
        if piece_idx >= self.num_pieces {
            return false;
        }
        let mut state = self.state.lock().await;
        if self.load_header_locked(&mut state).await.is_err() {
            return false;
        }
        (state.header_on_disk
            && state.piece_to_slot[piece_idx as usize] != UNASSIGNED_SLOT
            && !state.slot_ranges[piece_idx as usize].is_empty())
            || state
                .pending_ranges
                .get(&piece_idx)
                .is_some_and(|r| !r.is_empty())
    }

    /// Returns whether `[offset_in_piece, offset_in_piece + len)` is recorded
    /// as written (or staged in memory) in `piece_idx`'s slot.
    pub async fn has_piece_range(&self, piece_idx: u32, offset_in_piece: u32, len: u32) -> bool {
        if len == 0 {
            return true;
        }
        if piece_idx >= self.num_pieces
            || u64::from(offset_in_piece) + u64::from(len) > u64::from(self.piece_length)
        {
            return false;
        }
        let mut state = self.state.lock().await;
        if self.load_header_locked(&mut state).await.is_err() {
            return false;
        }
        Self::effective_slot(&state, piece_idx).is_some()
            && Self::effective_range_covered(
                &state,
                piece_idx,
                offset_in_piece,
                offset_in_piece + len,
            )
    }

    /// Stage payload bytes for `piece_idx` without calling `sync_data` and
    /// without updating the on-disk range record or header. Call
    /// [`commit_piece`] once the piece passes its hash check, or
    /// [`discard_pending_piece`] if verification fails.
    pub(crate) async fn stage_piece_range(
        &self,
        piece_idx: u32,
        offset_in_piece: u32,
        data: &[u8],
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> std::io::Result<()> {
        if data.is_empty() {
            return Ok(());
        }
        if piece_idx >= self.num_pieces
            || u64::from(offset_in_piece) + data.len() as u64 > u64::from(self.piece_length)
        {
            return Err(std::io::Error::new(
                std::io::ErrorKind::InvalidInput,
                "part file write out of piece bounds",
            ));
        }

        let _permit = match budget {
            Some(b) => Some(b.reserve_up_to(1).await),
            None => None,
        };

        let mut state = self.state.lock().await;
        self.load_header_locked(&mut state).await?;

        if let Some(parent) = self.path.parent()
            && !parent.as_os_str().is_empty()
        {
            tokio::fs::create_dir_all(parent).await?;
        }

        let mut file = OpenOptions::new()
            .create(true)
            .read(true)
            .write(true)
            .open(&self.path)
            .await?;

        let slot = match Self::effective_slot(&state, piece_idx) {
            Some(s) => s,
            None => {
                let s = Self::allocate_free_slot(&state.piece_to_slot, &state.pending_slots);
                state.pending_slots.insert(piece_idx, s);
                s
            }
        };

        let write_pos = self.slot_data_offset(slot) + u64::from(offset_in_piece);
        file.seek(SeekFrom::Start(write_pos)).await?;
        file.write_all(data).await?;

        let pending = state.pending_ranges.entry(piece_idx).or_default();
        let _ = Self::merge_range(
            pending,
            offset_in_piece,
            offset_in_piece + data.len() as u32,
        );
        Ok(())
    }

    /// Persist all staged bytes for `piece_idx` in crash-safe order with at
    /// most 2 `sync_data` calls: sync data once, write range record and header
    /// slot entry, then sync once more.
    pub(crate) async fn commit_piece(
        &self,
        piece_idx: u32,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> std::io::Result<()> {
        if piece_idx >= self.num_pieces {
            return Ok(());
        }

        let _permit = match budget {
            Some(b) => Some(b.reserve_up_to(1).await),
            None => None,
        };

        let mut state = self.state.lock().await;
        let Some(pending_ranges) = state.pending_ranges.remove(&piece_idx) else {
            state.pending_slots.remove(&piece_idx);
            return Ok(());
        };
        let pending_slot = state.pending_slots.remove(&piece_idx);
        if pending_ranges.is_empty() {
            return Ok(());
        }

        let existing_slot = state.piece_to_slot[piece_idx as usize];
        let (slot, newly_assigned) = if existing_slot != UNASSIGNED_SLOT {
            (existing_slot, false)
        } else if let Some(s) = pending_slot {
            (s, true)
        } else {
            return Ok(());
        };

        let mut updated_ranges = if newly_assigned {
            Vec::new()
        } else {
            state.slot_ranges[piece_idx as usize].clone()
        };
        let mut all_fit = true;
        for (s, e) in pending_ranges {
            if !Self::merge_range(&mut updated_ranges, s, e) {
                all_fit = false;
                break;
            }
        }
        if !all_fit && updated_ranges.is_empty() {
            return Ok(());
        }

        let mut file = OpenOptions::new()
            .create(true)
            .read(true)
            .write(true)
            .open(&self.path)
            .await?;

        if !state.header_on_disk {
            let header = self.encode_header(&state.piece_to_slot);
            file.seek(SeekFrom::Start(0)).await?;
            file.write_all(&header).await?;
            state.header_on_disk = true;
        }

        // Sync #1: make all staged payload bytes (and initial empty header) durable.
        file.sync_data().await?;
        self.sync_count.fetch_add(1, Ordering::Relaxed);

        // Write slot range record and (if newly assigned) header slot entry.
        let meta_bytes = Self::encode_slot_meta(&updated_ranges);
        file.seek(SeekFrom::Start(self.slot_meta_offset(slot)))
            .await?;
        file.write_all(&meta_bytes).await?;

        if newly_assigned {
            let entry_pos = HEADER_PREFIX_LEN as u64 + u64::from(piece_idx) * 4;
            file.seek(SeekFrom::Start(entry_pos)).await?;
            file.write_all(&slot.to_le_bytes()).await?;
        }

        // Sync #2: make range record and header entry durable.
        file.sync_data().await?;
        self.sync_count.fetch_add(1, Ordering::Relaxed);

        if newly_assigned {
            state.piece_to_slot[piece_idx as usize] = slot;
        }
        state.slot_ranges[piece_idx as usize] = updated_ranges;
        Ok(())
    }

    /// Drop staged ranges and any uncommitted slot for `piece_idx` (e.g. after
    /// a failed hash check). Nothing was recorded on disk for them.
    pub async fn discard_pending_piece(&self, piece_idx: u32) {
        let mut state = self.state.lock().await;
        state.pending_ranges.remove(&piece_idx);
        state.pending_slots.remove(&piece_idx);
    }

    #[cfg(test)]
    pub(crate) async fn write_piece_range(
        &self,
        piece_idx: u32,
        offset_in_piece: u32,
        data: &[u8],
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> std::io::Result<()> {
        self.stage_piece_range(piece_idx, offset_in_piece, data, budget)
            .await?;
        self.commit_piece(piece_idx, budget).await
    }

    pub(crate) async fn read_piece_range(
        &self,
        piece_idx: u32,
        offset_in_piece: u32,
        len: u32,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> std::io::Result<Option<Vec<u8>>> {
        if len == 0 {
            return Ok(Some(Vec::new()));
        }
        if piece_idx >= self.num_pieces
            || u64::from(offset_in_piece) + u64::from(len) > u64::from(self.piece_length)
        {
            return Ok(None);
        }

        let _permit = match budget {
            Some(b) => Some(b.reserve_up_to(1).await),
            None => None,
        };

        let mut state = self.state.lock().await;
        self.load_header_locked(&mut state).await?;
        let Some(slot) = Self::effective_slot(&state, piece_idx) else {
            return Ok(None);
        };
        if !Self::effective_range_covered(&state, piece_idx, offset_in_piece, offset_in_piece + len)
        {
            return Ok(None);
        }

        let mut file = match File::open(&self.path).await {
            Ok(f) => f,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                Self::reset_empty(&mut state);
                return Ok(None);
            }
            Err(e) => return Err(e),
        };

        let read_pos = self.slot_data_offset(slot) + u64::from(offset_in_piece);
        let file_len = file.metadata().await?.len();
        if file_len < read_pos + u64::from(len) {
            state.piece_to_slot[piece_idx as usize] = UNASSIGNED_SLOT;
            state.slot_ranges[piece_idx as usize].clear();
            return Ok(None);
        }

        file.seek(SeekFrom::Start(read_pos)).await?;
        let mut buf = vec![0u8; len as usize];
        match file.read_exact(&mut buf).await {
            Ok(_) => Ok(Some(buf)),
            Err(e) if e.kind() == std::io::ErrorKind::UnexpectedEof => {
                state.piece_to_slot[piece_idx as usize] = UNASSIGNED_SLOT;
                state.slot_ranges[piece_idx as usize].clear();
                Ok(None)
            }
            Err(e) => Err(e),
        }
    }

    pub(crate) async fn free_piece(
        &self,
        piece_idx: u32,
        budget: Option<&Arc<OpenFileBudget>>,
    ) -> std::io::Result<()> {
        if piece_idx >= self.num_pieces {
            return Ok(());
        }

        let _permit = match budget {
            Some(b) => Some(b.reserve_up_to(1).await),
            None => None,
        };

        let mut state = self.state.lock().await;
        self.load_header_locked(&mut state).await?;
        if !state.header_on_disk || state.piece_to_slot[piece_idx as usize] == UNASSIGNED_SLOT {
            return Ok(());
        }

        state.piece_to_slot[piece_idx as usize] = UNASSIGNED_SLOT;
        state.slot_ranges[piece_idx as usize].clear();

        if state.piece_to_slot.iter().all(|&s| s == UNASSIGNED_SLOT) {
            state.header_on_disk = false;
            match tokio::fs::remove_file(&self.path).await {
                Ok(()) => {}
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => {}
                Err(e) => return Err(e),
            }
            return Ok(());
        }

        let mut file = match OpenOptions::new().write(true).open(&self.path).await {
            Ok(f) => f,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                Self::reset_empty(&mut state);
                return Ok(());
            }
            Err(e) => return Err(e),
        };
        let entry_pos = HEADER_PREFIX_LEN as u64 + u64::from(piece_idx) * 4;
        file.seek(SeekFrom::Start(entry_pos)).await?;
        file.write_all(&UNASSIGNED_SLOT.to_le_bytes()).await?;
        file.sync_data().await?;
        Ok(())
    }

    pub async fn remove(&self) -> std::io::Result<()> {
        let mut state = self.state.lock().await;
        Self::reset_empty(&mut state);
        match tokio::fs::remove_file(&self.path).await {
            Ok(()) => Ok(()),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(()),
            Err(e) => Err(e),
        }
    }

    #[cfg(test)]
    pub async fn write_uncommitted_slot_for_test(
        &self,
        piece_idx: u32,
        offset_in_piece: u32,
        data: &[u8],
    ) -> std::io::Result<()> {
        let mut state = self.state.lock().await;
        self.load_header_locked(&mut state).await?;
        if let Some(parent) = self.path.parent()
            && !parent.as_os_str().is_empty()
        {
            tokio::fs::create_dir_all(parent).await?;
        }
        let mut file = OpenOptions::new()
            .create(true)
            .read(true)
            .write(true)
            .open(&self.path)
            .await?;
        if !state.header_on_disk {
            let header = self.encode_header(&state.piece_to_slot);
            file.seek(SeekFrom::Start(0)).await?;
            file.write_all(&header).await?;
            file.sync_data().await?;
            state.header_on_disk = true;
        }
        let slot = Self::allocate_free_slot(&state.piece_to_slot, &state.pending_slots);
        let write_pos = self.slot_data_offset(slot) + u64::from(offset_in_piece);
        file.seek(SeekFrom::Start(write_pos)).await?;
        file.write_all(data).await?;
        let meta =
            Self::encode_slot_meta(&[(offset_in_piece, offset_in_piece + data.len() as u32)]);
        file.seek(SeekFrom::Start(self.slot_meta_offset(slot)))
            .await?;
        file.write_all(&meta).await?;
        file.sync_data().await?;
        // Deliberately do NOT write `piece_to_slot[piece_idx] = slot` to header.
        let _ = piece_idx;
        Ok(())
    }
}

#[cfg(test)]
#[path = "part_file_tests.rs"]
mod tests;
