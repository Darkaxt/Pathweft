//! What ends a torrent that gets no data (#816): the whole engine with a peer, a tracker and web servers on this PC.
//! A program of its own, as the engine's caches, budgets and events belong to the process and disturb other tests.
#![cfg(all(feature = "bittorrent", feature = "metalink"))]

use std::collections::{HashSet, VecDeque};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, RwLock};
use std::time::Duration;

use aria2_protocol::bittorrent::message::{
    extension::UtMetadataMessage, handshake::Handshake, serializer::serialize, types::BtMessage,
};
use sha1::{Digest, Sha1};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};
use tokio::sync::{mpsc, watch};

use aria2_core::engine::command::Command;
use aria2_core::engine::download_engine::DownloadEngine;
use aria2_core::engine::engine_command::{EngineCommand, EngineCommandSender};
use aria2_core::engine::metalink::request_graph::MetalinkRequestGraph;
use aria2_core::request::request_group::{
    DownloadOptions, DownloadResult, DownloadResultCode, DownloadStatus, GroupId, HaltReason,
    RequestGroup,
};
use aria2_core::request::request_group_man::RequestGroupMan;
use aria2_core::session::save_session_command::SaveSessionCommand;

#[allow(dead_code)]
#[path = "fixtures/mock_tracker.rs"]
mod mock_tracker;

const BLOCK: usize = 16 * 1024;
const NAME: &str = "file.bin";
const ALL: usize = usize::MAX;

/// What the peer has, and what it was asked for.
struct Seed {
    hash: [u8; 20],
    id: [u8; 20],
    info: Vec<u8>,
    /// How often it gave the description.
    described: AtomicUsize,
    data: Vec<u8>,
    piece: usize,
    pace: Duration,
    /// How many blocks it may send in all; with none it does not give the description either.
    allow: watch::Sender<usize>,
    sent: Mutex<HashSet<(u32, u32)>>,
    /// Requests for blocks that it had sent before.
    again: AtomicUsize,
}

struct Swarm {
    seed: Arc<Seed>,
    torrent: Vec<u8>,
    hash: String,
    magnet: String,
    port: u16,
    _tracker: mock_tracker::MockTrackerServer,
}

fn hash(data: &[u8]) -> [u8; 20] {
    Sha1::digest(data).into()
}

async fn swarm(pieces: usize, piece: usize, pace: Duration, allow: usize) -> Swarm {
    let data = (0..pieces * piece)
        .map(|n| (n * 31 + n / BLOCK) as u8)
        .collect::<Vec<_>>();
    let mut info = format!(
        "d6:lengthi{}e4:name{}:{NAME}12:piece lengthi{piece}e6:pieces{}:",
        data.len(),
        NAME.len(),
        pieces * 20
    )
    .into_bytes();
    data.chunks(piece).for_each(|p| info.extend(hash(p)));
    info.push(b'e');

    let info_hash = hash(&info);
    let seed = Arc::new(Seed {
        hash: info_hash,
        id: *b"-PW0001-slow-peer-01",
        info,
        described: AtomicUsize::new(0),
        data,
        piece,
        pace,
        allow: watch::channel(allow).0,
        sent: Mutex::default(),
        again: AtomicUsize::new(0),
    });
    let port = listen(&seed).await;
    let tracker = mock_tracker::MockTrackerServer::start(port).await;
    let url = tracker.announce_url();
    let mut torrent = format!("d8:announce{}:{url}4:info", url.len()).into_bytes();
    torrent.extend(&seed.info);
    torrent.push(b'e');
    let hash = info_hash
        .iter()
        .map(|b| format!("{b:02x}"))
        .collect::<String>();
    let magnet = magnet(&hash, &tracker);

    Swarm {
        seed,
        torrent,
        hash,
        magnet,
        port,
        _tracker: tracker,
    }
}

fn magnet(hash: &str, tracker: &mock_tracker::MockTrackerServer) -> String {
    magnet_of(hash, &[tracker.announce_url()])
}

fn magnet_of(hash: &str, trackers: &[String]) -> String {
    let mut magnet = format!("magnet:?xt=urn:btih:{hash}&dn={NAME}");
    for url in trackers {
        magnet += &format!("&tr={}", url.replace(':', "%3A").replace('/', "%2F"));
    }
    magnet
}

async fn listen(seed: &Arc<Seed>) -> u16 {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = listener.local_addr().unwrap().port();
    let seed = Arc::clone(seed);
    tokio::spawn(async move {
        while let Ok((stream, _)) = listener.accept().await {
            tokio::spawn(serve(stream, Arc::clone(&seed)));
        }
    });
    port
}

async fn serve(mut stream: TcpStream, seed: Arc<Seed>) {
    let mut hello = [0u8; 68];
    // An encrypted greeting comes first; the client goes on without it.
    if stream.read_exact(&mut hello[..1]).await.is_err() || hello[0] != 19 {
        return;
    }
    if stream.read_exact(&mut hello[1..]).await.is_err() {
        return;
    }
    let pieces = seed.data.len() / seed.piece;
    let mut have = vec![0u8; pieces.div_ceil(8)];
    (0..pieces).for_each(|p| have[p / 8] |= 0x80 >> (p % 8));
    let extensions = format!(
        "d1:md11:ut_metadatai3ee13:metadata_sizei{}ee",
        seed.info.len()
    );
    let mut start = Handshake::new(&seed.hash, &seed.id).to_bytes().to_vec();
    start.extend(serialize(&BtMessage::Extended {
        ext_id: 0,
        payload: extensions.into_bytes(),
    }));
    start.extend(serialize(&BtMessage::Bitfield { data: have }));
    start.extend(serialize(&BtMessage::Unchoke));

    let (mut from, mut to) = stream.into_split();
    if to.write_all(&start).await.is_err() {
        return;
    }
    let (frame_tx, mut frames) = mpsc::unbounded_channel::<Vec<u8>>();
    tokio::spawn(async move {
        while let Ok(length) = from.read_u32().await {
            let mut frame = vec![0u8; length as usize];
            if from.read_exact(&mut frame).await.is_err() || frame_tx.send(frame).is_err() {
                return;
            }
        }
    });

    let mut allow = seed.allow.subscribe();
    let mut queue = VecDeque::<(u32, u32, u32)>::new();
    let mut description_asked = false;
    let mut pace = tokio::time::interval(seed.pace);
    pace.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
    loop {
        let may_send = !queue.is_empty() && seed.sent.lock().unwrap().len() < *allow.borrow();
        let mut out = Vec::new();
        tokio::select! {
            frame = frames.recv() => {
                let Some(frame) = frame else { return };
                let number = |at: usize| u32::from_be_bytes(frame[at..at + 4].try_into().unwrap());
                match frame.first() {
                    Some(6) => {
                        if seed.sent.lock().unwrap().contains(&(number(1), number(5))) {
                            seed.again.fetch_add(1, Ordering::SeqCst);
                        }
                        queue.push_back((number(1), number(5), number(9)));
                    }
                    Some(8) => {
                        let taken_back = (number(1), number(5), number(9));
                        queue.retain(|block| *block != taken_back);
                    }
                    Some(20) if frame[1] == 3 => description_asked = true,
                    _ => {}
                }
            }
            _ = pace.tick(), if may_send => {
                let (index, begin, length) = queue.pop_front().unwrap();
                let at = index as usize * seed.piece + begin as usize;
                let data = seed.data[at..at + length as usize].to_vec().into();
                seed.sent.lock().unwrap().insert((index, begin));
                out = serialize(&BtMessage::Piece { index, begin, data }).to_vec();
            }
            changed = allow.changed() => if changed.is_err() { return },
        }
        if description_asked && *allow.borrow() > 0 {
            description_asked = false;
            seed.described.fetch_add(1, Ordering::SeqCst);
            let payload = UtMetadataMessage::Data {
                piece: 0,
                total_size: seed.info.len() as u32,
                data: seed.info.clone(),
            }
            .to_payload();
            out.extend(serialize(&BtMessage::Extended { ext_id: 1, payload }));
        }
        if to.write_all(&out).await.is_err() {
            return;
        }
    }
}

/// An HTTP server: it gives `body`, or only the start of a file and then nothing more.
async fn site(body: Option<Vec<u8>>) -> String {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    tokio::spawn(async move {
        let mut silent = Vec::new();
        while let Ok((mut stream, _)) = listener.accept().await {
            let mut request = [0u8; 4096];
            let _ = stream.read(&mut request).await;
            let Some(body) = &body else {
                let start = b"HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\n";
                let _ = stream.write_all(start).await;
                silent.push(stream);
                continue;
            };
            let mut answer = format!(
                "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                body.len()
            )
            .into_bytes();
            if !request.starts_with(b"HEAD") {
                answer.extend(body);
            }
            let _ = stream.write_all(&answer).await;
        }
    });
    address
}

struct Engine {
    man: Arc<RequestGroupMan>,
    commands: EngineCommandSender,
    _stop: tokio::sync::oneshot::Sender<()>,
    task: tokio::task::JoinHandle<()>,
    dir: tempfile::TempDir,
}

impl Engine {
    fn start() -> Self {
        let man = Arc::new(RequestGroupMan::new());
        let mut engine = DownloadEngine::new();
        engine.set_request_group_man(Arc::clone(&man));
        engine.set_keep_alive(true);
        let commands = engine.engine_command_sender();
        let stop = engine.take_shutdown_sender().unwrap();
        let task = tokio::spawn(async move { engine.run().await.unwrap() });
        Self {
            man,
            commands,
            _stop: stop,
            task,
            dir: tempfile::tempdir().unwrap(),
        }
    }

    /// `timeout` is one second.
    fn options(&self) -> DownloadOptions {
        DownloadOptions {
            dir: Some(self.dir.path().to_string_lossy().into_owned()),
            timeout: Some(1),
            enable_dht: false,
            enable_public_trackers: false,
            disable_ipv6: true,
            file_allocation: Some("none".into()),
            seed_time: Some(0.0),
            ..DownloadOptions::default()
        }
    }

    fn add(
        &self,
        gid: u64,
        uri: &str,
        torrent: Option<&[u8]>,
        options: DownloadOptions,
    ) -> GroupId {
        let gid = GroupId::new(gid);
        let group = RequestGroup::new(gid, vec![uri.to_string()], options);
        if let Some(torrent) = torrent {
            group.set_bt_metadata_data(torrent.to_vec());
        }
        let group = Arc::new(RwLock::new(group));
        self.commands
            .send(EngineCommand::AddDownload { group })
            .unwrap();
        gid
    }

    /// Longer than the limit of one second, by far.
    async fn stays_active(&self, gid: GroupId) {
        tokio::time::sleep(Duration::from_millis(2500)).await;
        let ended = self.man.find_stopped_result(&gid.to_hex_string());
        assert!(
            ended.is_none(),
            "it ended: {:?}",
            ended.map(|r| (r.status, r.message))
        );
        let status = self
            .man
            .find_group(gid)
            .expect("it is gone")
            .read()
            .unwrap()
            .status();
        assert_eq!(status, DownloadStatus::Active);
    }

    async fn ended(&self, gid: GroupId, within: u64) -> DownloadResult {
        tokio::time::timeout(Duration::from_secs(within), async {
            loop {
                if let Some(result) = self.man.find_stopped_result(&gid.to_hex_string()) {
                    return result;
                }
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
        })
        .await
        .expect("it did not end")
    }

    async fn completes(&self, gid: GroupId, swarm: &Swarm) {
        let result = self.ended(gid, 20).await;
        assert_eq!(
            result.status,
            DownloadStatus::Complete,
            "{}",
            result.message
        );
        assert!(std::fs::read(self.dir.path().join(NAME)).unwrap() == swarm.seed.data);
    }

    async fn stop(self) {
        self.commands
            .send(EngineCommand::ForceHaltAll {
                reason: HaltReason::ShutdownSignal,
            })
            .unwrap();
        tokio::time::timeout(Duration::from_secs(10), self.task)
            .await
            .unwrap()
            .unwrap();
    }
}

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
    let session = engine.dir.path().join("session.txt");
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
        SaveSessionCommand::new(session.clone(), Arc::clone(&engine.man))
            .execute()
            .await
            .unwrap();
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
    assert_eq!(
        (result.info_hash, result.completed_length),
        (swarm.hash.clone(), 2 * BLOCK as u64)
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

/// A tracker that names `first` to who starts, and `later` to who asks again after `interval` seconds.
async fn tracker(
    first: Vec<u16>,
    later: Vec<u16>,
    interval: u64,
) -> mock_tracker::MockTrackerServer {
    mock_tracker::MockTrackerServer::start_with_event_peers(first, later, interval).await
}

async fn quick_swarm() -> Swarm {
    swarm(2, BLOCK, Duration::from_millis(1), ALL).await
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
    let liar = Arc::new(Seed {
        hash: real.hash,
        id: *b"-PW0001-wrong-one-01",
        info,
        described: AtomicUsize::new(0),
        data: real.data.clone(),
        piece: real.piece,
        pace: real.pace,
        allow: watch::channel(ALL).0,
        sent: Mutex::default(),
        again: AtomicUsize::new(0),
    });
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

/// A tracker that names the peer after a while, or takes every request and never answers.
async fn slow_tracker(answer: Option<(Duration, u16)>) -> String {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let url = format!("http://{}/announce", listener.local_addr().unwrap());
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            tokio::spawn(async move {
                let mut request = [0u8; 4096];
                let _ = stream.read(&mut request).await;
                let Some((wait, port)) = answer else {
                    return std::future::pending().await;
                };
                tokio::time::sleep(wait).await;
                let mut body = b"d8:intervali3600e5:peers6:".to_vec();
                body.extend([127, 0, 0, 1]);
                body.extend(port.to_be_bytes());
                body.push(b'e');
                let mut reply = format!(
                    "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                )
                .into_bytes();
                reply.extend(body);
                let _ = stream.write_all(&reply).await;
            });
        }
    });
    url
}

#[tokio::test]
async fn a_magnet_does_not_wait_for_a_dead_tracker() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let dead = slow_tracker(None).await;
    let good = tracker(vec![swarm.port], vec![swarm.port], 3600).await;
    let uri = magnet_of(&swarm.hash, &[dead, good.announce_url()]);
    let gid = engine.add(1, &uri, None, engine.options());
    tokio::time::timeout(Duration::from_secs(5), async {
        let id = gid.to_hex_string();
        let known = || match engine.man.find_group(gid) {
            Some(group) => group.read().unwrap().knows_torrent(),
            None => engine
                .man
                .find_stopped_result(&id)
                .is_some_and(|r| r.status == DownloadStatus::Complete),
        };
        while !known() {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("it waits for the dead tracker");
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
