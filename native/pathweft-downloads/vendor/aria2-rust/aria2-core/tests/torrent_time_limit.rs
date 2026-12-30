//! What ends a torrent that gets no data (#816): the whole engine with a peer, a tracker and web servers on this PC.
//! A program of its own, as the engine's caches, budgets and events belong to the process and disturb other tests.
#![cfg(all(feature = "bittorrent", feature = "metalink"))]

use std::net::SocketAddr;
use std::sync::Arc;
use std::sync::atomic::Ordering;
use std::time::Duration;

use aria2_protocol::bittorrent::dht::engine::{DhtEngine, DhtEngineConfig};
use tokio::net::{TcpListener, UdpSocket};

use aria2_core::engine::engine_command::EngineCommand;
use aria2_core::engine::metalink::request_graph::MetalinkRequestGraph;
use aria2_core::request::request_group::{
    DownloadOptions, DownloadResultCode, DownloadStatus, GroupId,
};

#[allow(dead_code)]
#[path = "fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::*;

#[tokio::test]
async fn a_torrent_waits_for_a_silent_peer() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(2, BLOCK, Duration::from_millis(1), 0).await,
    );
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), engine.options());
    engine.stays_active(gid).await;
    swarm.seed.allow.send_replace(ALL);
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_waits_for_its_description() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(2, BLOCK, Duration::from_millis(1), 0).await,
    );
    let gid = engine.add(1, &swarm.magnet, None, engine.options());
    engine.stays_active(gid).await;
    assert!(
        !engine
            .man
            .find_group(gid)
            .unwrap()
            .read()
            .unwrap()
            .knows_torrent()
    );
    swarm.seed.allow.send_replace(ALL);
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_torrent_of_a_link_list_waits_for_a_silent_peer() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(2, BLOCK, Duration::from_millis(1), 0).await,
    );
    let list = site(Some(swarm.torrent.clone())).await;
    let gid = GroupId::new(2);
    let graph = MetalinkRequestGraph::new_memory(
        &format!("{list}/set.torrent"),
        NAME,
        &engine.options(),
        GroupId::new(1),
        gid,
    )
    .unwrap();
    engine
        .commands
        .send(EngineCommand::AddMetalinkGraph { graph })
        .unwrap();
    engine.stays_active(gid).await;
    assert!(
        engine
            .man
            .find_group(gid)
            .unwrap()
            .read()
            .unwrap()
            .knows_torrent()
    );
    swarm.seed.allow.send_replace(ALL);
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_torrent_goes_on_seeding() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(2, BLOCK, Duration::from_millis(1), ALL).await,
    );
    let options = DownloadOptions {
        seed_time: Some(10.0),
        seed_ratio: None,
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    engine.stays_active(gid).await;
    let done = engine
        .man
        .find_group(gid)
        .unwrap()
        .read()
        .unwrap()
        .completed_length();
    assert_eq!(done, swarm.seed.data.len() as u64);
    engine.stop().await;
}

#[tokio::test]
async fn bt_stop_timeout_still_ends_a_torrent() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(2, BLOCK, Duration::from_millis(1), 0).await,
    );
    let options = DownloadOptions {
        timeout: None,
        bt_stop_timeout: Some(1),
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let result = engine.ended(gid, 10).await;
    assert_eq!(result.code, DownloadResultCode::TimeOut);
    assert_eq!(result.message, "Download timed out");
    engine.stop().await;
}

#[tokio::test]
async fn a_silent_web_server_still_ends_a_download() {
    let engine = Engine::start();
    let uri = format!("{}/a.bin", site(None).await);
    let gid = engine.add(1, &uri, None, engine.options());
    let result = engine.ended(gid, 10).await;
    assert!(matches!(result.status, DownloadStatus::Error(_)));
    assert_eq!(
        result.code,
        DownloadResultCode::TimeOut,
        "{}",
        result.message
    );
    engine.stop().await;
}

/// The session is saved and another row starts and pauses all the time while one large piece comes slowly.
async fn a_slow_piece_survives(endgame: u32) {
    let (engine, swarm) = (
        Engine::start(),
        swarm(1, 64 * BLOCK, Duration::from_millis(40), ALL).await,
    );
    let options = DownloadOptions {
        bt_endgame_threshold: endgame,
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let other = format!("{}/other.bin", site(None).await);
    let other = engine.add(
        2,
        &other,
        None,
        DownloadOptions {
            timeout: None,
            ..engine.options()
        },
    );
    let mut saves = 0;
    while engine
        .man
        .find_stopped_result(&gid.to_hex_string())
        .is_none()
    {
        assert!(saves < 100, "the piece does not come to an end");
        let command = if saves % 2 == 0 {
            EngineCommand::Pause { gid: other }
        } else {
            EngineCommand::Unpause { gid: other }
        };
        engine.commands.send(command).unwrap();
        engine.save_session().await;
        saves += 1;
        tokio::time::sleep(Duration::from_millis(150)).await;
    }
    engine.completes(gid, &swarm).await;
    let again = swarm.seed.again.load(Ordering::SeqCst);
    assert_eq!(again, 0, "blocks asked for again in {saves} saves");
    assert!(saves > 8, "only {saves} saves");
    engine.stop().await;
}

#[tokio::test]
async fn a_slow_piece_survives_saves_and_other_rows() {
    a_slow_piece_survives(0).await;
}

#[tokio::test]
async fn a_slow_last_piece_survives_saves_and_other_rows() {
    a_slow_piece_survives(20).await;
}

/// The next try of a torrent that ended is a magnet with the same folder and options.
#[tokio::test]
async fn a_timed_out_torrent_starts_again_with_its_pieces() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(4, BLOCK, Duration::from_millis(1), 2).await,
    );
    let options = DownloadOptions {
        bt_stop_timeout: Some(1),
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let result = engine.ended(gid, 10).await;
    assert_eq!(result.message, "Download timed out");
    let sent = swarm.seed.sent.lock().unwrap().clone();
    let length = |piece: usize| BLOCK.min(swarm.seed.data.len() - piece * BLOCK);
    let checked: usize = sent.iter().map(|(piece, _)| length(*piece as usize)).sum();
    assert_eq!(
        (result.info_hash, sent.len(), result.completed_length),
        (swarm.hash.clone(), 2, checked as u64)
    );

    swarm.seed.allow.send_replace(ALL);
    let gid = engine.add(2, &swarm.magnet, None, engine.options());
    engine.completes(gid, &swarm).await;
    assert_eq!(
        swarm.seed.again.load(Ordering::SeqCst),
        0,
        "a checked piece was fetched again"
    );
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_waits_until_its_tracker_names_a_peer() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let tracker = tracker(Vec::new(), vec![swarm.port], 2).await;
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, engine.options());
    assert!(
        tracker
            .wait_for_query_count(1, Duration::from_secs(5))
            .await
    );
    tokio::time::sleep(Duration::from_millis(1500)).await;
    let asked = tracker.captured_queries().await.len();
    assert_eq!(asked, 1, "asked before the interval of the tracker");
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_goes_on_after_a_peer_that_is_not_there() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let closed = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = closed.local_addr().unwrap().port();
    drop(closed);
    let tracker = tracker(vec![port], vec![port, swarm.port], 1).await;
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, engine.options());
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_goes_on_after_a_wrong_description() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let real = &swarm.seed;
    let wrong = NAME.replace('f', "g");
    let mut info = real.info.clone();
    let at = info
        .windows(NAME.len())
        .position(|part| part == NAME.as_bytes())
        .unwrap();
    info[at..at + NAME.len()].copy_from_slice(wrong.as_bytes());
    let liar = Seed::new(
        b"-PW0001-wrong-one-01",
        real.hash,
        info,
        real.data.clone(),
        real.piece,
        Duration::from_millis(1),
        ALL,
    );
    let port = listen(&liar).await;
    let tracker = tracker(vec![port], vec![port, swarm.port], 1).await;
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, engine.options());
    engine.completes(gid, &swarm).await;
    let (wrong, asked) = (
        liar.described.load(Ordering::SeqCst),
        tracker.captured_queries().await.len(),
    );
    assert!(
        wrong >= 1 && wrong <= asked,
        "{wrong} times in {asked} rounds"
    );
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_that_waits_is_paused_at_once_and_goes_on() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let tracker = tracker(Vec::new(), vec![swarm.port], 2).await;
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, engine.options());
    assert!(
        tracker
            .wait_for_query_count(1, Duration::from_secs(5))
            .await
    );
    engine.commands.send(EngineCommand::Pause { gid }).unwrap();
    let group = engine.man.find_group(gid).unwrap();
    tokio::time::timeout(Duration::from_secs(1), async {
        while group.read().unwrap().num_commands() > 0 {
            tokio::time::sleep(Duration::from_millis(10)).await;
        }
    })
    .await
    .expect("it still looks for the description");
    tokio::time::sleep(Duration::from_millis(2500)).await;
    assert_eq!(group.read().unwrap().status(), DownloadStatus::Paused);
    assert_eq!(tracker.captured_queries().await.len(), 1);

    engine
        .commands
        .send(EngineCommand::Unpause { gid })
        .unwrap();
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_that_waits_is_removed_or_shut_down_at_once() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let tracker = tracker(Vec::new(), Vec::new(), 3600).await;
    let uri = magnet(&swarm.hash, &tracker);
    let gid = engine.add(1, &uri, None, engine.options());
    assert!(
        tracker
            .wait_for_query_count(1, Duration::from_secs(5))
            .await
    );
    engine
        .commands
        .send(EngineCommand::RemoveDownload { gid })
        .unwrap();
    assert_eq!(engine.ended(gid, 1).await.status, DownloadStatus::Removed);

    engine.add(2, &uri, None, engine.options());
    assert!(
        tracker
            .wait_for_query_count(2, Duration::from_secs(5))
            .await
    );
    tokio::time::timeout(Duration::from_secs(2), engine.stop())
        .await
        .expect("the engine waits for the magnet");
}

#[tokio::test]
async fn bt_stop_timeout_still_ends_a_magnet_that_waits() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let tracker = tracker(Vec::new(), Vec::new(), 3600).await;
    let options = DownloadOptions {
        bt_stop_timeout: Some(1),
        ..engine.options()
    };
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, options);
    let result = engine.ended(gid, 5).await;
    assert_eq!(result.code, DownloadResultCode::TimeOut);
    assert_eq!(result.message, "Download timed out");
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_with_nowhere_to_look_ends_with_its_message() {
    let engine = Engine::start();
    let uri = format!("magnet:?xt=urn:btih:{}", "ab".repeat(20));
    let gid = engine.add(1, &uri, None, engine.options());
    let result = engine.ended(gid, 5).await;
    assert!(matches!(result.status, DownloadStatus::Error(_)));
    assert!(
        result
            .message
            .contains("No peers found via trackers or DHT"),
        "{}",
        result.message
    );
    engine.stop().await;
}

async fn knows_the_torrent(engine: &Engine, gid: GroupId, within: u64) {
    let id = gid.to_hex_string();
    let known = || match engine.man.find_group(gid) {
        Some(group) => group.read().unwrap().knows_torrent(),
        None => engine
            .man
            .find_stopped_result(&id)
            .is_some_and(|r| r.status == DownloadStatus::Complete),
    };
    tokio::time::timeout(Duration::from_secs(within), async {
        while !known() {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("it has no description");
}

#[tokio::test]
async fn a_magnet_does_not_wait_for_a_dead_tracker() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let dead = slow_tracker(None).await;
    let good = tracker(vec![swarm.port], vec![swarm.port], 3600).await;
    let uri = magnet_of(&swarm.hash, &[dead, good.announce_url()]);
    let gid = engine.add(1, &uri, None, engine.options());
    knows_the_torrent(&engine, gid, 5).await;
    engine.stop().await;
}

#[tokio::test]
async fn a_magnet_asks_the_slower_tracker_after_a_useless_peer() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let closed = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = closed.local_addr().unwrap().port();
    drop(closed);
    let useless = tracker(vec![port], vec![port], 3600).await;
    let slow = slow_tracker(Some((Duration::from_secs(1), swarm.port))).await;
    let uri = magnet_of(&swarm.hash, &[useless.announce_url(), slow]);
    let gid = engine.add(1, &uri, None, engine.options());
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

/// The peer answers the handshake, says how long the description is, and never gives it.
#[tokio::test]
async fn a_magnet_does_not_wait_for_a_silent_peer() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let real = &swarm.seed;
    let silent = Seed::new(
        b"-PW0001-silent-one-1",
        real.hash,
        real.info.clone(),
        real.data.clone(),
        real.piece,
        Duration::from_millis(1),
        0,
    );
    let port = listen(&silent).await;
    let fast = tracker(vec![port], vec![port], 60).await;
    let slow = slow_tracker(Some((Duration::from_secs(1), swarm.port))).await;
    let uri = magnet_of(&swarm.hash, &[fast.announce_url(), slow]);
    let gid = engine.add(1, &uri, None, engine.options());
    knows_the_torrent(&engine, gid, 5).await;
    engine.stop().await;
}

async fn dht_node() -> Arc<DhtEngine> {
    DhtEngine::start(DhtEngineConfig::local()).await.unwrap()
}

fn here(port: u16) -> SocketAddr {
    SocketAddr::from(([127, 0, 0, 1], port))
}

#[tokio::test]
async fn a_magnet_asks_dht_beside_a_silent_tracker() {
    let swarm = quick_swarm().await;
    let (ours, store, peer) = (dht_node().await, dht_node().await, dht_node().await);
    let address = here(store.local_addr().port());
    peer.add_node(address).await;
    ours.add_node(address).await;
    peer.announce_peer(&swarm.seed.hash, swarm.port)
        .await
        .unwrap();

    let engine = Engine::start_in(tempfile::tempdir().unwrap(), Some(Arc::clone(&ours)));
    let options = DownloadOptions {
        enable_dht: true,
        ..engine.options()
    };
    let uri = magnet_of(&swarm.hash, &[slow_tracker(None).await]);
    let gid = engine.add(1, &uri, None, options);
    knows_the_torrent(&engine, gid, 10).await;
    engine.stop().await;
    for node in [ours, store, peer] {
        node.shutdown_async().await;
    }
}

/// A DHT node that answers a ping and no other question. It tells when it was asked for peers.
async fn node_without_answers() -> (u16, tokio::sync::oneshot::Receiver<()>) {
    let socket = UdpSocket::bind("127.0.0.1:0").await.unwrap();
    let port = socket.local_addr().unwrap().port();
    let (asked, was_asked) = tokio::sync::oneshot::channel();
    tokio::spawn(async move {
        let mut asked = Some(asked);
        let mut query = [0u8; 1500];
        while let Ok((length, from)) = socket.recv_from(&mut query).await {
            let query = &query[..length];
            let has = |part: &[u8]| query.windows(part.len()).any(|bytes| bytes == part);
            if has(b"9:get_peers") {
                if let Some(asked) = asked.take() {
                    let _ = asked.send(());
                }
            } else if has(b"4:ping") {
                // The number of the question, with its length, stands between its key and the next one.
                let at = query
                    .windows(4)
                    .rposition(|bytes| bytes == b"1:t4")
                    .unwrap()
                    + 3;
                let mut answer = b"d1:rd2:id20:a node that is quiete1:t".to_vec();
                answer.extend(&query[at..at + 6]);
                answer.extend(b"1:y1:re");
                let _ = socket.send_to(&answer, from).await;
            }
        }
    });
    (port, was_asked)
}

#[tokio::test]
async fn a_magnet_stops_at_once_while_a_tracker_and_dht_are_asked() {
    let swarm = quick_swarm().await;
    let (port, asked) = node_without_answers().await;
    let ours = dht_node().await;
    ours.add_node(here(port)).await;
    let engine = Engine::start_in(tempfile::tempdir().unwrap(), Some(Arc::clone(&ours)));
    let options = DownloadOptions {
        enable_dht: true,
        ..engine.options()
    };
    let uri = magnet_of(&swarm.hash, &[slow_tracker(None).await]);
    let gid = engine.add(1, &uri, None, options);
    tokio::time::timeout(Duration::from_secs(5), asked)
        .await
        .expect("DHT is not asked")
        .unwrap();
    engine
        .commands
        .send(EngineCommand::RemoveDownload { gid })
        .unwrap();
    assert_eq!(engine.ended(gid, 1).await.status, DownloadStatus::Removed);
    engine.stop().await;
    ours.shutdown_async().await;
}
