//! Web seeds of a running torrent. This is the only test here: others at the same time can switch off parts of its log.
#![cfg(all(feature = "bittorrent", feature = "metalink"))]

use std::time::Duration;

use aria2_core::request::request_group::DownloadOptions;

#[allow(dead_code)]
#[path = "fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::*;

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
    tokio::time::timeout(Duration::from_secs(20), async {
        while !log().contains("waiting for discovery") {
            tokio::time::sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("the piece does not fail");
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
