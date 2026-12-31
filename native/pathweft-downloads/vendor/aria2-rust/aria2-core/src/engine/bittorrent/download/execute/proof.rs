//! Pathweft #971: whether what lies at a place that a file of a torrent has taken is still that file, and what becomes of it.

use std::path::{Path, PathBuf};

use super::moved_files::{bring_along, has_piece};
use super::new_places::{NewPlace, halted};
use super::start_check::{piece_is_right, single_piece_is_right};
use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::piece::PieceManager;
use crate::error::Result;
use crate::filesystem::own_files::key_of;
use crate::util::rwlock_ext::RwLockRecover;

impl BtDownloadCommand {
    /// The pieces that are noted as complete before the start has read its state.
    pub(super) async fn noted_pieces(&self) -> Vec<u8> {
        let bits = self.group.recover().get_bt_bitfield().filter(|bits| bits.iter().any(|byte| *byte != 0));
        match bits {
            Some(bits) => bits,
            None => self.bits_beside(&self.output_path, true).await.unwrap_or_default(),
        }
    }

    /// Whether the file at this place is still the one of this download, or none is there yet.
    pub(super) fn is_still_own(&self, file: &NewPlace) -> bool {
        let group = self.group.recover();
        group.is_own_place(file.index, &file.asked)
            || group.is_settled_at(file.index, &file.asked)
                && std::fs::symlink_metadata(&file.asked).is_err_and(|error| error.kind() == std::io::ErrorKind::NotFound)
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

    /// The file that lies there is not this download's, or nothing says so. Its right pieces are copied to `to`, and only the rest is
    /// fetched; it stays as it is.
    pub(super) async fn copy_right_pieces(&self, file: &NewPlace, to: &Path, hashes: &PieceManager, bits: &[u8]) -> Result<()> {
        let layout = self.multi_file_layout.as_ref().map(|l| l.with_file_at(file.index, file.asked.clone()));
        let info = layout.as_ref().and_then(|layout| layout.get_file_info(file.index));
        let pieces = info.map_or(0..=hashes.num_pieces().saturating_sub(1), |info| info.start_piece..=info.end_piece);
        let mut right = vec![0; bits.len()];
        for piece in pieces.filter(|&piece| has_piece(bits, piece)) {
            // A running download looks at that between its pieces.
            if self.checkpoint.is_none() && self.group.recover().must_stop() {
                return Err(halted());
            }
            let is_right = match &layout {
                Some(layout) => piece_is_right(hashes, layout, piece).await?,
                None => single_piece_is_right(hashes, &file.asked, piece).await?,
            };
            if is_right {
                right[piece as usize / 8] |= 0x80 >> (piece % 8);
            }
        }
        if right.iter().all(|byte| *byte == 0) {
            return Ok(());
        }
        match &layout {
            Some(layout) => bring_along(layout, file.index, file.asked.clone(), to.into(), &right).await,
            None => {
                // The download does not know its lengths yet.
                let lengths = (hashes.piece_length(), file.length);
                self.bring_single_file(file.asked.clone(), to, &right, lengths).await;
            }
        }
        Ok(())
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

    /// #971: sets the write time of a file that is complete. All writing before left it alone.
    pub(super) async fn finish_file(&self, path: PathBuf) {
        let own = self.group.recover().own_files();
        let finish = move || own.finish(&path).map_err(crate::error::Aria2Error::from);
        let done = crate::filesystem::disk_io_pool::shared().run(finish, "the time of a complete file").await;
        if let Err(error) = done {
            tracing::debug!(%error, "A complete file keeps the time it was made");
        }
    }

    /// After the last piece of a torrent with one file. The files of others are finished one by one.
    pub(super) async fn finish_single_file(&self) {
        let length = self.group.recover().get_total_length_atomic();
        let is_new = self.completed_bytes > self.restored_bytes && self.completed_bytes >= length;
        if self.multi_file_layout.is_none() && length > 0 && is_new {
            self.finish_file(self.output_path.clone()).await;
        }
    }

    /// A writer found another file at the place of one of this torrent, and wrote nothing. Its file gets a place again.
    pub(super) fn settle_taken_places(&self) {
        let group = self.group.recover();
        let taken = group.own_files().take_lost();
        let Some(layout) = self.multi_file_layout.as_ref().filter(|_| !taken.is_empty()) else { return };
        for index in 0..layout.num_files() {
            if layout.file_absolute_path(index).is_some_and(|path| taken.contains(&key_of(&path))) {
                group.place_is_taken(index);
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
        for (index, entry) in context.get_file_entries().iter().enumerate() {
            let Some(asked) = layout.file_absolute_path(index).filter(|_| !entry.is_requested()) else { continue };
            let own = {
                let group = self.group.recover();
                if group.was_found(index) || !group.has_place(index, &asked) {
                    continue;
                }
                group.own_files()
            };
            match own.delete(&asked) {
                Ok(true) => tracing::info!(path = %asked.display(), "Removed unselected BitTorrent file"),
                Ok(false) => {}
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
                Err(error) => {
                    tracing::warn!(path = %asked.display(), %error, "Could not remove unselected BitTorrent file");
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
