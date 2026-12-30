//! Real-session, real-peer, real-tracker, and magnet tests for one-torrent live selection.

use std::collections::HashMap;
use std::net::SocketAddr;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::time::Duration;

use aria2_protocol::bittorrent::message::factory::parse_message;
use aria2_protocol::bittorrent::message::handshake::Handshake;
use aria2_protocol::bittorrent::message::serializer::serialize;
use aria2_protocol::bittorrent::message::types::BtMessage;
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use sha1::{Digest, Sha1};
use tokio::io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;
use tokio::sync::{Mutex, Notify};

use crate::engine::bittorrent::download::command::{BtDownloadCommand, BtRuntimeState};
use crate::engine::bittorrent::download::execute::BtTrackerAnnouncerActor;
use crate::engine::bittorrent::magnet::download_command::MagnetDownloadCommand;
use crate::engine::bittorrent::tracker::communication::TrackerAnnouncer;
use crate::engine::command::Command;
use crate::request::request_group::{AtomicProgress, DownloadOptions, RequestGroup};
use crate::request::request_group_man::RequestGroupMan;
use crate::request::request_group_man::info_hash_index::{
    IncomingTorrentJoin, info_hashes_from_meta,
};
use crate::util::rwlock_ext::RwLockRecover;

/// Build a valid 2-file, 2-piece torrent (16 KiB each) with real SHA-1 hashes.
fn build_real_two_file_torrent(tracker_url: &str) -> (Vec<u8>, Vec<u8>, Vec<u8>) {
    let piece_len = 16384usize;
    let file1 = vec![0x31u8; piece_len];
    let file2 = vec![0x32u8; piece_len];
    let mut pieces = Vec::with_capacity(40);
    pieces.extend_from_slice(&Sha1::digest(&file1));
    pieces.extend_from_slice(&Sha1::digest(&file2));

    let mut info = Vec::new();
    info.extend_from_slice(b"d5:filesl");
    info.extend_from_slice(format!("d6:lengthi{piece_len}e4:pathl5:a.binee").as_bytes());
    info.extend_from_slice(format!("d6:lengthi{piece_len}e4:pathl5:b.binee").as_bytes());
    info.extend_from_slice(b"e4:name4:pack");
    info.extend_from_slice(format!("12:piece lengthi{piece_len}e6:pieces40:").as_bytes());
    info.extend_from_slice(&pieces);
    info.push(b'e');

    let mut root = Vec::new();
    root.extend_from_slice(
        format!("d8:announce{}:{tracker_url}4:info", tracker_url.len()).as_bytes(),
    );
    root.extend_from_slice(&info);
    root.push(b'e');
    (root, file1, file2)
}

async fn read_bt_message(stream: &mut tokio::net::TcpStream) -> Option<BtMessage> {
    let mut len_buf = [0u8; 4];
    stream.read_exact(&mut len_buf).await.ok()?;
    let len = u32::from_be_bytes(len_buf) as usize;
    if len == 0 {
        return Some(BtMessage::KeepAlive);
    }
    let mut frame = len_buf.to_vec();
    frame.resize(4 + len, 0);
    stream.read_exact(&mut frame[4..]).await.ok()?;
    parse_message(&frame).ok().flatten()
}

struct TestPeerStats {
    accept_count: AtomicUsize,
    piece_requests: Mutex<HashMap<u32, usize>>,
    cancels_seen: Mutex<Vec<u32>>,
    piece0_served: Notify,
    piece1_requested: Notify,
    hold_piece1: AtomicBool,
    release_piece1: Notify,
}

impl TestPeerStats {
    fn new(hold_piece1: bool) -> Arc<Self> {
        Arc::new(Self {
            accept_count: AtomicUsize::new(0),
            piece_requests: Mutex::new(HashMap::new()),
            cancels_seen: Mutex::new(Vec::new()),
            piece0_served: Notify::new(),
            piece1_requested: Notify::new(),
            hold_piece1: AtomicBool::new(hold_piece1),
            release_piece1: Notify::new(),
        })
    }
}

async fn spawn_test_peer(
    info_hash: [u8; 20],
    pieces: Vec<Vec<u8>>,
    stats: Arc<TestPeerStats>,
) -> (SocketAddr, tokio::task::JoinHandle<()>) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let addr = listener.local_addr().unwrap();
    let task = tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let pieces = pieces.clone();
            let stats = Arc::clone(&stats);
            tokio::spawn(async move {
                let mut hs_buf = [0u8; 68];
                // An encrypted greeting comes first; the client goes on without it.
                if stream.read_exact(&mut hs_buf).await.is_err()
                    || !hs_buf.starts_with(b"\x13BitTorrent protocol")
                {
                    return;
                }
                stats.accept_count.fetch_add(1, Ordering::SeqCst);
                let mut peer_id = [0u8; 20];
                peer_id.copy_from_slice(b"-PW0001-TESTPEER0001");
                let reply = Handshake::new(&info_hash, &peer_id);
                if stream.write_all(&reply.to_bytes()).await.is_err() {
                    return;
                }
                // Advertise both pieces and unchoke immediately.
                let bf = BtMessage::Bitfield {
                    data: vec![0b1100_0000],
                };
                let _ = stream.write_all(&serialize(&bf)).await;
                let _ = stream.write_all(&serialize(&BtMessage::Unchoke)).await;

                while let Some(msg) = read_bt_message(&mut stream).await {
                    match msg {
                        BtMessage::Request { request } => {
                            let (index, begin, length) =
                                (request.index, request.begin, request.length);
                            {
                                let mut map = stats.piece_requests.lock().await;
                                *map.entry(index).or_insert(0) += 1;
                            }
                            if index == 1 && stats.hold_piece1.load(Ordering::Acquire) {
                                stats.piece1_requested.notify_waiters();
                                stats.release_piece1.notified().await;
                            }
                            if let Some(piece) = pieces.get(index as usize) {
                                let start = begin as usize;
                                let end = (start + length as usize).min(piece.len());
                                let reply = BtMessage::Piece {
                                    index,
                                    begin,
                                    data: piece[start..end].to_vec().into(),
                                };
                                if stream.write_all(&serialize(&reply)).await.is_err() {
                                    break;
                                }
                                if index == 0 {
                                    stats.piece0_served.notify_waiters();
                                }
                            }
                        }
                        BtMessage::Cancel { request } => {
                            let index = request.index;
                            stats.cancels_seen.lock().await.push(index);
                            if index == 1 {
                                stats.release_piece1.notify_waiters();
                            }
                        }
                        _ => {}
                    }
                }
            });
        }
    });
    (addr, task)
}

async fn spawn_simple_http_tracker(
    peer_addr: Option<SocketAddr>,
) -> (
    String,
    Arc<AtomicUsize>,
    Arc<Notify>,
    tokio::task::JoinHandle<()>,
) {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let url = format!("http://{}/announce", listener.local_addr().unwrap());
    let hits = Arc::new(AtomicUsize::new(0));
    let notified = Arc::new(Notify::new());
    let hits_c = Arc::clone(&hits);
    let notified_c = Arc::clone(&notified);
    let task = tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let hits_c = Arc::clone(&hits_c);
            let notified_c = Arc::clone(&notified_c);
            tokio::spawn(async move {
                let mut reader = tokio::io::BufReader::new(&mut stream);
                let mut line = String::new();
                let _ = reader.read_line(&mut line).await;
                loop {
                    line.clear();
                    if reader.read_line(&mut line).await.unwrap_or(0) == 0 || line == "\r\n" {
                        break;
                    }
                }
                hits_c.fetch_add(1, Ordering::SeqCst);
                notified_c.notify_waiters();

                let peers_bytes = match peer_addr {
                    Some(SocketAddr::V4(v4)) => {
                        let mut b = Vec::with_capacity(6);
                        b.extend_from_slice(&v4.ip().octets());
                        b.extend_from_slice(&v4.port().to_be_bytes());
                        b
                    }
                    _ => Vec::new(),
                };
                let mut body = Vec::new();
                body.extend_from_slice(b"d8:intervali60e5:peers");
                body.extend_from_slice(format!("{}:", peers_bytes.len()).as_bytes());
                body.extend_from_slice(&peers_bytes);
                body.push(b'e');
                let resp = format!(
                    "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                let _ = reader.get_mut().write_all(resp.as_bytes()).await;
                let _ = reader.get_mut().write_all(&body).await;
            });
        }
    });
    (url, hits, notified, task)
}

#[tokio::test]
async fn widen_while_sharing_uses_same_peer_connection_and_never_fetches_piece_twice() {
    let dir = tempfile::tempdir().unwrap();
    let stats = TestPeerStats::new(false);
    let (dummy_torrent, file1, file2) = build_real_two_file_torrent("http://127.0.0.1:1/a");
    let meta_info_hash = TorrentMeta::parse(&dummy_torrent).unwrap().info_hash.bytes;
    let (peer_addr, peer_task) = spawn_test_peer(
        meta_info_hash,
        vec![file1.clone(), file2.clone()],
        Arc::clone(&stats),
    )
    .await;
    let (tracker_url, _hits, _trk_notify, trk_task) =
        spawn_simple_http_tracker(Some(peer_addr)).await;
    let (torrent_bytes, _, _) = build_real_two_file_torrent(&tracker_url);

    let man = Arc::new(RequestGroupMan::new());
    let gid = man.next_available_gid();
    let mut opts = DownloadOptions::default();
    opts.dir = Some(dir.path().to_string_lossy().into_owned());
    opts.select_file = Some("1".into());
    opts.enable_dht = false;
    opts.enable_dht6 = false;
    opts.enable_peer_exchange = false;
    opts.bt_enable_lpd = false;
    opts.enable_public_trackers = false;
    opts.seed_time = Some(15.0);

    man.add_group_with_gid(
        gid,
        vec![format!("bt://{}", gid.to_hex_string())],
        opts.clone(),
    )
    .unwrap();
    let group = man.find_group(gid).unwrap();
    group
        .recover_mut()
        .set_bt_metadata_data(torrent_bytes.clone());

    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &opts,
        opts.dir.as_deref(),
    )
    .unwrap();

    let man_c = Arc::clone(&man);
    let stats_c = Arc::clone(&stats);
    let group_c = Arc::clone(&group);
    let widen_task = tokio::spawn(async move {
        // Wait until piece 0 is served and torrent enters seeding.
        tokio::time::timeout(Duration::from_secs(5), stats_c.piece0_served.notified())
            .await
            .expect("piece 0 should be served");
        tokio::time::sleep(Duration::from_millis(150)).await;
        // Widen while sharing to include file 2!
        let mut changes = HashMap::new();
        changes.insert("select-file".into(), serde_json::json!("1,2"));
        man_c
            .change_group_options(&gid.to_hex_string(), changes)
            .unwrap();
        // Wait until piece 1 is fetched, then halt seeding cleanly.
        for _ in 0..50 {
            if stats_c.piece_requests.lock().await.contains_key(&1) {
                tokio::time::sleep(Duration::from_millis(150)).await;
                break;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
        group_c
            .recover()
            .request_halt(crate::request::request_group::HaltReason::UserRequest);
    });

    let _ = tokio::time::timeout(Duration::from_secs(10), cmd.execute()).await;
    let _ = widen_task.await;
    peer_task.abort();
    trk_task.abort();

    assert_eq!(
        stats.accept_count.load(Ordering::SeqCst),
        1,
        "widening while sharing must reuse the existing peer connection"
    );
    let reqs = stats.piece_requests.lock().await;
    assert_eq!(
        reqs.get(&0).copied(),
        Some(1),
        "piece 0 must never be fetched twice"
    );
    assert!(
        reqs.get(&1).copied().unwrap_or(0) >= 1,
        "piece 1 must be fetched after widening"
    );
    assert_eq!(std::fs::read(dir.path().join("pack/a.bin")).unwrap(), file1);
    assert_eq!(std::fs::read(dir.path().join("pack/b.bin")).unwrap(), file2);
}

#[tokio::test]
async fn narrow_with_piece_in_flight_sends_cancel_to_peer_without_peer_fault() {
    let dir = tempfile::tempdir().unwrap();
    let stats = TestPeerStats::new(true); // Hold piece 1 so it stays in flight!
    let (dummy_torrent, file1, file2) = build_real_two_file_torrent("http://127.0.0.1:1/a");
    let meta_info_hash = TorrentMeta::parse(&dummy_torrent).unwrap().info_hash.bytes;
    let (peer_addr, peer_task) = spawn_test_peer(
        meta_info_hash,
        vec![file1.clone(), file2.clone()],
        Arc::clone(&stats),
    )
    .await;
    let (tracker_url, _hits, _trk_notify, trk_task) =
        spawn_simple_http_tracker(Some(peer_addr)).await;
    let (torrent_bytes, _, _) = build_real_two_file_torrent(&tracker_url);

    let man = Arc::new(RequestGroupMan::new());
    let gid = man.next_available_gid();
    let mut opts = DownloadOptions::default();
    opts.dir = Some(dir.path().to_string_lossy().into_owned());
    opts.select_file = Some("1,2".into());
    opts.enable_dht = false;
    opts.enable_dht6 = false;
    opts.enable_peer_exchange = false;
    opts.bt_enable_lpd = false;
    opts.enable_public_trackers = false;
    opts.seed_time = Some(0.0);

    man.add_group_with_gid(
        gid,
        vec![format!("bt://{}", gid.to_hex_string())],
        opts.clone(),
    )
    .unwrap();
    let group = man.find_group(gid).unwrap();
    group
        .recover_mut()
        .set_bt_metadata_data(torrent_bytes.clone());

    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &opts,
        opts.dir.as_deref(),
    )
    .unwrap();

    let man_c = Arc::clone(&man);
    let stats_c = Arc::clone(&stats);
    let narrow_task = tokio::spawn(async move {
        tokio::time::timeout(Duration::from_secs(5), stats_c.piece1_requested.notified())
            .await
            .expect("piece 1 should be requested");
        // Narrow to file 1 while piece 1 is in flight!
        let mut changes = HashMap::new();
        changes.insert("select-file".into(), serde_json::json!("1"));
        man_c
            .change_group_options(&gid.to_hex_string(), changes)
            .unwrap();
    });

    let res = tokio::time::timeout(Duration::from_secs(10), cmd.execute())
        .await
        .expect("narrowed download should complete");
    let _ = narrow_task.await;
    peer_task.abort();
    trk_task.abort();

    assert!(
        res.is_ok(),
        "narrowed download must complete without peer fault: {:?}",
        res
    );
    let cancels = stats.cancels_seen.lock().await;
    assert!(
        cancels.contains(&1),
        "peer must receive Cancel for narrowed in-flight piece 1, saw: {:?}",
        *cancels
    );
    assert_eq!(std::fs::read(dir.path().join("pack/a.bin")).unwrap(), file1);
}

#[tokio::test]
async fn pause_and_resume_file_preserves_choice_and_downloads_after_resume() {
    let dir = tempfile::tempdir().unwrap();
    let stats = TestPeerStats::new(false);
    let (dummy_torrent, file1, file2) = build_real_two_file_torrent("http://127.0.0.1:1/a");
    let meta_info_hash = TorrentMeta::parse(&dummy_torrent).unwrap().info_hash.bytes;
    let (peer_addr, peer_task) = spawn_test_peer(
        meta_info_hash,
        vec![file1.clone(), file2.clone()],
        Arc::clone(&stats),
    )
    .await;
    let (tracker_url, _hits, _trk_notify, trk_task) =
        spawn_simple_http_tracker(Some(peer_addr)).await;
    let (torrent_bytes, _, _) = build_real_two_file_torrent(&tracker_url);

    let man = Arc::new(RequestGroupMan::new());
    let gid = man.next_available_gid();
    let mut opts = DownloadOptions::default();
    opts.dir = Some(dir.path().to_string_lossy().into_owned());
    opts.select_file = Some("1,2".into());
    opts.pathweft_file_pause = Some("2".into());
    opts.enable_dht = false;
    opts.enable_dht6 = false;
    opts.enable_peer_exchange = false;
    opts.bt_enable_lpd = false;
    opts.enable_public_trackers = false;
    opts.seed_time = Some(15.0);

    man.add_group_with_gid(
        gid,
        vec![format!("bt://{}", gid.to_hex_string())],
        opts.clone(),
    )
    .unwrap();
    let group = man.find_group(gid).unwrap();
    group
        .recover_mut()
        .set_bt_metadata_data(torrent_bytes.clone());

    let mut cmd = BtDownloadCommand::new_with_group(
        Arc::clone(&group),
        &torrent_bytes,
        &opts,
        opts.dir.as_deref(),
    )
    .unwrap();

    let man_c = Arc::clone(&man);
    let stats_c = Arc::clone(&stats);
    let group_c = Arc::clone(&group);
    let resume_task = tokio::spawn(async move {
        tokio::time::timeout(Duration::from_secs(5), stats_c.piece0_served.notified())
            .await
            .expect("piece 0 should be served while file 2 is paused");
        tokio::time::sleep(Duration::from_millis(150)).await;
        // File 2 MUST still be chosen (is_requested == true) while paused!
        {
            let g = group_c.recover();
            let ctx = g.get_download_context().unwrap();
            assert!(
                ctx.get_file_entries()[1].is_requested(),
                "paused file must stay chosen"
            );
        }
        assert!(
            !stats_c.piece_requests.lock().await.contains_key(&1),
            "paused file 2's piece must not be requested"
        );
        // Resume file 2!
        let mut changes = HashMap::new();
        changes.insert("pathweft-file-pause".into(), serde_json::json!(""));
        man_c
            .change_group_options(&gid.to_hex_string(), changes)
            .unwrap();
        for _ in 0..50 {
            if stats_c.piece_requests.lock().await.contains_key(&1) {
                tokio::time::sleep(Duration::from_millis(150)).await;
                break;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
        group_c
            .recover()
            .request_halt(crate::request::request_group::HaltReason::UserRequest);
    });

    let _ = tokio::time::timeout(Duration::from_secs(10), cmd.execute()).await;
    let _ = resume_task.await;
    peer_task.abort();
    trk_task.abort();

    assert_eq!(std::fs::read(dir.path().join("pack/a.bin")).unwrap(), file1);
    assert_eq!(std::fs::read(dir.path().join("pack/b.bin")).unwrap(), file2);
}

#[tokio::test]
async fn joined_trackers_are_announced_to_live_and_persisted_after_restart() {
    let (trk1_url, hits1, notify1, task1) = spawn_simple_http_tracker(None).await;
    let (trk2_url, hits2, notify2, task2) = spawn_simple_http_tracker(None).await;
    let (torrent_bytes, _, _) = build_real_two_file_torrent(&trk1_url);
    let meta = TorrentMeta::parse(&torrent_bytes).unwrap();

    let group = RequestGroup::new(
        crate::request::request_group::GroupId::new(1),
        vec!["bt://1".into()],
        DownloadOptions::default(),
    );
    group.set_bt_metadata_data(torrent_bytes);

    let announcer = TrackerAnnouncer::new(&[vec![trk1_url.clone()]], &None);
    let (actor, _peers) = BtTrackerAnnouncerActor::start(
        announcer,
        meta.info_hash.bytes,
        *b"-PW0001-TESTTRACKER1",
        32768,
        Arc::new(AtomicProgress::new()),
        Arc::new(BtRuntimeState::new(Arc::new(AtomicUsize::new(55)))),
        false,
        None,
    )
    .await;

    if hits1.load(Ordering::SeqCst) == 0 {
        let _ = tokio::time::timeout(Duration::from_secs(3), notify1.notified()).await;
    }
    assert!(hits1.load(Ordering::SeqCst) >= 1);

    // Join tracker 2 onto the live torrent and verify immediate announce + persistence in metadata!
    let added = group.append_bt_trackers(&[trk2_url.clone()]);
    assert_eq!(added, vec![trk2_url.clone()]);
    actor.add_trackers(added).await;

    if hits2.load(Ordering::SeqCst) == 0 {
        tokio::time::timeout(Duration::from_secs(3), notify2.notified())
            .await
            .expect("newly joined tracker must be announced to immediately");
    }
    assert!(hits2.load(Ordering::SeqCst) >= 1);

    // Verify tracker 2 is persisted in bt_metadata_data (survives restart) and NOT in group.uris!
    assert!(!group.uris().iter().any(|u| u.as_ref() == trk2_url));
    let persisted = group.bt_metadata_data().unwrap();
    let parsed = TorrentMeta::parse(&persisted).unwrap();
    let all_persisted_trackers: Vec<&str> = parsed
        .announce_list
        .iter()
        .flatten()
        .map(String::as_str)
        .collect();
    assert!(all_persisted_trackers.contains(&trk2_url.as_str()));

    actor.stop().await;
    task1.abort();
    task2.abort();
}

#[tokio::test]
async fn torrent_joining_searching_magnet_without_peers_starts_at_once() {
    let dir = tempfile::tempdir().unwrap();
    let (torrent_bytes, _, _) = build_real_two_file_torrent("http://127.0.0.1:1/a");
    let meta = TorrentMeta::parse(&torrent_bytes).unwrap();
    let keys = info_hashes_from_meta(&meta);
    // A tracker that never answers, so that the search goes on.
    let silent = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let magnet_uri = format!(
        "magnet:?xt=urn:btih:{}&tr=http%3A%2F%2F127.0.0.1%3A{}%2Fannounce",
        meta.info_hash.as_hex(),
        silent.local_addr().unwrap().port()
    );

    let man = Arc::new(RequestGroupMan::new());
    let gid = man.next_available_gid();
    let mut opts = DownloadOptions::default();
    opts.dir = Some(dir.path().to_string_lossy().into_owned());
    opts.pause_metadata = true;
    opts.enable_dht = false;
    opts.enable_dht6 = false;
    opts.bt_enable_lpd = false;
    opts.enable_public_trackers = false;

    man.add_or_join_torrent_with_gid(
        gid,
        vec![magnet_uri],
        opts.clone(),
        IncomingTorrentJoin {
            info_hashes: keys.clone(),
            ..Default::default()
        },
    )
    .unwrap();
    let group = man.find_group(gid).unwrap();

    let mut magnet_cmd =
        MagnetDownloadCommand::new_with_group(Arc::clone(&group), opts.dir.as_deref()).unwrap();

    let man_c = Arc::clone(&man);
    let join_task = tokio::spawn(async move {
        tokio::time::sleep(Duration::from_millis(80)).await;
        let gid2 = man_c.next_available_gid();
        let outcome = man_c
            .add_or_join_torrent_with_gid(
                gid2,
                vec!["bt://join".into()],
                DownloadOptions::default(),
                IncomingTorrentJoin {
                    info_hashes: keys,
                    torrent_data: Some(torrent_bytes),
                    undecided: true,
                    ..Default::default()
                },
            )
            .unwrap();
        assert!(outcome.joined);
        assert_eq!(outcome.gid, gid);
    });

    let res = tokio::time::timeout(Duration::from_secs(5), magnet_cmd.execute())
        .await
        .expect("magnet must wake immediately when .torrent joins it");
    join_task.await.unwrap();
    assert!(
        res.is_ok(),
        "magnet command should succeed with joined metadata: {:?}",
        res
    );
    assert!(group.recover().get_download_context().is_some());
}

#[tokio::test]
async fn http_address_to_held_torrent_downloads_and_joins_with_followed_by() {
    let dir = tempfile::tempdir().unwrap();
    let (torrent_bytes, _, _) = build_real_two_file_torrent("http://127.0.0.1:1/a");
    let meta = TorrentMeta::parse(&torrent_bytes).unwrap();
    let keys = info_hashes_from_meta(&meta);

    // Serve the .torrent bytes from a real local HTTP server.
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let torrent_url = format!("http://{}/pack.torrent", listener.local_addr().unwrap());
    let body = torrent_bytes.clone();
    let server_task = tokio::spawn(async move {
        if let Ok((mut stream, _)) = listener.accept().await {
            let mut reader = tokio::io::BufReader::new(&mut stream);
            let mut line = String::new();
            let _ = reader.read_line(&mut line).await;
            loop {
                line.clear();
                if reader.read_line(&mut line).await.unwrap_or(0) == 0 || line == "\r\n" {
                    break;
                }
            }
            let headers = format!(
                "HTTP/1.1 200 OK\r\nContent-Type: application/x-bittorrent\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            );
            let _ = reader.get_mut().write_all(headers.as_bytes()).await;
            let _ = reader.get_mut().write_all(&body).await;
        }
    });

    let man = RequestGroupMan::new();
    let gid1 = man.next_available_gid();
    let mut opts1 = DownloadOptions::default();
    opts1.dir = Some(dir.path().to_string_lossy().into_owned());
    opts1.select_file = Some("1".into());
    man.add_or_join_torrent_with_gid(
        gid1,
        vec![format!("bt://{}", gid1.to_hex_string())],
        opts1.clone(),
        IncomingTorrentJoin {
            info_hashes: keys,
            select_file: Some("1".into()),
            torrent_data: Some(torrent_bytes.clone()),
            ..Default::default()
        },
    )
    .unwrap();
    let held_group = man.find_group(gid1).unwrap();
    crate::engine::bittorrent::download::command::prepare_group_metadata(
        Arc::clone(&held_group),
        &torrent_bytes,
        &opts1,
        opts1.dir.as_deref(),
        &[],
    )
    .unwrap();
    held_group.recover_mut().set_bt_metadata_data(torrent_bytes);

    // Add the HTTP URL pointing to the same .torrent with file 2 selected.
    let http_gid = man.next_available_gid();
    let mut http_opts = DownloadOptions::default();
    http_opts.dir = Some(dir.path().to_string_lossy().into_owned());
    http_opts.select_file = Some("2".into());
    http_opts.follow_torrent = Some(crate::request::request_group::FollowMode::Memory);
    man.add_group_with_gid(http_gid, vec![torrent_url.clone()], http_opts.clone())
        .unwrap();
    let _ = man.fill_from_reserver();
    let http_group = man.find_group(http_gid).unwrap();

    let mut http_cmd = crate::engine::http::download_command::DownloadCommand::new_with_group(
        Arc::clone(&http_group),
        &torrent_url,
        &http_opts,
        dir.path().to_str(),
        None,
    )
    .unwrap();
    http_cmd
        .execute()
        .await
        .expect("HTTP .torrent fetch should succeed");

    // Demote completed HTTP download: post-download handler parses .torrent and joins gid1!
    let demoted = man.remove_stopped_groups(None);
    assert!(demoted.contains(&http_gid));
    assert_eq!(
        man.count(),
        1,
        "HTTP .torrent must join held download, not create a second"
    );
    let stopped_http = man.find_stopped_result(&http_gid.to_hex_string()).unwrap();
    assert_eq!(stopped_http.followed_by, vec![gid1]);
    assert!(
        held_group
            .recover()
            .get_download_context()
            .unwrap()
            .get_file_entries()[1]
            .is_requested(),
        "file 2 from HTTP .torrent must be added to held torrent's choice"
    );

    server_task.abort();
}
