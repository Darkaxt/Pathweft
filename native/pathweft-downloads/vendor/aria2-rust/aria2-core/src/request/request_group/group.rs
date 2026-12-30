//! RequestGroup struct definition and constructor.
//!
//! Each `RequestGroup` represents one download task, tracking its URIs,
//! status, progress, segments, and lifecycle control flags. Methods are
//! split across sub-modules for cohesion and to respect the 600-line
//! file size limit.

use std::collections::HashMap;
use std::sync::Arc;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize};

use tokio::sync::Notify;
use tracing::info;

use crate::download::DownloadContext;
use crate::rate_limiter::RateLimiter;
use crate::segment::Segment;

use super::activity::ActivitySignal;
use super::bt_peer_snapshot::BtPeerSnapshot;
use super::connection_state::ConnectionState;
use super::group_id::GroupId;
use super::halt_reason::{DownloadControlFlags, HaltReason};
use super::options::DownloadOptions;
use super::progress::AtomicProgress;
use super::result_code::DownloadResultCode;

/// A single download task managed by the engine.
///
/// Each `RequestGroup` owns:
/// - The initial URI list (transferred to `FileEntry` when `DownloadContext` is set)
/// - The current download status and control flags
/// - Lock-free progress counters for hot-path updates
/// - An optional `DownloadContext` with `FileEntry` objects that manage
///   the URI lifecycle (remaining → spent → results)
///
/// # Thread Safety
///
/// `RequestGroup` is `Send + Sync` — it uses `RwLock` and atomics for
/// interior mutability. It is typically shared via `Arc<RwLock<RequestGroup>>`
/// between the engine loop and RPC handlers.
///
/// # URI Lifecycle
///
/// URIs follow a 3-tier state machine (matching C++ `FileEntry`):
///
/// ```text
/// RequestGroup.uris (initial) → FileEntry.remaining_uris → FileEntry.spent_uris → FileEntry.uri_results
/// ```
///
/// When `set_download_context()` is called, the initial URIs are transferred
/// to the first `FileEntry`'s `remaining_uris`. After that, all URI lifecycle
/// operations delegate to `FileEntry` via `DownloadContext`.
pub struct RequestGroup {
    /// Group identifier — unique across the engine session.
    pub(super) gid: GroupId,
    /// Identity of the request manager that owns lifecycle events for this group.
    event_scope_id: u64,
    /// Initial URI list provided at construction time.
    ///
    /// These URIs are transferred to the first `FileEntry`'s `remaining_uris`
    /// when `set_download_context()` is called. After transfer, this field
    /// is still available for RPC queries that need the original URI list,
    /// but URI lifecycle operations should go through `DownloadContext`.
    pub(super) uris: Vec<Box<str>>,
    /// Metalink file name override, independent of the global `out` option.
    pub(super) output_name: std::sync::RwLock<Option<String>>,
    /// Effective local output path selected by the download command.
    ///
    /// This is updated after response metadata and collision resolution so
    /// RPC and UI consumers report the path that the writer actually uses.
    pub(super) resolved_output_path: std::sync::RwLock<Option<String>>,
    /// Pathweft DL-36: which file the finished download wrote, when its writer could prove it.
    pub(super) written_file: Option<String>,
    /// Download options — shared via `Arc` for cheap cloning.
    pub(super) options: Arc<DownloadOptions>,
    /// Live peer limit shared with the BT runtime and incoming listener.
    /// Runtime option changes publish here before returning to their caller.
    pub(crate) bt_max_peers_limit: Arc<AtomicUsize>,
    /// Live peer-exchange option observed by long-lived BitTorrent actors.
    pub(crate) bt_peer_exchange_enabled: Arc<AtomicBool>,
    /// Canonical option values captured when this task was created.
    ///
    /// The task owns this immutable snapshot so external adapters can report
    /// the same per-group options after later global configuration changes.
    /// Runtime changes stay separate in `runtime_options` and are overlaid
    /// only when they have actually taken effect.
    pub(super) option_snapshot: Option<HashMap<String, serde_json::Value>>,
    /// Successfully applied task-level runtime overrides.
    ///
    /// The typed fields in [`DownloadOptions`] remain the execution source for
    /// implemented options. This map preserves canonical options that are
    /// validated at the runtime seam but do not yet have a dedicated execution
    /// field, so adapters never report success and silently lose the value.
    pub(super) runtime_options: std::sync::RwLock<HashMap<String, serde_json::Value>>,
    /// Options deferred until the current command generation is restarted.
    pub pending_options: std::sync::RwLock<HashMap<String, serde_json::Value>>,
    /// Current download status.
    pub(super) status: std::sync::RwLock<super::status::DownloadStatus>,
    /// Allocated download segments.
    pub(super) segments: std::sync::RwLock<Vec<Segment>>,
    /// Timestamp when the download started.
    pub(super) start_time: std::sync::RwLock<Option<std::time::Instant>>,
    /// Timestamp when the download ended (completed, errored, or removed).
    pub(super) end_time: std::sync::RwLock<Option<std::time::Instant>>,

    /// Lock-free progress counters shared via `Arc` so the hot-path download
    /// code can update progress without acquiring the outer `RwLock`.
    pub progress: Arc<AtomicProgress>,
    /// BT piece bitfield.
    pub bt_bitfield: std::sync::RwLock<Option<Arc<std::sync::RwLock<Vec<u8>>>>>,
    /// Per-file write errors for BitTorrent multi-file downloads (0-based file index -> error).
    pub bt_file_errors: Arc<std::sync::RwLock<HashMap<usize, String>>>,
    /// Shared part file handle owned by this download so another download of
    /// the same info hash keeps the file alive if one is removed (Point 9).
    #[cfg(feature = "bittorrent")]
    pub bt_part_file:
        std::sync::RwLock<Option<Arc<crate::engine::bittorrent::torrent::part_file::PartFile>>>,
    /// Current active BT peer snapshots for read-only consumers.
    pub(crate) bt_peer_snapshots: Arc<std::sync::RwLock<Vec<BtPeerSnapshot>>>,

    /// Number of currently active protocol connections.
    ///
    /// This is deliberately separate from `num_commands` and from option
    /// limits such as HTTP `split` or BT `bt_max_peers`.  It is the value
    /// exposed through the shared status snapshot and is updated by the
    /// protocol schedulers while their real connections are active.
    pub(crate) connection_state: Arc<ConnectionState>,
    /// The addresses its running requests use (Pathweft PROG-20).
    pub(super) server_uses: Arc<super::ServerUses>,

    /// Changes when the group's URI sources are edited at runtime.
    pub(crate) uri_generation: Arc<AtomicU64>,
    /// Dedicated wake-up for schedulers waiting for source URI changes.
    pub(crate) uri_notify: Arc<Notify>,
    /// Changes when a torrent's file selection, pause, or priority changes live.
    pub(crate) bt_selection_generation: Arc<AtomicU64>,
    /// Dedicated wake-up for BT sessions waiting for live selection changes.
    pub(crate) bt_selection_notify: Arc<Notify>,
    /// Extra trackers joined onto a live torrent/magnet (TORR-01).
    pub(crate) bt_extra_trackers: std::sync::RwLock<Vec<String>>,
    /// The run ends by itself, as only paused files are left: started before it is gone, it has to start again.
    pub(crate) bt_waits_for_files: bool,
    /// See `close_bt_choice`.
    pub(crate) bt_choice_closed: bool,
    /// Changes when new trackers are joined onto a live torrent.
    pub(crate) bt_trackers_generation: Arc<AtomicU64>,
    /// Dedicated wake-up for BT sessions waiting for newly joined trackers.
    pub(crate) bt_trackers_notify: Arc<Notify>,
    /// Dedicated wake-up for an in-flight magnet when `.torrent` metadata arrives via join.
    pub(crate) bt_metadata_notify: Arc<Notify>,

    /// Download context — central metadata (file entries, piece hashes, attributes).
    /// In C++ aria2, `RequestGroup` owns `shared_ptr<DownloadContext> dctx_`.
    /// `None` until the download engine populates it.
    pub download_context: std::sync::RwLock<Option<Arc<DownloadContext>>>,

    // BT metadata fields (for session persistence enhancement)
    /// Number of pieces in the torrent (0 for non-BT downloads).
    pub bt_num_pieces: AtomicU32,
    /// Size of each piece in bytes (0 for non-BT downloads).
    pub bt_piece_length: AtomicU32,
    /// Info hash hex string for torrent identification (None for non-BT).
    pub bt_info_hash_hex: std::sync::RwLock<Option<String>>,
    /// Cached canonical info-hash keys (v1 and/or v2) so lookups and removals
    /// never re-parse multi-megabyte torrent descriptions (TORR-01).
    pub(crate) bt_info_hash_keys:
        std::sync::RwLock<Vec<crate::request::request_group_man::InfoHashKey>>,
    /// Owned BT metadata retained when the live download context is released.

    /// Handle to the download's `RateLimiter` for dynamic rate adjustment.
    /// `None` until the download engine wires up a `ThrottledWriter`.
    pub rate_limiter: std::sync::RwLock<Option<RateLimiter>>,

    /// Shared session transfer counters injected by `RequestGroupMan`.
    pub(super) global_net_stat:
        std::sync::RwLock<Option<Arc<crate::request::global_net_stat::GlobalNetStat>>>,

    // ── Lifecycle control flags (C++ haltRequested_/forceHaltRequested_/pauseRequested_) ──
    /// Number of in-flight command tasks for this group.
    /// When this reaches 0, the group can be demoted from active to stopped.
    pub num_commands: AtomicU32,

    /// Atomic control flags for halt/pause/force-halt/restart signals.
    /// Checked by hot download loops without acquiring the `RwLock` on status.
    pub control_flags: DownloadControlFlags,

    /// Notifies download tasks when a lifecycle control or status changes.
    ///
    /// This is deliberately separate from the atomic flags: the flags remain
    /// the source of truth, while the notification only wakes an async waiter
    /// so it can re-check those flags when a lifecycle event occurs.
    pub lifecycle_notify: Arc<Notify>,

    /// Manager-wide signal used by snapshot observers such as the console UI.
    /// It is injected when the group enters a `RequestGroupMan`.
    pub(super) activity_signal: OnceLock<Arc<ActivitySignal>>,

    /// Reason why the download was halted.
    pub halt_reason: std::sync::RwLock<HaltReason>,

    /// Its last start and return, for its place in the queue.
    pub(crate) queue_turns: crate::request::request_group_man::QueueTurns,

    /// Token shared with in-flight file allocation entries for this run.
    pub(super) alloc_cancel: std::sync::RwLock<Arc<AtomicBool>>,

    /// Last error code recorded for this download.
    pub last_error_code: std::sync::RwLock<DownloadResultCode>,

    /// Last error message recorded for this download.
    pub last_error_message: std::sync::RwLock<String>,

    /// Last real peer connection observed by an HTTP/FTP command.
    /// This is a snapshot only; protocol tasks remain the owners of sockets.
    pub connection_contexts: std::sync::RwLock<Vec<crate::network::ConnectionContext>>,

    /// Whether any command in the current command generation failed.
    pub command_failure: AtomicBool,

    /// Number of URI attempts that failed because the remote did not support
    /// resuming. Mirrors C++ `RequestGroup::resumeFailureCount_`.
    pub resume_failure_count: AtomicU32,

    /// Number of HTTP/FTP not-found responses observed for this group.
    /// Mirrors C++ `RequestGroup::fileNotFoundCount_`.
    pub file_not_found_count: AtomicU32,

    /// Whether saving the .aria2 control file is currently enabled.
    /// Disabled during hash checking to prevent corrupt state.
    pub save_control_file_enabled: std::sync::RwLock<std::sync::atomic::AtomicBool>,

    /// Whether the BitTorrent payload has completed and this group is now
    /// seed-only. Seed-only groups remain available for seeding but do not
    /// consume the normal active-download concurrency budget.
    pub seed_only: AtomicBool,

    /// Output path whose sidecar `.aria2` file belongs to this group.
    pub control_file_path: std::sync::RwLock<Option<std::path::PathBuf>>,

    /// Optional dependency that must be resolved before this group
    /// can be promoted from reserved to active.
    pub dependency: std::sync::RwLock<Option<Arc<dyn super::dependency::Dependency>>>,

    /// GID of the parent download that spawned this one.
    ///
    /// Mirrors C++ `RequestGroup::following_`. Set when a post-download
    /// handler creates child groups (e.g. Metalink → child downloads,
    /// torrent → magnet). Used by RPC `following` field and for
    /// parent-child relationship tracking.
    pub following_gid: std::sync::RwLock<Option<GroupId>>,

    /// GIDs of downloads spawned by this one.
    ///
    /// Mirrors C++ `RequestGroup::followedBy_`. Populated when a
    /// post-download handler creates child groups from this download.
    /// Used by RPC `followedBy` field.
    pub followed_by_gids: std::sync::RwLock<Vec<GroupId>>,

    /// GID of the download this group belongs to.
    ///
    /// Mirrors C++ `RequestGroup::belongsToGID_`, used for child downloads
    /// such as Metalink/torrent follow-up groups.
    pub belongs_to_gid: std::sync::RwLock<Option<GroupId>>,

    /// Provenance of the metadata that created this group.
    ///
    /// Mirrors C++ `RequestGroup::metadataInfo_`. It is intentionally kept
    /// separate from parent/child GIDs because metadata provenance can be
    /// data-only and does not itself imply a generated child.
    pub metadata_info: std::sync::RwLock<Option<super::metadata_info::MetadataInfo>>,

    /// In-memory torrent metadata supplied by a CLI/RPC caller (shared via Arc).
    #[cfg(feature = "bittorrent")]
    pub bt_metadata_data: std::sync::RwLock<Option<crate::session::bt_metadata_store::BtMetadata>>,
    /// What a save keeps of a description that `bt_metadata_data` does not hold; it counts for nothing else.
    #[cfg(feature = "bittorrent")]
    pub saved_bt_metadata:
        std::sync::RwLock<Option<crate::session::bt_metadata_store::SavedBtMetadata>>,
    /// Pathweft (#854): set by `note_private` and never taken back.
    pub(super) known_private: AtomicBool,
    /// Pathweft (#863): the trackers its description names, also before its files are listed.
    #[cfg(feature = "bittorrent")]
    pub(super) described_trackers: std::sync::RwLock<Vec<Vec<String>>>,
    /// Pathweft (#865): the torrent's own display name learned once from its description.
    #[cfg(feature = "bittorrent")]
    pub(super) described_name: std::sync::RwLock<Option<String>>,

    /// The web seeds of its torrent. See `web_seeds`.
    #[cfg(feature = "bittorrent")]
    pub(super) web_seeds: std::sync::RwLock<Vec<String>>,
    /// The parts that files of its link list were fetched into and that may still be there.
    pub(super) metalink_stages: std::sync::RwLock<Vec<std::path::PathBuf>>,

    /// Whether this group uses the C++ `MemoryPreDownloadHandler` semantics.
    ///
    /// This is separate from protocol-specific metadata slots because the
    /// flag describes the source download lifecycle, not the type of bytes
    /// eventually parsed by a post-download handler.
    pub in_memory_download: AtomicBool,
    /// Bytes collected by an in-memory source download.
    pub in_memory_data: std::sync::RwLock<Option<std::sync::Arc<Vec<u8>>>>,
    /// Content-Type observed for the source response.
    pub content_type: std::sync::RwLock<Option<String>>,

    /// Raw Metalink document and selected file index for manager-owned fallback execution.
    #[cfg(feature = "metalink")]
    pub metalink_data: std::sync::RwLock<Option<Vec<u8>>>,
    /// Pathweft PROG-15: the checksum its metalink gives this file, as the option `checksum` has it. The session keeps it.
    pub metalink_checksum: std::sync::RwLock<Option<String>>,
    #[cfg(feature = "metalink")]
    pub metalink_file_index: std::sync::RwLock<Option<usize>>,
    /// Parsed, normalized Metalink file for the current in-memory generation.
    /// Restored groups leave this empty and reconstruct the file from the
    /// persisted source document and index.
    #[cfg(feature = "metalink")]
    pub(crate) parsed_metalink_file:
        std::sync::RwLock<Option<Arc<aria2_protocol::metalink::parser::MetalinkFile>>>,
    /// Base URI used when the Metalink source was parsed.
    #[cfg(feature = "metalink")]
    pub metalink_base_uri: std::sync::RwLock<Option<String>>,
}

impl RequestGroup {
    /// Create a new `RequestGroup` with the given GID, URIs, and options.
    ///
    /// The group starts in `Waiting` status with no in-flight commands.
    /// URIs are stored in the `uris` field and will be transferred to the
    /// first `FileEntry` when `set_download_context()` is called.
    pub fn new(gid: GroupId, uris: Vec<String>, options: DownloadOptions) -> Self {
        info!("Creating request group #{}", gid.value());
        let bt_max_peers_limit = Arc::new(AtomicUsize::new(options.bt_max_peers));
        let bt_peer_exchange_enabled = Arc::new(AtomicBool::new(options.enable_peer_exchange));
        let marked_private = uris
            .iter()
            .any(|uri| aria2_protocol::bittorrent::magnet::is_marked_private(uri));

        let mut initial_hash_keys = Vec::new();
        #[cfg(feature = "bittorrent")]
        for uri in &uris {
            let trimmed = uri.trim();
            if trimmed.to_ascii_lowercase().starts_with("magnet:?")
                && let Ok(magnet) = aria2_protocol::bittorrent::magnet::MagnetLink::parse(trimmed)
            {
                for key in
                    crate::request::request_group_man::info_hash_index::info_hashes_from_magnet(
                        &magnet,
                    )
                {
                    if !initial_hash_keys.contains(&key) {
                        initial_hash_keys.push(key);
                    }
                }
            }
        }

        RequestGroup {
            gid,
            event_scope_id: 0,
            uris: uris.into_iter().map(String::into_boxed_str).collect(),
            output_name: std::sync::RwLock::new(None),
            resolved_output_path: std::sync::RwLock::new(None),
            written_file: None,
            options: Arc::new(options),
            bt_max_peers_limit,
            bt_peer_exchange_enabled,
            option_snapshot: None,
            runtime_options: std::sync::RwLock::new(HashMap::new()),
            pending_options: std::sync::RwLock::new(HashMap::new()),
            status: std::sync::RwLock::new(super::status::DownloadStatus::Waiting),
            segments: std::sync::RwLock::new(Vec::new()),
            start_time: std::sync::RwLock::new(None),
            end_time: std::sync::RwLock::new(None),
            progress: Arc::new(AtomicProgress::new()),
            bt_bitfield: std::sync::RwLock::new(None),
            bt_file_errors: Arc::new(std::sync::RwLock::new(HashMap::new())),
            #[cfg(feature = "bittorrent")]
            bt_part_file: std::sync::RwLock::new(None),
            bt_peer_snapshots: Arc::new(std::sync::RwLock::new(Vec::new())),
            connection_state: Arc::new(ConnectionState::new()),
            server_uses: Arc::default(),
            uri_generation: Arc::new(AtomicU64::new(0)),
            uri_notify: Arc::new(Notify::new()),
            bt_selection_generation: Arc::new(AtomicU64::new(0)),
            bt_selection_notify: Arc::new(Notify::new()),
            bt_extra_trackers: std::sync::RwLock::new(Vec::new()),
            bt_choice_closed: false,
            bt_waits_for_files: false,
            bt_trackers_generation: Arc::new(AtomicU64::new(0)),
            bt_trackers_notify: Arc::new(Notify::new()),
            bt_metadata_notify: Arc::new(Notify::new()),
            download_context: std::sync::RwLock::new(None),
            bt_num_pieces: AtomicU32::new(0),
            bt_piece_length: AtomicU32::new(0),
            bt_info_hash_hex: std::sync::RwLock::new(None),
            bt_info_hash_keys: std::sync::RwLock::new(initial_hash_keys),
            rate_limiter: std::sync::RwLock::new(None),
            global_net_stat: std::sync::RwLock::new(None),
            num_commands: AtomicU32::new(0),
            control_flags: DownloadControlFlags::new(),
            lifecycle_notify: Arc::new(Notify::new()),
            activity_signal: OnceLock::new(),
            halt_reason: std::sync::RwLock::new(HaltReason::None),
            queue_turns: Default::default(),
            alloc_cancel: std::sync::RwLock::new(Arc::new(AtomicBool::new(false))),
            last_error_code: std::sync::RwLock::new(DownloadResultCode::UnknownError),
            last_error_message: std::sync::RwLock::new(String::new()),
            connection_contexts: std::sync::RwLock::new(Vec::new()),
            command_failure: AtomicBool::new(false),
            resume_failure_count: AtomicU32::new(0),
            file_not_found_count: AtomicU32::new(0),
            save_control_file_enabled: std::sync::RwLock::new(std::sync::atomic::AtomicBool::new(
                true,
            )),
            seed_only: AtomicBool::new(false),
            control_file_path: std::sync::RwLock::new(None),
            dependency: std::sync::RwLock::new(None),
            following_gid: std::sync::RwLock::new(None),
            followed_by_gids: std::sync::RwLock::new(Vec::new()),
            belongs_to_gid: std::sync::RwLock::new(None),
            metadata_info: std::sync::RwLock::new(None),
            #[cfg(feature = "bittorrent")]
            bt_metadata_data: std::sync::RwLock::new(None),
            #[cfg(feature = "bittorrent")]
            saved_bt_metadata: std::sync::RwLock::new(None),
            known_private: AtomicBool::new(marked_private),
            #[cfg(feature = "bittorrent")]
            described_trackers: std::sync::RwLock::default(),
            #[cfg(feature = "bittorrent")]
            described_name: std::sync::RwLock::default(),
            #[cfg(feature = "bittorrent")]
            web_seeds: std::sync::RwLock::default(),
            metalink_stages: std::sync::RwLock::default(),
            in_memory_download: AtomicBool::new(false),
            in_memory_data: std::sync::RwLock::new(None),
            content_type: std::sync::RwLock::new(None),
            #[cfg(feature = "metalink")]
            metalink_data: std::sync::RwLock::new(None),
            metalink_checksum: std::sync::RwLock::new(None),
            #[cfg(feature = "metalink")]
            metalink_file_index: std::sync::RwLock::new(None),
            #[cfg(feature = "metalink")]
            parsed_metalink_file: std::sync::RwLock::new(None),
            #[cfg(feature = "metalink")]
            metalink_base_uri: std::sync::RwLock::new(None),
        }
    }

    pub(crate) fn event_scope_id(&self) -> u64 {
        self.event_scope_id
    }

    pub(crate) fn set_event_scope_id(&mut self, scope_id: u64) {
        self.event_scope_id = scope_id;
    }

    pub fn bt_file_errors_handle(&self) -> Arc<std::sync::RwLock<HashMap<usize, String>>> {
        Arc::clone(&self.bt_file_errors)
    }

    pub fn bt_file_error(&self, file_index: usize) -> Option<String> {
        self.bt_file_errors
            .read()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .get(&file_index)
            .cloned()
    }

    pub fn clear_bt_file_errors(&self) {
        self.bt_file_errors
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .clear();
    }

    #[cfg(feature = "bittorrent")]
    pub fn set_bt_part_file(
        &self,
        part_file: Option<Arc<crate::engine::bittorrent::torrent::part_file::PartFile>>,
    ) {
        *self
            .bt_part_file
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner) = part_file;
    }

    /// Remove this torrent's part file if `pathweft-part-dir` is configured
    /// and no other download in this process still holds a handle to it.
    pub fn remove_bt_part_file(&self) {
        #[cfg(feature = "bittorrent")]
        let owned = self
            .bt_part_file
            .write()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .take();
        if let Some(part_dir) = self.options().pathweft_part_dir.as_deref()
            && let Some(info_hash) = self.get_bt_info_hash_hex()
        {
            let path = std::path::PathBuf::from(part_dir).join(format!("{info_hash}.part"));
            #[cfg(feature = "bittorrent")]
            {
                let _ = crate::engine::bittorrent::torrent::part_file::PartFile::remove_if_unused(
                    &path, owned,
                );
            }
            #[cfg(not(feature = "bittorrent"))]
            {
                let _ = std::fs::remove_file(path);
            }
        }
    }
}
