//! Progress tracking, speed monitoring, and ETA calculation.
//!
//! These methods provide progress queries and speed updates for the
//! download, using the lock-free `AtomicProgress` counters where
//! possible to avoid contention on the `RwLock`.

use std::sync::Arc;
use std::sync::atomic::Ordering;

use crate::util::rwlock_ext::RwLockRecover;

impl super::RequestGroup {
    /// Attach the manager-owned session counters to this group.
    pub(crate) fn set_global_net_stat(
        &mut self,
        stats: Arc<crate::request::global_net_stat::GlobalNetStat>,
    ) {
        *self.global_net_stat.recover_mut() = Some(Arc::clone(&stats));
        if let Some(context) = self.download_context.recover().as_ref() {
            context.set_global_net_stat(stats);
        }
    }

    /// Return the manager-owned session counters, if this group is registered.
    pub(crate) fn global_net_stat(
        &self,
    ) -> Option<Arc<crate::request::global_net_stat::GlobalNetStat>> {
        self.global_net_stat.recover().clone()
    }

    // ── Progress Queries ────────────────────────────────────────────────

    /// Total file length in bytes.
    pub fn total_length(&self) -> u64 {
        self.progress.total_length()
    }

    /// Set the total file length.
    pub fn set_total_length(&self, length: u64) {
        self.progress.set_total_length(length);
    }

    /// Validate a remote protocol-reported length against an already known
    /// download length, matching aria2's `validateTotalLength`.
    pub fn validate_total_length(
        &self,
        expected_total_length: u64,
        actual_total_length: u64,
    ) -> crate::error::Result<()> {
        if expected_total_length != 0 && expected_total_length != actual_total_length {
            return Err(crate::error::Aria2Error::FtpProtocol(format!(
                "FTP remote size mismatch: expected {}, got {}",
                expected_total_length, actual_total_length
            )));
        }
        Ok(())
    }

    /// Completed bytes so far.
    pub fn completed_length(&self) -> u64 {
        self.progress.completed_length()
    }

    /// Total uploaded bytes for BT downloads. Non-BT downloads return 0.
    /// Mirrors C++ `RequestGroup::getUploadLength()`.
    pub fn upload_length(&self) -> u64 {
        self.progress.upload_length()
    }

    /// Update the completed length counter.
    pub fn update_completed_length(&self, length: u64) {
        self.progress.set_completed_length(length);
    }

    /// Update progress from the download engine.
    pub fn update_progress(&self, completed_length: u64) {
        self.progress.set_completed_length(completed_length);
    }

    /// Record a non-empty payload read without changing the displayed
    /// completed length.
    pub(crate) fn record_network_activity(&self) {
        self.progress.record_network_activity();
    }

    /// Return the monotonic timestamp of the most recent payload read.
    pub(crate) fn last_network_activity(&self) -> std::time::Instant {
        self.progress.last_network_activity()
    }

    /// Clear the published download speed and advance the sample epoch so
    /// no previous rate can be republished before a fresh interval.
    pub(crate) fn invalidate_speed_sample(&self) {
        self.progress.invalidate_speed_sample();
    }

    /// Download progress as a percentage (0.0 - 100.0).
    pub fn progress(&self) -> f64 {
        let total = self.progress.total_length();
        let completed = self.progress.completed_length();

        if total == 0 {
            0.0
        } else {
            (completed as f64 / total as f64) * 100.0
        }
    }

    /// Current download speed in bytes/sec.
    pub fn download_speed(&self) -> u64 {
        self.progress.download_speed()
    }

    /// Current upload speed in bytes/sec.
    pub fn upload_speed(&self) -> u64 {
        self.progress.upload_speed()
    }

    /// Update both download and upload speed counters.
    pub fn update_speed(&self, dl_speed: u64, ul_speed: u64) {
        self.progress.set_download_speed(dl_speed);
        self.progress.set_upload_speed(ul_speed);
    }

    /// Add a segment to the segment list.
    pub fn add_segment(&mut self, segment: crate::segment::Segment) {
        let mut segments = self.segments.recover_mut();
        segments.push(segment);
        tracing::debug!("Adding segment, current segments: {}", segments.len());
    }

    /// Return a snapshot of the current segments.
    pub fn segments(&self) -> Vec<crate::segment::Segment> {
        self.segments.recover().clone()
    }

    /// Time elapsed since download start.
    pub fn elapsed_time(&self) -> Option<std::time::Duration> {
        let start = *self.start_time.recover();
        let end = *self.end_time.recover();
        start.map(|t| {
            end.map(|end| end.duration_since(t))
                .unwrap_or_else(|| t.elapsed())
        })
    }

    /// Estimated time to completion based on current download speed.
    pub fn eta(&self) -> Option<std::time::Duration> {
        let speed = self.progress.download_speed();
        let total = self.progress.total_length();
        let completed = self.progress.completed_length();
        let remaining = total.saturating_sub(completed);

        if speed == 0 || remaining == 0 {
            None
        } else {
            Some(std::time::Duration::from_secs(remaining / speed))
        }
    }

    // ── Atomic Progress Accessors (for session persistence) ─────────────
    // These use AtomicU64 for lock-free snapshot reads and updates.

    /// Set completed length using atomic store (lock-free).
    pub fn set_completed_length(&self, val: u64) {
        self.progress.set_completed_length(val);
    }

    /// Get completed length using atomic load (lock-free).
    pub fn get_completed_length(&self) -> u64 {
        self.progress.completed_length()
    }

    /// Set total length using atomic store (lock-free).
    pub fn set_total_length_atomic(&self, val: u64) {
        self.progress.set_total_length(val);
    }

    /// Get total length using atomic load (lock-free).
    pub fn get_total_length_atomic(&self) -> u64 {
        self.progress.total_length()
    }

    /// Set uploaded length using atomic store (lock-free).
    pub fn set_uploaded_length(&self, val: u64) {
        self.progress.set_upload_length(val);
    }

    /// Get uploaded length using atomic load (lock-free).
    pub fn get_uploaded_length(&self) -> u64 {
        self.progress.upload_length()
    }

    /// Set download speed cache using atomic store (lock-free).
    pub fn set_download_speed_cached(&self, val: u64) {
        self.progress.set_download_speed(val);
    }

    /// Get download speed from cache using atomic load (lock-free).
    pub fn get_download_speed_cached(&self) -> u64 {
        self.progress.download_speed()
    }

    /// Set upload speed cache using atomic store (lock-free).
    pub fn set_upload_speed_cached(&self, val: u64) {
        self.progress.set_upload_speed(val);
    }

    /// Get upload speed from cache using atomic load (lock-free).
    pub fn get_upload_speed_cached(&self) -> u64 {
        self.progress.upload_speed()
    }

    /// Set resume offset for HTTP/FTP range request resumption.
    pub fn set_resume_offset(&self, offset: u64) {
        self.progress.set_completed_length(offset);
    }

    // ── BT Bitfield ─────────────────────────────────────────────────────

    /// Set BT bitfield (sync, uses std::sync::RwLock).
    pub fn set_bt_bitfield(&self, bf: Option<Vec<u8>>) {
        *self.bt_bitfield.recover_mut() = bf.map(|bytes| Arc::new(std::sync::RwLock::new(bytes)));
    }

    /// Share the download loop's bitfield backing store without copying it.
    #[cfg(any(feature = "bittorrent", test))]
    pub(crate) fn set_bt_bitfield_shared(&self, bitfield: Arc<std::sync::RwLock<Vec<u8>>>) {
        *self.bt_bitfield.recover_mut() = Some(bitfield);
    }

    /// Get BT bitfield (sync, uses std::sync::RwLock).
    pub fn get_bt_bitfield(&self) -> Option<Vec<u8>> {
        self.bt_bitfield
            .recover()
            .as_ref()
            .map(|bitfield| bitfield.recover().clone())
    }

    /// Update one completed piece in the shared internal bitfield.
    ///
    /// The public/session boundary still exposes an owned `Vec<u8>`, while
    /// piece completion only changes one byte in the shared backing storage.
    /// Invalid indexes are ignored so a malformed completion event cannot
    /// index beyond either the torrent or the allocated byte buffer.
    pub fn update_bt_bitfield_piece(&self, piece_index: u32, num_pieces: u32) {
        let index = piece_index as usize;
        let piece_count = num_pieces as usize;
        if index >= piece_count {
            return;
        }

        let Some(bitfield) = self.bt_bitfield.recover().as_ref().cloned() else {
            return;
        };
        let byte_index = index / 8;
        let mut bitfield = bitfield.recover_mut();
        let Some(byte) = bitfield.get_mut(byte_index) else {
            return;
        };
        *byte |= 1 << (7 - (index % 8));
    }

    // ── BT Peer Snapshots ──────────────────────────────────────────────

    /// Replace the current active BitTorrent peer snapshots.
    pub fn set_bt_peer_snapshots(&self, snapshots: Vec<super::BtPeerSnapshot>) {
        *self.bt_peer_snapshots.recover_mut() = snapshots;
    }

    pub fn bt_peer_snapshots(&self) -> Vec<super::BtPeerSnapshot> {
        self.bt_peer_snapshots.recover().clone()
    }

    pub fn clear_bt_peer_snapshots(&self) {
        self.bt_peer_snapshots.recover_mut().clear();
        self.connection_state.set_bt(0);
    }

    #[cfg(feature = "bittorrent")]
    pub(crate) fn bt_peer_snapshot_store(
        &self,
    ) -> std::sync::Arc<std::sync::RwLock<Vec<super::BtPeerSnapshot>>> {
        std::sync::Arc::clone(&self.bt_peer_snapshots)
    }

    // ── BT Metadata ─────────────────────────────────────────────────────

    /// Set BT metadata fields (num_pieces, piece_length, info_hash_hex).
    /// Called by BtDownloadCommand after parsing TorrentMeta.
    pub fn set_bt_metadata(&self, num_pieces: u32, piece_length: u32, info_hash_hex: String) {
        self.bt_num_pieces.store(num_pieces, Ordering::Relaxed);
        self.bt_piece_length.store(piece_length, Ordering::Relaxed);
        // Only derive a key from the hex string when no canonical keys are cached yet;
        // for v2-only torrents `meta.info_hash.as_hex()` is a 40-char SHA-1 that must
        // not add a false V1 key beside the real V2 key.
        if self.bt_info_hash_keys.recover().is_empty()
            && let Some(key) =
                crate::request::request_group_man::info_hash_index::info_hash_from_hex(
                    &info_hash_hex,
                )
        {
            self.merge_bt_info_hash_keys(&[key]);
        }
        *self.bt_info_hash_hex.recover_mut() = Some(info_hash_hex.to_ascii_lowercase());
    }

    /// Get number of pieces (lock-free atomic read).
    pub fn get_bt_num_pieces(&self) -> u32 {
        self.bt_num_pieces.load(Ordering::Relaxed)
    }

    /// Get piece length (lock-free atomic read).
    pub fn get_bt_piece_length(&self) -> u32 {
        self.bt_piece_length.load(Ordering::Relaxed)
    }

    /// Get info hash hex string (blocking read for non-async contexts).
    pub fn get_bt_info_hash_hex(&self) -> Option<String> {
        self.bt_info_hash_hex.recover().clone()
    }

    /// Merge known BitTorrent info-hash keys (v1 and/or v2) into this group's cache.
    pub fn merge_bt_info_hash_keys(&self, keys: &[crate::request::request_group_man::InfoHashKey]) {
        if keys.is_empty() {
            return;
        }
        let mut slot = self.bt_info_hash_keys.recover_mut();
        for key in keys {
            if !slot.contains(key) {
                slot.push(key.clone());
            }
        }
    }

    /// Return this group's canonical BitTorrent info-hash keys (v1 and/or v2),
    /// reading from the cached keys without re-parsing torrent descriptions.
    pub fn bt_info_hash_keys(&self) -> Vec<crate::request::request_group_man::InfoHashKey> {
        {
            let cached = self.bt_info_hash_keys.recover();
            if !cached.is_empty() {
                return cached.clone();
            }
        }
        let mut keys = Vec::new();
        let mut status_hex_from_meta: Option<String> = None;
        #[cfg(feature = "bittorrent")]
        {
            if let Some(bytes) = self.bt_metadata_data()
                && let Some((parsed_keys, status_hex)) =
                    crate::request::request_group_man::info_hash_index::parse_info_hashes_from_metadata_bytes(&bytes)
            {
                keys = parsed_keys;
                status_hex_from_meta = Some(status_hex);
            }
            if keys.is_empty() {
                for uri in self.uris() {
                    let trimmed = uri.trim();
                    if trimmed.to_ascii_lowercase().starts_with("magnet:?")
                        && let Ok(ml) =
                            aria2_protocol::bittorrent::magnet::MagnetLink::parse(trimmed)
                    {
                        for key in crate::request::request_group_man::info_hash_index::info_hashes_from_magnet(&ml) {
                            if !keys.contains(&key) {
                                keys.push(key);
                            }
                        }
                    }
                }
            }
        }
        if keys.is_empty()
            && let Some(hex) = self.get_bt_info_hash_hex().or_else(|| self.info_hash_hex())
            && let Some(key) =
                crate::request::request_group_man::info_hash_index::info_hash_from_hex(&hex)
        {
            keys.push(key);
        }
        if !keys.is_empty() {
            self.merge_bt_info_hash_keys(&keys);
            let mut hex_slot = self.bt_info_hash_hex.recover_mut();
            if hex_slot.is_none() {
                *hex_slot = status_hex_from_meta.or_else(|| Some(keys[0].to_hex()));
            }
        }
        keys
    }

    /// Known BT info hash hex (lowercase), derived from `bt_info_hash_keys()`.
    pub fn known_info_hash_hex(&self) -> Option<String> {
        self.bt_info_hash_keys()
            .into_iter()
            .next()
            .map(|key| key.to_hex())
    }
}
