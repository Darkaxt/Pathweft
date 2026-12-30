//! Protocol-neutral status snapshots shared by CLI, TUI, and RPC adapters.

use std::time::{Duration, Instant};

use crate::util::received_speed::SPEED_STALE_AFTER;

use super::{BtPeerSnapshot, DownloadStatus};

/// A point-in-time view of one request group for read-only consumers.
///
/// The snapshot owns all values so callers do not hold the request-group lock
/// while formatting output or serializing an RPC response.
#[derive(Debug, Clone)]
pub struct DownloadStatusSnapshot {
    pub status: DownloadStatus,
    pub total_length: u64,
    pub completed_length: u64,
    pub upload_length: u64,
    /// Current transfer rate, which is zero for downloads that do not run.
    pub download_speed: u64,
    /// Current transfer rate, which is zero for downloads that do not run.
    pub upload_speed: u64,
    /// Number of currently active protocol connections.
    pub connections: u32,
    /// Active HTTP/1.1 request connections.
    pub http1_connections: u32,
    /// HTTP/2 client pool sessions currently carrying active streams.
    pub http2_sessions: u32,
    /// Active HTTP/2 Range streams.
    pub http2_streams: u32,
    pub elapsed: Option<Duration>,
    pub bt: Option<BtStatusSnapshot>,
}

/// BitTorrent-specific portion of [`DownloadStatusSnapshot`].
#[derive(Debug, Clone)]
pub struct BtStatusSnapshot {
    pub info_hash: String,
    pub num_pieces: u32,
    pub piece_length: u32,
    pub bitfield: Option<Vec<u8>>,
    /// Number of pieces marked complete in the current local bitfield.
    pub completed_pieces: u32,
    /// Number of pieces still missing from the current local bitfield.
    pub missing_pieces: u32,
    pub peers: Vec<BtPeerSnapshot>,
}

impl BtStatusSnapshot {
    pub fn peer_count(&self) -> usize {
        self.peers.len()
    }

    /// Count connected peers whose advertised bitfield is complete.
    ///
    /// This is deliberately different from the Tracker swarm `complete`
    /// statistic.
    pub fn seeder_count(&self) -> usize {
        self.peers
            .iter()
            .filter(|peer| peer.seeder == Some(true))
            .count()
    }

    /// Whether the local bitfield is complete for all advertised pieces.
    pub fn is_complete(&self) -> bool {
        self.num_pieces > 0 && self.missing_pieces == 0
    }
}

impl super::RequestGroup {
    /// Capture all protocol-independent progress and BT status fields.
    pub fn status_snapshot(&self) -> DownloadStatusSnapshot {
        let bt_info_hash = self.known_info_hash_hex();
        let bt_num_pieces = self.get_bt_num_pieces();
        let bt = (bt_info_hash.is_some() || bt_num_pieces > 0).then(|| {
            let bitfield = self.get_bt_bitfield();
            let completed_pieces = bitfield
                .as_deref()
                .map(|bits| count_set_pieces(bits, bt_num_pieces))
                .unwrap_or(0);
            BtStatusSnapshot {
                info_hash: bt_info_hash.unwrap_or_default(),
                num_pieces: bt_num_pieces,
                piece_length: self.get_bt_piece_length(),
                missing_pieces: bt_num_pieces.saturating_sub(completed_pieces),
                completed_pieces,
                bitfield,
                peers: self.bt_peer_snapshots(),
            }
        });

        let status = self.status();
        // Only a running download has a live speed: a paused one kept its last
        // sample, and the global speed adds those up too.
        let (download_speed, upload_speed) = if status.is_running() {
            (
                self.live_download_speed_at(Instant::now()),
                self.get_upload_speed_cached(),
            )
        } else {
            (0, 0)
        };

        let (http1_connections, http2_sessions, http2_streams) = self.http_connection_counts();

        DownloadStatusSnapshot {
            status,
            total_length: self.get_total_length_atomic(),
            completed_length: self.get_completed_length(),
            upload_length: self.get_uploaded_length(),
            download_speed,
            upload_speed,
            connections: self.active_connection_count(),
            http1_connections,
            http2_sessions,
            http2_streams,
            elapsed: self.elapsed_time(),
            bt,
        }
    }
    /// Return the current download speed if bytes arrived within the staleness
    /// window, expiring the cached sample once the gap is exceeded.
    pub(crate) fn live_download_speed_at(&self, now: Instant) -> u64 {
        let since_last_bytes = now.saturating_duration_since(self.last_network_activity());
        if since_last_bytes >= SPEED_STALE_AFTER && self.get_download_speed_cached() != 0 {
            self.invalidate_speed_sample();
        }
        shown_download_speed(self.get_download_speed_cached(), since_last_bytes)
    }
}

fn shown_download_speed(sample: u64, since_last_bytes: Duration) -> u64 {
    if since_last_bytes >= SPEED_STALE_AFTER {
        0
    } else {
        sample
    }
}

fn count_set_pieces(bitfield: &[u8], num_pieces: u32) -> u32 {
    let full_bytes = (num_pieces / 8) as usize;
    let mut count = bitfield
        .get(..full_bytes)
        .unwrap_or_default()
        .iter()
        .map(|byte| byte.count_ones())
        .sum();

    let remaining = (num_pieces % 8) as usize;
    if remaining > 0
        && let Some(&byte) = bitfield.get(full_bytes)
    {
        // Bitfields are MSB-first. Ignore padding bits after the final piece.
        let mask = 0xffu8 << (8 - remaining);
        count += (byte & mask).count_ones();
    }

    count
}

#[cfg(test)]
mod tests {
    use std::time::{Duration, Instant};

    use super::{SPEED_STALE_AFTER, count_set_pieces, shown_download_speed};
    use crate::request::request_group::{DownloadOptions, DownloadStatus, GroupId, RequestGroup};

    #[test]
    fn a_speed_without_new_bytes_goes_away() {
        let just_before = SPEED_STALE_AFTER - Duration::from_millis(1);
        assert_eq!(shown_download_speed(512, just_before), 512);
        assert_eq!(shown_download_speed(512, SPEED_STALE_AFTER), 0);
    }

    #[test]
    fn quick_unpause_with_live_command_does_not_republish_old_speed() {
        let mut group =
            RequestGroup::new(GroupId::new(516), Vec::new(), DownloadOptions::default());
        group.start().expect("start download");
        group.inc_commands();
        group.set_download_speed_cached(512_000);
        group.set_upload_speed_cached(128_000);
        assert_eq!(group.status_snapshot().download_speed, 512_000);

        group.pause().expect("pause download");
        assert_eq!(group.status_snapshot().download_speed, 0);

        group.resume().expect("resume while command is still live");
        assert_eq!(group.status(), DownloadStatus::Active);
        let snapshot = group.status_snapshot();
        assert_eq!(snapshot.download_speed, 0);
        assert_eq!(snapshot.upload_speed, 0);
    }

    #[test]
    fn stale_speed_is_expired_so_fresh_activity_does_not_revive_it() {
        let mut group =
            RequestGroup::new(GroupId::new(518), Vec::new(), DownloadOptions::default());
        group.start().expect("start download");
        let start = Instant::now();
        group.progress.record_network_activity_at(start);
        group.set_download_speed_cached(10_000_000);
        assert_eq!(group.live_download_speed_at(start), 10_000_000);

        let after_stall = start + SPEED_STALE_AFTER + Duration::from_secs(1);
        assert_eq!(group.live_download_speed_at(after_stall), 0);
        assert_eq!(group.get_download_speed_cached(), 0);

        // Renewing activity with a small chunk after the stall must not
        // resurrect the pre-stall rate.
        let trickle = after_stall + Duration::from_millis(100);
        group.progress.record_network_activity_at(trickle);
        assert_eq!(group.live_download_speed_at(trickle), 0);
    }

    #[test]
    fn count_set_pieces_ignores_trailing_padding_bits() {
        assert_eq!(count_set_pieces(&[0b1111_1111], 5), 5);
    }

    #[test]
    fn count_set_pieces_handles_short_bitfields() {
        assert_eq!(count_set_pieces(&[0b1010_0000], 10), 2);
    }
}
