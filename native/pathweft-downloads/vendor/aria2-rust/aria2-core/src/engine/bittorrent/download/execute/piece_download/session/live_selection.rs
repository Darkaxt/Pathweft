//! Live file selection, per-file pause, and per-file priority updates (TORR-02, TORR-06).

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::sync::Arc;

use tokio::task::JoinSet;
use tracing::{debug, info};

use crate::engine::bittorrent::piece::selector::{
    BtPieceSelector, allowed_piece_indices_with_pause, piece_priorities_from_files,
};
use crate::engine::work_scheduler::{WorkLease, WorkScheduler};
use crate::error::Result;
use crate::request::request_group::file_selection::{
    FilePriority, parse_file_priorities, parse_index_list,
};
use crate::util::rwlock_ext::RwLockRecover;

use super::PieceDownloadSession;

/// Snapshot of a torrent's chosen files, paused files, and per-file priorities.
///
/// `chosen_files` tracks `select-file` ONLY (a paused file remains chosen!).
pub(super) struct ActiveSelectionState {
    pub(super) chosen_files: Vec<bool>,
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
        let chosen_files = group
            .get_download_context()
            .map(|ctx| {
                ctx.get_file_entries()
                    .iter()
                    .map(|f| f.is_requested())
                    .collect()
            })
            .unwrap_or_default();
        Self {
            chosen_files,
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
        web_seed_tasks: &mut JoinSet<(u32, std::result::Result<Vec<u8>, String>)>,
        active_web_seed_work: &mut HashMap<u32, WorkLease<u32>>,
        extra_in_flight: &[usize],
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

        // Notify the Part 2 layout seam when `select-file` choice or a chosen
        // file's place changes; pausing/unpausing a file never marks it unwanted.
        let gid_hex = self.command.group.recover().gid().to_hex_string();
        for (idx, &now_chosen) in state.chosen_files.iter().enumerate() {
            let was_chosen = self.last_chosen_files.get(idx).copied().unwrap_or(true);
            let effective_path = context
                .get_file_entries()
                .get(idx)
                .map(|f| f.effective_path());
            let place_changed = now_chosen
                && self
                    .command
                    .multi_file_layout
                    .as_ref()
                    .and_then(|l| l.file_absolute_path(idx))
                    .is_some_and(|cur| {
                        effective_path
                            .as_deref()
                            .is_some_and(|p| !p.is_empty() && cur != std::path::Path::new(p))
                    });
            if now_chosen && (!was_chosen || place_changed) {
                let target_path = effective_path
                    .as_deref()
                    .filter(|p| !p.is_empty())
                    .map(std::path::Path::new);
                self.selection_seam
                    .make_file_wanted(idx, target_path)
                    .await?;
                if let Some(ref layout) = self.command.multi_file_layout
                    && let Some(info) = layout.get_file_info(idx)
                {
                    // Ensure pieces marked complete actually have their bytes on disk
                    // after part-file import; if not, clear and reopen them so they
                    // are fetched instead of reporting an incomplete file as done.
                    if info.length > 0 {
                        for p in info.start_piece..=info.end_piece {
                            if self.piece_picker.is_completed(p)
                                && !layout.piece_bytes_available(p).await
                            {
                                {
                                    let mut bf = self
                                        .completed_bitfield
                                        .write()
                                        .unwrap_or_else(std::sync::PoisonError::into_inner);
                                    if let Some(byte) = bf.get_mut(p as usize / 8) {
                                        *byte &= !(1 << (7 - (p % 8)));
                                    }
                                }
                                self.piece_picker.mark_incomplete(p);
                            }
                        }
                    }
                    if !was_chosen
                        && layout.is_file_healthy(idx)
                        && !self.emitted_complete_files.contains(&idx)
                    {
                        let bf = self
                            .completed_bitfield
                            .read()
                            .unwrap_or_else(std::sync::PoisonError::into_inner)
                            .clone();
                        if info.length == 0 || layout.file_completed_bytes(idx, &bf) == info.length
                        {
                            self.emitted_complete_files.insert(idx);
                            crate::engine::download_event_hooks::DownloadEventHooks::shared()
                                .fire_file_complete(gid_hex.clone(), idx);
                        }
                    }
                }
            } else if !now_chosen && was_chosen {
                self.selection_seam.make_file_unwanted(idx).await?;
                self.emitted_complete_files.remove(&idx);
            }
        }
        self.last_chosen_files = state.chosen_files;

        // Recompute allowed pieces (chosen minus paused, excluding failed-only pieces).
        let mut allowed = allowed_piece_indices_with_pause(
            &context,
            self.piece_length as u64,
            self.num_pieces,
            &state.paused_files,
        )
        .unwrap_or_else(|| (0..self.num_pieces).collect());
        if let Some(ref layout) = self.command.multi_file_layout
            && layout.first_selected_file_error().is_some()
        {
            let healthy: std::collections::HashSet<u32> =
                layout.healthy_selected_pieces().into_iter().collect();
            allowed.retain(|p| healthy.contains(p));
            if !layout.any_selected_file_healthy()
                && let Some(error) = layout.first_selected_file_error()
            {
                return Err(crate::error::Aria2Error::FileIo(error));
            }
        }
        self.piece_picker.set_allowed_pieces(&allowed);

        // Leave picker priorities untouched when no per-file priority is set (Point 10).
        if !state.file_priorities.is_empty() {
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
            self.has_custom_file_priorities = true;
        } else if self.has_custom_file_priorities {
            for idx in 0..self.num_pieces {
                self.piece_picker.set_priority(idx, 0);
            }
            self.has_custom_file_priorities = false;
        }

        // Narrowing: send real `Cancel` to peers for every disallowed in-flight piece,
        // drop it from in_flight_pieces, and reopen it in the picker.
        let mut disallowed_in_flight: Vec<u32> = self
            .in_flight_pieces
            .keys()
            .copied()
            .filter(|&piece_idx| !self.piece_picker.is_allowed(piece_idx))
            .collect();
        for &piece_idx in extra_in_flight {
            let piece_u32 = piece_idx as u32;
            if !self.piece_picker.is_allowed(piece_u32)
                && !disallowed_in_flight.contains(&piece_u32)
            {
                disallowed_in_flight.push(piece_u32);
            }
        }
        for piece_idx in disallowed_in_flight {
            self.swarm.cancel_piece(piece_idx);
            self.in_flight_pieces.remove(&piece_idx);
            self.piece_picker.mark_in_progress(piece_idx, false);
            self.piece_picker.mark_reserved(piece_idx, false);
            debug!(
                piece = piece_idx,
                "[BT] Sent Cancel and dropped in-flight piece after live narrowing"
            );
        }

        // Stop any web-seed fetch for a piece that is no longer allowed.
        let web_seed_disallowed = active_web_seed_work
            .keys()
            .any(|&piece_idx| !self.piece_picker.is_allowed(piece_idx));
        if web_seed_disallowed {
            self.abort_web_seed_tasks(web_seed_tasks, active_web_seed_work, web_seed_work_queue)?;
        }

        piece_work_queue.discard_pending();
        web_seed_work_queue.discard_pending();

        // Push updated wanted bitfield and seeder state so peers learn changed interest immediately.
        self.swarm
            .set_wanted_pieces(Arc::from(self.piece_picker.missing_pieces_bitfield()));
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
