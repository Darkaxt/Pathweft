//! #841: a private torrent is looked for at its own trackers only, also when it is tried again as a magnet.

use super::*;
use ::base64::{Engine, engine::general_purpose::STANDARD};
use std::collections::BTreeMap;
use tokio::net::UdpSocket;

#[allow(dead_code)]
#[path = "../../vendor/aria2-rust/aria2-core/tests/fixtures/local_swarm.rs"]
mod local_swarm;

use local_swarm::{ALL, BLOCK, NAME, SHORT, Swarm, swarm_with};

const LENGTH: usize = 2 * BLOCK - SHORT;

/// A DHT node on this PC that knows nobody. It keeps the hashes it was asked for.
async fn observer() -> (u16, Arc<Mutex<Vec<[u8; 20]>>>) {
    let socket = UdpSocket::bind("127.0.0.1:0").await.unwrap();
    let port = socket.local_addr().unwrap().port();
    let asked = Arc::new(Mutex::new(Vec::new()));
    let kept = Arc::clone(&asked);
    tokio::spawn(async move {
        let mut query = [0u8; 1500];
        // A node that has gone is told as an error here.
        loop {
            let Ok((length, from)) = socket.recv_from(&mut query).await else { continue };
            let query = &query[..length];
            let behind = |key: &[u8]| query.windows(key.len()).rposition(|part| part == key).map(|at| at + key.len());
            if let Some(hash) = behind(b"9:info_hash20:").and_then(|at| query.get(at..at + 20)) {
                kept.lock().unwrap().push(hash.try_into().unwrap());
            }
            // Four bytes are the number of a question.
            let Some(number) = behind(b"1:t4:").and_then(|at| query.get(at..at + 4)) else { continue };
            let mut answer = b"d1:rd2:id20:a node that is quiet5:nodes0:5:token1:xe1:t4:".to_vec();
            answer.extend(number);
            answer.extend(b"1:y1:re");
            let _ = socket.send_to(&answer, from).await;
        }
    });
    (port, asked)
}

fn free_udp_port() -> u16 {
    std::net::UdpSocket::bind("127.0.0.1:0").unwrap().local_addr().unwrap().port()
}

/// Nothing of it leaves this PC: DHT knows the observer only, and no list of public trackers is read.
fn engine_options(dir: &Scratch, observer: u16) -> BTreeMap<String, String> {
    [
        ("enable-dht", "true".to_string()),
        ("dht-listen-addr", "127.0.0.1".into()),
        ("dht-listen-port", free_udp_port().to_string()),
        ("dht-entry-point", format!("127.0.0.1:{observer}")),
        ("dht-file-path", dir.0.join("dht.dat").to_string_lossy().into_owned()),
        ("enable-public-trackers", "false".into()),
        ("disable-ipv6", "true".into()),
        // A block is lost when a lookup ends just after it was asked for; it is asked for again after this.
        ("bt-request-timeout", "2".into()),
        ("file-allocation", "none".into()),
    ]
    .map(|(name, value)| (name.to_string(), value))
    .into()
}

/// A torrent that failed at its first block, as a folder stood where its file goes; that folder is gone again.
async fn failed(s: &Service, swarm: &Swarm, folder: &str) -> String {
    let out = s.out.join(folder);
    std::fs::create_dir_all(out.join(NAME)).unwrap();
    let options = Map::from_iter([("dir".to_string(), json!(out.to_string_lossy()))]);
    let gid = s.rpc.add_file(false, STANDARD.encode(&swarm.torrent), &options).await.unwrap();
    until("it fails", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["status"] == "error")).await;
    std::fs::remove_dir(out.join(NAME)).unwrap();
    gid
}

#[tokio::test]
async fn a_private_torrent_is_tried_again_without_a_lookup() {
    for all in [false, true] {
        let (dir, site, (port, asked)) = (Scratch::new(), Site::start().await, observer().await);
        // Two torrents, so that DHT is known to be ready when nothing comes for the private one.
        let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
        let quick = Duration::from_millis(1);
        let private = swarm_with(&file, "7:privatei1e", LENGTH, BLOCK, quick, ALL).await;
        let public = swarm_with(&file, "", LENGTH, BLOCK, quick, ALL).await;
        let s = Service::start_with(&dir, &site, 4, engine_options(&dir, port)).await;
        let old = [failed(&s, &private, "private").await, failed(&s, &public, "public").await];
        assert!(s.links.again(&old[0]).await.unwrap().text.ends_with("&x.private=1"));
        assert!(!s.links.again(&old[1]).await.unwrap().text.contains("x.private"));

        // From here on the peer gives nothing, not even the description, until DHT was asked.
        for swarm in [&private, &public] {
            swarm.seed.allow.send_replace(0);
        }
        asked.lock().unwrap().clear();
        if all {
            assert_eq!(s.links.resume_all().await.unwrap().0, Vec::<String>::new());
        } else {
            for gid in &old {
                s.links.resume(gid).await.unwrap();
            }
        }
        until("DHT is asked for the public one", async || asked.lock().unwrap().contains(&public.seed.hash).then_some(())).await;
        tokio::time::sleep(Duration::from_secs(1)).await;
        // Neither has its description yet, and the engine tells already which one is private.
        let told: Vec<Value> = s.rpc.tell_active().await.unwrap();
        assert_eq!(told.iter().filter(|d| d["pathweftPrivate"] == "true").count(), 1, "{told:?}");

        for swarm in [&private, &public] {
            swarm.seed.allow.send_replace(ALL);
        }
        s.ended("complete", 2).await;
        for (folder, swarm) in [("private", &private), ("public", &public)] {
            assert!(std::fs::read(s.out.join(folder).join(NAME)).unwrap() == swarm.seed.data, "{folder}");
        }
        assert!(!asked.lock().unwrap().contains(&private.seed.hash), "all: {all}: the private one was looked up");
        s.end().await;
    }
}

/// Given to the engine itself: nothing the service sets for such a magnet is there.
async fn add(s: &Service, magnet: &str, folder: &str) -> String {
    let options = json!({ "dir": s.out.join(folder).to_string_lossy() });
    let gid = s.rpc.call("aria2.addUri", vec![json!([magnet]), options]).await.unwrap();
    gid.as_str().unwrap().to_string()
}

#[tokio::test]
async fn the_engine_looks_up_no_private_magnet() {
    let (dir, site, (port, asked)) = (Scratch::new(), Site::start().await, observer().await);
    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let quick = Duration::from_millis(1);
    // They give nothing until DHT was asked.
    let private = swarm_with(&file, "7:privatei1e", LENGTH, BLOCK, quick, 0).await;
    let public = swarm_with(&file, "", LENGTH, BLOCK, quick, 0).await;
    let s = Service::start_with(&dir, &site, 4, engine_options(&dir, port)).await;
    let gid = add(&s, &format!("{}&x.private=1", private.magnet), "private").await;
    add(&s, &public.magnet, "public").await;
    until("DHT is asked for the public one", async || asked.lock().unwrap().contains(&public.seed.hash).then_some(())).await;
    tokio::time::sleep(Duration::from_secs(1)).await;
    assert_eq!(s.rpc.get_option(&gid).await.unwrap()["enable-dht"], "false");

    for swarm in [&private, &public] {
        swarm.seed.allow.send_replace(ALL);
    }
    s.ended("complete", 2).await;
    for (folder, swarm) in [("private", &private), ("public", &public)] {
        assert!(std::fs::read(s.out.join(folder).join(NAME)).unwrap() == swarm.seed.data, "{folder}");
    }
    assert!(!asked.lock().unwrap().contains(&private.seed.hash), "the private one was looked up");
    s.end().await;
}
