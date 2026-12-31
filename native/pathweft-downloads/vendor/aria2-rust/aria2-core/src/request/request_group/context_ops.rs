//! DownloadContext interaction and URI lifecycle delegation methods.
//!
//! In C++ aria2, `RequestGroup` delegates URI management to `FileEntry`
//! objects via `DownloadContext`. This module implements that delegation:
//!
//! - When `DownloadContext` is set, initial URIs are transferred to the
//!   first `FileEntry`'s `remaining_uris`.
//! - URI lifecycle queries (remaining, spent, results) delegate to
//!   `FileEntry` when `DownloadContext` is available.
//! - When `DownloadContext` is not yet set, queries fall back to
//!   `RequestGroup.uris` (the initial URI list).

use std::collections::{HashMap, VecDeque};
use std::sync::Arc;

use tracing::{debug, trace};

use crate::download::DownloadContext;
use crate::download::file_entry::UriResult;
use crate::util::rwlock_ext::RwLockRecover;

const MAX_CONNECTION_CONTEXTS: usize = 32;

/// Storage accounting for URI strings retained by a request group.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct UriMemoryStats {
    /// Number of URI string values currently retained by the group/context.
    pub stored_count: usize,
    /// Sum of string lengths, excluding allocator overhead.
    pub logical_bytes: usize,
    /// Sum of `String::capacity()` values.
    pub capacity_bytes: usize,
    /// Logical bytes belonging to repeated URI values.
    pub duplicate_logical_bytes: usize,
    /// Capacity bytes belonging to repeated URI values.
    pub duplicate_capacity_bytes: usize,
}

impl super::RequestGroup {
    pub(crate) fn uri_generation(&self) -> u64 {
        self.uri_generation
            .load(std::sync::atomic::Ordering::Acquire)
    }

    pub(crate) fn uri_generation_handle(&self) -> Arc<std::sync::atomic::AtomicU64> {
        Arc::clone(&self.uri_generation)
    }

    pub(crate) fn uri_notifier(&self) -> Arc<tokio::sync::Notify> {
        Arc::clone(&self.uri_notify)
    }

    pub(super) fn notify_uri_changed(&self) {
        self.uri_generation
            .fetch_add(1, std::sync::atomic::Ordering::Release);
        self.uri_notify.notify_waiters();
        self.notify_activity_changed();
    }

    pub(crate) fn bt_selection_generation(&self) -> u64 {
        self.bt_selection_generation
            .load(std::sync::atomic::Ordering::Acquire)
    }

    pub(crate) fn bt_selection_notifier(&self) -> Arc<tokio::sync::Notify> {
        Arc::clone(&self.bt_selection_notify)
    }

    pub fn notify_bt_selection_changed(&self) {
        self.bt_selection_generation
            .fetch_add(1, std::sync::atomic::Ordering::Release);
        self.bt_selection_notify.notify_waiters();
        self.notify_activity_changed();
    }

    pub(crate) fn bt_trackers_generation(&self) -> u64 {
        self.bt_trackers_generation
            .load(std::sync::atomic::Ordering::Acquire)
    }

    pub(crate) fn bt_trackers_notifier(&self) -> Arc<tokio::sync::Notify> {
        Arc::clone(&self.bt_trackers_notify)
    }

    /// Whether a chosen file still waits for a piece; one that is paused counts only `with_paused`.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn lacks_chosen_pieces(&self, with_paused: bool) -> bool {
        let (Some(context), Some(bitfield)) = (self.get_download_context(), self.get_bt_bitfield())
        else {
            return false;
        };
        let paused = self
            .options()
            .pathweft_file_pause
            .as_deref()
            .filter(|_| !with_paused)
            .and_then(|list| super::file_selection::parse_index_list(list).ok())
            .unwrap_or_default();
        let pieces = self.get_bt_num_pieces();
        let missing = |&piece: &u32| {
            bitfield
                .get(piece as usize / 8)
                .is_none_or(|byte| byte & (0x80 >> (piece % 8)) == 0)
        };
        match crate::engine::bittorrent::piece::selector::allowed_piece_indices_with_pause(
            &context,
            u64::from(self.get_bt_piece_length()),
            pieces,
            &paused,
        ) {
            Some(chosen) => chosen.iter().any(missing),
            None => (0..pieces).any(|piece| missing(&piece)),
        }
    }

    /// The torrent ends now: a file that is wanted from here on makes a new download. `false` when one was added in the last
    /// moment and still has to be fetched. Taking `&mut` keeps every join out between the look and the mark.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn close_bt_choice(&mut self) -> bool {
        let closed = !self.lacks_chosen_pieces(true);
        self.bt_choice_closed = closed;
        closed
    }

    /// Whether the choice of files of this torrent can still grow.
    pub(crate) fn takes_more_files(&self) -> bool {
        !self.bt_choice_closed
            && !matches!(
                self.status(),
                super::DownloadStatus::Complete
                    | super::DownloadStatus::Error(_)
                    | super::DownloadStatus::Removed
            )
    }

    /// Trackers of others that named this torrent. A private one asks only its own.
    pub fn bt_extra_trackers(&self) -> Vec<String> {
        if self.is_private_torrent() {
            return Vec::new();
        }
        self.bt_extra_trackers.recover().clone()
    }

    /// Append non-duplicate trackers to a torrent/magnet group, merge them into
    /// persisted `bt_metadata_data` if already present, and wake live announcers.
    pub fn append_bt_trackers(&self, trackers: &[String]) -> Vec<String> {
        let mut added = Vec::new();
        if self.is_private_torrent() {
            return added;
        }
        {
            let mut list = self.bt_extra_trackers.recover_mut();
            for tracker in trackers {
                let trimmed = tracker.trim();
                if !trimmed.is_empty() && !list.iter().any(|existing| existing == trimmed) {
                    list.push(trimmed.to_string());
                    added.push(trimmed.to_string());
                }
            }
        }
        if !added.is_empty() {
            #[cfg(feature = "bittorrent")]
            if let Some(data) = self.bt_metadata_data()
                && let Ok(Some(updated)) =
                    aria2_protocol::bittorrent::torrent::metainfo::add_trackers(
                        data.as_slice(),
                        &added,
                    )
            {
                self.set_bt_metadata_data(updated);
            }
            self.bt_trackers_generation
                .fetch_add(1, std::sync::atomic::Ordering::Release);
            self.bt_trackers_notify.notify_waiters();
            self.notify_activity_changed();
        }
        added
    }

    pub(crate) fn bt_metadata_notifier(&self) -> Arc<tokio::sync::Notify> {
        Arc::clone(&self.bt_metadata_notify)
    }

    pub fn notify_bt_metadata_arrived(&self) {
        self.bt_metadata_notify.notify_waiters();
        self.notify_activity_changed();
    }

    /// Apply `pathweft-file-places` directly to the live `DownloadContext`
    /// without cloning it, and clear any previous per-file write errors.
    pub fn apply_file_places_to_context(&self, places: Option<&str>) -> Result<(), String> {
        let Some(places) = places.map(str::trim).filter(|s| !s.is_empty()) else {
            return Ok(());
        };
        let parsed = crate::config::parse_file_places(places)?;
        if let Some(context) = self.get_download_context() {
            let entries = context.get_file_entries();
            for (one_based, abs_path) in parsed {
                if let Some(entry) = entries.get(one_based - 1) {
                    if one_based == 1 {
                        // The answers name the first file by this path, taken at the start.
                        self.set_resolved_output_path(abs_path.clone());
                    }
                    let old = entry.effective_path();
                    if std::path::Path::new(&old) != std::path::Path::new(&abs_path) {
                        self.forget_asked_path(one_based - 1);
                    }
                    self.note_new_place(one_based - 1, old, &abs_path);
                    entry.set_path_live(abs_path);
                }
            }
        }
        self.clear_bt_file_errors();
        Ok(())
    }

    /// Measure URI duplication across the group's fallback list and its
    /// download-context URI lifecycle lists. This is diagnostic only and
    /// does not change URI ownership or ordering.
    pub fn uri_memory_stats(&self) -> UriMemoryStats {
        let mut stats = UriMemoryStats::default();
        let mut seen: HashMap<String, usize> = HashMap::new();

        let mut account = |uri: &str, capacity: usize| {
            stats.stored_count += 1;
            stats.logical_bytes += uri.len();
            stats.capacity_bytes += capacity;
            if seen.insert(uri.to_owned(), uri.len()).is_some() {
                stats.duplicate_logical_bytes += uri.len();
                stats.duplicate_capacity_bytes += capacity;
            }
        };

        for uri in &self.uris {
            account(uri, uri.len());
        }

        if let Some(ctx) = self.download_context.recover().as_ref() {
            for entry in ctx.get_file_entries() {
                entry.visit_uri_storage(&mut account);
            }
        }

        stats
    }

    // ── DownloadContext Accessors ────────────────────────────────────────

    /// Get a shared reference to the `DownloadContext`, if set.
    ///
    /// Returns `None` if the download context has not been initialized yet
    /// (e.g. before torrent metadata is parsed for BT downloads).
    pub fn get_download_context(&self) -> Option<Arc<DownloadContext>> {
        self.download_context.recover().clone()
    }

    /// Mark the owned download context as whole-file checksum verified.
    pub fn set_checksum_verified(&self, verified: bool) {
        if let Some(ctx) = self.download_context.recover().as_ref() {
            ctx.set_checksum_verified(verified);
        }
    }

    /// Set the `DownloadContext` for this download and transfer initial URIs.
    ///
    /// When `DownloadContext` is set for the first time, the URIs from
    /// `RequestGroup.uris` are transferred to the first `FileEntry`'s
    /// `remaining_uris`. This mirrors the C++ flow where `RequestGroup`
    /// creates `DownloadContext` with URIs already in `FileEntry`.
    ///
    /// If the `DownloadContext` already has file entries with URIs (e.g.
    /// for BT downloads), the transfer is skipped to avoid duplication.
    ///
    /// # URI Transfer Logic
    ///
    /// In C++ aria2, URIs are added to `FileEntry` during the construction
    /// of `DownloadContext`. In Rust, `DownloadContext` may be created
    /// independently (e.g. by `BtDownloadCommand` after parsing torrent
    /// metadata), so we transfer URIs lazily at the point of attachment.
    pub fn set_download_context(&self, mut ctx: Arc<DownloadContext>) {
        let torrent = ctx
            .get_attribute(crate::download::ContextAttributeType::BitTorrent)
            .and_then(|value| value.downcast_ref::<crate::download::TorrentAttribute>());
        if torrent.is_some_and(|torrent| torrent.private_torrent) {
            self.note_private();
        }
        #[cfg(feature = "bittorrent")]
        if let Some(torrent) = torrent {
            self.note_web_seeds(&torrent.url_list);
        }
        let is_torrent = torrent.is_some();
        if let Some(stats) = self.global_net_stat() {
            ctx.set_global_net_stat(stats);
        }
        let mut guard = self.download_context.recover_mut();

        // Transfer initial URIs to the first FileEntry's remaining_uris.
        // This mirrors C++ where RequestGroup constructor adds URIs to FileEntry.
        // We only do this if the first FileEntry has no remaining URIs yet
        // (i.e. this is a fresh context, not one loaded from torrent metadata).
        //
        // We use Arc::get_mut which requires exclusive ownership of the Arc.
        // Since we just received this Arc and it hasn't been stored yet, we
        // should have the only reference. If Arc::get_mut fails (shouldn't
        // happen here), we skip the URI transfer — the context is still
        // stored correctly.
        if let Some(ctx_ref) = Arc::get_mut(&mut ctx) {
            let first_fe = match ctx_ref.get_file_entries_mut().first_mut() {
                Some(fe) => fe,
                None => {
                    debug!(
                        gid = self.gid.value(),
                        "DownloadContext has no file entries, cannot transfer URIs"
                    );
                    *guard = Some(ctx);
                    return;
                }
            };

            // Only transfer if the FileEntry doesn't already have URIs
            // (BT downloads have URIs from torrent metadata, HTTP don't).
            if first_fe.remaining_uris().is_empty() && !self.uris.is_empty() {
                trace!(
                    gid = self.gid.value(),
                    uri_count = self.uris.len(),
                    "Transferring initial URIs to FileEntry"
                );
                // Pathweft (#844): the web seeds of a torrent are at its files already. In a list of an older version its
                // trackers are among its addresses too, and none of them gives a file.
                let gives_no_file = |uri: &str| {
                    is_torrent
                        && uri.split_once("://").is_some_and(|(scheme, _)| {
                            ["http", "https", "udp", "ws", "wss"]
                                .iter()
                                .any(|web| scheme.eq_ignore_ascii_case(web))
                        })
                };
                for uri in self.uris.iter().filter(|uri| !gives_no_file(uri)) {
                    first_fe.add_uri(uri);
                }
            }
        }

        #[cfg(feature = "bittorrent")]
        if is_torrent {
            self.apply_changed_files(&ctx);
        }
        *guard = Some(ctx);
    }

    /// Apply `select-file` directly to the live `DownloadContext` without cloning it.
    pub fn apply_select_file_to_context(&self, select_file: Option<&str>) -> Result<(), String> {
        let Some(context) = self.get_download_context() else {
            return Ok(());
        };
        let trimmed = select_file.map(str::trim).filter(|s| !s.is_empty());
        let ranges = match trimmed {
            None => Vec::new(),
            Some(spec) => {
                let max_index = i64::try_from(usize::MAX).unwrap_or(i64::MAX);
                crate::config::parse_integer_segments(spec, 1, max_index)?
                    .into_iter()
                    .map(|range| {
                        let start = usize::try_from(*range.start()).map_err(|_| {
                            "select-file index does not fit the current platform".to_string()
                        })?;
                        let end = usize::try_from(*range.end()).map_err(|_| {
                            "select-file index does not fit the current platform".to_string()
                        })?;
                        Ok(start..=end)
                    })
                    .collect::<Result<Vec<_>, String>>()?
            }
        };
        let was: Vec<bool> =
            context.get_file_entries().iter().map(|file| file.is_requested()).collect();
        context.apply_file_filter_ranges(&ranges);
        let changed = || {
            let now = context.get_file_entries().iter().zip(&was).enumerate();
            now.filter(|(_, (file, was))| file.is_requested() != **was)
        };
        let new = changed().filter(|(_, (file, _))| file.is_requested());
        self.note_chosen(new.map(|(index, _)| index));
        let left = changed().filter(|(_, (file, _))| !file.is_requested());
        self.leave_files(left.map(|(index, (file, _))| (index, file.effective_path())));
        Ok(())
    }

    // ── URI Lifecycle Delegation ────────────────────────────────────────
    // These methods delegate to FileEntry via DownloadContext when available,
    // falling back to the initial URI list when context is not yet set.

    /// Return the remaining (not-yet-dispatched) URIs.
    ///
    /// Delegates to `FileEntry::remaining_uris()` when `DownloadContext`
    /// is set; otherwise returns a snapshot of the initial URI list.
    /// Mirrors C++ `RequestGroup::getRemainingUris()` which iterates
    /// file entries in the download context.
    pub fn get_remaining_uris(&self) -> Vec<String> {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            let entries = ctx.get_file_entries();
            let mut uris = Vec::new();
            for fe in entries {
                if fe.is_requested() {
                    uris.extend(fe.remaining_uris().iter().cloned());
                }
            }
            uris
        } else {
            // Fallback: return initial URIs (none have been dispatched yet)
            self.uris.iter().map(|uri| uri.to_string()).collect()
        }
    }

    /// Return the spent (already-dispatched) URIs.
    ///
    /// Delegates to `FileEntry::spent_uris()` when `DownloadContext`
    /// is set; otherwise returns empty (no URIs have been dispatched).
    /// Mirrors C++ `RequestGroup::getSpentUris()`.
    pub fn get_spent_uris(&self) -> Vec<String> {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            let entries = ctx.get_file_entries();
            let mut uris = Vec::new();
            for fe in entries {
                if fe.is_requested() {
                    uris.extend(fe.spent_uris().iter().cloned());
                }
            }
            uris
        } else {
            Vec::new()
        }
    }

    /// Return all URIs (spent + remaining) across all requested file entries.
    ///
    /// This is an internal aggregate used by lifecycle/session accounting. The
    /// upstream-compatible RPC `getUris` projection intentionally reads only
    /// the first `FileEntry`.
    pub fn get_all_uris(&self) -> Vec<String> {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            let entries = ctx.get_file_entries();
            let mut uris = Vec::new();
            for fe in entries {
                if fe.is_requested() {
                    uris.extend(fe.uris());
                }
            }
            uris
        } else {
            self.uris.iter().map(|uri| uri.to_string()).collect()
        }
    }

    /// Return a snapshot of all URI entries and their current lifecycle state.
    pub fn uri_entries(&self) -> Vec<super::UriEntry> {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            ctx.get_file_entries()
                .iter()
                .filter(|fe| fe.is_requested())
                .flat_map(|fe| {
                    let (remaining, spent, _) = fe.uri_state_snapshot();
                    let uris = spent
                        .iter()
                        .chain(remaining.iter())
                        .cloned()
                        .collect::<Vec<_>>();
                    uris.into_iter().map(move |uri| {
                        let status = if remaining.iter().any(|value| value == &uri) {
                            "waiting"
                        } else if spent.iter().any(|value| value == &uri) {
                            "used"
                        } else {
                            "spent"
                        };
                        super::UriEntry {
                            uri,
                            status: status.to_string(),
                        }
                    })
                })
                .collect()
        } else {
            self.uris
                .iter()
                .map(|uri| uri.to_string())
                .map(|uri| super::UriEntry {
                    uri,
                    status: "waiting".to_string(),
                })
                .collect()
        }
    }

    /// Remove the requested URIs and add new URIs to the first requested file entry.
    ///
    /// When `position` is present, additions are inserted at that zero-based
    /// position in the same order as the input. This mirrors aria2's optional
    /// `changeUri` position argument; deletion happens before insertion.
    pub fn change_uris(
        &mut self,
        file_index: usize,
        del_uris: &[String],
        add_uris: &[String],
        position: Option<usize>,
    ) -> crate::error::Result<(usize, usize)> {
        let file_index = file_index.checked_sub(1).ok_or_else(|| {
            crate::error::Aria2Error::InvalidArgument("file index must be at least 1".to_string())
        })?;
        let guard = self.download_context.recover();
        if let Some(ctx) = guard.as_ref() {
            let entry = ctx.get_file_entries().get(file_index).ok_or_else(|| {
                crate::error::Aria2Error::InvalidArgument("fileIndex is out of range".to_string())
            })?;
            let (deleted, added) = entry.change_uris_shared(del_uris, add_uris, position);
            if deleted > 0 || added > 0 {
                #[cfg(feature = "bittorrent")]
                if ctx.get_attribute(crate::download::ContextAttributeType::BitTorrent).is_some() {
                    self.note_changed_file(file_index, entry);
                }
                self.notify_uri_changed();
            } else {
                self.notify_activity_changed();
            }
            return Ok((deleted, added));
        }

        let mut deleted = 0;
        if file_index != 0 {
            return Err(crate::error::Aria2Error::InvalidArgument(
                "file index is unavailable before download context initialization".to_string(),
            ));
        }
        self.uris.retain(|uri| {
            if del_uris
                .iter()
                .any(|deleted_uri| deleted_uri == uri.as_ref())
            {
                deleted += 1;
                false
            } else {
                true
            }
        });
        let added = match position {
            Some(mut position) => {
                let mut added = 0;
                for uri in add_uris {
                    if url::Url::parse(uri).is_err() {
                        continue;
                    }
                    let insert_position = position.min(self.uris.len());
                    self.uris
                        .insert(insert_position, uri.clone().into_boxed_str());
                    position = position.saturating_add(1);
                    added += 1;
                }
                added
            }
            None => add_uris
                .iter()
                .filter(|uri| url::Url::parse(uri).is_ok())
                .map(|uri| {
                    self.uris.push(uri.clone().into_boxed_str());
                    1
                })
                .sum(),
        };
        if deleted > 0 || added > 0 {
            self.notify_uri_changed();
        } else {
            self.notify_activity_changed();
        }
        Ok((deleted, added))
    }

    /// Return URI attempt results across all requested file entries.
    ///
    /// Delegates to `FileEntry::uri_results()` when `DownloadContext`
    /// is set. Mirrors C++ `RequestGroup::getUriResults()`.
    pub fn get_uri_results(&self) -> VecDeque<UriResult> {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            let entries = ctx.get_file_entries();
            let mut results = VecDeque::new();
            for fe in entries {
                if fe.is_requested() {
                    results.extend(fe.uri_results().iter().cloned());
                }
            }
            results
        } else {
            VecDeque::new()
        }
    }

    /// Add a URI result record for the first requested file entry.
    ///
    /// Mirrors C++ `FileEntry::addURIResult()`. Called by download commands
    /// when a URI attempt completes (success or failure).
    /// Publish a real protocol connection for timeout/error handling.
    pub fn set_connection_context(&self, context: crate::network::ConnectionContext) {
        if let Ok(mut contexts) = self.connection_contexts.write() {
            if let Some(index) = contexts.iter().position(|existing| existing == &context) {
                contexts.remove(index);
            }
            if contexts.len() >= MAX_CONNECTION_CONTEXTS {
                contexts.remove(0);
            }
            contexts.push(context);
        }
    }

    /// Clear connection snapshots before a new command generation starts.
    pub fn clear_connection_contexts(&self) {
        if let Ok(mut contexts) = self.connection_contexts.write() {
            contexts.clear();
        }
    }

    /// Read all real protocol connections observed by this group.
    pub fn connection_contexts(&self) -> Vec<crate::network::ConnectionContext> {
        self.connection_contexts
            .read()
            .map(|contexts| contexts.clone())
            .unwrap_or_default()
    }

    /// Return the most recently observed peer for timeout attribution.
    ///
    /// The history remains available for diagnostics, but a timeout belongs
    /// to the latest active connection rather than every peer seen by a
    /// concurrent or mirror-aware command generation.
    pub fn latest_connection_context(&self) -> Option<crate::network::ConnectionContext> {
        self.connection_contexts
            .read()
            .ok()
            .and_then(|contexts| contexts.last().cloned())
    }

    pub fn add_uri_result(&self, uri: String, result_code: u16) {
        let mut guard = self.download_context.recover_mut();
        if let Some(ref mut ctx) = *guard
            && let Some(ctx_inner) = Arc::get_mut(ctx)
            && let Some(fe) = ctx_inner
                .get_file_entries_mut()
                .iter_mut()
                .find(|fe| fe.is_requested())
        {
            fe.add_uri_result(uri, result_code);
        }
        // If no DownloadContext yet, the result is lost. This is acceptable
        // because URI results are only meaningful after a download attempt.
    }

    /// Reuse spent URIs that have not produced errors.
    ///
    /// Delegates to `FileEntry::reuse_uri()` for the first requested file
    /// entry. Called when all remaining URIs have been exhausted.
    /// Mirrors C++ `FileEntry::reuseUri()`.
    pub fn reuse_uri(&self, ignore_hosts: &[String]) {
        let mut guard = self.download_context.recover_mut();
        if let Some(ref mut ctx) = *guard
            && let Some(ctx_inner) = Arc::get_mut(ctx)
            && let Some(fe) = ctx_inner
                .get_file_entries_mut()
                .iter_mut()
                .find(|fe| fe.is_requested())
        {
            fe.reuse_uri(ignore_hosts);
        }
    }

    /// Check whether any requested file entry has remaining URIs.
    ///
    /// Mirrors C++ `isUriSuppliedForRequestedFileEntry()`. Returns `true`
    /// if at least one requested file entry has URIs that haven't been tried.
    pub fn has_remaining_uris(&self) -> bool {
        let guard = self.download_context.recover();
        if let Some(ref ctx) = *guard {
            ctx.get_file_entries()
                .iter()
                .any(|fe| fe.is_requested() && !fe.remaining_uris().is_empty())
        } else {
            !self.uris.is_empty()
        }
    }

    /// Add a redirect URI to the first requested file entry's remaining URIs.
    ///
    /// Matches C++ aria2 behavior where `HttpSkipResponseCommand` adds
    /// redirect target URIs to the `FileEntry`'s URI pool so they can be
    /// used for future download attempts (e.g. when the original URI fails
    /// but the redirect target succeeded before).
    ///
    /// If no `DownloadContext` is set yet, the URI is appended to the
    /// group's initial URI list instead.
    pub fn add_redirect_uri(&mut self, uri: &str) {
        let mut guard = self.download_context.recover_mut();
        if let Some(ref mut ctx) = *guard {
            // Try to get exclusive mutable access to the inner DownloadContext.
            // Arc::get_mut succeeds only when we hold the sole Arc reference,
            // which is typical during download execution.
            if let Some(ctx_inner) = Arc::get_mut(ctx)
                && let Some(fe) = ctx_inner
                    .get_file_entries_mut()
                    .iter_mut()
                    .find(|fe| fe.is_requested())
            {
                if fe.add_uri(uri) {
                    trace!("Added redirect URI to FileEntry: {}", uri);
                }
                return;
            }
            // If Arc is shared (rare during download), fall back to the
            // initial URI list. The URI will be available for the next
            // download attempt via reuse_uri().
            drop(guard);
            self.uris.push(uri.to_owned().into_boxed_str());
            trace!(
                "Added redirect URI to initial URI list (shared Arc): {}",
                uri
            );
        } else {
            drop(guard);
            self.uris.push(uri.to_owned().into_boxed_str());
            trace!(
                "Added redirect URI to initial URI list (no context): {}",
                uri
            );
        }
    }
}
