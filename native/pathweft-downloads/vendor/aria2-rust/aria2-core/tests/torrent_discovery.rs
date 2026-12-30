//! Looking for peers beside a running torrent: the whole engine with peers, trackers and DHT nodes on this PC.
#![cfg(all(feature = "bittorrent", feature = "metalink"))]

use std::sync::Arc;
use std::sync::atomic::Ordering;
use std::time::Duration;

use aria2_core::request::request_group::DownloadOptions;

#[allow(dead_code)]
#[path = "fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::*;

/// Another peer of the same torrent.
fn other_peer(swarm: &Swarm, id: &[u8; 20], allow: usize, have: Vec<usize>) -> Arc<Seed> {
    let real = &swarm.seed;
    let peer = Seed::new(
        id,
        real.hash,
        real.info.clone(),
        real.data.clone(),
        real.piece,
        Duration::from_millis(1),
        allow,
    );
    peer.have.send_replace(have);
    peer
}

async fn until(what: &str, happened: impl Fn() -> bool) {
    tokio::time::timeout(Duration::from_secs(20), async {
        while !happened() {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .unwrap_or_else(|_| panic!("{what}"));
}

/// One piece comes slowly. Meanwhile a DHT lookup ends, a peer calls, another lookup finds a peer and that is dialed.
/// None of them has the piece: each block is asked for once.
async fn discovery_leaves_the_requests_alone(endgame: u32) {
    const BLOCKS: usize = 90;
    let swarm = swarm(1, BLOCKS * BLOCK, Duration::from_millis(80), ALL).await;
    let (ours, store, announcer) = (dht_node().await, dht_node().await, dht_node().await);
    let store_address = here(store.local_addr().port());
    ours.add_node(store_address).await;
    announcer.add_node(store_address).await;

    let engine = Engine::start_in(tempfile::tempdir().unwrap(), Some(Arc::clone(&ours)));
    let port = free_port().await;
    let options = DownloadOptions {
        enable_dht: true,
        listen_port: Some(port.to_string()),
        bt_endgame_threshold: endgame,
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let seed = &swarm.seed;
    until("the piece does not come", || {
        !seed.sent.lock().unwrap().is_empty()
    })
    .await;
    let dialed = other_peer(&swarm, b"-PW0001-dialed-one-1", 0, Vec::new());
    announcer
        .announce_peer(&seed.hash, listen(&dialed).await)
        .await
        .unwrap();
    // The next lookup is due after five seconds; the turn that a caller brings starts it.
    let callers = [b"-PW0001-calling-one1", b"-PW0001-calling-one2"]
        .map(|id| other_peer(&swarm, id, 0, Vec::new()));
    visit(port, &callers[0]).await;
    tokio::time::sleep(Duration::from_millis(5300)).await;
    visit(port, &callers[1]).await;
    until("no peer is dialed", || {
        dialed.met.load(Ordering::SeqCst) > 0
    })
    .await;
    let sent = seed.sent.lock().unwrap().len();
    assert!(sent < BLOCKS, "the piece was over before the peers came");
    assert!(callers.iter().all(|c| c.met.load(Ordering::SeqCst) == 1));

    engine.completes(gid, &swarm).await;
    assert_eq!(seed.asked.load(Ordering::SeqCst), BLOCKS);
    engine.stop().await;
    for node in [ours, store, announcer] {
        node.shutdown_async().await;
    }
}

#[tokio::test]
async fn new_peers_do_not_interrupt_a_piece() {
    discovery_leaves_the_requests_alone(0).await;
}

#[tokio::test]
async fn new_peers_do_not_interrupt_the_last_piece() {
    discovery_leaves_the_requests_alone(20).await;
}

/// The first peer took all requests and is silent. The one that comes later gets its share before the limit of a minute.
#[tokio::test]
async fn a_new_peer_gets_a_share_of_what_a_silent_one_has() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(1, 2 * BLOCK, Duration::from_millis(1), 0).await,
    );
    let port = free_port().await;
    let options = DownloadOptions {
        listen_port: Some(port.to_string()),
        bt_endgame_threshold: 0,
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let silent = &swarm.seed;
    until("the first peer is not asked", || {
        silent.asked.load(Ordering::SeqCst) == 2
    })
    .await;
    let helper = other_peer(&swarm, b"-PW0001-helping-one1", ALL, vec![0]);
    visit(port, &helper).await;
    until("the second peer gets nothing to do", || {
        !helper.sent.lock().unwrap().is_empty()
    })
    .await;
    silent.allow.send_replace(ALL);
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

/// #832: the tracker names the same 51 peers each time; the last is the only one that has the torrent.
#[tokio::test]
async fn the_last_of_a_long_list_of_peers_gets_its_turn() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let mut ports = Vec::new();
    for _ in 0..50 {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        ports.push(listener.local_addr().unwrap().port());
        tokio::spawn(async move { while listener.accept().await.is_ok() {} });
    }
    ports.push(swarm.port);
    let tracker = tracker(ports.clone(), ports, 1).await;
    let gid = engine.add(1, &magnet(&swarm.hash, &tracker), None, engine.options());
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}

/// #845: each second the tracker names the peer again; another tracker names a new one later.
#[tokio::test]
async fn a_peer_with_a_wrong_description_rests_and_a_new_one_does_not_wait() {
    let (engine, swarm) = (Engine::start(), quick_swarm().await);
    let liar = liar(&swarm);
    let port = listen(&liar).await;
    let often = tracker(vec![port], vec![port], 1).await;
    let later = slow_tracker(Some((Duration::from_secs(4), swarm.port))).await;
    let uri = magnet_of(&swarm.hash, &[often.announce_url(), later]);
    let gid = engine.add(1, &uri, None, engine.options());
    assert!(often.wait_for_query_count(3, Duration::from_secs(10)).await);
    engine.completes(gid, &swarm).await;
    assert_eq!(liar.described.load(Ordering::SeqCst), 1);
    engine.stop().await;
}

/// #844: the only peer is silent. A web seed that comes later is used at once.
#[tokio::test]
async fn a_torrent_without_web_seeds_asks_none_until_one_is_added() {
    let (engine, swarm) = (
        Engine::start(),
        swarm(1, BLOCK, Duration::from_millis(1), 0).await,
    );
    let path = engine.dir.path().join("log.txt");
    let file = std::fs::File::create(&path).unwrap();
    let subscriber = tracing_subscriber::fmt()
        .with_ansi(false)
        .with_writer(move || file.try_clone().unwrap())
        .finish();
    // Everything here runs on this thread.
    let logging = tracing::subscriber::set_default(subscriber);
    let options = DownloadOptions {
        bt_enable_web_seed: true,
        bt_request_timeout: 1,
        max_retries: 1,
        ..engine.options()
    };
    let gid = engine.add(1, "bt://1", Some(&swarm.torrent), options);
    let log = || std::fs::read_to_string(&path).unwrap();
    until("the piece does not fail", || {
        log().contains("waiting for discovery")
    })
    .await;
    let log = log();
    assert!(
        !log.contains("web seed") && !log.contains("WebSeed"),
        "{log}"
    );
    drop(logging);

    let url = format!("{}/{NAME}", site(Some(swarm.seed.data.clone())).await);
    let group = engine.man.find_group(gid).unwrap();
    group
        .write()
        .unwrap()
        .change_uris(1, &[], &[url], None)
        .unwrap();
    engine.completes(gid, &swarm).await;
    engine.stop().await;
}
