//! A file is chosen while its torrent ends or sends to others: it starts again, with all that it has.

use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::bittorrent::persistence::checkpoint::BtCheckpoint;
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

    /// See `close_bt_choice`. An error when the torrent has just been told to start again, for its file at another place (#974).
    pub(super) fn ends_now(&self) -> Result<bool> {
        let mut group = self.group.recover_mut();
        if group.is_restart_requested() && group.is_pause_requested() {
            return Err(super::new_places::halted());
        }
        Ok(group.close_bt_choice())
    }

    /// The peers that have everything are gone by now, and the tracker names them only to who starts. The checkpoint went when
    /// all chosen files were there, so it is written again. What comes back is how this run ends.
    pub(super) async fn start_again_for_more(
        &mut self,
        meta: &TorrentMeta,
        num_pieces: u32,
        complete: &[usize],
    ) -> Result<Aria2Error> {
        let mut checkpoint = BtCheckpoint::open(
            &self.output_path,
            false,
            meta.total_size(),
            meta.info.piece_length,
            num_pieces as usize,
            meta.network_info_hash(),
        )
        .await?;
        checkpoint
            .save_verified_pieces(complete.iter().copied(), self.completed_bytes)
            .await?;
        self.checkpoint = Some(checkpoint);
        let mut group = self.group.recover_mut();
        group.request_restart();
        group.pause()?;
        Ok(super::new_places::halted())
    }
}
