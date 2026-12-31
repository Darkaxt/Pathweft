//! Live file selection, per-file pause, and per-file priority updates (TORR-02, TORR-06).

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::path::Path;
use std::sync::Arc;

use tokio::task::JoinSet;
use tracing::{debug, info};

use crate::engine::bittorrent::piece::selector::{
    BtPieceSelector, allowed_piece_indices_with_pause, piece_priorities_from_files,
};
use crate::engine::work_scheduler::{WorkLease, WorkScheduler};
use crate::engine::bittorrent::torrent::file_layout::{FileInfo, MultiFileLayout};
use crate::error::Result;
use crate::request::request_group::file_selection::{
    FilePriority, parse_file_priorities, parse_index_list,
};
use crate::util::rwlock_ext::RwLockRecover;

use super::PieceDownloadSession;
use super::super::super::new_places::NewPlace;
use super::wait::SeenChanges;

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

/// The work of the loop that a changed choice reaches into.
pub(super) struct PieceQueues<'a> {
    pub(super) pieces: &'a mut WorkScheduler<u32>,
    pub(super) web_seeds: &'a mut WorkScheduler<u32>,
    pub(super) web_seed_tasks: &'a mut JoinSet<(u32, std::result::Result<Vec<u8>, String>)>,
    pub(super) active_web_seeds: &'a mut HashMap<u32, WorkLease<u32>>,
}

impl PieceQueues<'_> {
    pub(super) fn again(&mut self) -> PieceQueues<'_> {
        PieceQueues {
            pieces: self.pieces,
            web_seeds: self.web_seeds,
            web_seed_tasks: self.web_seed_tasks,
            active_web_seeds: self.active_web_seeds,
        }
    }
}

impl PieceDownloadSession<'_> {
    /// Take over what a caller changed since `seen`. `being_fetched` are the pieces of the running transfer.
    pub(super) async fn apply_live_changes(
        &mut self,
        seen: &mut SeenChanges,
        queues: PieceQueues<'_>,
        being_fetched: &[usize],
    ) -> Result<()> {
        let now = SeenChanges::now(&self.command.group);
        let before = std::mem::replace(seen, now);
        if before.trackers != now.trackers {
            let extra = self.command.group.recover().bt_extra_trackers();
            if let Some(actor) = self.command.tracker_actor.as_ref() {
                actor.add_trackers(extra).await;
            }
        }
        if before.selection != now.selection {
            self.apply_live_selection_update(queues, being_fetched)
                .await?;
            // Everything is written by this loop, so nothing is under way by the old layout.
            self.command.group.recover().layout_has(now.selection);
        }
        Ok(())
    }

    /// #937: what is there of a file goes with it to its new place.
    async fn bring_file(&self, index: usize, target: Option<&std::path::Path>) {
        if let Some(layout) = &self.command.multi_file_layout
            && let (Some(from), Some(to)) = (layout.file_absolute_path(index), target)
        {
            let bits = self
                .completed_bitfield
                .read()
                .unwrap_or_else(std::sync::PoisonError::into_inner)
                .clone();
            super::super::super::moved_files::bring_along(layout, index, from, to.into(), &bits)
                .await;
        }
    }

    /// Puts a chosen file at its place, which is settled first when it is a new one (#971). False when another file stays there.
    async fn put_file(
        &mut self,
        index: usize,
        target: Option<&Path>,
        being_fetched: &[usize],
        web_seeds: &HashMap<u32, WorkLease<u32>>,
    ) -> Result<bool> {
        let place = self.command.multi_file_layout.as_ref().and_then(|layout| {
            let asked = target.map(Path::to_path_buf).or_else(|| layout.file_absolute_path(index))?;
            Some(NewPlace { index, asked, length: layout.get_file_info(index)?.length })
        });
        let bits = self.completed_bitfield.recover().clone();
        let mut new = None;
        if let Some(file) = place
            // It may have been replaced while nobody had chosen it.
            && !self.command.is_still_own(&file, Some(&self.piece_manager), &bits).await?
        {
            new = Some(file);
        }
        let Some(new) = new else {
            {
                let group = self.command.group.recover();
                group.allow_file(index);
                group.hold_place(index);
            }
            self.bring_file(index, target).await;
            self.selection_seam.make_file_wanted(index, target).await?;
            return Ok(true);
        };
        let settled = match self.command.settle(&new, Some(&self.piece_manager), &bits).await? {
            Ok(settled) => settled,
            Err(error) => {
                // The layout keeps the old place, so nothing goes to the new one.
                if let Some(layout) = &self.command.multi_file_layout {
                    let _ = layout.set_file_selected_live(index, true);
                }
                self.command.group.recover().lose_place(index, &new.asked);
                self.command.group.recover().refuse_file(index, error);
                return Ok(false);
            }
        };
        self.command.group.recover_mut().file_is_at(index, &new.asked, &settled.path, settled.own, settled.right);
        // Blocks of pieces that are not whole do not go along: with them the pieces would be wrong.
        if let Some(file) = self.command.multi_file_layout.as_ref().and_then(|layout| layout.get_file_info(index)) {
            let pieces = file.start_piece..=file.end_piece;
            self.in_flight_pieces.retain(|piece, _| !pieces.contains(piece) || being_fetched.contains(&(*piece as usize)));
        }
        if settled.right && let Some(layout) = self.command.multi_file_layout.clone() {
            layout.adopt_file(index, settled.path);
            self.take_pieces_of(&layout, index, being_fetched, web_seeds).await;
        } else {
            // What lies at the place that was asked for is not of this file.
            let layout = self.command.multi_file_layout.as_ref();
            if layout.and_then(|layout| layout.file_absolute_path(index)).is_some_and(|from| from != new.asked) {
                self.bring_file(index, Some(&settled.path)).await;
            }
            self.selection_seam.make_file_wanted(index, Some(&settled.path)).await?;
        }
        Ok(true)
    }

    /// All pieces of this file have just been found right on the disk. One that is on its way comes as usual.
    async fn take_pieces_of(
        &mut self,
        layout: &MultiFileLayout,
        index: usize,
        being_fetched: &[usize],
        web_seeds: &HashMap<u32, WorkLease<u32>>,
    ) {
        let Some(file) = layout.get_file_info(index).filter(|file| file.length > 0) else { return };
        for piece in file.start_piece..=file.end_piece {
            if self.piece_picker.is_completed(piece)
                || self.in_flight_pieces.contains_key(&piece)
                || being_fetched.contains(&(piece as usize))
                || web_seeds.contains_key(&piece)
            {
                continue;
            }
            self.piece_manager.mark_piece_complete(piece);
            self.piece_picker.mark_completed(piece);
            super::super::super::checkpoint::mark_piece_completed(&self.completed_bitfield, piece);
            self.command.completed_bytes += layout.content_bytes_in_piece(piece);
            self.command.progress.set_completed_length(self.command.completed_bytes);
            // The saved state gets them with the next piece only.
            self.command.group.recover().check_files_at_start();
            self.swarm.broadcast_have(piece).await;
        }
    }

    /// Hashes the pieces of a file that has just been put at its place. Those that are not right there are fetched again.
    async fn reopen_wrong_pieces(&mut self, layout: &MultiFileLayout, file: &FileInfo) -> Result<()> {
        if file.length == 0 {
            return Ok(());
        }
        for piece in file.start_piece..=file.end_piece {
            if !self.piece_picker.is_completed(piece)
                || super::super::super::start_check::piece_is_right(
                    &self.piece_manager,
                    layout,
                    piece,
                )
                .await?
            {
                continue;
            }
            if let Some(byte) = self
                .completed_bitfield
                .write()
                .unwrap_or_else(std::sync::PoisonError::into_inner)
                .get_mut(piece as usize / 8)
            {
                *byte &= !(0x80 >> (piece % 8));
            }
            self.piece_picker.mark_incomplete(piece);
            let left = self.command.completed_bytes;
            self.command.completed_bytes = left.saturating_sub(layout.content_bytes_in_piece(piece));
            self.command.progress.set_completed_length(self.command.completed_bytes);
            // The saved state may still have the piece if this ends before the next save.
            self.command.group.recover().check_files_at_start();
        }
        Ok(())
    }

    /// Apply a live change to `select-file`, `pathweft-file-pause`, or `pathweft-file-priority`
    /// without stopping the download, dropping peers, or re-fetching completed pieces.
    async fn apply_live_selection_update(
        &mut self,
        queues: PieceQueues<'_>,
        being_fetched: &[usize],
    ) -> Result<()> {
        let (state, context, unplaced) = {
            let group = self.command.group.recover();
            (
                ActiveSelectionState::from_group(&group),
                group.get_download_context(),
                group.unplaced_files(),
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
            if now_chosen && was_chosen {
                // It was not let go, or chosen again before this look: it never left the hands of this loop.
                self.command.group.recover().hold_place(idx);
            }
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
            if now_chosen && (!was_chosen || place_changed || unplaced.contains_key(&idx)) {
                let target_path = effective_path
                    .as_deref()
                    .filter(|p| !p.is_empty())
                    .map(std::path::Path::new);
                if !self.put_file(idx, target_path, being_fetched, queues.active_web_seeds).await? {
                    continue;
                }
                if let Some(ref layout) = self.command.multi_file_layout
                    && let Some(info) = layout.get_file_info(idx)
                {
                    let layout = layout.clone();
                    let info = info.clone();
                    if layout.is_file_healthy(idx) {
                        self.reopen_wrong_pieces(&layout, &info).await?;
                        if let Some(path) = layout.file_absolute_path(idx) {
                            self.command.group.recover().file_is_placed(idx, &path);
                        }
                    }
                    if layout.is_file_healthy(idx) {
                        let bf = self
                            .completed_bitfield
                            .read()
                            .unwrap_or_else(std::sync::PoisonError::into_inner)
                            .clone();
                        if (info.length == 0 || layout.file_completed_bytes(idx, &bf) == info.length)
                            && self.command.group.recover().note_told(idx)
                        {
                            crate::engine::download_event_hooks::DownloadEventHooks::shared()
                                .fire_file_complete(gid_hex.clone(), idx);
                        }
                    }
                }
            } else if !now_chosen && was_chosen {
                self.selection_seam.make_file_unwanted(idx).await?;
                let group = self.command.group.recover();
                group.forget_told(idx);
                if let Some(path) =
                    self.command.multi_file_layout.as_ref().and_then(|layout| layout.file_absolute_path(idx))
                {
                    group.rest_place(idx, &path, true);
                }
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
            self.piece_picker.set_file_priorities(priorities);
        } else {
            self.piece_picker.set_file_priorities(Vec::new());
        }

        // Blocks that are here already stay noted, for when the file is wanted again.
        let mut unwanted = self
            .in_flight_pieces
            .keys()
            .copied()
            .collect::<BTreeSet<_>>();
        unwanted.extend(being_fetched.iter().map(|&piece| piece as u32));
        unwanted.retain(|&piece| !self.piece_picker.is_allowed(piece));
        for piece_idx in unwanted {
            self.swarm.cancel_piece(piece_idx);
            self.piece_picker.mark_in_progress(piece_idx, false);
            self.piece_picker.mark_reserved(piece_idx, false);
            debug!(
                piece = piece_idx,
                "[BT] Cancelled a piece that no chosen file wants any more"
            );
        }

        // Stop any web-seed fetch for a piece that is no longer allowed.
        if queues
            .active_web_seeds
            .keys()
            .any(|&piece_idx| !self.piece_picker.is_allowed(piece_idx))
        {
            self.abort_web_seed_tasks(
                queues.web_seed_tasks,
                queues.active_web_seeds,
                queues.web_seeds,
            )?;
        }
        queues.pieces.discard_pending();
        queues.web_seeds.discard_pending();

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
