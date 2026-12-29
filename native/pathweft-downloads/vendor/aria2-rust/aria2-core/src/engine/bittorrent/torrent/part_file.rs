//! Per-torrent part file storing bytes of unselected files that share pieces
//! with selected files.
//!
//! Inspired by libtorrent's `part_file` (`https://github.com/arvidn/libtorrent`):
//! fixed header mapping `piece_index -> slot_index`, followed by piece-sized
//! slots. Data is written and synced to a slot before the header names it, so
//! a crash leaves at most an unreferenced slot.

use std::io::SeekFrom;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use tokio::fs::{File, OpenOptions};
use tokio::io::{AsyncReadExt, AsyncSeekExt, AsyncWriteExt};
use tokio::sync::Mutex;

use crate::filesystem::open_file_budget::OpenFileBudget;

const MAGIC: [u8; 8] = *b"PWPART01";
const VERSION: u32 = 1;
const HEADER_PREFIX_LEN: usize = 24;
const UNASSIGNED_SLOT: u32 = u32::MAX;

struct PartFileState {
    loaded: bool,
    header_on_disk: bool,
    piece_to_slot: Vec<u32>,
}

pub struct PartFile {
    path: PathBuf,
    piece_length: u32,
    num_pieces: u32,
    state: Mutex<PartFileState>,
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
            }),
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

    fn slot_offset(&self, slot: u32) -> u64 {
        self.header_size() + u64::from(slot) * u64::from(self.piece_length)
    }

    fn encode_header(&self, piece_to_slot: &[u32]) -> Vec<u8> {
        let mut buf = Vec::with_capacity(self.header_size() as usize);
        buf.extend_from_slice(&MAGIC);
        buf.extend_from_slice(&VERSION.to_le_bytes());
        buf.extend_from_slice(&self.piece_length.to_le_bytes());
        buf.extend_from_slice(&self.num_pieces.to_le_bytes());
        buf.extend_from_slice(&0u32.to_le_bytes());
        for &slot in piece_to_slot {
            buf.extend_from_slice(&slot.to_le_bytes());
        }
        buf
    }

    async fn load_header_locked(&self, state: &mut PartFileState) -> std::io::Result<()> {
        if !self.path.exists() {
            state.loaded = true;
            state.header_on_disk = false;
            state.piece_to_slot.fill(UNASSIGNED_SLOT);
            return Ok(());
        }
        if state.loaded && state.header_on_disk {
            return Ok(());
        }
        let mut file = match File::open(&self.path).await {
            Ok(f) => f,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                state.loaded = true;
                state.header_on_disk = false;
                state.piece_to_slot.fill(UNASSIGNED_SLOT);
                return Ok(());
            }
            Err(e) => return Err(e),
        };
        let expected_len = self.header_size() as usize;
        let mut header = vec![0u8; expected_len];
        if file.read_exact(&mut header).await.is_err() {
            state.loaded = true;
            state.header_on_disk = false;
            state.piece_to_slot.fill(UNASSIGNED_SLOT);
            return Ok(());
        }
        let magic = &header[0..8];
        let version = u32::from_le_bytes(header[8..12].try_into().unwrap());
        let piece_length = u32::from_le_bytes(header[12..16].try_into().unwrap());
        let num_pieces = u32::from_le_bytes(header[16..20].try_into().unwrap());
        if magic != MAGIC
            || version != VERSION
            || piece_length != self.piece_length
            || num_pieces != self.num_pieces
        {
            state.loaded = true;
            state.header_on_disk = false;
            state.piece_to_slot.fill(UNASSIGNED_SLOT);
            return Ok(());
        }
        for (i, chunk) in header[HEADER_PREFIX_LEN..].chunks_exact(4).enumerate() {
            state.piece_to_slot[i] = u32::from_le_bytes(chunk.try_into().unwrap());
        }
        state.loaded = true;
        state.header_on_disk = true;
        Ok(())
    }

    fn allocate_free_slot(piece_to_slot: &[u32]) -> u32 {
        let mut used = vec![false; piece_to_slot.len()];
        for &slot in piece_to_slot {
            if slot != UNASSIGNED_SLOT && (slot as usize) < used.len() {
                used[slot as usize] = true;
            }
        }
        used.iter()
            .position(|&is_used| !is_used)
            .unwrap_or(piece_to_slot.len()) as u32
    }

    pub async fn has_piece(&self, piece_idx: u32) -> bool {
        if piece_idx >= self.num_pieces {
            return false;
        }
        let mut state = self.state.lock().await;
        if self.load_header_locked(&mut state).await.is_err() {
            return false;
        }
        state.header_on_disk && state.piece_to_slot[piece_idx as usize] != UNASSIGNED_SLOT
    }

    pub async fn write_piece_range(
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

        if !state.header_on_disk {
            let header = self.encode_header(&state.piece_to_slot);
            file.seek(SeekFrom::Start(0)).await?;
            file.write_all(&header).await?;
            file.sync_data().await?;
            state.header_on_disk = true;
        }

        let existing_slot = state.piece_to_slot[piece_idx as usize];
        let (slot, newly_assigned) = if existing_slot != UNASSIGNED_SLOT {
            (existing_slot, false)
        } else {
            (Self::allocate_free_slot(&state.piece_to_slot), true)
        };

        // Write and sync payload bytes BEFORE updating the header entry so a
        // crash leaves at most an unreferenced slot.
        let write_pos = self.slot_offset(slot) + u64::from(offset_in_piece);
        file.seek(SeekFrom::Start(write_pos)).await?;
        file.write_all(data).await?;
        let slot_end = self.slot_offset(slot) + u64::from(self.piece_length);
        if file.metadata().await?.len() < slot_end {
            file.set_len(slot_end).await?;
        }
        file.sync_data().await?;

        if newly_assigned {
            let entry_pos = HEADER_PREFIX_LEN as u64 + u64::from(piece_idx) * 4;
            file.seek(SeekFrom::Start(entry_pos)).await?;
            file.write_all(&slot.to_le_bytes()).await?;
            file.sync_data().await?;
            state.piece_to_slot[piece_idx as usize] = slot;
        }

        Ok(())
    }

    pub async fn read_piece_range(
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
        if !state.header_on_disk {
            return Ok(None);
        }
        let slot = state.piece_to_slot[piece_idx as usize];
        if slot == UNASSIGNED_SLOT {
            return Ok(None);
        }

        let mut file = match File::open(&self.path).await {
            Ok(f) => f,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
                state.header_on_disk = false;
                state.piece_to_slot.fill(UNASSIGNED_SLOT);
                return Ok(None);
            }
            Err(e) => return Err(e),
        };

        let read_pos = self.slot_offset(slot) + u64::from(offset_in_piece);
        let file_len = file.metadata().await?.len();
        if file_len < read_pos + u64::from(len) {
            return Ok(None);
        }

        file.seek(SeekFrom::Start(read_pos)).await?;
        let mut buf = vec![0u8; len as usize];
        match file.read_exact(&mut buf).await {
            Ok(_) => Ok(Some(buf)),
            Err(e) if e.kind() == std::io::ErrorKind::UnexpectedEof => Ok(None),
            Err(e) => Err(e),
        }
    }

    pub async fn free_piece(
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

        if state.piece_to_slot.iter().all(|&s| s == UNASSIGNED_SLOT) {
            state.header_on_disk = false;
            match tokio::fs::remove_file(&self.path).await {
                Ok(()) => {}
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => {}
                Err(e) => return Err(e),
            }
            return Ok(());
        }

        let mut file = OpenOptions::new().write(true).open(&self.path).await?;
        let entry_pos = HEADER_PREFIX_LEN as u64 + u64::from(piece_idx) * 4;
        file.seek(SeekFrom::Start(entry_pos)).await?;
        file.write_all(&UNASSIGNED_SLOT.to_le_bytes()).await?;
        file.sync_data().await?;
        Ok(())
    }

    pub async fn remove(&self) -> std::io::Result<()> {
        let mut state = self.state.lock().await;
        state.loaded = true;
        state.header_on_disk = false;
        state.piece_to_slot.fill(UNASSIGNED_SLOT);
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
        let slot = Self::allocate_free_slot(&state.piece_to_slot);
        let write_pos = self.slot_offset(slot) + u64::from(offset_in_piece);
        file.seek(SeekFrom::Start(write_pos)).await?;
        file.write_all(data).await?;
        let slot_end = self.slot_offset(slot) + u64::from(self.piece_length);
        if file.metadata().await?.len() < slot_end {
            file.set_len(slot_end).await?;
        }
        file.sync_data().await?;
        // Deliberately do NOT write `piece_to_slot[piece_idx] = slot` to header.
        let _ = piece_idx;
        Ok(())
    }
}

#[cfg(test)]
#[path = "part_file_tests.rs"]
mod tests;
