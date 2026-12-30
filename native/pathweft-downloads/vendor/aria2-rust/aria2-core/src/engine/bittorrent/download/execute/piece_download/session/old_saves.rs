//! Versions up to 1.1.297 put the blocks of a short last piece of a single file too early in it, on other pieces
//! that may have been checked before (#820). What they saved is looked at before it is trusted.

use std::ops::RangeInclusive;

use super::super::super::hash_verification::verify_piece_hash_async;
use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::piece::PieceManager;
use crate::error::{Aria2Error, Result};
use crate::filesystem::control_file::ControlFileInFlightPiece;
use crate::filesystem::positioned_disk_writer::platform_io::read_exact_at;

/// The pieces on which the blocks of the last one were put: one or two.
fn touched_pieces(
    piece_length: u32,
    total_size: u64,
    num_pieces: u32,
) -> Option<RangeInclusive<u32>> {
    let nominal = u64::from(piece_length.max(1));
    let short = total_size % nominal;
    if short == 0 || num_pieces < 2 {
        return None;
    }
    let start = u64::from(num_pieces - 1) * short;
    Some((start / nominal) as u32..=((start + short - 1) / nominal) as u32)
}

impl BtDownloadCommand {
    /// The pieces an old version may have damaged, if the saved state is all that speaks for them.
    pub(super) fn pieces_old_saves_touched(
        &self,
        piece_length: u32,
        total_size: u64,
        num_pieces: u32,
    ) -> Option<RangeInclusive<u32>> {
        if self.multi_file_layout.is_some() || self.check_integrity || self.bt_seed_unverified {
            return None;
        }
        touched_pieces(piece_length, total_size, num_pieces)
    }

    /// Hash those of them that are saved as complete, and take back the ones that are not right. A file that cannot
    /// be read says nothing about them: the download ends with that error and what is saved stays (#842).
    pub(super) async fn pieces_old_saves_damaged(
        &mut self,
        touched: Option<RangeInclusive<u32>>,
        piece_manager: &PieceManager,
        saved_piece_indices: &[usize],
    ) -> Result<Vec<u32>> {
        let mut damaged = Vec::new();
        let mut lost = 0;
        for index in touched.into_iter().flatten() {
            let saved = saved_piece_indices.contains(&(index as usize))
                || self
                    .checkpoint
                    .as_ref()
                    .and_then(|checkpoint| checkpoint.bitfield())
                    .and_then(|bits| bits.get(index as usize / 8))
                    .is_some_and(|byte| byte & (1 << (7 - index % 8)) != 0);
            let Some(expected) = piece_manager.expected_piece_verification(index) else {
                continue;
            };
            if !saved {
                continue;
            }
            let offset = u64::from(index) * u64::from(piece_manager.piece_length());
            let length = piece_manager
                .total_size()
                .saturating_sub(offset)
                .min(u64::from(piece_manager.piece_length()));
            let path = self.output_path.clone();
            let data = crate::filesystem::disk_io_pool::shared()
                .run(
                    move || {
                        let mut data = vec![0; length as usize];
                        let read = std::fs::File::open(path)
                            .map_err(Into::into)
                            .and_then(|file| read_exact_at(&file, &mut data, offset))
                            .map_err(|error: Aria2Error| {
                                Aria2Error::FileIo(format!("A saved piece cannot be read: {error}"))
                            })?;
                        // Behind the end of the file there is nothing: that fails the check.
                        data.truncate(read);
                        Ok(data)
                    },
                    "saved piece read",
                )
                .await?;
            if verify_piece_hash_async(Some(expected), data).await?.0 {
                continue;
            }
            tracing::warn!(
                piece = index,
                "A saved piece is damaged and is fetched again"
            );
            damaged.push(index);
            lost += length;
        }
        if !damaged.is_empty() {
            self.completed_bytes = self.completed_bytes.saturating_sub(lost);
            self.restored_bytes = self.restored_bytes.min(self.completed_bytes);
            self.progress.set_completed_length(self.completed_bytes);
        }
        Ok(damaged)
    }

    /// The saved blocks of unfinished pieces, without those that an old version may have put at the wrong place or
    /// written over: the state does not tell which version saved it.
    pub(super) fn saved_blocks(
        &self,
        touched: Option<RangeInclusive<u32>>,
        num_pieces: u32,
    ) -> std::collections::HashMap<u32, ControlFileInFlightPiece> {
        let doubtful = |index: u32| {
            touched
                .as_ref()
                .is_some_and(|touched| touched.contains(&index) || index + 1 == num_pieces)
        };
        self.checkpoint
            .iter()
            .flat_map(|checkpoint| checkpoint.in_flight_pieces())
            .filter(|piece| !doubtful(piece.index))
            .map(|piece| (piece.index, piece.clone()))
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::touched_pieces;

    #[test]
    fn a_short_last_piece_landed_on_one_or_two_pieces() {
        // 96 KiB in pieces of 64: the last 32 KiB went to 32 KiB.
        assert_eq!(touched_pieces(64, 96, 2), Some(0..=0));
        assert_eq!(touched_pieces(64, 3 * 64 + 40, 4), Some(1..=2));
        assert_eq!(touched_pieces(64, 128, 2), None);
        assert_eq!(touched_pieces(64, 40, 1), None);
    }
}
