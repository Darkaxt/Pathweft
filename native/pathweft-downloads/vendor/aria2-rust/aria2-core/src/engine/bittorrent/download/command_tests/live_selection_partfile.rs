//! Real `BtDownloadCommand` + test-peer integration tests connecting live file
//! selection (Part 1) with `MultiFileLayout`, `PartFile`, `pathweft-file-places`,
//! and `DownloadNotification::FileComplete` (Part 2).

use std::collections::BTreeMap;
use std::net::SocketAddr;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, RwLock};

use aria2_protocol::bittorrent::bencode::codec::BencodeValue;
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use sha1::{Digest, Sha1};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;
use tokio::sync::Notify;

use crate::engine::bittorrent::download::command::BtDownloadCommand;
use crate::engine::command::Command;
use crate::engine::download_event_hooks::{DownloadEventHooks, DownloadNotification};
use crate::request::request_group::{DownloadOptions, GroupId, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

const PIECE_LEN: usize = 16 * 1024; // 16 KiB (1 block per piece)
// 3 files totaling 64 KiB (4 pieces):
//   piece 0: f1 (10 KiB) + f2 (6 KiB)
//   piece 1: f2 (16 KiB)
//   piece 2: f2 (2 KiB)  + f3 (14 KiB)
//   piece 3: f3 (16 KiB)
const F1_LEN: usize = 10 * 1024;
const F2_LEN: usize = 24 * 1024;
const F3_LEN: usize = 30 * 1024;

fn build_three_file_torrent(tracker_url: &str) -> (Vec<u8>, [Vec<u8>; 3], Vec<Vec<u8>>) {
    let f1: Vec<u8> = (0..F1_LEN).map(|i| (i % 251) as u8 ^ 0x11).collect();
    let f2: Vec<u8> = (0..F2_LEN).map(|i| (i % 241) as u8 ^ 0x22).collect();
    let f3: Vec<u8> = (0..F3_LEN).map(|i| (i % 239) as u8 ^ 0x33).collect();

    let mut combined = Vec::with_capacity(F1_LEN + F2_LEN + F3_LEN);
    combined.extend_from_slice(&f1);
    combined.extend_from_slice(&f2);
    combined.extend_from_slice(&f3);

    let pieces: Vec<Vec<u8>> = combined.chunks(PIECE_LEN).map(|c| c.to_vec()).collect();
    let mut sha1_bytes = Vec::with_capacity(pieces.len() * 20);
    for p in &pieces {
        sha1_bytes.extend_from_slice(&Sha1::digest(p));
    }

    let make_file = |name: &str, len: usize| {
        let mut d = BTreeMap::new();
        d.insert(b"length".to_vec(), BencodeValue::Int(len as i64));
        d.insert(
            b"path".to_vec(),
            BencodeValue::List(vec![BencodeValue::Bytes(name.as_bytes().to_vec())]),
        );
        BencodeValue::Dict(d)
    };

    let mut info = BTreeMap::new();
    info.insert(
        b"files".to_vec(),
        BencodeValue::List(vec![
            make_file("file1.bin", F1_LEN),
            make_file("file2.bin", F2_LEN),
            make_file("file3.bin", F3_LEN),
        ]),
    );
    info.insert(b"name".to_vec(), BencodeValue::Bytes(b"seam3".to_vec()));
    info.insert(
        b"piece length".to_vec(),
        BencodeValue::Int(PIECE_LEN as i64),
    );
    info.insert(b"pieces".to_vec(), BencodeValue::Bytes(sha1_bytes));

    let mut root = BTreeMap::new();
    root.insert(
        b"announce".to_vec(),
        BencodeValue::Bytes(tracker_url.as_bytes().to_vec()),
    );
    root.insert(b"info".to_vec(), BencodeValue::Dict(info));

    (BencodeValue::Dict(root).encode(), [f1, f2, f3], pieces)
}

struct PeerControl {
    /// Per-piece request counts observed by the test peer.
    piece_requests: Vec<AtomicUsize>,
    /// Optional piece index that blocks until `gate_release` is notified.
    gated_piece: Option<usize>,
    /// Notified when `gated_piece` is requested by the client.
    gate_hit: Arc<Notify>,
    /// Client test notifies this to let `gated_piece` be served.
    gate_release: Arc<Notify>,
}

impl PeerControl {
    fn new(num_pieces: usize, gated_piece: Option<usize>) -> Arc<Self> {
        Arc::new(Self {
            piece_requests: (0..num_pieces).map(|_| AtomicUsize::new(0)).collect(),
            gated_piece,
            gate_hit: Arc::new(Notify::new()),
            gate_release: Arc::new(Notify::new()),
        })
    }

    fn requests_for(&self, piece: usize) -> usize {
        self.piece_requests[piece].load(Ordering::SeqCst)
    }
}

async fn spawn_controlled_peer(
    info_hash: [u8; 20],
    pieces: Arc<Vec<Vec<u8>>>,
    control: Arc<PeerControl>,
) -> (SocketAddr, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let addr = listener.local_addr().unwrap();
    let handle = tokio::spawn(async move {
        // An encrypted greeting comes first; the client goes on without it.
        let mut stream = loop {
            let Ok((mut stream, _)) = listener.accept().await else {
                return;
            };
            let mut hs = [0u8; 68];
            if stream.read_exact(&mut hs).await.is_ok()
                && hs.starts_with(b"\x13BitTorrent protocol")
            {
                break stream;
            }
        };
        let mut reply = [0u8; 68];
        reply[0] = 19;
        reply[1..20].copy_from_slice(b"BitTorrent protocol");
        reply[28..48].copy_from_slice(&info_hash);
        reply[48..68].copy_from_slice(b"-PW0002-000000000001");
        if stream.write_all(&reply).await.is_err() {
            return;
        }

        let num_pieces = pieces.len();
        let mut bf = vec![0u8; num_pieces.div_ceil(8)];
        for i in 0..num_pieces {
            bf[i / 8] |= 1 << (7 - (i % 8));
        }
        let bf_len = (1 + bf.len()) as u32;
        let _ = stream.write_all(&bf_len.to_be_bytes()).await;
        let _ = stream.write_all(&[5u8]).await;
        let _ = stream.write_all(&bf).await;
        let _ = stream.write_all(&1u32.to_be_bytes()).await;
        let _ = stream.write_all(&[1u8]).await; // Unchoke

        loop {
            let mut len_buf = [0u8; 4];
            if stream.read_exact(&mut len_buf).await.is_err() {
                break;
            }
            let msg_len = u32::from_be_bytes(len_buf) as usize;
            if msg_len == 0 {
                continue;
            }
            let mut payload = vec![0u8; msg_len];
            if stream.read_exact(&mut payload).await.is_err() {
                break;
            }
            if payload[0] == 6 && payload.len() == 13 {
                let index = u32::from_be_bytes(payload[1..5].try_into().unwrap()) as usize;
                let begin = u32::from_be_bytes(payload[5..9].try_into().unwrap()) as usize;
                let length = u32::from_be_bytes(payload[9..13].try_into().unwrap()) as usize;
                if let Some(counter) = control.piece_requests.get(index) {
                    counter.fetch_add(1, Ordering::SeqCst);
                }
                if control.gated_piece == Some(index) {
                    control.gate_hit.notify_waiters();
                    control.gate_release.notified().await;
                }
                if let Some(piece) = pieces.get(index)
                    && let Some(slice) = piece.get(begin..begin + length)
                {
                    let out_len = (9 + slice.len()) as u32;
                    let mut header = Vec::with_capacity(13);
                    header.extend_from_slice(&out_len.to_be_bytes());
                    header.push(7u8); // Piece
                    header.extend_from_slice(&(index as u32).to_be_bytes());
                    header.extend_from_slice(&(begin as u32).to_be_bytes());
                    if stream.write_all(&header).await.is_err()
                        || stream.write_all(slice).await.is_err()
                    {
                        break;
                    }
                }
            }
        }
    });
    (addr, handle)
}

async fn spawn_tracker(peer_addr: SocketAddr) -> (String, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let tracker_addr = listener.local_addr().unwrap();
    let url = format!("http://{tracker_addr}/announce");
    let handle = tokio::spawn(async move {
        let mut compact = Vec::with_capacity(6);
        if let SocketAddr::V4(v4) = peer_addr {
            compact.extend_from_slice(&v4.ip().octets());
            compact.extend_from_slice(&v4.port().to_be_bytes());
        }
        let mut body_dict = BTreeMap::new();
        body_dict.insert(b"interval".to_vec(), BencodeValue::Int(60));
        body_dict.insert(b"peers".to_vec(), BencodeValue::Bytes(compact));
        let body = BencodeValue::Dict(body_dict).encode();

        while let Ok((mut stream, _)) = listener.accept().await {
            let mut req = [0u8; 1024];
            let _ = stream.read(&mut req).await;
            let resp = format!(
                "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            );
            let _ = stream.write_all(resp.as_bytes()).await;
            let _ = stream.write_all(&body).await;
        }
    });
    (url, handle)
}

fn base_options(
    dl_dir: &std::path::Path,
    part_dir: &std::path::Path,
    select_file: &str,
) -> DownloadOptions {
    let mut options = DownloadOptions::default();
    options.dir = Some(dl_dir.to_string_lossy().into_owned());
    options.pathweft_part_dir = Some(part_dir.to_string_lossy().into_owned());
    options.select_file = Some(select_file.to_string());
    options.bt_piece_selection_strategy = "sequential".to_string();
    options.seed_time = Some(0.0);
    options.enable_dht = false;
    options.enable_dht6 = false;
    options.bt_enable_lpd = false;
    options.enable_peer_exchange = false;
    options.enable_public_trackers = false;
    options.file_allocation = Some("none".to_string());
    options
}

#[tokio::test]
async fn live_widen_file3_at_custom_place_imports_from_part_file_without_refetching_shared_piece() {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().join("dl");
    let part_dir = tmp.path().join("parts");
    let custom_file3 = tmp.path().join("custom_folder").join("renamed_f3.bin");
    std::fs::create_dir_all(&dl_dir).unwrap();

    let (tmp_bytes, [_, f2_expected, f3_expected], pieces) =
        build_three_file_torrent("http://127.0.0.1:1/announce");
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    let control = PeerControl::new(pieces.len(), Some(1));
    let (peer_addr, peer_task) = spawn_controlled_peer(
        meta.network_info_hash(),
        Arc::new(pieces),
        Arc::clone(&control),
    )
    .await;
    let (tracker_url, tracker_task) = spawn_tracker(peer_addr).await;
    let (torrent_bytes, _, _) = build_three_file_torrent(&tracker_url);

    let options = base_options(&dl_dir, &part_dir, "2");
    let group = Arc::new(RwLock::new(RequestGroup::new(
        GroupId::new(8001),
        vec![format!("bt://{}", meta.info_hash.as_hex())],
        options.clone(),
    )));
    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &options,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();

    let group_for_update = Arc::clone(&group);
    let custom_for_update = custom_file3.clone();
    let ctrl_for_update = Arc::clone(&control);
    let updater = tokio::spawn(async move {
        // Wait until piece 1 is requested, then widen to include file 3 at custom_place.
        ctrl_for_update.gate_hit.notified().await;
        {
            let g = group_for_update.recover();
            let place_spec = format!("3={}", custom_for_update.display());
            g.apply_file_places_to_context(Some(&place_spec)).unwrap();
            g.apply_select_file_to_context(Some("2,3")).unwrap();
            g.notify_bt_selection_changed();
        }
        ctrl_for_update.gate_release.notify_waiters();
    });

    tokio::time::timeout(std::time::Duration::from_secs(30), cmd.execute())
        .await
        .expect("live widen timed out")
        .expect("live widen failed");
    let _ = updater.await;
    peer_task.abort();
    tracker_task.abort();

    assert!(!dl_dir.join("seam3").join("file1.bin").exists());
    assert!(!dl_dir.join("seam3").join("file3.bin").exists());
    assert_eq!(
        std::fs::read(dl_dir.join("seam3").join("file2.bin")).unwrap(),
        f2_expected
    );
    assert_eq!(std::fs::read(&custom_file3).unwrap(), f3_expected);
    assert_eq!(
        control.requests_for(2),
        1,
        "shared piece 2 must not be fetched twice"
    );
}

#[tokio::test]
async fn live_narrow_removes_file3_while_running_file2_completes() {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().join("dl");
    let part_dir = tmp.path().join("parts");
    std::fs::create_dir_all(&dl_dir).unwrap();

    let (tmp_bytes, [_, f2_expected, _], pieces) =
        build_three_file_torrent("http://127.0.0.1:1/announce");
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    let control = PeerControl::new(pieces.len(), Some(1));
    let (peer_addr, peer_task) = spawn_controlled_peer(
        meta.network_info_hash(),
        Arc::new(pieces),
        Arc::clone(&control),
    )
    .await;
    let (tracker_url, tracker_task) = spawn_tracker(peer_addr).await;
    let (torrent_bytes, _, _) = build_three_file_torrent(&tracker_url);

    let options = base_options(&dl_dir, &part_dir, "2,3");
    let group = Arc::new(RwLock::new(RequestGroup::new(
        GroupId::new(8002),
        vec![format!("bt://{}", meta.info_hash.as_hex())],
        options.clone(),
    )));
    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &options,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();

    let group_for_update = Arc::clone(&group);
    let ctrl_for_update = Arc::clone(&control);
    let updater = tokio::spawn(async move {
        ctrl_for_update.gate_hit.notified().await;
        {
            let g = group_for_update.recover();
            g.apply_select_file_to_context(Some("2")).unwrap();
            g.notify_bt_selection_changed();
        }
        ctrl_for_update.gate_release.notify_waiters();
    });

    tokio::time::timeout(std::time::Duration::from_secs(30), cmd.execute())
        .await
        .expect("live narrow timed out")
        .expect("live narrow failed");
    let _ = updater.await;
    peer_task.abort();
    tracker_task.abort();

    assert_eq!(
        std::fs::read(dl_dir.join("seam3").join("file2.bin")).unwrap(),
        f2_expected
    );
    assert!(!dl_dir.join("seam3").join("file1.bin").exists());
    assert!(!dl_dir.join("seam3").join("file3.bin").exists());
    assert_eq!(
        control.requests_for(3),
        0,
        "piece 3 (file 3 only) must not be fetched after narrowing"
    );
}

#[tokio::test]
async fn a_file_chosen_after_the_end_goes_to_its_place() {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().join("dl");
    let part_dir = tmp.path().join("parts");
    let custom_file3 = tmp.path().join("restart_place").join("f3.bin");
    std::fs::create_dir_all(&dl_dir).unwrap();

    let (tmp_bytes, [_, f2_expected, f3_expected], pieces) =
        build_three_file_torrent("http://127.0.0.1:1/announce");
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    let pieces = Arc::new(pieces);

    // Run 1: only file 2 chosen -> completes; with the end of the download its part file goes.
    let ctrl1 = PeerControl::new(pieces.len(), None);
    let (peer1, peer_task1) = spawn_controlled_peer(
        meta.network_info_hash(),
        Arc::clone(&pieces),
        Arc::clone(&ctrl1),
    )
    .await;
    let (tracker1, tracker_task1) = spawn_tracker(peer1).await;
    let (torrent1, _, _) = build_three_file_torrent(&tracker1);
    let opts1 = base_options(&dl_dir, &part_dir, "2");
    let mut cmd1 = BtDownloadCommand::new(
        GroupId::new(8003),
        &torrent1,
        &opts1,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();
    tokio::time::timeout(std::time::Duration::from_secs(30), cmd1.execute())
        .await
        .expect("run 1 timed out")
        .expect("run 1 failed");
    peer_task1.abort();
    tracker_task1.abort();

    assert_eq!(
        std::fs::read(dl_dir.join("seam3").join("file2.bin")).unwrap(),
        f2_expected
    );
    assert!(!custom_file3.exists());
    assert_eq!(std::fs::read_dir(&part_dir).unwrap().count(), 0);

    // Run 2: 2,3 with custom_file3. What file 2 has for itself is not fetched again; the piece it shares is.
    let ctrl2 = PeerControl::new(pieces.len(), None);
    let (peer2, peer_task2) = spawn_controlled_peer(
        meta.network_info_hash(),
        Arc::clone(&pieces),
        Arc::clone(&ctrl2),
    )
    .await;
    let (tracker2, tracker_task2) = spawn_tracker(peer2).await;
    let (torrent2, _, _) = build_three_file_torrent(&tracker2);
    let mut opts2 = base_options(&dl_dir, &part_dir, "2,3");
    opts2.pathweft_file_places = Some(format!("3={}", custom_file3.display()));
    // Nothing says any more that file 2 is this download's, and the pieces it shares cannot be proven.
    (opts2.check_integrity, opts2.allow_overwrite) = (true, true);
    let mut cmd2 = BtDownloadCommand::new(
        GroupId::new(8004),
        &torrent2,
        &opts2,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();
    tokio::time::timeout(std::time::Duration::from_secs(30), cmd2.execute())
        .await
        .expect("run 2 timed out")
        .expect("run 2 failed");
    peer_task2.abort();
    tracker_task2.abort();

    assert_eq!(std::fs::read(&custom_file3).unwrap(), f3_expected);
    assert_eq!(ctrl2.requests_for(1), 0, "file 2 is there");
    assert_eq!(ctrl2.requests_for(2), 1);
    assert_eq!(ctrl2.requests_for(3), 1);
}

#[tokio::test]
async fn complete_file_unselected_and_reselected_emits_file_complete_without_fetching() {
    let tmp = tempfile::tempdir().unwrap();
    let dl_dir = tmp.path().join("dl");
    let part_dir = tmp.path().join("parts");
    std::fs::create_dir_all(&dl_dir).unwrap();

    let (tmp_bytes, [_, f2_expected, f3_expected], pieces) =
        build_three_file_torrent("http://127.0.0.1:1/announce");
    let meta = TorrentMeta::parse(&tmp_bytes).unwrap();
    // Gate piece 3 (file 3 only) so file 2 (pieces 0, 1, 2) completes first while session stays live!
    let control = PeerControl::new(pieces.len(), Some(3));
    let (peer_addr, peer_task) = spawn_controlled_peer(
        meta.network_info_hash(),
        Arc::new(pieces),
        Arc::clone(&control),
    )
    .await;
    let (tracker_url, tracker_task) = spawn_tracker(peer_addr).await;
    let (torrent_bytes, _, _) = build_three_file_torrent(&tracker_url);

    let options = base_options(&dl_dir, &part_dir, "2,3");
    let gid = GroupId::new(8005);
    let gid_hex = gid.to_hex_string();
    let group = Arc::new(RwLock::new(RequestGroup::new(
        gid,
        vec![format!("bt://{}", meta.info_hash.as_hex())],
        options.clone(),
    )));
    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &options,
        Some(&dl_dir.to_string_lossy()),
    )
    .unwrap();

    let mut events = DownloadEventHooks::shared().subscribe();
    let group_for_update = Arc::clone(&group);
    let ctrl_for_update = Arc::clone(&control);
    let gid_for_update = gid_hex.clone();
    let updater = tokio::spawn(async move {
        // Wait for piece 3 to be requested (pieces 0, 1, 2 for file 2 are already complete in sequential mode).
        ctrl_for_update.gate_hit.notified().await;
        // Wait until the first FileComplete for file 2 (0-based index 1) arrives.
        let mut completions = 0usize;
        while completions == 0 {
            if let Ok(DownloadNotification::FileComplete { gid, file_index }) = events.recv().await
                && gid == gid_for_update
                && file_index == 1
            {
                completions += 1;
            }
        }
        let reqs_before = (
            ctrl_for_update.requests_for(0),
            ctrl_for_update.requests_for(1),
            ctrl_for_update.requests_for(2),
        );

        // Unselect file 2, then re-select file 2.
        {
            let g = group_for_update.recover();
            g.apply_select_file_to_context(Some("3")).unwrap();
            g.notify_bt_selection_changed();
        }
        tokio::time::sleep(std::time::Duration::from_millis(50)).await;
        {
            let g = group_for_update.recover();
            g.apply_select_file_to_context(Some("2,3")).unwrap();
            g.notify_bt_selection_changed();
        }

        // Expect one more FileComplete for file 2 (index 1) without fetching any of pieces 0..=2.
        let second_complete = tokio::time::timeout(std::time::Duration::from_secs(5), async {
            loop {
                if let Ok(DownloadNotification::FileComplete { gid, file_index }) =
                    events.recv().await
                    && gid == gid_for_update
                    && file_index == 1
                {
                    return true;
                }
            }
        })
        .await
        .expect("expected second FileComplete event after re-selecting completed file");
        assert!(second_complete);
        let reqs_after = (
            ctrl_for_update.requests_for(0),
            ctrl_for_update.requests_for(1),
            ctrl_for_update.requests_for(2),
        );
        assert_eq!(
            reqs_before, reqs_after,
            "no pieces of file 2 should be re-fetched"
        );

        ctrl_for_update.gate_release.notify_waiters();
    });

    tokio::time::timeout(std::time::Duration::from_secs(30), cmd.execute())
        .await
        .expect("reselect test timed out")
        .expect("reselect test failed");
    updater.await.unwrap();
    peer_task.abort();
    tracker_task.abort();

    assert_eq!(
        std::fs::read(dl_dir.join("seam3").join("file2.bin")).unwrap(),
        f2_expected
    );
    assert_eq!(
        std::fs::read(dl_dir.join("seam3").join("file3.bin")).unwrap(),
        f3_expected
    );
}
