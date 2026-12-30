//! 4h: every kind of torrent and every way to it joins.
use super::local_swarm::{listen, magnet_of, mock_tracker::MockTrackerServer, site, swarm_with};
use super::*;
use sha1::Digest;
use sha2::Sha256;

/// Each file is one whole piece, so the hash tree of version 2 needs no layers beside the description.
const WHOLE: [(&str, usize); 3] = [("a", PIECE), ("b", PIECE), ("c", PIECE)];

/// `file tree` of the data that `swarm_with` makes.
fn file_tree() -> Vec<u8> {
    let sha = |bytes: &[u8]| -> [u8; 32] { Sha256::digest(bytes).into() };
    let data = (0..3 * PIECE)
        .map(|n| (n * 31 + n / BLOCK) as u8)
        .collect::<Vec<_>>();
    let mut tree = b"9:file treed".to_vec();
    for ((name, length), piece) in WHOLE.iter().zip(data.chunks(PIECE)) {
        let blocks = piece.chunks(BLOCK).map(sha).collect::<Vec<_>>();
        let pairs = blocks.chunks(2).map(|pair| sha(&pair.concat()));
        let root = sha(&pairs.collect::<Vec<_>>().concat());
        tree.extend(format!("1:{name}d0:d6:lengthi{length}e11:pieces root32:").bytes());
        tree.extend(root);
        tree.extend(b"ee");
    }
    tree.push(b'e');
    tree
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|byte| format!("{byte:02x}")).collect()
}

/// The peer, the .torrent file and the hash of version 2.
struct Newer {
    seed: Arc<Seed>,
    torrent: Vec<u8>,
    v2: String,
    tracker: MockTrackerServer,
}

async fn newer(hybrid: bool, allow: usize) -> Newer {
    let data = swarm_with("", "", 3 * PIECE, PIECE, Duration::from_millis(1), 0).await;
    let data = data.seed.data.clone();
    let mut info = b"d".to_vec();
    info.extend(file_tree());
    if hybrid {
        info.extend(b"5:filesl");
        for (name, length) in WHOLE {
            info.extend(format!("d6:lengthi{length}e4:pathl1:{name}ee").bytes());
        }
        info.push(b'e');
    }
    info.extend(format!("12:meta versioni2e4:name3:set12:piece lengthi{PIECE}e").bytes());
    if hybrid {
        info.extend(b"6:pieces60:");
        data.chunks(PIECE)
            .for_each(|piece| info.extend(sha1::Sha1::digest(piece)));
    }
    info.push(b'e');
    let v2: [u8; 32] = Sha256::digest(&info).into();
    let hash = if hybrid {
        sha1::Sha1::digest(&info).into()
    } else {
        v2[..20].try_into().unwrap()
    };
    let pace = Duration::from_millis(1);
    let seed = Seed::new(
        b"-PW0001-slow-peer-02",
        hash,
        info,
        data,
        PIECE,
        pace,
        allow,
    );
    let tracker = MockTrackerServer::start(listen(&seed).await).await;
    let url = tracker.announce_url();
    let mut torrent = format!("d8:announce{}:{url}4:info", url.len()).into_bytes();
    torrent.extend(&seed.info);
    torrent.extend(b"12:piece layersdee");
    Newer {
        seed,
        torrent,
        v2: hex(&v2),
        tracker,
    }
}

impl Newer {
    fn magnet(&self) -> String {
        let magnet = magnet_of("", &[self.tracker.announce_url()]);
        magnet.replace("urn:btih:", &format!("urn:btmh:1220{}", self.v2))
    }
}

async fn joins_and_arrives(host: Host, seed: &Seed, gids: [PathweftAddResult; 2]) {
    let [first, second] = gids;
    assert!(!first.joined);
    assert!(second.joined);
    assert_eq!(first.gid, second.gid);
    assert_eq!(host.live().len(), 1);
    seed.allow.send_replace(ALL);
    host.all_done().await;
    assert!(read(&host.file("a")) == real(seed, &WHOLE, 1));
    assert!(read(&host.file("c")) == real(seed, &WHOLE, 3));
    assert_eq!(host.left("downloads"), names(&["set/a", "set/c"]));
    assert_eq!(seed.again.load(Ordering::SeqCst), 0);
    host.stop().await;
}

#[tokio::test]
async fn a_torrent_file_joins_a_magnet_that_searches() {
    let (host, swarm) = (Host::start().await, torrent_of(&WHOLE, 0).await);
    let first = host.add_uri(&swarm.magnet, host.options("1")).await;
    within("the peer", || swarm.seed.met.load(Ordering::SeqCst) > 0).await;
    let second = host.add_torrent(&swarm.torrent, host.options("3")).await;
    joins_and_arrives(host, &swarm.seed, [first, second]).await;
}

#[tokio::test]
async fn a_magnet_of_version_2_joins_a_version_2_torrent() {
    let (host, torrent) = (Host::start().await, newer(false, 2).await);
    let first = host.add_torrent(&torrent.torrent, host.options("1")).await;
    let second = host.add_uri(&torrent.magnet(), host.options("3")).await;
    joins_and_arrives(host, &torrent.seed, [first, second]).await;
}

#[tokio::test]
async fn a_hybrid_torrent_is_joined_by_either_hash() {
    for by_new_hash in [true, false] {
        let (host, torrent) = (Host::start().await, newer(true, 2).await);
        let first = host.add_torrent(&torrent.torrent, host.options("1")).await;
        let magnet = if by_new_hash {
            torrent.magnet()
        } else {
            magnet_of(&hex(&torrent.seed.hash), &[torrent.tracker.announce_url()])
        };
        let second = host.add_uri(&magnet, host.options("3")).await;
        joins_and_arrives(host, &torrent.seed, [first, second]).await;
    }
}

#[tokio::test]
async fn an_address_that_leads_to_a_torrent_joins() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
    within("five blocks", || sent(&swarm.seed) == 5).await;
    let address = site(Some(swarm.torrent.clone())).await + "/set.torrent";
    let second = host.add_uri(&address, host.options("3")).await;
    assert!(
        !second.joined,
        "nobody knows yet what is behind the address"
    );
    let man = &host.app.request_man;
    within("the end of the address", || {
        man.find_stopped_result(&second.gid).is_some()
    })
    .await;
    assert_eq!(host.live().len(), 1);
    assert_eq!(host.live()[0].to_hex_string(), first.gid);
    let wanted = FOUR[0].1 + FOUR[2].1;
    assert_eq!(host.progress(&first.gid).await.1, wanted);

    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
    assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
    assert!(!host.file("two").exists() && !host.file("four").exists());
    host.stop().await;
}
