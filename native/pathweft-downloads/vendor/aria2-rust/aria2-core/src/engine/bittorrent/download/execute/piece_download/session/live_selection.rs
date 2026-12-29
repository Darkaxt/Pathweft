//! Live file selection, per-file pause, and per-file priority updates (TORR-02, TORR-06).

use std::collections::{BTreeMap, BTreeSet};

use tracing::{debug, info};

use crate::engine::bittorrent::piece::file_selection_seam::FileLayoutSelectionSeam;
use crate::engine::bittorrent::piece::selector::{
    BtPieceSelector, allowed_piece_indices_with_pause, piece_priorities_from_files,
};
use crate::engine::work_scheduler::WorkScheduler;
use crate::error::Result;
use crate::request::request_group::file_selection::{
    FilePriority, parse_file_priorities, parse_index_list,
};
use crate::util::rwlock_ext::RwLockRecover;

use super::PieceDownloadSession;

/// Snapshot of a torrent's active (chosen & non-paused) files and priorities.
pub(super) struct ActiveSelectionState {
    pub(super) wanted_files: Vec<bool>,
    pub(super) paused_files: BTreeSet<usize>,
    pub(super) file_priorities: BTreeMap<usize, FilePriority>,
}

impl ActiveSelectionState {
    pub(super) fn from_group(group: &crate::request::request_group::RequestGroup) -> Self {
        let paused_files = group
            .options()
            .pathweft_file_pause
            .as_deref()
            .and_then(|s| parse_index_list(s).ok())
            .unwrap_or_default();
        let file_priorities = group
            .options()
            .pathweft_file_priority
            .as_deref()
            .and_then(|s| parse_file_priorities(s).ok())
            .unwrap_or_default();
        let wanted_files = group
            .get_download_context()
            .map(|ctx| {
                ctx.get_file_entries()
                    .iter()
                    .enumerate()
                    .map(|(idx, f)| f.is_requested() && !paused_files.contains(&(idx + 1)))
                    .collect()
            })
            .unwrap_or_default();
        Self {
            wanted_files,
            paused_files,
            file_priorities,
        }
    }
}

impl PieceDownloadSession<'_> {
    /// Apply a live change to `select-file`, `pathweft-file-pause`, or `pathweft-file-priority`
    /// without stopping the download, dropping peers, or re-fetching completed pieces.
    pub(super) async fn apply_live_selection_update(
        &mut self,
        piece_work_queue: &mut WorkScheduler<u32>,
        web_seed_work_queue: &mut WorkScheduler<u32>,
    ) -> Result<()> {
        let (state, context) = {
            let group = self.command.group.recover();
            (
                ActiveSelectionState::from_group(&group),
                group.get_download_context(),
            )
        };
        let Some(context) = context else {
            return Ok(());
        };

        // Notify the Part 2 layout seam for any file whose wanted state changed.
        for (idx, &now_wanted) in state.wanted_files.iter().enumerate() {
            let was_wanted = self.last_wanted_files.get(idx).copied().unwrap_or(true);
            if now_wanted != was_wanted {
                if now_wanted {
                    let path = context
                        .get_file_entries()
                        .get(idx)
                        .map(|f| std::path::Path::new(f.path()));
                    self.selection_seam.make_file_wanted(idx, path)?;
                } else {
                    self.selection_seam.make_file_unwanted(idx)?;
                }
            }
        }
        self.last_wanted_files = state.wanted_files;

        // Recompute allowed pieces and per-piece priorities.
        let allowed = allowed_piece_indices_with_pause(
            &context,
            self.piece_length as u64,
            self.num_pieces,
            &state.paused_files,
        );
        match allowed {
            Some(ref indices) => {
                self.piece_picker.set_allowed_pieces(indices);
            }
            None => {
                let all: Vec<u32> = (0..self.num_pieces).collect();
                self.piece_picker.set_allowed_pieces(&all);
            }
        }

        let priorities = piece_priorities_from_files(
            &context,
            self.piece_length as u64,
            self.num_pieces,
            &state.paused_files,
            &state.file_priorities,
        );
        for (idx, prio) in priorities.into_iter().enumerate() {
            self.piece_picker.set_priority(idx as u32, prio);
        }

        // Narrowing: cancel any in-flight pieces that are no longer allowed.
        let disallowed_in_flight: Vec<u32> = self
            .in_flight_pieces
            .keys()
            .copied()
            .filter(|&piece_idx| !self.piece_picker.is_allowed(piece_idx))
            .collect();
        for piece_idx in disallowed_in_flight {
            self.in_flight_pieces.remove(&piece_idx);
            self.piece_picker.reopen(piece_idx);
            debug!(
                piece = piece_idx,
                "[BT] Cancelled in-flight piece after live narrowing"
            );
        }
        piece_work_queue.discard_pending();
        web_seed_work_queue.discard_pending();

        // Update peer interest: if widened from seeding, clear local_seeder;
        // if narrowed to complete (or all paused), mark local_seeder so peers know.
        let is_complete = BtPieceSelector::is_complete(&self.piece_picker);
        self.swarm.set_local_seeder(is_complete);

        info!(
            allowed = self.piece_picker.allowed_count(),
            total = self.num_pieces,
            "[BT] Applied live file selection update without restarting"
        );
        Ok(())
    }
}
