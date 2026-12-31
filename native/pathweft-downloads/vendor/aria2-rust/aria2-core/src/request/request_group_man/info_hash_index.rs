//! Info-hash index and torrent joining for `RequestGroupMan` (TORR-01, TORR-02, TORR-03).

use std::collections::HashMap;
use std::sync::Arc;
use std::sync::atomic::Ordering;

use tracing::{debug, info};

use super::RequestGroupMan;
#[cfg(feature = "bittorrent")]
use super::ended_torrent::Again;
use crate::error::Result;
use crate::request::request_group::file_selection::{
    MergedSelection, merge_select_file, parse_index_list,
};
use crate::request::request_group::{DownloadOptions, GroupId, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

/// Canonical BitTorrent info-hash key (v1 SHA-1 or v2 SHA-256).
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub enum InfoHashKey {
    V1([u8; 20]),
    V2([u8; 32]),
}

impl InfoHashKey {
    /// Lowercase hex representation (40 chars for v1, 64 chars for v2).
    pub fn to_hex(&self) -> String {
        let bytes: &[u8] = match self {
            Self::V1(b) => b,
            Self::V2(b) => b,
        };
        let mut out = String::with_capacity(bytes.len() * 2);
        for b in bytes {
            use std::fmt::Write;
            let _ = write!(&mut out, "{b:02x}");
        }
        out
    }
}

#[cfg(test)]
thread_local! {
    static BT_METADATA_PARSE_COUNT: std::cell::Cell<usize> = const { std::cell::Cell::new(0) };
}

#[cfg(test)]
pub(crate) fn bt_metadata_parse_count() -> usize {
    BT_METADATA_PARSE_COUNT.with(|c| c.get())
}

/// Parse canonical v1/v2 info-hash keys and the legacy `TorrentMeta::info_hash` hex
/// from raw bencoded `.torrent` bytes (counted per thread in test builds).
#[cfg(feature = "bittorrent")]
pub(crate) fn parse_info_hashes_from_metadata_bytes(
    bytes: &[u8],
) -> Option<(Vec<InfoHashKey>, String)> {
    #[cfg(test)]
    BT_METADATA_PARSE_COUNT.with(|c| c.set(c.get() + 1));
    aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(bytes)
        .ok()
        .map(|meta| {
            let keys = info_hashes_from_meta(&meta);
            let status_hex = meta.info_hash.as_hex().to_ascii_lowercase();
            (keys, status_hex)
        })
}

/// Metadata carried by an incoming torrent or magnet that may join an existing download.
#[derive(Debug, Clone, Default)]
pub struct IncomingTorrentJoin {
    pub info_hashes: Vec<InfoHashKey>,
    pub trackers: Vec<String>,
    pub web_seeds: Vec<String>,
    pub is_private: bool,
    pub select_file: Option<String>,
    /// `pathweft-file-places` of the request; it counts for the files that it adds.
    pub file_places: Option<String>,
    /// Its files are still to be chosen by somebody: it adds none.
    pub undecided: bool,
    pub paused: bool,
    pub torrent_data: Option<Vec<u8>>,
    /// It names the ended download that it replaces.
    pub replaces: bool,
    /// Its caller chose its id.
    pub keeps_id: bool,
}

/// Result of an atomic add-or-join operation.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TorrentJoinOutcome {
    pub gid: GroupId,
    /// The torrent was in the list, running or ended.
    pub joined: bool,
    /// The group of the request is in the list and has to start.
    pub started: bool,
    /// The id of the ended download it goes on for, when that is another one.
    pub replaced: Option<GroupId>,
    pub added: Option<Vec<usize>>,
    pub present: Option<Vec<usize>>,
}

/// Extract v1 and/or v2 info-hash keys from parsed `TorrentMeta`.
#[cfg(feature = "bittorrent")]
pub fn info_hashes_from_meta(
    meta: &aria2_protocol::bittorrent::torrent::parser::TorrentMeta,
) -> Vec<InfoHashKey> {
    let mut keys = Vec::with_capacity(2);
    let is_v2_only = meta.info.meta_version == Some(2) && meta.info.pieces.is_empty();
    if !is_v2_only {
        keys.push(InfoHashKey::V1(meta.info_hash.bytes));
    }
    if let Some(v2) = meta.info_hash_v2 {
        keys.push(InfoHashKey::V2(v2));
    }
    keys
}

/// Extract v1 and/or v2 info-hash keys from a parsed `MagnetLink`.
#[cfg(feature = "bittorrent")]
pub fn info_hashes_from_magnet(
    magnet: &aria2_protocol::bittorrent::magnet::MagnetLink,
) -> Vec<InfoHashKey> {
    let mut keys = Vec::with_capacity(2);
    if let Some(v1) = magnet.info_hash_v1 {
        keys.push(InfoHashKey::V1(v1));
    }
    if let Some(v2) = magnet.info_hash_v2 {
        keys.push(InfoHashKey::V2(v2));
    }
    keys
}

/// Extract trackers and web seeds from parsed `TorrentMeta`.
#[cfg(feature = "bittorrent")]
pub fn trackers_and_web_seeds_from_meta(
    meta: &aria2_protocol::bittorrent::torrent::parser::TorrentMeta,
) -> (Vec<String>, Vec<String>) {
    let mut trackers = Vec::new();
    if !meta.announce.is_empty() {
        trackers.push(meta.announce.clone());
    }
    for tier in &meta.announce_list {
        for tracker in tier {
            if !tracker.is_empty() && !trackers.contains(tracker) {
                trackers.push(tracker.clone());
            }
        }
    }
    let mut web_seeds = Vec::new();
    for ws in &meta.web_seeds {
        if !ws.is_empty() && !web_seeds.contains(ws) {
            web_seeds.push(ws.clone());
        }
    }
    (trackers, web_seeds)
}

/// Parse a hex info hash (40 chars for v1, 64 chars for v2) into an `InfoHashKey`.
pub fn info_hash_from_hex(hex: &str) -> Option<InfoHashKey> {
    let hex = hex.trim();
    if hex.len() == 40 {
        let mut bytes = [0u8; 20];
        for i in 0..20 {
            bytes[i] = u8::from_str_radix(&hex[i * 2..i * 2 + 2], 16).ok()?;
        }
        Some(InfoHashKey::V1(bytes))
    } else if hex.len() == 64 {
        let mut bytes = [0u8; 32];
        for i in 0..32 {
            bytes[i] = u8::from_str_radix(&hex[i * 2..i * 2 + 2], 16).ok()?;
        }
        Some(InfoHashKey::V2(bytes))
    } else {
        None
    }
}

/// Return cached info-hash keys for a `RequestGroup` without re-parsing descriptions.
pub fn info_hashes_from_group(group: &RequestGroup) -> Vec<InfoHashKey> {
    group.bt_info_hash_keys()
}

impl RequestGroupMan {
    /// Look up an active, waiting, or paused group by any of the given info-hash keys.
    pub fn find_group_by_info_hash(&self, keys: &[InfoHashKey]) -> Option<GroupId> {
        self.find_live_by_hash_unlocked(keys, None)
    }

    /// Whether another request can still join this download; one that is just ending takes no more files.
    fn can_be_joined(&self, gid: GroupId) -> bool {
        self.find_group(gid)
            .is_some_and(|group| group.recover().takes_more_files())
    }

    /// Register info-hash keys for `gid` if not already mapped (first wins for restored duplicates).
    pub(super) fn register_info_hashes_unlocked(&self, gid: GroupId, keys: &[InfoHashKey]) {
        if keys.is_empty() {
            return;
        }
        let known = {
            let index = self.info_hashes.recover();
            keys.iter()
                .map(|key| index.get(key).copied())
                .collect::<Vec<_>>()
        };
        for (key, known) in keys.iter().zip(known) {
            if known.is_none_or(|known| known == gid || !self.can_be_joined(known)) {
                self.info_hashes.recover_mut().insert(key.clone(), gid);
            }
        }
    }

    /// Remove all info-hash index entries belonging to `gid`.
    /// If another live group (e.g. a restored duplicate from the saved list) still
    /// holds any of those hashes, promote that group into the index (TORR-01).
    pub(super) fn unregister_info_hashes_unlocked(&self, gid: GroupId) {
        let mut removed_keys = Vec::new();
        {
            let mut index = self.info_hashes.recover_mut();
            index.retain(|key, existing| {
                if *existing == gid {
                    removed_keys.push(key.clone());
                    false
                } else {
                    true
                }
            });
        }
        if removed_keys.is_empty() {
            return;
        }
        let mut replacements: Vec<(InfoHashKey, GroupId)> = Vec::new();
        for entry in self.groups.iter() {
            let other_gid = *entry.key();
            if other_gid == gid {
                continue;
            }
            let other_hashes = info_hashes_from_group(&entry.value().recover());
            for key in &removed_keys {
                if other_hashes.contains(key)
                    && !replacements
                        .iter()
                        .any(|(existing_key, _)| existing_key == key)
                {
                    replacements.push((key.clone(), other_gid));
                }
            }
            if replacements.len() == removed_keys.len() {
                break;
            }
        }
        if !replacements.is_empty() {
            let mut index = self.info_hashes.recover_mut();
            for (key, other_gid) in replacements {
                index.entry(key).or_insert(other_gid);
            }
        }
    }

    /// Atomically check the info-hash index under `lifecycle_guard()`:
    /// if a live download already holds any of `incoming.info_hashes`, join into it;
    /// otherwise insert the new group under `gid` and index its hashes.
    pub fn add_or_join_torrent_with_gid(
        &self,
        gid: GroupId,
        uris: Vec<String>,
        options: DownloadOptions,
        incoming: IncomingTorrentJoin,
    ) -> Result<TorrentJoinOutcome> {
        let group = Self::new_group(gid, uris, options)?;
        self.add_or_join_prepared(group, incoming)
    }

    /// The same for a group of `new_group` that has everything it needs: from its insertion on anybody can start it.
    /// A group that joins another one is dropped.
    pub fn add_or_join_prepared(
        &self,
        group: Arc<std::sync::RwLock<RequestGroup>>,
        incoming: IncomingTorrentJoin,
    ) -> Result<TorrentJoinOutcome> {
        let _lifecycle = self.lifecycle_guard();
        if let Some(existing_gid) = self.find_live_by_hash_unlocked(&incoming.info_hashes, None) {
            return self.join_into_group_unlocked(existing_gid, incoming);
        }
        #[cfg(feature = "bittorrent")]
        let again = match self.continue_ended_unlocked(&group, &incoming)? {
            Some(Again::Present { gid, present }) => {
                return Ok(TorrentJoinOutcome {
                    gid,
                    joined: true,
                    started: false,
                    replaced: None,
                    added: Some(Vec::new()),
                    present: Some(present),
                });
            }
            Some(Again::Continues { was, added, present }) => {
                if !incoming.keeps_id {
                    group.recover_mut().take_id(was);
                }
                Some((was, added, present))
            }
            None => None,
        };
        #[cfg(not(feature = "bittorrent"))]
        let again: Option<(GroupId, Option<Vec<usize>>, Option<Vec<usize>>)> = None;
        let gid = group.recover().gid();
        group
            .recover()
            .merge_bt_info_hash_keys(&incoming.info_hashes);
        if !self.register_group(Arc::clone(&group)) {
            return Err(crate::error::Aria2Error::DownloadFailed(format!(
                "GID {} already exists",
                gid.to_hex_string()
            )));
        }
        self.next_gid
            .fetch_max(gid.value().saturating_add(1), Ordering::SeqCst);
        self.reserved.push_back(group);
        info!(
            "Adding download task (RPC) #{} (reserved)",
            gid.to_hex_string()
        );
        let joined = again.is_some();
        let (was, added, present) = again.unwrap_or((gid, None, None));
        Ok(TorrentJoinOutcome {
            gid,
            joined,
            started: true,
            replaced: (was != gid).then_some(was),
            added,
            present,
        })
    }

    /// Check whether `incoming` matches an already-held live group (excluding `exclude_gid`)
    /// and join into it if so. Returns `Ok(None)` if no other live group holds any of the hashes.
    pub fn join_into_existing_by_info_hash(
        &self,
        exclude_gid: Option<GroupId>,
        incoming: IncomingTorrentJoin,
    ) -> Result<Option<TorrentJoinOutcome>> {
        let _lifecycle = self.lifecycle_guard();
        let Some(existing_gid) =
            self.find_live_by_hash_unlocked(&incoming.info_hashes, exclude_gid)
        else {
            return Ok(None);
        };
        self.join_into_group_unlocked(existing_gid, incoming)
            .map(Some)
    }

    /// Register newly discovered info hashes for an existing live group (e.g. after metadata arrives).
    pub fn register_group_info_hashes(&self, gid: GroupId, keys: &[InfoHashKey]) {
        let _lifecycle = self.lifecycle_guard();
        if self.groups.contains_key(&gid) {
            self.register_info_hashes_unlocked(gid, keys);
        }
    }

    /// Atomically hand off a completed parent (magnet or followed `.torrent`) to its
    /// child group(s) under a single `lifecycle_guard()`:
    /// - Transfers the parent's latest choice, file pause/priority, and extra trackers.
    /// - If another live download already holds the child's info hash, joins into it
    ///   and records the held GID in `parent.followed_by`.
    /// - Otherwise registers the child and queues it at the front of `reserved`
    ///   before releasing the lock, leaving zero window for duplicate adds.
    /// Returns the list of followed GIDs (inserted children or joined existing GIDs).
    pub(super) fn demote_and_handoff_children_atomic(
        &self,
        parent_gid: GroupId,
        parent_group: &Arc<std::sync::RwLock<RequestGroup>>,
        children: Vec<Arc<std::sync::RwLock<RequestGroup>>>,
        is_complete: bool,
        fallback_result: crate::request::request_group::DownloadResult,
    ) -> Vec<GroupId> {
        let _lifecycle = self.lifecycle_guard();
        let (
            parent_select,
            parent_places,
            parent_pause,
            parent_prio,
            parent_extra_trackers,
            parent_checks,
        ) = {
            let g = parent_group.recover();
            (
                g.options().select_file.clone(),
                g.options().pathweft_file_places.clone(),
                g.options().pathweft_file_pause.clone(),
                g.options().pathweft_file_priority.clone(),
                g.bt_extra_trackers(),
                g.must_check_files(),
            )
        };
        #[cfg(feature = "bittorrent")]
        let parent_web_seeds = parent_group.recover().web_seeds();

        let mut followed_gids = Vec::with_capacity(children.len());
        let mut to_insert = Vec::with_capacity(children.len());

        for child in children {
            // Transfer the parent's latest choice, pauses, priorities, and joined trackers.
            {
                let mut cg = child.recover_mut();
                let mut changes = HashMap::new();
                // Without one all files are chosen, also when the child was made from an older choice.
                let is_torrent = cg.knows_torrent();
                // The parent's numbers are those of its link list, which a torrent in that does not share.
                #[cfg(feature = "bittorrent")]
                let own_numbers = cg.bt_dependency_descriptor().is_some();
                #[cfg(not(feature = "bittorrent"))]
                let own_numbers = false;
                let parent_select = parent_select.as_ref().filter(|_| !own_numbers);
                let parent_places = parent_places.as_ref().filter(|_| !own_numbers);
                if parent_select.is_some() || is_torrent {
                    changes.insert(
                        "select-file".to_string(),
                        serde_json::Value::String(parent_select.cloned().unwrap_or_default()),
                    );
                }
                if let Some(places) = parent_places {
                    changes.insert(
                        "pathweft-file-places".to_string(),
                        serde_json::Value::String(places.clone()),
                    );
                }
                if let Some(ref pause) = parent_pause {
                    changes.insert(
                        "pathweft-file-pause".to_string(),
                        serde_json::Value::String(pause.clone()),
                    );
                }
                if let Some(ref prio) = parent_prio {
                    changes.insert(
                        "pathweft-file-priority".to_string(),
                        serde_json::Value::String(prio.clone()),
                    );
                }
                if !changes.is_empty() {
                    let _ = cg.apply_runtime_options(changes);
                    if parent_select.is_some() || is_torrent {
                        let _ = cg.apply_select_file_to_context(parent_select.map(String::as_str));
                    }
                    let _ = cg.apply_file_places_to_context(parent_places.map(String::as_str));
                }
                if !parent_extra_trackers.is_empty() {
                    cg.append_bt_trackers(&parent_extra_trackers);
                }
                #[cfg(feature = "bittorrent")]
                if is_torrent {
                    cg.join_web_seeds(&parent_web_seeds);
                }
                if is_torrent && parent_checks {
                    cg.check_files_at_start();
                }
            }

            let incoming = incoming_from_group(&child.recover());
            if !incoming.info_hashes.is_empty()
                && let Some(existing_gid) =
                    self.find_live_by_hash_unlocked(&incoming.info_hashes, Some(parent_gid))
                && let Ok(outcome) = self.join_into_group_unlocked(existing_gid, incoming)
            {
                info!(
                    parent_gid = parent_gid.to_hex_string(),
                    child_gid = child.recover().gid().to_hex_string(),
                    existing_gid = outcome.gid.to_hex_string(),
                    "Joined post-download child torrent into existing download"
                );
                followed_gids.push(outcome.gid);
                continue;
            }
            #[cfg(feature = "bittorrent")]
            {
                let incoming = incoming_from_group(&child.recover());
                match self.continue_ended_unlocked(&child, &incoming) {
                    Ok(Some(Again::Present { gid, .. })) => {
                        followed_gids.push(gid);
                        continue;
                    }
                    Ok(Some(Again::Continues { was, .. })) => child.recover_mut().take_id(was),
                    Ok(None) => {}
                    Err(error) => tracing::warn!(%error, "An ended torrent could not be continued"),
                }
            }
            followed_gids.push(child.recover().gid());
            to_insert.push(child);
        }

        // Record actual followed_by GIDs (including joined existing GIDs) on parent before demoting.
        if !followed_gids.is_empty() {
            let g = parent_group.recover();
            for &fgid in &followed_gids {
                g.add_followed_by_gid(fgid);
            }
        }
        let result = if is_complete {
            parent_group.recover().create_download_result()
        } else {
            fallback_result
        };

        // Demote parent under the same lifecycle_guard().
        if let Some((_, group)) = self.active.remove(&parent_gid) {
            {
                let g = group.recover();
                *g.download_context.recover_mut() = None;
                g.rate_limiter.recover_mut().take();
            }
            self.remove_active_order(parent_gid);
            self.record_stopped_result(result);
            self.unregister_group(parent_gid);
            self.clear_timeout_attempts(parent_gid);
        }

        // Insert surviving children at the front of reserved under the same lifecycle_guard().
        if !to_insert.is_empty() {
            let mut registered = Vec::with_capacity(to_insert.len());
            for child in to_insert {
                let cid = child.recover().gid();
                let waits = child.recover().is_pause_requested();
                if waits && let Err(error) = child.recover_mut().pause() {
                    tracing::warn!(gid = cid.value(), %error, "Failed to pause a child download");
                }
                if self.register_group(Arc::clone(&child)) {
                    registered.push(child);
                }
            }
            self.reserved.insert_front_batch(registered);
        }

        followed_gids
    }

    /// If a resolved Metalink torrent payload matches an already-held live download,
    /// join into that download under one `lifecycle_guard()`, leave a stopped result
    /// whose `followedBy` names the held download, and remove the duplicate from `reserved`.
    #[cfg(feature = "bittorrent")]
    pub(super) fn try_join_resolved_metalink_torrent(
        &self,
        payload_gid: GroupId,
    ) -> Option<GroupId> {
        let _lifecycle = self.lifecycle_guard();
        let payload = self.find_group(payload_gid)?;
        let incoming = incoming_from_group(&payload.recover());
        if incoming.info_hashes.is_empty() {
            return None;
        }
        let live = self.find_live_by_hash_unlocked(&incoming.info_hashes, Some(payload_gid));
        let mut continues = false;
        let existing_gid = match live {
            Some(gid) => self.join_into_group_unlocked(gid, incoming).ok()?.gid,
            None => match self.continue_ended_unlocked(&payload, &incoming).ok()?? {
                Again::Present { gid, .. } => gid,
                Again::Continues { was, .. } => {
                    continues = true;
                    was
                }
            },
        };
        let _ = self.reserved.remove_by_gid(payload_gid);
        let result = {
            let pg = payload.recover();
            let mut result = pg.create_download_result();
            result.status = crate::request::request_group::DownloadStatus::Complete;
            result.code = crate::request::request_group::DownloadResultCode::Finished;
            result.followed_by = vec![existing_gid];
            result
        };
        self.record_stopped_result(result);
        self.unregister_group(payload_gid);
        if continues {
            // The id that was told for the payload leads to the row that goes on.
            payload.recover_mut().take_id(existing_gid);
            if self.register_group(Arc::clone(&payload)) {
                self.reserved.insert_front_batch(vec![payload]);
            }
        }
        info!(
            payload_gid = payload_gid.to_hex_string(),
            existing_gid = existing_gid.to_hex_string(),
            "Joined resolved Metalink torrent into existing download"
        );
        Some(existing_gid)
    }

    fn find_live_by_hash_unlocked(
        &self,
        keys: &[InfoHashKey],
        exclude_gid: Option<GroupId>,
    ) -> Option<GroupId> {
        let known = {
            let index = self.info_hashes.recover();
            keys.iter()
                .filter_map(|key| index.get(key).copied())
                .collect::<Vec<_>>()
        };
        known
            .into_iter()
            .find(|&gid| exclude_gid != Some(gid) && self.can_be_joined(gid))
    }

    fn join_into_group_unlocked(
        &self,
        existing_gid: GroupId,
        incoming: IncomingTorrentJoin,
    ) -> Result<TorrentJoinOutcome> {
        let group_lock = self.find_group(existing_gid).ok_or_else(|| {
            crate::error::Aria2Error::DownloadFailed(format!(
                "Existing torrent group {} disappeared",
                existing_gid.to_hex_string()
            ))
        })?;

        self.register_info_hashes_unlocked(existing_gid, &incoming.info_hashes);

        let mut group = group_lock.recover_mut();
        group.merge_bt_info_hash_keys(&incoming.info_hashes);

        let allow_source_mix = !group.is_private_torrent() && !incoming.is_private;

        // If existing has no torrent metadata yet (e.g. in-flight magnet) and incoming has it,
        // attach it (failing the join if it cannot be attached) and wake the magnet command.
        #[cfg(feature = "bittorrent")]
        if !group.knows_torrent()
            && let Some(data) = incoming.torrent_data.as_deref()
        {
            let opts = group.options().clone();
            drop(group);
            let meta = crate::engine::bittorrent::download::command::prepare_group_metadata(
                Arc::clone(&group_lock),
                data,
                &opts,
                opts.dir.as_deref(),
                if allow_source_mix {
                    &incoming.web_seeds
                } else {
                    &[]
                },
            )?;
            group = group_lock.recover_mut();
            group.set_parsed_bt_metadata(data.to_vec(), &meta);
            group.keep_to_own_trackers();
            group.notify_bt_metadata_arrived();
        }

        // Mix trackers (to the announcer + persisted metadata) and web seeds (to the files)
        // when neither torrent is private.
        if allow_source_mix {
            if !incoming.trackers.is_empty() {
                group.append_bt_trackers(&incoming.trackers);
            }
            #[cfg(feature = "bittorrent")]
            group.join_web_seeds(&incoming.web_seeds);
        }

        // Merge select-file choice; propagate any option/context error before claiming success.
        let file_count = group
            .get_download_context()
            .map(|ctx| ctx.get_file_entries().len());
        let existing_select = group.options().select_file.clone();
        // Nobody chose any of its files yet.
        let was_undecided = group.options().pause_metadata;
        let merged = if incoming.undecided {
            MergedSelection {
                merged_spec: existing_select.clone(),
                added: file_count.map(|_| Vec::new()),
                present: file_count.map(|_| Vec::new()),
            }
        } else if was_undecided {
            let wanted = incoming.select_file.as_deref();
            let merged = merge_select_file(wanted, wanted, file_count)
                .map_err(crate::error::Aria2Error::InvalidArgument)?;
            MergedSelection {
                added: merged.present,
                present: merged.added,
                ..merged
            }
        } else {
            merge_select_file(
                existing_select.as_deref(),
                incoming.select_file.as_deref(),
                file_count,
            )
            .map_err(crate::error::Aria2Error::InvalidArgument)?
        };

        let mut changes = HashMap::new();
        if merged.merged_spec != existing_select {
            changes.insert(
                "select-file".to_string(),
                serde_json::Value::String(merged.merged_spec.clone().unwrap_or_default()),
            );
        }
        // While the files are not known, one that is wanted already keeps its place, as it does later on.
        let asked = match (file_count, existing_select.as_deref()) {
            (None, chosen) if !was_undecided => without_chosen(incoming.file_places.as_deref(), chosen),
            _ => incoming.file_places.clone(),
        };
        let places = if incoming.undecided {
            None
        } else {
            places_of_added(
                group.options().pathweft_file_places.as_deref(),
                asked.as_deref(),
                merged.added.as_deref(),
            )
        };
        if let Some(places) = &places {
            changes.insert(
                "pathweft-file-places".to_string(),
                serde_json::Value::String(places.clone()),
            );
        }
        if !changes.is_empty() {
            let refused = crate::error::Aria2Error::InvalidArgument;
            group.apply_runtime_options(changes).map_err(refused)?;
            group
                .apply_file_places_to_context(places.as_deref())
                .map_err(refused)?;
            group
                .apply_select_file_to_context(merged.merged_spec.as_deref())
                .map_err(refused)?;
            group.notify_bt_selection_changed();
        }
        if was_undecided && !incoming.undecided {
            group.choice_is_made(!incoming.paused)?;
        }

        debug!(
            gid = existing_gid.to_hex_string(),
            added = ?merged.added,
            present = ?merged.present,
            "Joined incoming torrent into existing download"
        );

        Ok(TorrentJoinOutcome {
            gid: existing_gid,
            joined: true,
            started: false,
            replaced: None,
            added: merged.added,
            present: merged.present,
        })
    }
}

/// The places of files that are not in `chosen`; `None` stands for all.
fn without_chosen(places: Option<&str>, chosen: Option<&str>) -> Option<String> {
    let chosen = parse_index_list(chosen?).ok()?;
    let is_new = |line: &&str| {
        line.split_once('=')
            .and_then(|(index, _)| index.trim().parse().ok())
            .is_some_and(|index: usize| !chosen.contains(&index))
    };
    Some(places?.lines().filter(is_new).collect::<Vec<_>>().join("\n"))
}

/// The places of `known` and those that a request brings for the files it added. `None` when nothing is new. While the
/// number of files is not known, a file keeps the place it has.
pub(super) fn places_of_added(
    known: Option<&str>,
    asked: Option<&str>,
    added: Option<&[usize]>,
) -> Option<String> {
    let number = |line: &str| line.split_once('=')?.0.trim().parse::<usize>().ok();
    let known = known.unwrap_or_default();
    let is_new = |index: usize| match added {
        Some(added) => added.contains(&index),
        None => !known.lines().any(|line| number(line) == Some(index)),
    };
    let new = asked?
        .lines()
        .filter(|line| number(line).is_some_and(is_new))
        .collect::<Vec<_>>();
    if new.is_empty() {
        return None;
    }
    let is_kept = |line: &&str| {
        let index = number(line);
        index.is_some() && !new.iter().any(|new| number(new) == index)
    };
    Some(
        known
            .lines()
            .filter(is_kept)
            .chain(new.iter().copied())
            .collect::<Vec<_>>()
            .join("\n"),
    )
}

fn incoming_from_group(group: &RequestGroup) -> IncomingTorrentJoin {
    let mut incoming = IncomingTorrentJoin {
        info_hashes: info_hashes_from_group(group),
        select_file: group.options().select_file.clone(),
        file_places: group.options().pathweft_file_places.clone(),
        undecided: group.options().pause_metadata,
        paused: group.is_pause_requested(),
        ..Default::default()
    };
    #[cfg(feature = "bittorrent")]
    if let Some(data) = group.bt_metadata_data() {
        if let Ok(meta) = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data) {
            let (trackers, web_seeds) = trackers_and_web_seeds_from_meta(&meta);
            incoming.trackers = trackers;
            incoming.web_seeds = web_seeds;
            incoming.is_private = meta.is_private();
        }
        incoming.torrent_data = Some(data.as_slice().to_vec());
    }
    incoming
}
