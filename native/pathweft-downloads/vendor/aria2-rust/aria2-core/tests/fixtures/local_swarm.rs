//! The whole engine with a peer, a tracker and web servers on this PC, for the test programs of this folder.

use std::collections::{BTreeSet, HashSet, VecDeque};
use std::net::SocketAddr;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, RwLock};
use std::time::Duration;

use aria2_protocol::bittorrent::dht::engine::{DhtEngine, DhtEngineConfig};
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
use aria2_core::request::request_group::{
    DownloadOptions, DownloadResult, DownloadStatus, GroupId, HaltReason, RequestGroup,
};
use aria2_core::request::request_group_man::RequestGroupMan;
use aria2_core::session::save_session_command::SaveSessionCommand;

#[path = "mock_tracker.rs"]
pub mod mock_tracker;

pub const BLOCK: usize = 16 * 1024;
pub const NAME: &str = "file.bin";
pub const ALL: usize = usize::MAX;
/// By so much the last piece is shorter than the others.
pub const SHORT: usize = 5000;

/// What the peer has, and what it was asked for.
pub struct Seed {
    pub hash: [u8; 20],
    id: [u8; 20],
    pub info: Vec<u8>,
    /// How often it gave the description.
    pub described: AtomicUsize,
    pub data: Vec<u8>,
    pub piece: usize,
    pace: Duration,
    /// How many blocks it may send in all; with none it does not give the description either.
    pub allow: watch::Sender<usize>,
    /// The pieces it has. A longer list is told to those that are connected.
    pub have: watch::Sender<Vec<usize>>,
    pub sent: Mutex<HashSet<(u32, u32)>>,
    /// All requests for blocks.
    pub asked: AtomicUsize,
    /// Requests for blocks that it had sent before.
    pub again: AtomicUsize,
    /// How often a connection to it got as far as the handshake.
    pub met: AtomicUsize,
}

impl Seed {
    pub fn new(
        id: &[u8; 20],
        hash: [u8; 20],
        info: Vec<u8>,
        data: Vec<u8>,
        piece: usize,
        pace: Duration,
        allow: usize,
    ) -> Arc<Self> {
        let pieces = data.len().div_ceil(piece);
        Arc::new(Self {
            hash,
            id: *id,
            info,
            described: AtomicUsize::new(0),
            data,
            piece,
            pace,
            allow: watch::channel(allow).0,
            have: watch::channel((0..pieces).collect()).0,
            sent: Mutex::default(),
            asked: AtomicUsize::new(0),
            again: AtomicUsize::new(0),
            met: AtomicUsize::new(0),
        })
    }
}

pub struct Swarm {
    pub seed: Arc<Seed>,
    pub torrent: Vec<u8>,
    pub hash: String,
    pub magnet: String,
    pub port: u16,
    _tracker: mock_tracker::MockTrackerServer,
}

fn hash(data: &[u8]) -> [u8; 20] {
    Sha1::digest(data).into()
}

/// One file whose last piece is shorter than the others.
pub async fn swarm(pieces: usize, piece: usize, pace: Duration, allow: usize) -> Swarm {
    let length = pieces * piece - SHORT;
    let files = format!("6:lengthi{length}e4:name{}:{NAME}", NAME.len());
    swarm_of(&files, length, piece, pace, allow).await
}

/// `files` is the part of the description before `piece length`.
pub async fn swarm_of(
    files: &str,
    length: usize,
    piece: usize,
    pace: Duration,
    allow: usize,
) -> Swarm {
    swarm_with(files, "", length, piece, pace, allow).await
}

/// `more` is the part of the description behind the pieces.
pub async fn swarm_with(
    files: &str,
    more: &str,
    length: usize,
    piece: usize,
    pace: Duration,
    allow: usize,
) -> Swarm {
    // No two blocks are the same.
    let data = (0..length)
        .map(|n| (n * 31 + n / BLOCK) as u8)
        .collect::<Vec<_>>();
    let mut info = format!(
        "d{files}12:piece lengthi{piece}e6:pieces{}:",
        length.div_ceil(piece) * 20
    )
    .into_bytes();
    data.chunks(piece).for_each(|p| info.extend(hash(p)));
    info.extend(more.as_bytes());
    info.push(b'e');

    let info_hash = hash(&info);
    let id = b"-PW0001-slow-peer-01";
    let seed = Seed::new(id, info_hash, info, data, piece, pace, allow);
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

pub fn magnet(hash: &str, tracker: &mock_tracker::MockTrackerServer) -> String {
    magnet_of(hash, &[tracker.announce_url()])
}

pub fn magnet_of(hash: &str, trackers: &[String]) -> String {
    let mut magnet = format!("magnet:?xt=urn:btih:{hash}&dn={NAME}");
    for url in trackers {
        magnet += &format!("&tr={}", url.replace(':', "%3A").replace('/', "%2F"));
    }
    magnet
}

pub async fn listen(seed: &Arc<Seed>) -> u16 {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = listener.local_addr().unwrap().port();
    let seed = Arc::clone(seed);
    tokio::spawn(async move {
        while let Ok((stream, _)) = listener.accept().await {
            tokio::spawn(serve(stream, Arc::clone(&seed), false));
        }
    });
    port
}

/// The peer connects to the engine itself.
pub async fn visit(port: u16, seed: &Arc<Seed>) {
    let stream = TcpStream::connect(("127.0.0.1", port)).await.unwrap();
    tokio::spawn(serve(stream, Arc::clone(seed), true));
}

/// A port for `listen_port` that nobody uses now.
pub async fn free_port() -> u16 {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    listener.local_addr().unwrap().port()
}

pub async fn dht_node() -> Arc<DhtEngine> {
    DhtEngine::start(DhtEngineConfig::local()).await.unwrap()
}

pub fn here(port: u16) -> SocketAddr {
    SocketAddr::from(([127, 0, 0, 1], port))
}

async fn serve(mut stream: TcpStream, seed: Arc<Seed>, calls: bool) {
    let hello_of_seed = Handshake::new(&seed.hash, &seed.id).to_bytes();
    if calls && stream.write_all(&hello_of_seed).await.is_err() {
        return;
    }
    let mut hello = [0u8; 68];
    // An encrypted greeting comes first; the client goes on without it. Its bytes are random: the first alone does not
    // tell it from a plain one.
    if stream.read_exact(&mut hello).await.is_err()
        || !hello.starts_with(b"\x13BitTorrent protocol")
    {
        return;
    }
    let mut have = seed.have.subscribe();
    let mut told = have.borrow_and_update().clone();
    let mut bits = vec![0u8; seed.data.len().div_ceil(seed.piece).div_ceil(8)];
    told.iter().for_each(|p| bits[p / 8] |= 0x80 >> (p % 8));
    let extensions = format!(
        "d1:md11:ut_metadatai3ee13:metadata_sizei{}ee",
        seed.info.len()
    );
    seed.met.fetch_add(1, Ordering::SeqCst);
    let mut start = if calls {
        Vec::new()
    } else {
        hello_of_seed.to_vec()
    };
    start.extend(serialize(&BtMessage::Extended {
        ext_id: 0,
        payload: extensions.into_bytes(),
    }));
    start.extend(serialize(&BtMessage::Bitfield { data: bits }));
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
    let mut description_asked = BTreeSet::new();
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
                        seed.asked.fetch_add(1, Ordering::SeqCst);
                        if seed.sent.lock().unwrap().contains(&(number(1), number(5))) {
                            seed.again.fetch_add(1, Ordering::SeqCst);
                        }
                        queue.push_back((number(1), number(5), number(9)));
                    }
                    Some(8) => {
                        let taken_back = (number(1), number(5), number(9));
                        queue.retain(|block| *block != taken_back);
                    }
                    Some(20) if frame[1] == 3 => {
                        let asked = String::from_utf8_lossy(&frame[2..]).into_owned();
                        let part = asked.split_once("5:piecei").and_then(|(_, n)| n.split('e').next()?.parse::<u32>().ok());
                        description_asked.insert(part.unwrap_or(0));
                    }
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
            changed = have.changed() => {
                if changed.is_err() {
                    return;
                }
                let now = have.borrow_and_update().clone();
                for piece in now.iter().filter(|piece| !told.contains(piece)) {
                    let piece_index = *piece as u32;
                    out.extend(serialize(&BtMessage::Have { piece_index }));
                }
                told = now;
            }
        }
        // A long description goes in parts of 16 KiB.
        while *allow.borrow() > 0
            && let Some(piece) = description_asked.pop_first()
        {
            if piece == 0 {
                seed.described.fetch_add(1, Ordering::SeqCst);
            }
            let at = piece as usize * BLOCK;
            let Some(part) = seed.info.get(at..seed.info.len().min(at + BLOCK)) else { continue };
            let payload = UtMetadataMessage::Data {
                piece,
                total_size: seed.info.len() as u32,
                data: part.to_vec(),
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
pub async fn site(body: Option<Vec<u8>>) -> String {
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

pub struct Engine {
    pub man: Arc<RequestGroupMan>,
    pub commands: EngineCommandSender,
    _stop: tokio::sync::oneshot::Sender<()>,
    task: tokio::task::JoinHandle<()>,
    pub dir: tempfile::TempDir,
}

impl Engine {
    pub fn start() -> Self {
        Self::start_in(tempfile::tempdir().unwrap(), None)
    }

    /// With the files that another engine left, and with this DHT node.
    pub fn start_in(dir: tempfile::TempDir, dht: Option<Arc<DhtEngine>>) -> Self {
        let man = Arc::new(RequestGroupMan::new());
        let mut engine = DownloadEngine::new();
        engine.set_request_group_man(Arc::clone(&man));
        engine.set_keep_alive(true);
        if let Some(dht) = dht {
            let registry = engine.bt_registry();
            registry.write().unwrap().set_global_dht_engine(dht);
        }
        let commands = engine.engine_command_sender();
        let stop = engine.take_shutdown_sender().unwrap();
        let task = tokio::spawn(async move { engine.run().await.unwrap() });
        Self {
            man,
            commands,
            _stop: stop,
            task,
            dir,
        }
    }

    /// `timeout` is one second.
    pub fn options(&self) -> DownloadOptions {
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

    pub fn add(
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
    pub async fn stays_active(&self, gid: GroupId) {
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

    /// Wait until so many bytes are checked.
    pub async fn has(&self, gid: GroupId, bytes: usize) {
        let checked = async {
            loop {
                let group = self.man.find_group(gid);
                let done = group.map(|group| group.read().unwrap().completed_length());
                if done == Some(bytes as u64) {
                    return;
                }
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
        };
        tokio::time::timeout(Duration::from_secs(20), checked)
            .await
            .expect("the pieces do not come");
    }

    pub async fn save_session(&self) {
        let session = self.dir.path().join("session.txt");
        SaveSessionCommand::new(session, Arc::clone(&self.man))
            .execute()
            .await
            .unwrap();
    }

    pub async fn ended(&self, gid: GroupId, within: u64) -> DownloadResult {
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

    pub async fn completes(&self, gid: GroupId, swarm: &Swarm) {
        self.completes_at(gid, swarm, NAME).await;
    }

    pub async fn completes_at(&self, gid: GroupId, swarm: &Swarm, name: &str) {
        let result = self.ended(gid, 20).await;
        assert_eq!(
            result.status,
            DownloadStatus::Complete,
            "{}",
            result.message
        );
        assert!(std::fs::read(self.dir.path().join(name)).unwrap() == swarm.seed.data);
    }

    pub async fn stop(self) -> tempfile::TempDir {
        self.commands
            .send(EngineCommand::ForceHaltAll {
                reason: HaltReason::ShutdownSignal,
            })
            .unwrap();
        tokio::time::timeout(Duration::from_secs(10), self.task)
            .await
            .unwrap()
            .unwrap();
        self.dir
    }
}

/// A tracker that names `first` to who starts, and `later` to who asks again after `interval` seconds.
pub async fn tracker(
    first: Vec<u16>,
    later: Vec<u16>,
    interval: u64,
) -> mock_tracker::MockTrackerServer {
    mock_tracker::MockTrackerServer::start_with_event_peers(first, later, interval).await
}

pub async fn quick_swarm() -> Swarm {
    swarm(2, BLOCK, Duration::from_millis(1), ALL).await
}

/// A tracker that names the peer after a while, or takes every request and never answers.
pub async fn slow_tracker(answer: Option<(Duration, u16)>) -> String {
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

/// A peer that gives a description of the right size that is not that of the torrent.
pub fn liar(swarm: &Swarm) -> Arc<Seed> {
    let real = &swarm.seed;
    let mut info = real.info.clone();
    let at = info
        .windows(NAME.len())
        .position(|part| part == NAME.as_bytes())
        .unwrap();
    info[at] = b'g';
    Seed::new(
        b"-PW0001-wrong-one-01",
        real.hash,
        info,
        real.data.clone(),
        real.piece,
        Duration::from_millis(1),
        ALL,
    )
}
