//! Download status and file metadata returned by RPC methods.

use serde::{Deserialize, Deserializer, Serialize, Serializer};

use super::transfer::UriEntry;
use crate::wire;

/// Public download lifecycle state used by RPC DTOs.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub enum DownloadStatus {
    #[default]
    Waiting,
    Active,
    Paused,
    Error(String),
    Complete,
    Removed,
}

impl Serialize for DownloadStatus {
    fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        serializer.serialize_str(match self {
            Self::Waiting => "waiting",
            Self::Active => "active",
            Self::Paused => "paused",
            Self::Error(_) => "error",
            Self::Complete => "complete",
            Self::Removed => "removed",
        })
    }
}

impl<'de> Deserialize<'de> for DownloadStatus {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        match String::deserialize(deserializer)?.as_str() {
            "waiting" => Ok(Self::Waiting),
            "active" => Ok(Self::Active),
            "paused" => Ok(Self::Paused),
            "error" => Ok(Self::Error(String::new())),
            "complete" => Ok(Self::Complete),
            "removed" => Ok(Self::Removed),
            value => Err(serde::de::Error::unknown_variant(
                value,
                &[
                    "waiting", "active", "paused", "error", "complete", "removed",
                ],
            )),
        }
    }
}

impl DownloadStatus {
    pub fn as_str(&self) -> &'static str {
        match self {
            Self::Waiting => "waiting",
            Self::Active => "active",
            Self::Paused => "paused",
            Self::Error(_) => "error",
            Self::Complete => "complete",
            Self::Removed => "removed",
        }
    }

    pub fn is_active(&self) -> bool {
        matches!(self, Self::Active | Self::Waiting)
    }

    /// Whether the task reached a terminal outcome.
    ///
    /// Metadata resolution is reported as a separate event and is not a wire
    /// status variant, so it is deliberately absent from this predicate.
    pub fn is_terminal(&self) -> bool {
        matches!(self, Self::Complete | Self::Error(_) | Self::Removed)
    }

    pub fn is_stopped(&self) -> bool {
        !self.is_active()
    }
}

// =========================================================================
// BitTorrent Metadata Types
// =========================================================================

/// BitTorrent metadata for tellStatus response.
///
/// Matches original aria2 `gatherBitTorrentMetadata` output structure:
/// ```json
/// {
///   "announceList": [["udp://tracker:80"]],
///   "comment": "a comment",
///   "creationDate": 1234567890,
///   "mode": "single",
///   "info": {"name": "filename"}
/// }
/// ```
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct BittorrentInfo {
    /// Announce URIs grouped by tier
    pub announce_list: Vec<Vec<String>>,
    /// Torrent comment (optional)
    #[serde(skip_serializing_if = "Option::is_none")]
    pub comment: Option<String>,
    /// Creation date as Unix timestamp (Integer in original JSON)
    #[serde(skip_serializing_if = "Option::is_none")]
    pub creation_date: Option<i64>,
    /// Torrent mode: "single" or "multi"
    #[serde(skip_serializing_if = "Option::is_none")]
    pub mode: Option<String>,
    /// Torrent info containing the name
    #[serde(skip_serializing_if = "Option::is_none")]
    pub info: Option<BittorrentMetaInfo>,
}

/// Inner info dict of bittorrent metadata.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct BittorrentMetaInfo {
    /// Torrent name
    pub name: String,
}

// =========================================================================
// Download Status Types
// =========================================================================

/// Detailed status information for a download task.
///
/// Returned by `aria2.tellStatus`, `aria2.tellActive`, `aria2.tellWaiting`,
/// and `aria2.tellStopped`. Contains both static metadata (GID, directory)
/// and dynamic progress fields (speeds, lengths, connections).
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StatusInfo {
    pub gid: String,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub total_length: Option<u64>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub completed_length: Option<u64>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub upload_length: Option<u64>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub download_speed: Option<u64>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub upload_speed: Option<u64>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub connections: Option<u32>,
    /// Active HTTP/1.1 request connections.
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub http1_connections: Option<u32>,
    /// HTTP/2 client sessions currently carrying active streams.
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub http2_sessions: Option<u32>,
    /// Active HTTP/2 Range streams.
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub http2_streams: Option<u32>,
    /// HTTP protocol version observed from the task's responses.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub http_version: Option<String>,
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub error_code: Option<i32>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub error_message: Option<String>,
    pub status: DownloadStatus,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub dir: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub files: Option<Vec<FileInfo>>,
    /// BitTorrent metadata (matches original nested `bittorrent` object)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bittorrent: Option<BittorrentInfo>,
    /// Following GID (single string, matches original aria2 behavior)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub following: Option<String>,
    /// Whether this download is seeding (BitTorrent only)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub seeder: Option<String>,
    /// Hex-encoded piece bitfield (BitTorrent only)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bitfield: Option<String>,
    /// Piece length in bytes (BitTorrent only)
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub piece_length: Option<u64>,
    /// Number of pieces (BitTorrent only)
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub num_pieces: Option<u32>,
    /// Rust extension: number of locally verified pieces.
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub completed_pieces: Option<u32>,
    /// Rust extension: number of pieces still missing locally.
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub missing_pieces: Option<u32>,
    /// List of GIDs that follow (chained downloads)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub followed_by: Option<Vec<String>>,
    /// Parent GID this download belongs to (chained downloads)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub belongs_to: Option<String>,
    /// BitTorrent info hash (hex string)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub info_hash: Option<String>,
    /// Number of seeders (BitTorrent only)
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub num_seeders: Option<u32>,
    /// Verified bytes length (when --check-integrity is active)
    #[serde(
        default,
        serialize_with = "wire::serialize_option_display_as_string",
        deserialize_with = "wire::deserialize_option_string_or_number",
        skip_serializing_if = "Option::is_none"
    )]
    pub verified_length: Option<u64>,
    /// Whether integrity verification is pending ("true"/"false" string)
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub verify_integrity_pending: Option<String>,
    /// Pathweft DL-20: "true" while a paused download's connections are still being ended.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub stopping: Option<String>,
    /// Pathweft DL-36: the file a finished download wrote, as "volume-index-length-last write".
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub written_file: Option<String>,
    /// Pathweft DL-38: the size in bytes the file was found with, also before a server has told one.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_size: Option<String>,
    /// Pathweft PROG-15: what the service added this download for.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_mark: Option<String>,
    /// Pathweft #966: the files of a torrent that a link list without a mark chose, as "2,3".
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_listed: Option<String>,
    /// Pathweft DL-24: "true" while the download waits for its files to be chosen.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_choose: Option<String>,
    /// Pathweft (#841): "true" for a torrent whose description says that it is private.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_private: Option<String>,
    /// Pathweft (#863): the torrent's own trackers by tier, also before its files are listed. An address may hold the user's key,
    /// so this is for the service and the window alone.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_trackers: Option<Vec<Vec<String>>>,
    /// Pathweft (#864): the torrent's web seeds as they were given, without the path of a file. Also only for those two.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_web_seeds: Option<Vec<String>>,
    /// Pathweft #732: compact file summary for list views, populated only when asked for in `keys`.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_files: Option<PathweftFilesSummary>,
    /// The parts that the service keeps for a download that waits outside the engine (#885); only when asked for by name.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_stages: Option<Vec<String>>,
    /// Pathweft #996: the files that the download wrote and that nobody has replaced or changed since, looked up on the disk; only when asked for by name.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub pathweft_claimed: Option<Vec<PathweftClaimedFile>>,
}

/// Where the file is, and what its writer left of it: the path, the number and the times belong together.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PathweftClaimedFile {
    /// From 1.
    pub index: usize,
    pub path: String,
    /// "volume-high-low".
    pub id: String,
    /// Windows times, as text: they do not fit into a number of JSON.
    pub written: String,
    pub changed: String,
}

/// Compact summary of a download's files for list queries (`pathweftFiles`).
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PathweftFilesSummary {
    pub count: usize,
    pub selected_count: usize,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub first: Option<PathweftFirstFile>,
    /// All selected files of the download; omitted while waiting for file choice.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub selected: Option<Vec<PathweftSelectedFile>>,
    /// False while a change of files, places or pauses has not reached the disk (#947).
    #[serde(default = "settled")]
    pub settled: bool,
}

fn settled() -> bool {
    true
}

/// Selected file entry inside [`PathweftFilesSummary::selected`].
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PathweftSelectedFile {
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub index: usize,
    /// Its path inside the torrent.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub name: String,
    pub path: String,
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub length: u64,
    #[serde(
        default,
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub completed_length: u64,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub paused: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub priority: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub error: Option<String>,
    /// All of it is checked and at `path` (#935).
    #[serde(default)]
    pub delivered: bool,
    /// What is at `path` is of this download, so it may be deleted with it (#971).
    #[serde(default = "yes", skip_serializing_if = "Clone::clone")]
    pub claimed: bool,
    /// The place that was asked for, only while the file has another name because of a file that was there (#971).
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub asked_path: Option<String>,
}

fn yes() -> bool {
    true
}

/// First selected file entry inside [`PathweftFilesSummary`].
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PathweftFirstFile {
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub index: usize,
    pub path: String,
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub length: u64,
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub completed_length: u64,
    pub uris: Vec<UriEntry>,
}

impl Default for StatusInfo {
    fn default() -> Self {
        Self {
            gid: String::new(),
            total_length: None,
            completed_length: None,
            upload_length: None,
            download_speed: None,
            upload_speed: None,
            connections: None,
            http1_connections: None,
            http2_sessions: None,
            http2_streams: None,
            http_version: None,
            error_code: None,
            error_message: None,
            status: DownloadStatus::Active,
            dir: None,
            files: None,
            bittorrent: None,
            following: None,
            seeder: None,
            bitfield: None,
            piece_length: None,
            num_pieces: None,
            completed_pieces: None,
            missing_pieces: None,
            followed_by: None,
            belongs_to: None,
            info_hash: None,
            num_seeders: None,
            verified_length: None,
            verify_integrity_pending: None,
            stopping: None,
            written_file: None,
            pathweft_size: None,
            pathweft_mark: None,
            pathweft_listed: None,
            pathweft_choose: None,
            pathweft_private: None,
            pathweft_trackers: None,
            pathweft_web_seeds: None,
            pathweft_files: None,
            pathweft_stages: None,
            pathweft_claimed: None,
        }
    }
}

impl StatusInfo {
    pub fn new(gid: impl Into<String>) -> Self {
        Self {
            gid: gid.into(),
            ..Default::default()
        }
    }

    pub fn with_total_length(mut self, v: u64) -> Self {
        self.total_length = Some(v);
        self
    }
    pub fn with_completed_length(mut self, v: u64) -> Self {
        self.completed_length = Some(v);
        self
    }
    pub fn with_download_speed(mut self, v: u64) -> Self {
        self.download_speed = Some(v);
        self
    }
    pub fn with_status(mut self, s: DownloadStatus) -> Self {
        self.status = s;
        self
    }
    pub fn with_dir(mut self, d: impl Into<String>) -> Self {
        self.dir = Some(d.into());
        self
    }
    pub fn with_files(mut self, f: Vec<FileInfo>) -> Self {
        self.files = Some(f);
        self
    }
    pub fn with_bittorrent(mut self, v: BittorrentInfo) -> Self {
        self.bittorrent = Some(v);
        self
    }
    pub fn with_following(mut self, v: impl Into<String>) -> Self {
        self.following = Some(v.into());
        self
    }
    pub fn with_error_code(mut self, c: i32) -> Self {
        self.error_code = Some(c);
        self
    }
    pub fn with_error_message(mut self, m: impl Into<String>) -> Self {
        self.error_message = Some(m.into());
        self
    }
    pub fn with_connections(mut self, c: u32) -> Self {
        self.connections = Some(c);
        self
    }
    pub fn with_http_connection_counts(
        mut self,
        http1_connections: u32,
        http2_sessions: u32,
        http2_streams: u32,
    ) -> Self {
        self.http1_connections = Some(http1_connections);
        self.http2_sessions = Some(http2_sessions);
        self.http2_streams = Some(http2_streams);
        self
    }
    pub fn with_http_version(mut self, version: impl Into<String>) -> Self {
        self.http_version = Some(version.into());
        self
    }
    pub fn with_upload_length(mut self, v: u64) -> Self {
        self.upload_length = Some(v);
        self
    }
    pub fn with_upload_speed(mut self, v: u64) -> Self {
        self.upload_speed = Some(v);
        self
    }
    pub fn with_seeder(mut self, v: impl Into<String>) -> Self {
        self.seeder = Some(v.into());
        self
    }
    pub fn with_bitfield(mut self, v: impl Into<String>) -> Self {
        self.bitfield = Some(v.into());
        self
    }
    pub fn with_piece_length(mut self, v: u64) -> Self {
        self.piece_length = Some(v);
        self
    }
    pub fn with_num_pieces(mut self, v: u32) -> Self {
        self.num_pieces = Some(v);
        self
    }
    pub fn with_completed_pieces(mut self, v: u32) -> Self {
        self.completed_pieces = Some(v);
        self
    }
    pub fn with_missing_pieces(mut self, v: u32) -> Self {
        self.missing_pieces = Some(v);
        self
    }
    pub fn with_followed_by(mut self, v: Vec<String>) -> Self {
        self.followed_by = Some(v);
        self
    }
    pub fn with_belongs_to(mut self, v: impl Into<String>) -> Self {
        self.belongs_to = Some(v.into());
        self
    }
    pub fn with_info_hash(mut self, v: impl Into<String>) -> Self {
        self.info_hash = Some(v.into());
        self
    }
    pub fn with_num_seeders(mut self, v: u32) -> Self {
        self.num_seeders = Some(v);
        self
    }
    pub fn with_verified_length(mut self, v: u64) -> Self {
        self.verified_length = Some(v);
        self
    }
    pub fn with_verify_integrity_pending(mut self, v: impl Into<String>) -> Self {
        self.verify_integrity_pending = Some(v.into());
        self
    }

    pub fn progress_percent(&self) -> f64 {
        match (self.total_length, self.completed_length) {
            (Some(total), Some(done)) if total > 0 => (done as f64 / total as f64) * 100.0,
            _ => 0.0,
        }
    }
}

// =========================================================================
// File and URI Types
// =========================================================================

/// File information for a download entry.
///
/// Returned by `aria2.getFiles`. Contains file path, size, progress,
/// selection state, and associated URIs. All numeric fields are serialized
/// as strings matching original aria2c wire format.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FileInfo {
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub index: usize,
    pub path: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub torrent_path: Option<String>,
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub length: u64,
    #[serde(
        serialize_with = "wire::serialize_display_as_string",
        deserialize_with = "wire::deserialize_string_or_number"
    )]
    pub completed_length: u64,
    /// Whether this file is selected for download.
    /// Original aria2c serializes as "true"/"false" string.
    #[serde(
        serialize_with = "wire::serialize_bool_as_string",
        deserialize_with = "wire::deserialize_bool_from_string_or_bool"
    )]
    pub selected: bool,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub paused: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub priority: Option<String>,
    pub uris: Vec<UriEntry>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub error: Option<String>,
}

impl Default for FileInfo {
    fn default() -> Self {
        Self {
            index: 1,
            path: String::new(),
            torrent_path: None,
            length: 0,
            completed_length: 0,
            selected: true,
            paused: None,
            priority: None,
            uris: vec![],
            error: None,
        }
    }
}

impl FileInfo {
    pub fn new(path: impl Into<String>, length: u64) -> Self {
        Self {
            path: path.into(),
            length,
            ..Default::default()
        }
    }

    pub fn with_uris(mut self, uris: Vec<UriEntry>) -> Self {
        self.uris = uris;
        self
    }
    pub fn with_completed(mut self, v: u64) -> Self {
        self.completed_length = v;
        self
    }
    pub fn with_index(mut self, v: usize) -> Self {
        self.index = v;
        self
    }
}
