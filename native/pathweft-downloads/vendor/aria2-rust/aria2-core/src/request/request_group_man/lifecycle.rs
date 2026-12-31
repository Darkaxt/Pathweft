//! Lifecycle transitions for request groups.

use std::collections::{HashMap, HashSet};
use std::sync::Arc;
use std::sync::atomic::Ordering;
use tracing::{debug, info, warn};

use super::{GroupId, RequestGroup, RequestGroupMan};
use crate::error::Result;
use crate::request::request_group::{DownloadStatus, HaltReason};
use crate::util::rwlock_ext::RwLockRecover;

impl RequestGroupMan {
    // ── Group Removal ───────────────────────────────────────────────────

    /// Remove a group by numeric GID from either active or reserved.
    pub fn remove_group_by_id(&self, gid: GroupId) -> Option<Arc<std::sync::RwLock<RequestGroup>>> {
        let _lifecycle = self.lifecycle_guard();
        // Try active first, then reserved.
        let removed = self
            .active
            .remove(&gid)
            .map(|(_, v)| v)
            .or_else(|| self.reserved.remove_by_gid(gid));
        if removed.is_some() {
            self.unregister_group(gid);
        }
        removed
    }

    pub fn remove_group(&self, gid: GroupId) -> Result<()> {
        let _lifecycle = self.lifecycle_guard();
        // Keep active groups in requestGroups_ and only mark them for halt;
        // RequestGroupMan removes them after their last command exits.
        if let Some(group_lock) = self.active.get(&gid).map(|entry| entry.value().clone()) {
            let group = group_lock.recover();
            group.request_halt(HaltReason::UserRequest);
            info!("Requested removal of active download task #{}", gid.value());
            return Ok(());
        }

        self.remove_reserved_group(gid)
    }

    /// Remove a reserved group while the lifecycle transition lock is held.
    fn remove_reserved_group(&self, gid: GroupId) -> Result<()> {
        let group_lock = self.reserved.find_by_gid(gid).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument(format!("GID {} not found", gid.value()))
        })?;

        // Match aria2_original's removeDownload() contract: a reserved group
        // whose dependency is unresolved cannot be removed independently.
        // Pathweft: with the metadata that only it waits for it can; an address
        // that does not answer would keep it in the list for as long as it is tried.
        if !group_lock.recover().is_dependency_resolved() && !self.remove_metadata_of(gid) {
            return Err(crate::error::Aria2Error::InvalidArgument(format!(
                "GID#{} cannot be removed now",
                gid.to_hex_string()
            )));
        }

        // A reserved group has no command to drain, so it can be removed now.
        if let Some(group_lock) = self.reserved.remove_by_gid(gid) {
            let mut group = group_lock.recover_mut();
            group.remove()?;
            self.record_stopped_result(group.create_download_result());
            self.unregister_group(gid);
            info!("Removing reserved download task #{}", gid.value());
        }
        Ok(())
    }

    /// The metadata half of a Metalink graph goes with its payload: a running
    /// one is halted, one that waits leaves the queue. False when the payload
    /// waits for something else.
    fn remove_metadata_of(&self, payload_gid: GroupId) -> bool {
        let graph = self.metalink_graph_groups(payload_gid);
        let [metadata, payload] = graph.as_slice() else {
            return false;
        };
        if payload.recover().gid() != payload_gid {
            return false;
        }
        let metadata_gid = metadata.recover().gid();
        if self.active.contains_key(&metadata_gid) {
            metadata.recover().request_halt(HaltReason::UserRequest);
        } else if self.reserved.remove_by_gid(metadata_gid).is_some() {
            metadata.recover().mark_removed();
            self.unregister_group(metadata_gid);
        }
        true
    }

    /// Request immediate removal of an active group.
    ///
    /// The engine still owns task abortion and completion accounting; this
    /// method only publishes the C++ force-halt intent on the group.
    pub fn force_remove_group(&self, gid: GroupId) -> Result<()> {
        let _lifecycle = self.lifecycle_guard();
        if let Some(group_lock) = self.active.get(&gid).map(|entry| entry.value().clone()) {
            group_lock
                .recover()
                .request_force_halt(HaltReason::UserRequest);
            info!(
                "Requested force removal of active download task #{}",
                gid.value()
            );
            return Ok(());
        }
        // Reserved groups have no in-flight task, so remove them synchronously.
        self.remove_reserved_group(gid)
    }

    /// Mark an active command as timed out while preserving finalization.
    pub fn timeout_group(&self, gid: GroupId) -> bool {
        if let Some(group_lock) = self.active.get(&gid).map(|entry| entry.value().clone()) {
            let group = group_lock.recover();
            if matches!(
                group.get_halt_reason(),
                HaltReason::UserRequest | HaltReason::ShutdownSignal
            ) {
                return false;
            }
            group.request_halt(HaltReason::Timeout);
            group.set_last_error(
                crate::request::request_group::DownloadResultCode::TimeOut,
                "Download timed out",
            );
            return true;
        }
        false
    }

    /// Handle a promoted group whose download task failed to spawn.
    ///
    /// `fill_from_reserver()` inserts the group into the active DashMap, but
    /// if no command can be created for it (e.g. an empty URI list or an
    /// unsupported scheme) there is no running task to ever demote it. This
    /// removes the group from active, records an error, and stores a stopped
    /// result so the group does not stay in the active list forever.
    ///
    /// Mirrors C++ `createInitialCommand()` failure handling which stops the
    /// group with an error.
    pub fn fail_spawned_group(&self, gid: GroupId, message: &str) -> bool {
        let _lifecycle = self.lifecycle_guard();
        if let Some((_, group)) = self.active.remove(&gid) {
            self.remove_active_order(gid);
            group.recover_mut().mark_error(message.to_string());
            let result = group.recover().create_download_result();
            self.record_stopped_result(result);
            self.unregister_group(gid);
            debug!(
                gid = gid.value(),
                "Removed failed-spawn group from active and recorded error"
            );
            true
        } else {
            warn!(gid = gid.value(), "Failed-spawn group not found in active");
            false
        }
    }

    /// Remove a reserved dependency payload that cannot ever be promoted.
    ///
    /// This is deliberately separate from `fail_spawned_group`: no command
    /// exists yet, so leaving the group in `reserved` would make it appear as
    /// waiting forever and prevent the engine from reaching an idle state.
    pub(super) fn fail_reserved_group_with_code(
        &self,
        gid: GroupId,
        code: crate::request::request_group::DownloadResultCode,
        message: String,
    ) -> bool {
        let _lifecycle = self.lifecycle_guard();
        let Some(group) = self.reserved.remove_by_gid(gid) else {
            warn!(gid = gid.value(), "Failed reserved group not found");
            return false;
        };

        group.recover().mark_error_with_code(code, message);
        self.record_stopped_result(group.recover().create_download_result());
        self.unregister_group(gid);
        info!(
            gid = gid.value(),
            "Recorded failed reserved dependency group"
        );
        true
    }

    #[cfg(feature = "bittorrent")]
    pub(super) fn fail_reserved_group(&self, gid: GroupId, message: &str) -> bool {
        self.fail_reserved_group_with_code(
            gid,
            crate::request::request_group::DownloadResultCode::BittorrentParseError,
            message.to_string(),
        )
    }

    /// Return both sides of a standard Metalink metadata/payload graph.
    ///
    /// Session restore materializes the metadata prerequisite and payload as
    /// separate Rust groups, while the persisted task identity is the
    /// metadata GID. Keep lifecycle operations on that identity coherent
    /// without treating arbitrary `belongs_to` follow children as one task.
    fn metalink_graph_groups(&self, gid: GroupId) -> Vec<Arc<std::sync::RwLock<RequestGroup>>> {
        let Some(target) = self.find_group(gid) else {
            return Vec::new();
        };

        let (metadata_gid, payload_gid) =
            if let Some(metadata_info) = target.recover().metadata_info() {
                let Some(metadata_gid) = metadata_info.gid() else {
                    return vec![Arc::clone(&target)];
                };
                let Some(metadata) = self.find_group(metadata_gid) else {
                    return vec![Arc::clone(&target)];
                };
                if metadata.recover().belongs_to_gid() != Some(gid) {
                    return vec![Arc::clone(&target)];
                }
                (metadata_gid, gid)
            } else if let Some(payload_gid) = target.recover().belongs_to_gid() {
                let Some(payload) = self.find_group(payload_gid) else {
                    return vec![Arc::clone(&target)];
                };
                let Some(metadata_gid) = payload
                    .recover()
                    .metadata_info()
                    .and_then(|info| info.gid())
                else {
                    return vec![Arc::clone(&target)];
                };
                if metadata_gid != gid {
                    return vec![Arc::clone(&target)];
                }
                (gid, payload_gid)
            } else {
                return vec![Arc::clone(&target)];
            };

        let Some(metadata) = self.find_group(metadata_gid) else {
            return vec![Arc::clone(&target)];
        };
        let Some(payload) = self.find_group(payload_gid) else {
            return vec![Arc::clone(&target)];
        };
        vec![metadata, payload]
    }

    // ── Pause/Unpause ───────────────────────────────────────────────────

    /// Pathweft DL-26: also one that is only stopped to start again; it stays paused then.
    fn can_pause(group: &RequestGroup) -> bool {
        match group.status() {
            DownloadStatus::Active | DownloadStatus::Waiting => true,
            DownloadStatus::Paused => group.is_restart_requested(),
            _ => false,
        }
    }

    pub fn pause_group(&self, gid: GroupId) -> Result<()> {
        let _lifecycle = self.lifecycle_guard();
        let group_lock = self.find_group(gid).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument(format!("GID {} not found", gid.value()))
        })?;
        let group = group_lock.recover();
        if !Self::can_pause(&group) {
            return Err(crate::error::Aria2Error::InvalidArgument(format!(
                "GID#{} cannot be paused now",
                gid.to_hex_string()
            )));
        }
        drop(group);
        self.clear_timeout_attempts(gid);
        for group_lock in self.metalink_graph_groups(gid) {
            group_lock.recover_mut().pause()?;
        }
        info!("Pausing download task #{}", gid.value());
        Ok(())
    }

    pub fn unpause_group(&self, gid: GroupId) -> Result<()> {
        let _lifecycle = self.lifecycle_guard();
        let group_lock = self.find_group(gid).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument(format!("GID {} not found", gid.value()))
        })?;
        let group = group_lock.recover();
        if !group.status().is_paused() {
            return Err(crate::error::Aria2Error::InvalidArgument(format!(
                "GID#{} cannot be unpaused now",
                gid.to_hex_string()
            )));
        }
        drop(group);
        self.clear_timeout_attempts(gid);
        for group_lock in self.metalink_graph_groups(gid) {
            group_lock.recover_mut().resume()?;
        }
        info!("Resuming download task #{}", gid.value());
        Ok(())
    }

    /// Resume a paused group only if it does not wait for a file choice.
    ///
    /// Returns `(changed, left)` under one write guard of the group:
    /// - waiting for choice -> `(false, true)`, nothing changes
    /// - paused otherwise -> resumes like `unpause_group`, `(changed, false)`
    /// - active or waiting -> `(false, false)`, nothing changes
    /// - unknown or ended -> same error as `unpause_group`
    pub fn unpause_chosen_group(&self, gid: GroupId) -> Result<(bool, bool)> {
        let _lifecycle = self.lifecycle_guard();
        let group_lock = self.find_group(gid).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument(format!("GID {} not found", gid.value()))
        })?;
        let changed = {
            let mut group = group_lock.recover_mut();
            if group.waits_for_choice() {
                return Ok((false, true));
            }
            match group.status() {
                DownloadStatus::Paused => {
                    if matches!(
                        group.get_halt_reason(),
                        HaltReason::UserRequest | HaltReason::ShutdownSignal
                    ) {
                        return Ok((false, false));
                    }
                    group.resume()?;
                    true
                }
                DownloadStatus::Active | DownloadStatus::Waiting => return Ok((false, false)),
                _ => {
                    return Err(crate::error::Aria2Error::InvalidArgument(format!(
                        "GID#{} cannot be unpaused now",
                        gid.to_hex_string()
                    )));
                }
            }
        };
        if changed {
            for related in self.metalink_graph_groups(gid) {
                let mut related = related.recover_mut();
                // The helper of a torrent goes where that goes, whatever it says itself.
                let helps = related.belongs_to_gid() == Some(gid);
                if related.gid() != gid && (helps || !related.waits_for_choice()) {
                    let _ = related.resume();
                }
            }
            info!("Resuming chosen download task #{}", gid.value());
        }
        Ok((changed, false))
    }

    pub fn force_pause_group(&self, gid: GroupId) -> Result<()> {
        let _lifecycle = self.lifecycle_guard();
        let group_lock = self.find_group(gid).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument(format!("GID {} not found", gid.value()))
        })?;
        let group = group_lock.recover();
        if !Self::can_pause(&group) {
            return Err(crate::error::Aria2Error::InvalidArgument(format!(
                "GID#{} cannot be paused now",
                gid.to_hex_string()
            )));
        }
        drop(group);
        self.clear_timeout_attempts(gid);
        for group_lock in self.metalink_graph_groups(gid) {
            group_lock.recover_mut().force_pause()?;
        }
        Ok(())
    }

    pub fn pause_all(&self) -> Vec<GroupId> {
        let _lifecycle = self.lifecycle_guard();
        let gids: Vec<_> = self.groups.iter().map(|entry| *entry.key()).collect();
        let mut visited = HashSet::with_capacity(gids.len());
        let mut paused = Vec::new();
        for gid in gids {
            for group_lock in self.metalink_graph_groups(gid) {
                let mut group = group_lock.recover_mut();
                let related_gid = group.gid();
                if visited.insert(related_gid) {
                    let was_running_or_waiting = matches!(
                        group.status(),
                        DownloadStatus::Active | DownloadStatus::Waiting
                    );
                    if group.pause().is_ok() && was_running_or_waiting {
                        paused.push(related_gid);
                    }
                }
            }
        }
        paused
    }

    pub fn force_pause_all(&self) -> Vec<GroupId> {
        let _lifecycle = self.lifecycle_guard();
        let gids: Vec<_> = self.groups.iter().map(|entry| *entry.key()).collect();
        let mut visited = HashSet::with_capacity(gids.len());
        let mut paused = Vec::new();
        for gid in gids {
            for group_lock in self.metalink_graph_groups(gid) {
                let mut group = group_lock.recover_mut();
                let related_gid = group.gid();
                if visited.insert(related_gid) {
                    let was_running_or_waiting = matches!(
                        group.status(),
                        DownloadStatus::Active | DownloadStatus::Waiting
                    );
                    if group.force_pause().is_ok() && was_running_or_waiting {
                        paused.push(related_gid);
                    }
                }
            }
        }
        paused
    }

    pub fn unpause_all(&self) -> Vec<GroupId> {
        let _lifecycle = self.lifecycle_guard();
        let gids: Vec<_> = self.groups.iter().map(|entry| *entry.key()).collect();
        let mut visited = HashSet::with_capacity(gids.len());
        let mut resumed = Vec::new();
        for gid in gids {
            let graph = self.metalink_graph_groups(gid);
            // Of a torrent and the helper that fetches its description the torrent decides.
            let waits = graph.iter().any(|group| {
                let group = group.recover();
                (graph.len() == 1 || group.belongs_to_gid().is_none()) && group.waits_for_choice()
            });
            for group_lock in graph {
                let mut group = group_lock.recover_mut();
                let related_gid = group.gid();
                if visited.insert(related_gid)
                    && group.status().is_paused()
                    && !waits
                    && !matches!(
                        group.get_halt_reason(),
                        HaltReason::UserRequest | HaltReason::ShutdownSignal
                    )
                    && group.resume().is_ok()
                {
                    resumed.push(related_gid);
                }
            }
        }
        resumed
    }

    // ── Halt ────────────────────────────────────────────────────────────

    pub fn halt_all(&self, reason: HaltReason) {
        for entry in self.groups.iter() {
            let group = entry.recover();
            group.request_halt(reason);
        }
    }

    pub fn force_halt_all(&self, reason: HaltReason) {
        if matches!(reason, HaltReason::ShutdownSignal) {
            self.force_shutdown_requested.store(true, Ordering::Release);
        }
        for entry in self.groups.iter() {
            let group = entry.recover();
            group.request_force_halt(reason);
        }
    }

    /// Whether the process was explicitly asked to force-shutdown.
    pub fn force_shutdown_requested(&self) -> bool {
        self.force_shutdown_requested.load(Ordering::Acquire)
    }

    /// Remove all groups that have not started yet.
    ///
    /// A force shutdown must not leave queued work behind while the engine is
    /// terminating. Active groups are deliberately untouched here: the engine
    /// still owns their command handles and will force-halt them through
    /// [`Self::force_halt_all`].
    pub fn force_remove_reserved(&self) -> usize {
        let _lifecycle = self.lifecycle_guard();
        let groups = self.reserved.drain();
        let removed = groups.len();
        for group_lock in groups {
            let gid = group_lock.recover().gid();
            let mut group = group_lock.recover_mut();
            let _ = group.remove();
            self.record_stopped_result(group.create_download_result());
            self.unregister_group(gid);
        }
        if removed > 0 {
            info!(removed, "Removed reserved downloads during force shutdown");
        }
        removed
    }

    // ── Option Updates ──────────────────────────────────────────────────

    /// Apply a raw option batch to a group without classifying immediate and
    /// pending changes or restarting an active task.
    ///
    /// Adapters implementing aria2's `changeOption` lifecycle should use
    /// [`Self::change_group_options`] instead.
    pub fn update_group_options(
        &self,
        gid_hex: &str,
        changes: HashMap<String, serde_json::Value>,
    ) -> std::result::Result<(), String> {
        let group = self
            .group_by_hex(gid_hex)
            .ok_or_else(|| format!("GID {} not found", gid_hex))?;

        group.recover_mut().apply_runtime_options(changes)
    }

    /// Apply task-level runtime changes with aria2-compatible
    /// immediate/pending semantics. The lifecycle transition belongs here so
    /// RPC, C API, and future adapters cannot disagree about when a change is
    /// visible or when an active command must be restarted.
    ///
    /// Pathweft DL-26: with `pathweft-restart` a running download takes every
    /// option that a waiting one takes, all of them with its next start, and
    /// that is at once: it goes back to the head of the queue and keeps its
    /// place among those that run.
    pub fn change_group_options(
        &self,
        gid_hex: &str,
        mut changes: HashMap<String, serde_json::Value>,
    ) -> std::result::Result<(), String> {
        let _lifecycle = self.lifecycle_guard();
        let group = self
            .group_by_hex(gid_hex)
            .ok_or_else(|| format!("GID {} not found", gid_hex))?;
        let mut group = group.recover_mut();
        let running = group.status().is_running();
        let moves = group.files_that_need_a_start(&changes);
        let restart = (changes.remove("pathweft-restart").is_some() || !moves.is_empty()) && running;
        let mut classified = group.classify_runtime_options(changes, running && !restart)?;
        // Others wait already: a newer value must not come before them, or the older one would win at the next start.
        let stopping = group.status().is_paused() && (!moves.is_empty() || !group.pending_options().is_empty());
        if restart || stopping {
            classified.pending.extend(classified.immediate.drain());
        }

        let selection_touched = classified.immediate.contains_key("select-file")
            || classified.immediate.contains_key("pathweft-file-pause")
            || classified.immediate.contains_key("pathweft-file-priority")
            || classified.immediate.contains_key("pathweft-file-places");
        if selection_touched && !group.takes_more_files() {
            return Err(format!("GID {gid_hex} is just finished"));
        }
        if !moves.is_empty() {
            if !group.takes_more_files() {
                return Err(format!("GID {gid_hex} is just finished"));
            }
            group.files_move_at_start(moves);
        }
        group.apply_runtime_options(classified.immediate)?;
        if selection_touched {
            let select_file = group.options().select_file.clone();
            let file_places = group.options().pathweft_file_places.clone();
            group.apply_file_places_to_context(file_places.as_deref())?;
            group.apply_select_file_to_context(select_file.as_deref())?;
            group.notify_bt_selection_changed();
        }
        let should_restart = running && !classified.pending.is_empty();
        group.set_pending_options(classified.pending);
        if should_restart {
            // Before the pause: a command that ends at once must find it.
            group.request_restart();
            group.pause().map_err(|error| error.to_string())?;
        }
        group.notify_activity_changed();
        Ok(())
    }
}
