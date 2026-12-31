//! Request group manager with active/reserved/stopped queue split.
//!
//! Mirrors C++ `RequestGroupMan` which uses two `IndexedList`s:
//! `requestGroups_` (active) and `reservedGroups_` (waiting), plus
//! `downloadResults_` (completed). The Rust version uses:
//! - `DashMap` for active groups (concurrent RPC reads)
//! - `VecDeque` for reserved groups (FIFO promotion order)
//! - `Vec` for stopped results (RPC `tellStopped` queries)

mod demotion;
#[cfg(feature = "bittorrent")]
mod ended_torrent;
pub mod info_hash_index;
mod promotion;
mod reserved;
mod start_permits;
mod stopped;

use dashmap::DashMap;
use std::sync::Arc;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering};
use tokio::sync::Notify;
use tracing::info;

use reserved::ReservedQueue;
use stopped::StoppedResults;

pub use info_hash_index::{IncomingTorrentJoin, InfoHashKey, TorrentJoinOutcome};
pub use reserved::PositionMode;
pub(crate) use reserved::QueueTurns;
pub use start_permits::StartPermits;

use super::global_net_stat::GlobalNetStat;
use super::request_group::{ActivitySignal, GroupId, RequestGroup};

static NEXT_EVENT_SCOPE_ID: AtomicU64 = AtomicU64::new(1);

/// Result of resolving an RPC GID or high-order hexadecimal prefix.
///
/// aria2 distinguishes malformed, missing, and ambiguous GIDs. Keeping that
/// distinction at the manager boundary prevents adapters from guessing with
/// a synthetic numeric ID and accidentally targeting a real task.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GroupIdResolution {
    Resolved(GroupId),
    NotFound,
    NotUnique,
    Invalid,
}

/// Request group manager with active/reserved/stopped queue split.
///
/// In C++ aria2, `RequestGroupMan` uses `IndexedList` for both active
/// and reserved groups. In Rust, we use `DashMap` for active groups
/// (enabling lock-free concurrent RPC reads) and `VecDeque` for reserved
/// groups (FIFO order with O(1) front removal during promotion).
pub struct RequestGroupMan {
    /// Canonical index of every non-terminal request group.
    ///
    /// `active` and `reserved` are scheduling stores, so moving a group
    /// between them must not make the group temporarily undiscoverable to
    /// RPC/C API callers. This index owns the lookup invariant and is removed
    /// only when a group leaves the manager for good.
    groups: DashMap<GroupId, Arc<std::sync::RwLock<RequestGroup>>>,
    /// Secondary index from BitTorrent info hash (v1 and/or v2) to live GID (TORR-01).
    info_hashes: std::sync::RwLock<std::collections::HashMap<InfoHashKey, GroupId>>,
    /// Active downloads — currently running with at least one in-flight command.
    /// Uses DashMap for concurrent RPC reads without blocking the engine loop.
    active: DashMap<GroupId, Arc<std::sync::RwLock<RequestGroup>>>,

    /// Stable activation order of active groups (Pathweft #870).
    active_order: std::sync::Mutex<Vec<GroupId>>,

    /// Counts starts and returns to the queue (Pathweft #870).
    queue_turn: AtomicU64,

    /// Reserved (waiting) downloads — queued but not yet started.
    pub(super) reserved: ReservedQueue,

    /// Serializes transitions between the canonical index and the active or
    /// reserved scheduling stores. RPC lifecycle calls may run concurrently
    /// with the engine's promotion and requeue passes.
    lifecycle_lock: std::sync::Mutex<()>,

    /// Completed/failed downloads — stored for RPC `tellStopped`.
    pub(super) stopped: StoppedResults,

    /// Maximum number of concurrent active downloads.
    /// 0 means unlimited. Mirrors C++ `maxConcurrentDownloads_`.
    max_concurrent: AtomicU32,

    /// Next GID for auto-generated group IDs.
    pub(crate) next_gid: AtomicU64,

    /// Process-unique identity used to scope events from this manager.
    event_scope_id: u64,

    /// Global download speed limit (bytes/sec).
    global_download_limit: std::sync::RwLock<Option<u64>>,

    /// Global upload speed limit (bytes/sec).
    global_upload_limit: std::sync::RwLock<Option<u64>>,

    /// Session transfer counters shared by all registered groups.
    global_net_stat: Arc<GlobalNetStat>,

    /// Wakes consumers waiting for the manager to become empty or non-empty.
    download_finished_notify: Arc<Notify>,

    /// Wakes snapshot observers when a group or its progress changes.
    activity_signal: Arc<ActivitySignal>,

    /// Records an explicit process-level force shutdown so the application
    /// can distinguish intentional termination from an ordinary failed run.
    force_shutdown_requested: std::sync::atomic::AtomicBool,

    /// Optional per-group start permits (Pathweft DL-48).
    start_permits: Arc<StartPermits>,

    /// Consecutive no-progress inactivity timeout attempts per group: (attempts, last_completed_length) (Pathweft #821).
    timeout_attempts: DashMap<GroupId, (u32, u64)>,
}

/// Where a run begins to count its ids. Two engines of one process that start in the same second share the events, so not the ids too.
fn first_gid() -> u64 {
    static LAST: AtomicU64 = AtomicU64::new(0);
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map_or(1, |now| now.as_secs() << 20);
    let next = |last: u64| now.max(last + (1 << 20));
    let last = LAST
        .fetch_update(Ordering::Relaxed, Ordering::Relaxed, |last| Some(next(last)))
        .unwrap_or_default();
    next(last)
}

impl RequestGroupMan {
    pub fn new() -> Self {
        info!("Initializing request group manager");

        RequestGroupMan {
            groups: DashMap::new(),
            info_hashes: std::sync::RwLock::new(std::collections::HashMap::new()),
            active: DashMap::new(),
            active_order: std::sync::Mutex::new(Vec::new()),
            queue_turn: AtomicU64::new(0),
            reserved: ReservedQueue::new(),
            lifecycle_lock: std::sync::Mutex::new(()),
            stopped: StoppedResults::new(),
            max_concurrent: AtomicU32::new(5), // Default matching aria2
            // Pathweft DL-16: ids never repeat from one run to the next (C++ aria2 draws them at random). Counted from 1, a new
            // download got the id of an old one, and with it that one's notes and source.
            next_gid: AtomicU64::new(first_gid()),
            event_scope_id: NEXT_EVENT_SCOPE_ID.fetch_add(1, Ordering::Relaxed),
            global_download_limit: std::sync::RwLock::new(None),
            global_upload_limit: std::sync::RwLock::new(None),
            global_net_stat: Arc::new(GlobalNetStat::default()),
            download_finished_notify: Arc::new(Notify::new()),
            activity_signal: Arc::new(ActivitySignal::new()),
            force_shutdown_requested: std::sync::atomic::AtomicBool::new(false),
            start_permits: Arc::new(StartPermits::new()),
            timeout_attempts: DashMap::new(),
        }
    }

    /// Record one inactivity timeout attempt for `gid` and return the consecutive
    /// no-progress attempt count. Resets to 1 whenever `completed_length` advanced.
    pub fn record_timeout_attempt(&self, gid: GroupId, completed_length: u64) -> u32 {
        let mut entry = self
            .timeout_attempts
            .entry(gid)
            .or_insert((0, completed_length));
        if completed_length > entry.1 {
            *entry = (1, completed_length);
        } else {
            entry.0 = entry.0.saturating_add(1);
            entry.1 = completed_length;
        }
        entry.0
    }

    /// Clear tracked inactivity timeout attempts when a group leaves the manager.
    pub fn clear_timeout_attempts(&self, gid: GroupId) {
        self.timeout_attempts.remove(&gid);
    }

    fn next_queue_turn(&self) -> u64 {
        self.queue_turn.fetch_add(1, Ordering::Relaxed) + 1
    }

    pub(super) fn record_active_order(&self, gid: GroupId) {
        let mut order = self
            .active_order
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        if !order.contains(&gid) {
            order.push(gid);
        }
    }

    pub(super) fn remove_active_order(&self, gid: GroupId) {
        let mut order = self
            .active_order
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        order.retain(|id| *id != gid);
    }

    pub(super) fn ordered_active(&self) -> Vec<(GroupId, Arc<std::sync::RwLock<RequestGroup>>)> {
        let order = self
            .active_order
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
            .clone();
        let mut result = Vec::with_capacity(self.active.len());
        let mut seen = std::collections::HashSet::with_capacity(self.active.len());
        for gid in order {
            if let Some(entry) = self.active.get(&gid)
                && seen.insert(gid)
            {
                result.push((gid, entry.value().clone()));
            }
        }
        if result.len() < self.active.len() {
            let mut extras: Vec<_> = self
                .active
                .iter()
                .filter(|entry| seen.insert(*entry.key()))
                .map(|entry| (*entry.key(), entry.value().clone()))
                .collect();
            extras.sort_by_key(|(gid, _)| gid.value());
            result.extend(extras);
        }
        result
    }

    pub fn start_permits(&self) -> Arc<StartPermits> {
        Arc::clone(&self.start_permits)
    }

    pub(crate) fn event_scope_id(&self) -> u64 {
        self.event_scope_id
    }

    fn lifecycle_guard(&self) -> std::sync::MutexGuard<'_, ()> {
        self.lifecycle_lock
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }
}

mod group_addition;
mod group_lookup;
mod lifecycle;
mod queries;

impl Default for RequestGroupMan {
    fn default() -> Self {
        Self::new()
    }
}

#[cfg(test)]
mod tests;
