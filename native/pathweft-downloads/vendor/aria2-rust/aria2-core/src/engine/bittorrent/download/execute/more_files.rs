//! A file is chosen while its torrent ends or sends to others: the same run goes on with fetching.

use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::persistence::checkpoint::BtCheckpoint;
use crate::engine::bittorrent::piece::selector::build_bitfield_from_completed;
use crate::error::{Aria2Error, Result};
use crate::util::rwlock_ext::RwLockRecover;

impl BtDownloadCommand {
    pub(super) fn complete_pieces(&self, num_pieces: u32) -> Vec<usize> {
        let bitfield = self.group.recover().get_bt_bitfield().unwrap_or_default();
        (0..num_pieces as usize)
            .filter(|&piece| {
                bitfield
                    .get(piece / 8)
                    .is_some_and(|byte| byte & (0x80 >> (piece % 8)) != 0)
            })
            .collect()
    }

    /// The checkpoint went when all chosen files were there.
    pub(super) async fn keep_progress_again(
        &mut self,
        meta: &TorrentMeta,
        complete: &[usize],
    ) -> Result<()> {
        let mut checkpoint = BtCheckpoint::open(
            &self.output_path,
            false,
            meta.total_size(),
            meta.info.piece_length,
            meta.num_pieces(),
            meta.network_info_hash(),
        )
        .await?;
        checkpoint
            .save_verified_pieces(complete.iter().copied(), self.completed_bytes)
            .await?;
        self.checkpoint = Some(checkpoint);
        Ok(())
    }

    /// Gets ready to fetch what was added. The description is read again: the loop took its hashes.
    pub(super) async fn fetch_more(&mut self, complete: &mut Vec<usize>) -> Result<TorrentMeta> {
        let meta = TorrentMeta::parse(&self.torrent_data).map_err(|error| {
            Aria2Error::BittorrentParse(format!("Torrent parse error: {error}"))
        })?;
        let context = self.group.recover().get_download_context();
        if let (Some(layout), Some(context)) = (&self.multi_file_layout, context) {
            for (index, entry) in context.get_file_entries().iter().enumerate() {
                if !entry.is_requested() {
                    let _ = layout.deselect_file(index);
                } else if !layout.is_file_selected(index)
                    && let Err(error) = layout
                        .select_file_at(
                            index,
                            entry.effective_path().into(),
                            self.open_file_budget.as_ref(),
                        )
                        .await
                {
                    layout.set_file_error(index, error);
                }
            }
            let mut there = Vec::with_capacity(complete.len());
            for &piece in complete.iter() {
                if layout.piece_bytes_available(piece as u32).await {
                    there.push(piece);
                }
            }
            if there.len() != complete.len() {
                self.completed_bytes = there
                    .iter()
                    .map(|&piece| layout.content_bytes_in_piece(piece as u32))
                    .sum();
                *complete = there;
                let left = build_bitfield_from_completed(meta.num_pieces() as u32, |piece| {
                    complete.binary_search(&(piece as usize)).is_ok()
                });
                self.group.recover().set_bt_bitfield(Some(left));
            }
        }
        self.keep_progress_again(&meta, complete).await?;
        Ok(meta)
    }
}
