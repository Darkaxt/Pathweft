//! Rich download result for RPC consumers.
//!
//! Mirrors C++ `DownloadResult` which carries the full download snapshot
//! for `aria2.tellStatus`, `aria2.tellStopped`, `aria2.getDownloadResult`
//! RPC methods. Contains GID, progress stats, file entries, BT info hash,
//! and relationship GIDs (followedBy / following / belongsTo).

use serde::{Deserialize, Serialize};

#[cfg(feature = "bittorrent")]
use crate::download::download_context::{ContextAttributeType, TorrentAttribute};

use super::GroupId;
use super::result_code::DownloadResultCode;
use super::status::DownloadStatus;
use crate::segment::piece_storage::BitfieldMan;

/// File entry within a download result.
///
/// Mirrors C++ `FileData` / `FileEntry` information exposed by RPC.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct FileEntry {
    /// File index (1-based, matching C++ convention).
    pub index: usize,
    /// Its path inside the torrent; empty for any other download.
    #[serde(default)]
    pub name: String,
    /// File path relative to download directory.
    pub path: String,
    /// Total file length in bytes.
    pub length: u64,
    /// Completed bytes for this file.
    pub completed_length: u64,
    /// Whether this file is selected for download.
    pub selected: bool,
    /// URIs associated with this file.
    pub uris: Vec<UriEntry>,
}

/// URI entry within a file entry.
///
/// Mirrors C++ `URIResult` exposed by RPC.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct UriEntry {
    /// The URI string.
    pub uri: String,
    /// Current status of this URI ("used", "waiting", "spent").
    pub status: String,
}

/// BitTorrent metadata retained with a stopped result for RPC snapshots.
///
/// The live download context is released when a group is demoted. Keeping
/// this small owned projection preserves the original aria2 stopped-status
/// fields without retaining protocol state or sockets.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct BittorrentResultMetadata {
    pub announce_list: Vec<Vec<String>>,
    pub comment: Option<String>,
    pub creation_date: Option<i64>,
    pub mode: Option<String>,
    pub name: Option<String>,
}

#[cfg(feature = "bittorrent")]
impl BittorrentResultMetadata {
    pub(crate) fn from_torrent_attribute(attribute: &TorrentAttribute) -> Self {
        let mode = match attribute.mode {
            crate::download::download_context::BtFileMode::Single => "single",
            crate::download::download_context::BtFileMode::Multi => "multi",
        };
        Self {
            announce_list: attribute.announce_list.clone(),
            comment: (!attribute.comment.is_empty()).then(|| attribute.comment.clone()),
            creation_date: (attribute.creation_date != 0).then_some(attribute.creation_date),
            mode: Some(mode.to_string()),
            name: (!attribute.name.is_empty()).then(|| attribute.name.clone()),
        }
    }
}

/// Rich download result for RPC consumers.
///
/// Mirrors C++ `DownloadResult` with all fields needed for
/// `aria2.tellStatus`, `aria2.tellStopped`, and `aria2.getDownloadResult`.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DownloadResult {
    // ── Identity ────────────────────────────────────────────────────────
    /// GID of the download this result refers to.
    pub gid: GroupId,
    /// Download status at the time of result creation.
    pub status: DownloadStatus,
    /// Structured result code.
    pub code: DownloadResultCode,
    /// Human-readable error / status message.
    pub message: String,
    /// The request-option snapshot owned by this terminal result.
    ///
    /// C++ aria2 retains the group's `Option` so `aria2.getOption` continues
    /// to work after the request group has moved into stopped storage. This
    /// is adapter-facing state, not part of the serialized result payload.
    #[serde(skip)]
    option_snapshot: Option<std::collections::HashMap<String, serde_json::Value>>,
    /// Pathweft (#868): what the session keeps of the options of a download without such a snapshot, as one that the engine
    /// made of a torrent or a metalink: its folder with them.
    #[serde(skip)]
    options_without_snapshot: Option<std::collections::HashMap<String, String>>,

    // ── Progress ────────────────────────────────────────────────────────
    /// Total length of the download in bytes.
    pub total_length: u64,
    /// Completed length in bytes.
    pub completed_length: u64,
    /// Total uploaded bytes (BT only, 0 for non-BT).
    pub upload_length: u64,
    /// Download speed in bytes/sec at the time of snapshot.
    pub download_speed: u64,
    /// Upload speed in bytes/sec at the time of snapshot (BT only).
    pub upload_speed: u64,
    /// Total number of pieces.
    pub num_pieces: u32,
    /// Piece length in bytes.
    pub piece_length: u32,
    /// Bitfield representing completed pieces (hex string for RPC).
    /// Empty string if not applicable.
    pub bitfield: String,

    // ── Relationships ──────────────────────────────────────────────────
    /// GIDs of downloads that were spawned by this one
    /// (e.g. Metalink → child downloads, torrent → magnet).
    pub followed_by: Vec<GroupId>,
    /// GID of the parent download that spawned this one.
    pub following: Option<GroupId>,
    /// GID of the download this one belongs to (e.g. BT parent).
    pub belongs_to: Option<GroupId>,

    // ── File info ──────────────────────────────────────────────────────
    /// Download directory.
    pub dir: String,
    /// File entries for multi-file downloads.
    pub files: Vec<FileEntry>,
    /// BT info hash (empty string for non-BT).
    pub info_hash: String,
    /// BT metadata needed after the live download context is released.
    pub bt_metadata: Option<BittorrentResultMetadata>,
    /// Raw torrent metadata retained only for session entries that may be
    /// written after this result has been detached from its RequestGroup.
    #[cfg(feature = "bittorrent")]
    #[serde(skip)]
    bt_metadata_data: Option<crate::session::bt_metadata_store::SavedBtMetadata>,
    /// The torrent's own addresses, for the session too: those of `files` are only its web seeds, and it may have none.
    #[cfg(feature = "bittorrent")]
    #[serde(skip)]
    torrent_uris: Vec<String>,
    /// Pathweft (#863): the torrent's own trackers by tier. They stay out of what is written of a result, as one may hold a key.
    #[serde(skip)]
    pub own_trackers: Vec<Vec<String>>,
    /// Pathweft (#824, #885): what the download that is started in its place takes over.
    #[serde(skip)]
    carried: super::carried::Carried,

    // ── Metadata ───────────────────────────────────────────────────────
    /// Download context attributes (e.g. CTX_ATTR_ED2K for aria2-next).
    pub attrs: std::collections::HashMap<String, String>,
    /// Declared output name (e.g. from a Metalink file entry) preserved across stops (#882).
    #[serde(skip)]
    output_name: Option<String>,
    /// Whether this was an in-memory download (metadata exchange only).
    pub in_memory_download: bool,
    /// Session download length (bytes downloaded since session start).
    pub session_download_length: u64,
    /// Session time (seconds since session start).
    pub session_time: u64,
}

impl DownloadResult {
    /// Create a new download result with identity fields and defaults.
    pub fn new(gid: GroupId, status: DownloadStatus, code: DownloadResultCode) -> Self {
        let message = match code {
            DownloadResultCode::Finished => "OK".to_string(),
            DownloadResultCode::Removed => "Download removed by user".to_string(),
            DownloadResultCode::InProgress => "Download interrupted by shutdown".to_string(),
            _ => format!("{}", code),
        };

        Self {
            gid,
            status,
            code,
            message,
            option_snapshot: None,
            options_without_snapshot: None,
            total_length: 0,
            completed_length: 0,
            upload_length: 0,
            download_speed: 0,
            upload_speed: 0,
            num_pieces: 0,
            piece_length: 0,
            bitfield: String::new(),
            followed_by: Vec::new(),
            following: None,
            belongs_to: None,
            dir: String::new(),
            files: Vec::new(),
            info_hash: String::new(),
            bt_metadata: None,
            #[cfg(feature = "bittorrent")]
            bt_metadata_data: None,
            #[cfg(feature = "bittorrent")]
            torrent_uris: Vec::new(),
            own_trackers: Vec::new(),
            carried: Default::default(),
            attrs: std::collections::HashMap::new(),
            output_name: None,
            in_memory_download: false,
            session_download_length: 0,
            session_time: 0,
        }
    }

    pub(crate) fn set_option_snapshot(
        &mut self,
        options: Option<std::collections::HashMap<String, serde_json::Value>>,
    ) {
        self.option_snapshot = options;
    }

    /// Return the option state captured when the request became terminal.
    pub fn option_snapshot(&self) -> Option<&std::collections::HashMap<String, serde_json::Value>> {
        self.option_snapshot.as_ref()
    }

    /// Pathweft (#858): the settings it stopped with, as `RequestGroup::told_options` tells those of a running one.
    pub fn told_options(
        &self,
        global: std::collections::HashMap<String, serde_json::Value>,
    ) -> std::collections::HashMap<String, serde_json::Value> {
        let mut options = match (&self.option_snapshot, &self.options_without_snapshot) {
            (Some(snapshot), _) => snapshot.clone(),
            (None, Some(own)) => {
                super::options_ops::told_without_snapshot(global, own, !self.info_hash.is_empty())
            }
            (None, None) => global,
        };
        if self.attrs.get("pathweftPrivate").is_some_and(|value| value == "true") {
            super::RequestGroup::off_if_private(&mut options);
        }
        self.carried.tell_list_name(&mut options);
        options
    }

    pub(crate) fn set_options_without_snapshot(
        &mut self,
        options: std::collections::HashMap<String, String>,
    ) {
        self.options_without_snapshot = Some(options);
    }

    pub(crate) fn options_without_snapshot(
        &self,
    ) -> Option<&std::collections::HashMap<String, String>> {
        self.options_without_snapshot.as_ref()
    }

    /// The description it was stopped with, for the session.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn bt_metadata_to_save(
        &self,
    ) -> Option<&crate::session::bt_metadata_store::SavedBtMetadata> {
        self.bt_metadata_data.as_ref()
    }

    #[cfg(feature = "bittorrent")]
    pub(crate) fn torrent_uris(&self) -> &[String] {
        &self.torrent_uris
    }

    /// Create a successful result (convenience for tests).
    pub fn finished() -> Self {
        Self {
            gid: GroupId(0),
            status: DownloadStatus::Complete,
            code: DownloadResultCode::Finished,
            message: String::from("OK"),
            option_snapshot: None,
            options_without_snapshot: None,
            total_length: 0,
            completed_length: 0,
            upload_length: 0,
            download_speed: 0,
            upload_speed: 0,
            num_pieces: 0,
            piece_length: 0,
            bitfield: String::new(),
            followed_by: Vec::new(),
            following: None,
            belongs_to: None,
            dir: String::new(),
            files: Vec::new(),
            info_hash: String::new(),
            bt_metadata: None,
            #[cfg(feature = "bittorrent")]
            bt_metadata_data: None,
            #[cfg(feature = "bittorrent")]
            torrent_uris: Vec::new(),
            own_trackers: Vec::new(),
            carried: Default::default(),
            attrs: std::collections::HashMap::new(),
            output_name: None,
            in_memory_download: false,
            session_download_length: 0,
            session_time: 0,
        }
    }

    /// Create a result for a user-removed download.
    pub fn removed() -> Self {
        Self {
            gid: GroupId(0),
            status: DownloadStatus::Removed,
            code: DownloadResultCode::Removed,
            message: String::from("Download removed by user"),
            ..Self::finished()
        }
    }

    /// Create a result for an interrupted (shutdown) download.
    pub fn in_progress() -> Self {
        Self {
            gid: GroupId(0),
            status: DownloadStatus::Active,
            code: DownloadResultCode::InProgress,
            message: String::from("Download interrupted by shutdown"),
            ..Self::finished()
        }
    }

    /// Create a result for a paused download.
    pub fn paused() -> Self {
        Self {
            gid: GroupId(0),
            status: DownloadStatus::Paused,
            // C++ has no paused error code. A paused task is not normally
            // stored as a stopped result; keep this constructor wire-safe for
            // callers that need a snapshot before requeueing.
            code: DownloadResultCode::UnknownError,
            message: String::from("Download paused"),
            ..Self::finished()
        }
    }

    /// Create an error result with a specific code and message.
    pub fn error(code: DownloadResultCode, message: impl Into<String>) -> Self {
        Self {
            gid: GroupId(0),
            status: DownloadStatus::Error(String::new()),
            code,
            message: message.into(),
            ..Self::finished()
        }
    }

    /// Get the GID as a hex string (for RPC compatibility).
    pub fn gid_hex(&self) -> String {
        self.gid.to_hex_string()
    }

    /// Fill in progress stats from the given `RequestGroup`.
    ///
    /// Reads completed-byte counters, `dir`, and `info_hash` from the group.
    fn effective_option_bool(&self, key: &str, default: bool) -> bool {
        self.option_snapshot
            .as_ref()
            .and_then(|snapshot| snapshot.get(key))
            .and_then(crate::request::request_group::option_value_to_string)
            .or_else(|| {
                self.options_without_snapshot
                    .as_ref()
                    .and_then(|map| map.get(key))
                    .cloned()
            })
            .and_then(|value| value.parse::<bool>().ok())
            .unwrap_or(default)
    }

    /// Single session-retention decision for both the stopped row and its
    /// torrent description, falling back to typed options when no snapshot exists (#881).
    pub(crate) fn should_save_in_session(&self) -> bool {
        match self.code {
            DownloadResultCode::Finished | DownloadResultCode::Removed => {
                self.effective_option_bool("force-save", false)
            }
            DownloadResultCode::InProgress => true,
            DownloadResultCode::ResourceNotFound | DownloadResultCode::MaxFileNotFound => {
                self.effective_option_bool("save-not-found", true)
            }
            _ => true,
        }
    }

    /// Return raw torrent bytes retained on this stopped result when readable (#824).
    #[cfg(feature = "bittorrent")]
    pub fn bt_metadata_bytes(&self) -> Option<&[u8]> {
        match self.bt_metadata_data.as_ref() {
            Some(crate::session::bt_metadata_store::SavedBtMetadata::Here(meta)) => {
                Some(meta.as_slice())
            }
            _ => None,
        }
    }

    /// The web seeds of its torrent (#824) as they were given; those of `files` have the path of the file.
    #[cfg(feature = "bittorrent")]
    pub fn web_seeds(&self) -> &[String] {
        self.carried.web_seeds()
    }

    /// Those that a file of it still used.
    #[cfg(feature = "bittorrent")]
    pub fn told_web_seeds(&self) -> &[String] {
        self.carried.told_web_seeds()
    }

    pub(super) fn carried(&self) -> &super::carried::Carried {
        &self.carried
    }

    /// Append `ws=` web seeds to a fallback magnet URI when metadata bytes are absent (#824).
    #[cfg(feature = "bittorrent")]
    pub fn append_web_seeds_to_magnet(magnet: &str, seeds: &[String]) -> String {
        if seeds.is_empty() {
            return magnet.to_string();
        }
        let Ok(mut parsed) = reqwest::Url::parse(magnet) else {
            return magnet.to_string();
        };
        let mut missing = seeds.to_vec();
        missing.retain(|seed| !parsed.query_pairs().any(|(key, value)| key == "ws" && value == *seed));
        for seed in missing {
            parsed.query_pairs_mut().append_pair("ws", &seed);
        }
        parsed.into()
    }

    /// See `RequestGroup::told_stages`.
    pub fn told_stages(&self) -> Vec<String> {
        self.carried.told_stages()
    }

    /// Return the declared output name captured from the group when it stopped.
    pub fn output_name(&self) -> Option<&str> {
        self.output_name.as_deref()
    }

    /// Transfer speeds are always zero in a stopped result, matching aria2's
    /// `gatherStoppedDownload` contract; live speeds remain on the active
    /// `RequestGroup` status path.
    pub fn fill_from_group(&mut self, group: &super::RequestGroup) {
        self.total_length = group.total_length();
        self.completed_length = group.completed_length();
        self.upload_length = group.upload_length();
        self.download_speed = 0;
        self.upload_speed = 0;
        self.session_time = group.elapsed_time().map_or(0, |elapsed| elapsed.as_secs());
        self.dir = group.options().dir.clone().unwrap_or_default();
        self.output_name = group.output_name();
        self.carried = group.carried();
        self.info_hash = group
            .info_hash_hex()
            .or_else(|| group.get_bt_info_hash_hex())
            .unwrap_or_default();
        self.in_memory_download = group.is_in_memory_download();
        // Pathweft DL-36.
        if let Some(written) = group.written_file() {
            self.attrs.insert("writtenFile".into(), written.into());
        }
        // Pathweft PROG-15.
        if let Some(mark) = &group.options().pathweft_mark {
            self.attrs.insert("pathweftMark".into(), mark.clone());
        }
        // Pathweft (#966).
        if let Some(listed) = &group.options().pathweft_listed {
            self.attrs.insert("pathweftListed".into(), listed.clone());
        }
        // Pathweft DL-38.
        if let Some(size) = group.options().pathweft_size {
            self.attrs.insert("pathweftSize".into(), size.to_string());
        }
        // Pathweft (#841).
        if group.is_private_torrent() {
            self.attrs.insert("pathweftPrivate".into(), "true".into());
        }

        #[cfg(feature = "bittorrent")]
        {
            self.own_trackers = group.own_trackers();
            self.bt_metadata = group.get_download_context().and_then(|context| {
                context
                    .get_attribute(ContextAttributeType::BitTorrent)
                    .and_then(|value| value.downcast_ref::<TorrentAttribute>())
                    .map(BittorrentResultMetadata::from_torrent_attribute)
            });

            if self.should_save_in_session() {
                self.bt_metadata_data = group.bt_metadata_to_save();
                if self.bt_metadata_data.is_some() {
                    self.torrent_uris = group.uris().iter().map(|uri| uri.to_string()).collect();
                }
            }
        }

        let fallback_path = {
            if let Some(path) = group.resolved_output_path() {
                path
            } else {
                let options = group.options();
                let name = group
                    .output_name()
                    .or_else(|| options.out.clone())
                    .or_else(|| {
                        group
                            .uris()
                            .first()
                            .map(|uri| crate::validation::uri::sanitize_filename_from_uri(uri))
                    })
                    .unwrap_or_default();
                match options.dir.as_deref().filter(|dir| !dir.is_empty()) {
                    Some(dir) if !name.is_empty() => std::path::PathBuf::from(dir)
                        .join(name)
                        .to_string_lossy()
                        .into_owned(),
                    _ => name,
                }
            }
        };
        let resolved_path = group.resolved_output_path();
        let completion = bt_completion_bitfield(group);
        let files = if let Some(context) = group.get_download_context() {
            context
                .get_file_entries()
                .iter()
                .enumerate()
                .map(|(index, file)| {
                    let path = if index == 0 {
                        resolved_path
                            .clone()
                            .unwrap_or_else(|| file.effective_path())
                    } else {
                        file.effective_path()
                    };
                    let completed_length = completion
                        .as_ref()
                        .map(|bitfield| {
                            bitfield.get_offset_completed_length(file.offset(), file.length())
                        })
                        .unwrap_or_else(|| {
                            self.completed_length
                                .saturating_sub(file.offset())
                                .min(file.length())
                        });
                    let (remaining_uris, spent_uris, _) = file.uri_state_snapshot();
                    let uris = spent_uris
                        .iter()
                        .chain(remaining_uris.iter())
                        .cloned()
                        .map(|uri| {
                            let status = if remaining_uris.iter().any(|value| value == &uri) {
                                "waiting"
                            } else if spent_uris.iter().any(|value| value == &uri) {
                                "used"
                            } else {
                                "spent"
                            };
                            UriEntry {
                                uri,
                                status: status.to_string(),
                            }
                        })
                        .collect();

                    FileEntry {
                        index: index + 1,
                        name: file.original_name().to_string(),
                        path,
                        length: file.length(),
                        completed_length,
                        selected: file.is_requested(),
                        uris,
                    }
                })
                .collect()
        } else {
            let uris = group
                .get_all_uris()
                .into_iter()
                .map(|uri| UriEntry {
                    uri,
                    status: "waiting".to_string(),
                })
                .collect();
            vec![FileEntry {
                index: 1,
                name: String::new(),
                path: fallback_path.clone(),
                length: self.total_length,
                completed_length: self.completed_length,
                selected: true,
                uris,
            }]
        };
        self.files = if files.is_empty() {
            let uris = group
                .get_all_uris()
                .into_iter()
                .map(|uri| UriEntry {
                    uri,
                    status: "waiting".to_string(),
                })
                .collect();
            vec![FileEntry {
                index: 1,
                name: String::new(),
                path: fallback_path,
                length: self.total_length,
                completed_length: self.completed_length,
                selected: true,
                uris,
            }]
        } else {
            files
        };

        self.num_pieces = group.get_bt_num_pieces();
        self.piece_length = group.get_bt_piece_length();
        if let Some(bitfield) = group.get_bt_bitfield() {
            self.bitfield = bitfield.iter().map(|byte| format!("{byte:02x}")).collect();
        }
    }
}

fn bt_completion_bitfield(group: &super::RequestGroup) -> Option<BitfieldMan> {
    let piece_length = group.get_bt_piece_length() as u64;
    let bitfield = group.get_bt_bitfield()?;
    if piece_length == 0 || bitfield.is_empty() {
        return None;
    }
    let mut completion = BitfieldMan::new(piece_length, group.get_total_length_atomic());
    completion.set_bitfield(&bitfield);
    Some(completion)
}

#[cfg(test)]
#[path = "download_result/tests.rs"]
mod tests;
