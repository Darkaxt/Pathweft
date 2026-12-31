//! #841: a private torrent is looked for at its own trackers only, also when it is tried again as a magnet.

use super::*;
use ::base64::{Engine, engine::general_purpose::STANDARD};
use aria2_core::session::session_serializer;
use std::collections::BTreeMap;
use tokio::net::UdpSocket;

#[allow(dead_code)]
#[path = "../../vendor/aria2-rust/aria2-core/tests/fixtures/local_swarm.rs"]
mod local_swarm;

#[path = "followed_tests.rs"]
mod followed;

#[path = "list_name_tests.rs"]
mod list_name;
#[path = "logged_tests.rs"]
mod logged;
#[path = "torrent_files_tests.rs"]
mod torrents;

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

/// The torrents a tracker was asked for.
fn hashes(queries: &[String]) -> Vec<Vec<u8>> {
    let of = |query: &String| {
        let mut rest = query.split("info_hash=").nth(1)?.split('&').next()?.bytes();
        let mut hash = Vec::new();
        while let Some(byte) = rest.next() {
            hash.push(if byte == b'%' { u8::from_str_radix(std::str::from_utf8(&[rest.next()?, rest.next()?]).ok()?, 16).ok()? } else { byte });
        }
        Some(hash)
    };
    queries.iter().filter_map(of).collect()
}

#[tokio::test]
async fn a_private_torrent_leaves_the_trackers_of_the_settings_alone() {
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let more = local_swarm::tracker(vec![], vec![], 300).await;
    let mut engine = engine_options(&dir, port);
    engine.insert("bt-tracker".into(), more.announce_url());
    let s = Service::start_with(&dir, &site, 5, engine).await;

    // For the files the next tracker is asked only when the torrent's own one fails. That of a magnet does so once it named
    // the peer twice for the description, which then gives the files too; that of a "lost" file always does.
    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let all = [
        ("private", "7:privatei1e", Some(3)),
        ("public", "", Some(3)),
        ("private file", "7:privatei1e6:source1:a", None),
        ("private lost file", "7:privatei1e6:source1:b", Some(1)),
        ("public lost file", "6:source1:b", Some(1)),
    ];
    let (mut swarms, mut own, mut magnets) = (Vec::new(), Vec::new(), Vec::new());
    for (folder, described, fails_from) in all {
        let allow = if folder.ends_with("file") { ALL } else { 0 };
        let swarm = swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), allow).await;
        let tracker = local_swarm::mock_tracker::MockTrackerServer::start_with_dynamic_announce_list(vec![swarm.port], 300, vec![], fails_from).await;
        let url = tracker.announce_url();
        if folder.ends_with("file") {
            let bytes = [format!("d8:announce{}:{url}4:info", url.len()).as_bytes(), &swarm.seed.info, b"e"].concat();
            let options = Map::from_iter([("dir".to_string(), json!(s.out.join(folder).to_string_lossy()))]);
            s.rpc.add_file(false, STANDARD.encode(bytes), &options).await.unwrap();
        } else {
            let mark = if described.is_empty() { "" } else { "&x.private=1" };
            magnets.push(add(&s, &format!("{}{mark}", local_swarm::magnet_of(&swarm.hash, &[url])), folder).await);
        }
        swarms.push(swarm);
        own.push(tracker);
    }
    // How often, for the description (nothing is left of a size that is not known) or for the files.
    let asked = async |at: usize, files: bool| {
        let queries: Vec<String> = more.captured_queries().await.into_iter().filter(|q| q.contains("&left=0&") != files).collect();
        hashes(&queries).iter().filter(|hash| **hash == swarms[at].seed.hash).count()
    };
    until("the settings' tracker is asked for the description", async || (asked(1, false).await > 0).then_some(())).await;
    until("and for the files of the lost one", async || (asked(4, true).await > 0).then_some(())).await;
    until("the private one tried its own", async || (!own[3].captured_queries().await.is_empty()).then_some(())).await;

    // Changed while they run, both start again.
    for (at, gid) in magnets.iter().enumerate() {
        until("its own tracker is asked", async || (!own[at].captured_queries().await.is_empty()).then_some(())).await;
        let change = json!({ "bt-tracker": more.announce_url(), "pathweft-restart": "true" });
        s.rpc.call("aria2.changeOption", vec![json!(gid), change]).await.unwrap();
        until("it starts again", async || (own[at].captured_queries().await.len() == 2).then_some(())).await;
    }
    tokio::time::sleep(Duration::from_secs(1)).await;
    for swarm in &swarms {
        swarm.seed.allow.send_replace(ALL);
    }
    s.ended("complete", 3).await;
    for (at, (folder, ..)) in all.iter().enumerate() {
        if !folder.contains("lost") {
            assert!(std::fs::read(s.out.join(folder).join(NAME)).unwrap() == swarms[at].seed.data, "{folder}");
        }
        let times = (asked(at, false).await, asked(at, true).await);
        let right = match *folder {
            "public" => times.0 > 0 && times.1 > 0,
            "public lost file" => times.1 > 0,
            _ => times == (0, 0),
        };
        assert!(right, "{folder}: {times:?}");
    }
    s.end().await;
}

/// The status of this download once it is in this state, and whether the engine and the link made of it say that it is private. The link
/// names the tracker of its swarm (#863), and is given back.
async fn tells(s: &Service, gid: &str, state: &str, private: bool, swarm: &Swarm) -> String {
    let phase = if private { "private" } else { "public" };
    let last = std::sync::Mutex::new(String::from("<none>"));
    let deadline = tokio::time::Instant::now() + Duration::from_secs(20);
    let told = loop {
        match s.rpc.tell_status(gid).await {
            Ok(d) => {
                *last.lock().unwrap() = format!(
                    "status={} errorCode={} private={}",
                    d["status"].as_str().unwrap_or("?"),
                    d["errorCode"].as_str().unwrap_or(""),
                    d["pathweftPrivate"].as_str().unwrap_or(""),
                );
                if d["status"] == state {
                    break d;
                }
            }
            Err(e) => *last.lock().unwrap() = format!("rpc_err={e}"),
        }
        assert!(
            tokio::time::Instant::now() < deadline,
            "#888 phase={phase} expected_state={state} timed out; last_status={}",
            last.lock().unwrap()
        );
        tokio::time::sleep(Duration::from_millis(50)).await;
    };
    assert_eq!(
        told["pathweftPrivate"] == "true",
        private,
        "#888 phase={phase} expected_state={state} pathweftPrivate mismatch: status={} private={}",
        told["status"],
        told["pathweftPrivate"]
    );
    let link = s.links.again(gid).await.unwrap_or_else(|e| panic!("#888 phase={phase} again() failed: {e}")).text;
    assert!(
        link.starts_with("magnet:?") && link.ends_with("&x.private=1") == private && link.contains("x.private") == private,
        "#888 phase={phase} retry link privacy flag mismatch (has_private={})",
        link.contains("x.private")
    );
    let tracker = swarm.magnet.split('&').find(|part| part.starts_with("tr=")).unwrap();
    assert_eq!(
        link.split('&').filter(|part| part.starts_with("tr=")).collect::<Vec<_>>(),
        [tracker],
        "#888 phase={phase} retry link tracker count mismatch"
    );
    link
}

/// A torrent that the engine followed from its page; its address is its tracker's.
async fn followed(s: &Service, swarm: &Swarm, folder: &str) -> String {
    let page = local_swarm::site(Some(swarm.torrent.clone())).await;
    let options = json!({ "dir": s.out.join(folder).to_string_lossy(), "follow-torrent": "mem" });
    let parent = s.rpc.call("aria2.addUri", vec![json!([format!("{page}/set.torrent")]), options]).await.unwrap();
    let parent = parent.as_str().unwrap();
    until("it is followed", async || s.rpc.tell_status(parent).await.ok()?["followedBy"][0].as_str().map(str::to_string)).await
}

#[tokio::test]
async fn a_private_torrent_stays_known_over_a_restart() {
    for readable in [false, true] {
        let (dir, site, (port, asked)) = (Scratch::new(), Site::start().await, observer().await);
        let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
        let s = Service::start_with(&dir, &site, 4, engine_options(&dir, port)).await;
        // Their magnets do not say it. Each gives its description and one of its two blocks.
        let mut all = Vec::new();
        for (folder, described) in [("first", "6:source1:a"), ("private", "7:privatei1e"), ("public", "")] {
            let swarm = swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), 1).await;
            let gid = add(&s, &swarm.magnet, folder).await;
            until("its description is here", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["bittorrent"]["info"]["name"] == NAME)).await;
            swarm.seed.allow.send_replace(0);
            all.push((gid, swarm));
        }
        let mut pages = Vec::new();
        for (folder, described, private) in [("followed private", "7:privatei1e6:source1:b", true), ("followed public", "6:source1:b", false)] {
            let swarm = swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), 0).await;
            pages.push((followed(&s, &swarm, folder).await, swarm, private));
        }
        let [(first, front), (private, secret), (public, open)] = &all[..] else { unreachable!() };
        s.end().await;
        asked.lock().unwrap().clear();

        let mut engine = engine_options(&dir, port);
        let state = if readable {
            // Those that ran are saved in no order: the first one gets the only place.
            let session = dir.0.join("session.txt");
            let mut rows = session_serializer::load_from_bytes(&session, &std::fs::read(&session).unwrap()).unwrap();
            rows.sort_by_key(|row| format!("{:016x}", row.gid) != *first);
            assert!(rows.len() == 5 && format!("{:016x}", rows[0].gid) == *first);
            session_serializer::save_to_file_with_entries(&session, &rows).await.unwrap();
            // The others wait for their turn, with a description that nothing has looked into.
            engine.insert("max-concurrent-downloads".into(), "1".into());
            "waiting"
        } else {
            let descriptions = aria2_core::session::bt_metadata_store::torrents_dir_for_session(&dir.0.join("session.txt"));
            std::fs::remove_dir_all(descriptions).unwrap();
            "active"
        };
        let s = Service::start_with(&dir, &site, 4, engine).await;
        tells(&s, first, "active", false, front).await;
        let link = tells(&s, private, state, true, secret).await;
        tells(&s, public, state, false, open).await;
        if readable {
            let mut links = Vec::new();
            for (gid, swarm, private) in &pages {
                links.push(tells(&s, gid, state, *private, swarm).await);
            }
            // They must not start while the same torrents are added again.
            for gid in [private, &pages[0].0, &pages[1].0] {
                s.rpc.call("aria2.remove", vec![json!(gid)]).await.unwrap();
            }
            // Added again by its link, a private one gets its files from the peer that only its tracker knows.
            s.rpc.call("aria2.changeGlobalOption", vec![json!({ "max-concurrent-downloads": "9" })]).await.unwrap();
            for (link, swarm, folder) in [(&link, secret, "again"), (&links[0], &pages[0].1, "followed again")] {
                swarm.seed.allow.send_replace(ALL);
                let again = add(&s, link, folder).await;
                until("it is complete", async || s.rpc.tell_status(&again).await.ok().filter(|d| d["status"] == "complete")).await;
                assert!(std::fs::read(s.out.join(folder).join(NAME)).unwrap() == swarm.seed.data, "{folder}");
            }
        } else {
            // #864: without its description file, the followed private torrent still keeps its hash,
            // own tracker and private mark as a magnet link, never the bare tracker address.
            let link = s.links.again(&pages[0].0).await.unwrap().text;
            let expected_hash: String = pages[0].1.seed.hash.iter().map(|b| format!("{b:02x}")).collect();
            let prefix = format!("magnet:?xt=urn:btih:{expected_hash}");
            assert!(
                link.starts_with(&prefix),
                "expected magnet with followed private hash ({prefix}), got {link}"
            );
            assert_eq!(
                link.split('&').filter(|part| *part == "x.private=1").count(),
                1,
                "expected exactly one x.private=1 in {link}"
            );
            let tracker = pages[0].1.magnet.split('&').find(|part| part.starts_with("tr=")).unwrap();
            assert_eq!(
                link.split('&').filter(|part| part.starts_with("tr=")).collect::<Vec<_>>(),
                [tracker],
                "expected own tracker once in {link}"
            );
            assert_eq!(
                link.split('&').collect::<Vec<_>>(),
                vec![prefix.as_str(), tracker, "x.private=1"],
                "expected only xt, tr and x.private=1 in {link}"
            );
            until("DHT is asked for the public one", async || asked.lock().unwrap().contains(&open.seed.hash).then_some(())).await;
            tokio::time::sleep(Duration::from_secs(1)).await;
            let seen = asked.lock().unwrap();
            assert!(!seen.contains(&secret.seed.hash), "the private one was looked up");
            assert!(!seen.contains(&pages[0].1.seed.hash), "the followed private one was looked up");
        }
        s.end().await;
    }
}

#[tokio::test]
async fn a_private_description_fetched_alone_says_so() {
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let s = Service::start_with(&dir, &site, 4, engine_options(&dir, port)).await;
    for (described, private) in [("7:privatei1e", true), ("", false)] {
        let swarm = swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), ALL).await;
        let options = json!({ "dir": s.out.to_string_lossy(), "bt-metadata-only": "true" });
        let gid = s.rpc.call("aria2.addUri", vec![json!([swarm.magnet]), options]).await.unwrap();
        tells(&s, gid.as_str().unwrap(), "complete", private, &swarm).await;
        assert!(swarm.seed.sent.lock().unwrap().is_empty(), "it fetched files");
    }
    s.end().await;
}
