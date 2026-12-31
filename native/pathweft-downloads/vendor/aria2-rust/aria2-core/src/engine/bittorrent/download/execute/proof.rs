//! Pathweft #971: whether what lies at a place that a file of a torrent has taken is still that file. It can have been deleted and
//! replaced while nobody had it in his hands.

use std::io::Read;
use std::path::PathBuf;

use super::moved_files::{checked_ranges, has_piece};
use super::new_places::{NewPlace, halted};
use super::start_check::{piece_is_right, single_piece_is_right};
use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::peer::message_handler::types::BLOCK_SIZE;
use crate::engine::bittorrent::piece::PieceManager;
use crate::error::Result;
use crate::request::request_group::Ownership;
use crate::util::rwlock_ext::RwLockRecover;

/// A file that a download made to its full length and did not write to yet: nobody loses anything with it. `known`: ranges that count
/// for nothing here.
async fn holds_nothing(path: PathBuf, known: Vec<(u64, u64)>) -> bool {
    let read = move || -> std::io::Result<bool> {
        let mut file = std::fs::File::open(path)?;
        let (mut buffer, mut at) = (vec![0; 1 << 20], 0);
        loop {
            let count = file.read(&mut buffer)?;
            if count == 0 {
                return Ok(true);
            }
            let end = at + count as u64;
            for &(from, to) in known.iter().filter(|(from, to)| *from < end && *to > at) {
                buffer[(from.max(at) - at) as usize..(to.min(end) - at) as usize].fill(0);
            }
            if buffer[..count].iter().any(|byte| *byte != 0) {
                return Ok(false);
            }
            at = end;
        }
    };
    matches!(tokio::task::spawn_blocking(read).await, Ok(Ok(true)))
}

impl BtDownloadCommand {
    /// The pieces that are noted as complete before the start has read its state.
    pub(super) async fn noted_pieces(&self) -> Vec<u8> {
        let bits = self.group.recover().get_bt_bitfield().filter(|bits| bits.iter().any(|byte| *byte != 0));
        match bits {
            Some(bits) => bits,
            None => self.bits_beside(&self.output_path, true).await.unwrap_or_default(),
        }
    }

    /// Whether the file at this place is still the one of this download, by how it looked or by its content. True also when nothing
    /// lies there.
    pub(super) async fn is_still_own(
        &self,
        file: &NewPlace,
        hashes: Option<&PieceManager>,
        bits: &[u8],
    ) -> Result<bool> {
        match self.group.recover().ownership(file.index, &file.asked) {
            Ownership::Own => return Ok(true),
            Ownership::Foreign => return Ok(false),
            Ownership::Unproven => {}
        }
        let there = match std::fs::metadata(&file.asked) {
            Err(error) => return Ok(error.kind() == std::io::ErrorKind::NotFound),
            Ok(there) => there,
        };
        if !there.is_file() || there.len() > file.length {
            return Ok(false);
        }
        match self.noted_is_right(file, hashes, bits).await? {
            Some(right) => Ok(right),
            None => Ok(holds_nothing(file.asked.clone(), self.begun_ranges(file, hashes).await).await),
        }
    }

    /// Where the state beside the torrent has blocks of pieces that are not complete. They cannot be checked, but a file that holds
    /// nothing outside of them is nobody else's.
    async fn begun_ranges(&self, file: &NewPlace, hashes: Option<&PieceManager>) -> Vec<(u64, u64)> {
        let state = self.state_beside(&self.output_path, true).await;
        let (Some(state), Some(hashes)) = (state, hashes) else { return Vec::new() };
        let nominal = u64::from(hashes.piece_length());
        let info = self.multi_file_layout.as_ref().and_then(|layout| layout.get_file_info(file.index));
        let start = info.map_or(0, |info| u64::from(info.start_piece) * nominal + u64::from(info.start_offset_in_piece));
        let mut ranges = Vec::new();
        for piece in state.in_flight_pieces() {
            for block in (0..piece.bitfield.len() as u32 * 8).filter(|&block| has_piece(&piece.bitfield, block)) {
                let at = u64::from(piece.index) * nominal + u64::from(block) * u64::from(BLOCK_SIZE);
                let end = (at + u64::from(BLOCK_SIZE)).min(start + file.length);
                if at.max(start) < end {
                    ranges.push((at.max(start) - start, end - start));
                }
            }
        }
        ranges
    }

    /// Another file lies at the place of this one. The pieces that are noted for it are looked at again, and its blocks are not waited
    /// upon: with them their pieces would be wrong. Those of other files stay.
    pub(super) async fn forget_what_went_with(&self, file: &NewPlace, bits: &[u8]) -> Result<()> {
        let layout = self.multi_file_layout.as_ref();
        let info = layout.and_then(|layout| layout.get_file_info(file.index));
        let pieces = info.map_or(0..=u32::MAX, |info| info.start_piece..=info.end_piece);
        if (0..bits.len() as u32 * 8).any(|piece| pieces.contains(&piece) && has_piece(bits, piece)) {
            self.group.recover().check_files_at_start();
        }
        if layout.is_some()
            && let Some(mut state) = self.state_beside(&self.output_path, true).await
        {
            let all = state.in_flight_pieces().to_vec();
            let left: Vec<_> = all.iter().filter(|piece| !pieces.contains(&piece.index)).cloned().collect();
            if left.len() < all.len() {
                state.set_in_flight_pieces(left);
                state.save().await?;
            }
        }
        Ok(())
    }

    /// A file that is moved can have come to its new place just before the program ended, without a word of it in the saved list. It is
    /// this one when it holds the noted pieces and nothing else, or when the state beside a single file speaks for what is in it.
    pub(super) async fn has_just_come(
        &self,
        file: &NewPlace,
        hashes: Option<&PieceManager>,
        bits: &[u8],
    ) -> Result<bool> {
        let moves = self.group.recover().unplaced_files().get(&file.index).is_some_and(|file| file.from.is_some());
        if !moves || std::fs::metadata(&file.asked).map_or(true, |there| there.len() > file.length) {
            return Ok(false);
        }
        let layout = self.multi_file_layout.as_ref();
        if layout.is_none()
            && let Some(beside) = self.bits_beside(&file.asked, false).await
            && self.noted_is_right(file, hashes, &beside).await? == Some(true)
        {
            return Ok(true);
        }
        if self.noted_is_right(file, hashes, bits).await? != Some(true) {
            return Ok(false);
        }
        let ranges = match (layout, hashes) {
            (Some(layout), _) => layout
                .get_file_info(file.index)
                .map(|info| checked_ranges(info, layout.piece_length(), bits))
                .unwrap_or_default(),
            (None, Some(hashes)) => {
                let length = u64::from(hashes.piece_length());
                let noted = (0..hashes.num_pieces()).filter(|&piece| has_piece(bits, piece));
                noted.map(|piece| (u64::from(piece) * length, (u64::from(piece) + 1) * length)).collect()
            }
            _ => return Ok(false),
        };
        Ok(holds_nothing(file.asked.clone(), ranges).await)
    }

    /// Whether all pieces that are noted for this file are in it. A piece that it shares counts only when it has none of its own.
    /// None: nothing is noted for it.
    pub(super) async fn noted_is_right(
        &self,
        file: &NewPlace,
        hashes: Option<&PieceManager>,
        bits: &[u8],
    ) -> Result<Option<bool>> {
        let Some(hashes) = hashes else { return Ok(None) };
        let layout = self.multi_file_layout.as_ref().map(|l| l.with_file_at(file.index, file.asked.clone()));
        let noted: Vec<u32> = match &layout {
            None => (0..hashes.num_pieces()).filter(|&piece| has_piece(bits, piece)).collect(),
            Some(layout) => {
                let Some(info) = layout.get_file_info(file.index).filter(|info| info.length > 0) else {
                    return Ok(None);
                };
                let all: Vec<u32> =
                    (info.start_piece..=info.end_piece).filter(|&piece| has_piece(bits, piece)).collect();
                let alone = |piece: &u32| layout.files_overlapping_piece(*piece).len() == 1;
                let its_own: Vec<u32> = all.iter().copied().filter(alone).collect();
                if its_own.is_empty() { all } else { its_own }
            }
        };
        if noted.is_empty() {
            return Ok(None);
        }
        for piece in noted {
            // A running download looks at that between its pieces.
            if self.checkpoint.is_none() && self.group.recover().must_stop() {
                return Err(halted());
            }
            let right = match &layout {
                Some(layout) => piece_is_right(hashes, layout, piece).await?,
                None => single_piece_is_right(hashes, &file.asked, piece).await?,
            };
            if !right {
                return Ok(Some(false));
            }
        }
        Ok(Some(true))
    }

    /// #981: a file that is not chosen and is to go elsewhere stays where it was until somebody chooses it. Only then its new place is
    /// settled, and its pieces go there.
    pub(super) fn read_unchosen_where_they_were(&self) {
        let Some(layout) = self.multi_file_layout.as_ref().filter(|layout| layout.part_file().is_some()) else {
            return;
        };
        for (index, file) in self.group.recover().unplaced_files() {
            if let Some(from) = file.from.filter(|_| !layout.is_file_selected(index)) {
                let _ = layout.set_file_absolute_path_live(index, from);
            }
        }
    }

    /// Nothing writes to the files any more.
    pub(super) fn rest_places(&self) {
        let group = self.group.recover();
        let Some(layout) = &self.multi_file_layout else {
            group.rest_place(0, &self.output_path, false);
            return;
        };
        for index in 0..layout.num_files() {
            if let Some(path) = layout.file_absolute_path(index) {
                group.rest_place(index, &path, false);
            }
        }
    }

    /// #982: deletes the files nobody chose that this download wrote, and no other: not one that lay there before, and not one that
    /// may have come since.
    pub(super) async fn remove_unselected_files(&self) -> Result<()> {
        let (Some(layout), Some(context)) = (&self.multi_file_layout, self.group.recover().get_download_context())
        else {
            return Ok(());
        };
        let (mut hashes, bits) = (None, self.group.recover().get_bt_bitfield().unwrap_or_default());
        for (index, entry) in context.get_file_entries().iter().enumerate() {
            let Some(asked) = layout.file_absolute_path(index).filter(|_| !entry.is_requested()) else { continue };
            let ownership = {
                let group = self.group.recover();
                if group.was_found(index) { Ownership::Foreign } else { group.ownership(index, &asked) }
            };
            let file = NewPlace { index, asked, length: entry.length() };
            let own = match ownership {
                Ownership::Own => true,
                Ownership::Foreign => false,
                Ownership::Unproven => {
                    if hashes.is_none() {
                        hashes = Some(self.start_hashes()?);
                    }
                    let fits = std::fs::metadata(&file.asked).is_ok_and(|there| there.len() <= file.length);
                    fits && self.noted_is_right(&file, hashes.as_ref(), &bits).await? == Some(true)
                }
            };
            if !own {
                continue;
            }
            match std::fs::remove_file(&file.asked) {
                Ok(()) => tracing::info!(path = %file.asked.display(), "Removed unselected BitTorrent file"),
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
                Err(error) => {
                    tracing::warn!(path = %file.asked.display(), %error, "Could not remove unselected BitTorrent file");
                }
            }
        }
        Ok(())
    }

    /// #985: tells the files that are whole as the torrent starts, as one that is completed later. Those that were told before a
    /// restart are not told again.
    pub(super) fn tell_whole_files(&self) {
        let group = self.group.recover();
        let whole = self.whole_files(&group.get_bt_bitfield().unwrap_or_default());
        let gid = group.gid().to_hex_string();
        for index in group.untold_files(whole) {
            crate::engine::download_event_hooks::DownloadEventHooks::shared().fire_file_complete(gid.clone(), index);
        }
    }

    /// The files that were whole when an earlier version ended count as told.
    pub(super) fn recall_told_files(&self) {
        let group = self.group.recover();
        group.know_told_files(|| {
            let bits = group.get_bt_bitfield().unwrap_or_default();
            let mut whole = if group.has_pieces() { self.whole_files(&bits) } else { Default::default() };
            let unplaced = group.unplaced_files();
            whole.retain(|index| !unplaced.contains_key(index));
            whole
        });
    }

    fn whole_files(&self, bits: &[u8]) -> std::collections::BTreeSet<usize> {
        let Some(layout) = &self.multi_file_layout else { return Default::default() };
        let is_whole = |index: &usize| {
            layout.is_file_selected(*index)
                && layout.is_file_healthy(*index)
                && layout.get_file_info(*index).is_some_and(|info| {
                    info.length == 0 || layout.file_completed_bytes(*index, bits) == info.length
                })
        };
        (0..layout.num_files()).filter(is_whole).collect()
    }
}
