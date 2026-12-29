//! Info-hash index and torrent joining for `RequestGroupMan` (TORR-01, TORR-02, TORR-03).

use std::collections::HashMap;
use std::sync::Arc;
use std::sync::atomic::Ordering;

use tracing::{debug, info};

use super::RequestGroupMan;
use crate::error::Result;
use crate::request::request_group::file_selection::merge_select_file;
use crate::request::request_group::{DownloadOptions, GroupId, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

/// Canonical BitTorrent info-hash key (v1 SHA-1 or v2 SHA-256).
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub enum InfoHashKey {
    V1([u8; 20]),
    V2([u8; 32]),
}

/// Metadata carried by an incoming torrent or magnet that may join an existing download.
#[derive(Debug, Clone, Default)]
pub struct IncomingTorrentJoin {
    pub info_hashes: Vec<InfoHashKey>,
    pub trackers: Vec<String>,
    pub web_seeds: Vec<String>,
    pub is_private: bool,
    pub select_file: Option<String>,
    pub torrent_data: Option<Vec<u8>>,
}

/// Result of an atomic add-or-join operation.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TorrentJoinOutcome {
    pub gid: GroupId,
    pub joined: bool,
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

/// Extract all known info-hash keys from a `RequestGroup`.
pub fn info_hashes_from_group(group: &RequestGroup) -> Vec<InfoHashKey> {
    #[cfg(feature = "bittorrent")]
    {
        if let Some(data) = group.get_bt_metadata_data()
            && let Ok(meta) =
                aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data)
        {
            return info_hashes_from_meta(&meta);
        }
    }
    let mut keys = Vec::new();
    if let Some(hex) = group.get_bt_info_hash_hex()
        && let Some(key) = info_hash_from_hex(&hex)
    {
        keys.push(key);
    }
    #[cfg(feature = "bittorrent")]
    {
        for uri in group.uris() {
            if uri.to_ascii_lowercase().starts_with("magnet:?")
                && let Ok(magnet) = aria2_protocol::bittorrent::magnet::MagnetLink::parse(uri)
            {
                for key in info_hashes_from_magnet(&magnet) {
                    if !keys.contains(&key) {
                        keys.push(key);
                    }
                }
            }
        }
    }
    keys
}

impl RequestGroupMan {
    /// Look up an active, waiting, or paused group by any of the given info-hash keys.
    pub fn find_group_by_info_hash(&self, keys: &[InfoHashKey]) -> Option<GroupId> {
        let index = self.info_hashes.recover();
        for key in keys {
            if let Some(&gid) = index.get(key)
                && self.groups.contains_key(&gid)
            {
                return Some(gid);
            }
        }
        None
    }

    /// Register info-hash keys for `gid` if not already mapped (first wins for restored duplicates).
    pub(super) fn register_info_hashes_unlocked(&self, gid: GroupId, keys: &[InfoHashKey]) {
        if keys.is_empty() {
            return;
        }
        let mut index = self.info_hashes.recover_mut();
        for key in keys {
            index.entry(key.clone()).or_insert(gid);
        }
    }

    /// Remove all info-hash index entries belonging to `gid`.
    pub(super) fn unregister_info_hashes_unlocked(&self, gid: GroupId) {
        let mut index = self.info_hashes.recover_mut();
        index.retain(|_, existing| *existing != gid);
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
        let _lifecycle = self.lifecycle_guard();
        if let Some(existing_gid) = self.find_live_by_hash_unlocked(&incoming.info_hashes, None) {
            return self.join_into_group_unlocked(existing_gid, incoming);
        }

        let memory_download = uris
            .first()
            .is_some_and(|uri| options.uses_memory_download_for_uri(uri));
        let mut group = RequestGroup::new(gid, uris, options);
        if memory_download {
            group.mark_in_memory_download();
        }
        if group.options().pause {
            group.pause()?;
        }
        let group = Arc::new(std::sync::RwLock::new(group));
        if !self.register_group(Arc::clone(&group)) {
            return Err(crate::error::Aria2Error::DownloadFailed(format!(
                "GID {} already exists",
                gid.to_hex_string()
            )));
        }
        self.register_info_hashes_unlocked(gid, &incoming.info_hashes);
        self.next_gid
            .fetch_max(gid.value().saturating_add(1), Ordering::SeqCst);
        self.reserved.push_back(group);
        info!(
            "Adding download task (RPC) #{} (reserved)",
            gid.to_hex_string()
        );
        Ok(TorrentJoinOutcome {
            gid,
            joined: false,
            added: None,
            present: None,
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

    /// Filter post-download child groups: any torrent child whose info hash is already held
    /// by a live download joins that download and is dropped.
    pub(super) fn join_or_keep_child_torrents(
        &self,
        children: Vec<Arc<std::sync::RwLock<RequestGroup>>>,
    ) -> Vec<Arc<std::sync::RwLock<RequestGroup>>> {
        let mut keep = Vec::with_capacity(children.len());
        for child in children {
            let incoming = incoming_from_group(&child.recover());
            if !incoming.info_hashes.is_empty()
                && let Ok(Some(outcome)) = self.join_into_existing_by_info_hash(None, incoming)
            {
                info!(
                    child_gid = child.recover().gid().to_hex_string(),
                    existing_gid = outcome.gid.to_hex_string(),
                    "Joined post-download child torrent into existing download"
                );
                continue;
            }
            keep.push(child);
        }
        keep
    }

    /// If a resolved Metalink torrent payload matches an already-held live download,
    /// join into that download and remove the duplicate payload from `reserved`.
    #[cfg(feature = "bittorrent")]
    pub(super) fn try_join_resolved_metalink_torrent(&self, payload_gid: GroupId) -> bool {
        let Some(payload) = self.find_group(payload_gid) else {
            return false;
        };
        let incoming = incoming_from_group(&payload.recover());
        if incoming.info_hashes.is_empty() {
            return false;
        }
        match self.join_into_existing_by_info_hash(Some(payload_gid), incoming) {
            Ok(Some(outcome)) => {
                let _lifecycle = self.lifecycle_guard();
                let _ = self.reserved.remove_by_gid(payload_gid);
                self.unregister_group(payload_gid);
                info!(
                    payload_gid = payload_gid.to_hex_string(),
                    existing_gid = outcome.gid.to_hex_string(),
                    "Joined resolved Metalink torrent into existing download"
                );
                true
            }
            _ => false,
        }
    }

    fn find_live_by_hash_unlocked(
        &self,
        keys: &[InfoHashKey],
        exclude_gid: Option<GroupId>,
    ) -> Option<GroupId> {
        let index = self.info_hashes.recover();
        for key in keys {
            if let Some(&gid) = index.get(key)
                && exclude_gid != Some(gid)
                && self.groups.contains_key(&gid)
            {
                return Some(gid);
            }
        }
        None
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

        // Check if existing torrent is private.
        let existing_private = is_group_private(&group);
        let allow_source_mix = !existing_private && !incoming.is_private;

        // If existing has no torrent metadata yet (e.g. in-flight magnet) and incoming has it, attach it.
        #[cfg(feature = "bittorrent")]
        if group.get_bt_metadata_data().is_none()
            && let Some(data) = incoming.torrent_data.as_deref()
        {
            let opts = group.options().clone();
            drop(group);
            if let Err(err) =
                crate::engine::bittorrent::download::command::prepare_group_metadata(
                    Arc::clone(&group_lock),
                    data,
                    &opts,
                    opts.dir.as_deref(),
                    if allow_source_mix {
                        &incoming.web_seeds
                    } else {
                        &[]
                    },
                )
            {
                debug!(%err, "Could not attach incoming torrent metadata to existing magnet");
            }
            group = group_lock.recover_mut();
            group.set_bt_metadata_data(data.to_vec());
        }

        // Mix trackers and web seeds when neither is private.
        if allow_source_mix {
            let mut extra_uris = Vec::new();
            for tracker in &incoming.trackers {
                if !tracker.is_empty() && !extra_uris.contains(tracker) {
                    extra_uris.push(tracker.clone());
                }
            }
            for ws in &incoming.web_seeds {
                if !ws.is_empty() && !extra_uris.contains(ws) {
                    extra_uris.push(ws.clone());
                }
            }
            if !extra_uris.is_empty() {
                group.append_uris_dedup(&extra_uris);
            }
        }

        // Merge select-file choice.
        let file_count = group
            .get_download_context()
            .map(|ctx| ctx.get_file_entries().len());
        let existing_select = group.options().select_file.clone();
        let merged = merge_select_file(
            existing_select.as_deref(),
            incoming.select_file.as_deref(),
            file_count,
        )
        .map_err(crate::error::Aria2Error::InvalidArgument)?;

        if merged.merged_spec != existing_select {
            let mut changes = HashMap::new();
            changes.insert(
                "select-file".to_string(),
                serde_json::Value::String(merged.merged_spec.clone().unwrap_or_default()),
            );
            let _ = group.apply_runtime_options(changes);
            let _ = group.apply_select_file_to_context(merged.merged_spec.as_deref());
            group.notify_bt_selection_changed();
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
            added: merged.added,
            present: merged.present,
        })
    }
}

fn is_group_private(group: &RequestGroup) -> bool {
    #[cfg(feature = "bittorrent")]
    {
        if let Some(data) = group.get_bt_metadata_data()
            && let Ok(meta) =
                aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data)
        {
            return meta.info.private;
        }
    }
    let _ = group;
    false
}

fn incoming_from_group(group: &RequestGroup) -> IncomingTorrentJoin {
    let mut incoming = IncomingTorrentJoin {
        info_hashes: info_hashes_from_group(group),
        select_file: group.options().select_file.clone(),
        ..Default::default()
    };
    #[cfg(feature = "bittorrent")]
    if let Some(data) = group.get_bt_metadata_data() {
        if let Ok(meta) = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&data) {
            let (trackers, web_seeds) = trackers_and_web_seeds_from_meta(&meta);
            incoming.trackers = trackers;
            incoming.web_seeds = web_seeds;
            incoming.is_private = meta.info.private;
        }
        incoming.torrent_data = Some(data.as_ref().clone());
    }
    incoming
}
