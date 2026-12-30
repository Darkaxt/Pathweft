//! #868: what the engine starts for the contents of a torrent or a link list goes on in the chosen folder after a restart.

use super::*;
use aria2_core::session::bt_metadata_store::BT_PRIVATE_KEY;
use aria2_core::session::session_entry::SessionEntry;
use sha2::{Digest, Sha256};

/// A web server that gives the start of its file and then waits until it may go on.
async fn held(body: Vec<u8>) -> (String, watch::Sender<bool>) {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let (go, wait) = watch::channel(false);
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (body, mut wait) = (body.clone(), wait.clone());
            tokio::spawn(async move {
                let mut request = [0u8; 4096];
                let _ = stream.read(&mut request).await;
                let _ = stream.write_all(format!("HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", body.len()).as_bytes()).await;
                if request.starts_with(b"HEAD") {
                    return;
                }
                let _ = stream.write_all(&body[..1000]).await;
                let _ = wait.wait_for(|go| *go).await;
                let _ = stream.write_all(&body[1000..]).await;
            });
        }
    });
    (address, go)
}

/// One that is interrupted, and what has to be in its saved row besides the folder.
struct Case {
    folder: &'static str,
    gid: String,
    name: &'static str,
    data: Vec<u8>,
    kept: Vec<(&'static str, String)>,
}

/// What was asked for with the address counts for the contents.
const ASKED: [(&str, &str); 3] = [("select-file", "1"), ("max-upload-limit", "4096"), ("seed-time", "0")];

/// Adds this address and gives the last download that was made of what it brought: of a torrent in a link list that is the torrent itself.
async fn follow(s: &Service, address: String, folder: &str) -> String {
    let mut options = json!({ "dir": s.out.join(folder).to_string_lossy(), "follow-torrent": "mem", "follow-metalink": "mem" });
    for (name, value) in ASKED {
        options[name] = json!(value);
    }
    let parent = s.rpc.call("aria2.addUri", vec![json!([address]), options]).await.unwrap();
    let parent = parent.as_str().unwrap();
    until(&format!("{folder} is followed"), async || {
        let row = s.rpc.tell_status(parent).await.ok()?;
        assert_ne!(row["status"], "error", "{folder}: {row}");
        row["followedBy"].as_array()?.last()?.as_str().map(str::to_string)
    })
    .await
}

fn rows(dir: &Scratch) -> Vec<SessionEntry> {
    let session = dir.0.join("session.txt");
    session_serializer::load_from_bytes(&session, &std::fs::read(&session).unwrap()).unwrap()
}

/// What the saved row of each lacks.
fn lacks(dir: &Scratch, cases: &[Case], when: &str) -> Vec<String> {
    let rows = rows(dir);
    let mut lacks = Vec::new();
    for case in cases {
        // A torrent of a link list is saved under the id of its description while that belongs to it.
        let its = |row: &&SessionEntry| format!("{:016x}", row.gid) == case.gid || row.options.get("aria2-rust-payload-gid") == Some(&case.gid);
        let Some(row) = rows.iter().find(its) else {
            lacks.push(format!("{when}, {}: its row", case.folder));
            continue;
        };
        let folder = ("dir", dir.out().join(case.folder).to_string_lossy().into_owned());
        for (name, value) in std::iter::once(&folder).chain(&case.kept) {
            if row.options.get(*name) != Some(value) {
                lacks.push(format!("{when}, {}: {name} is {:?}", case.folder, row.options.get(*name)));
            }
        }
    }
    lacks
}

/// Waits until its status is as wanted. One that never comes there tells when that was and what was seen last.
async fn reaches(s: &Service, case: &Case, when: &str, wanted: impl Fn(&Value) -> bool) {
    let mut last = "no answer".to_string();
    for _ in 0..500 {
        match s.rpc.tell_status(&case.gid).await {
            Ok(row) if wanted(&row) => return,
            Ok(row) => last = format!("{}, {} of {} bytes, {} connections, {}", row["status"], row["completedLength"], row["totalLength"], row["connections"], row["errorMessage"]),
            Err(error) => last = error,
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("{when}, {}: it never came to this; last seen: {last}", case.folder);
}

/// Waits until each has begun, or has failed.
async fn interruptible(s: &Service, cases: &[Case], when: &str) {
    for case in cases {
        reaches(s, case, when, |row| match case.folder {
            "failed" => row["status"] == "error",
            "list" | "early magnet" => row["status"] == "active",
            _ => row["status"] == "active" && row["completedLength"] == json!(BLOCK.to_string()),
        })
        .await;
    }
}

#[tokio::test]
async fn the_contents_of_a_torrent_or_a_list_stay_in_their_folder_over_a_restart() {
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let file = format!("6:lengthi{LENGTH}e4:name{}:{NAME}", NAME.len());
    let mut engine = engine_options(&dir, port);
    engine.insert("max-concurrent-downloads".into(), "20".into());
    // This is about folders: the tracker names the only peer. A lookup that ends while a block is asked for would put that request off,
    // by up to a minute for a magnet after the restart (#884).
    engine.insert("enable-dht".into(), "false".into());
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;
    // Of each the peer gives one of the two blocks, and of one not even the description.
    let swarm = async |described: &str, allow| swarm_with(&file, described, LENGTH, BLOCK, Duration::from_millis(1), allow).await;
    let asked = || ASKED.map(|(name, value)| (name, value.to_string())).to_vec();
    let (mut cases, mut swarms) = (Vec::new(), Vec::new());

    for (folder, described) in [("torrent", "7:privatei1e6:source1:a"), ("failed", "6:source1:c")] {
        let fails = folder == "failed";
        let swarm = swarm(described, if fails { ALL } else { 1 }).await;
        if fails {
            // A folder stands where its file goes.
            std::fs::create_dir_all(s.out.join(folder).join(NAME)).unwrap();
        }
        let page = local_swarm::site(Some(swarm.torrent.clone())).await;
        let gid = follow(&s, format!("{page}/set.torrent"), folder).await;
        let mut kept = asked();
        if folder == "torrent" {
            kept.push((BT_PRIVATE_KEY, "true".into()));
        }
        cases.push(Case { folder, gid, name: NAME, data: swarm.seed.data.clone(), kept });
        swarms.push(swarm);
    }

    let list = |inside: String| format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\">{inside}</metalink>").into_bytes();
    let inner = swarm("6:source1:d", 1).await;
    let torrent = local_swarm::site(Some(inner.torrent.clone())).await;
    let page = local_swarm::site(Some(list(format!("<file name=\"{NAME}\"><size>{LENGTH}</size><metaurl mediatype=\"torrent\">{torrent}/in.torrent</metaurl></file>")))).await;
    let gid = follow(&s, format!("{page}/set.meta4"), "torrent of a list").await;
    cases.push(Case { folder: "torrent of a list", gid, name: NAME, data: inner.seed.data.clone(), kept: asked() });
    swarms.push(inner);

    for (folder, described, allow) in [("magnet", "6:source1:e", 1), ("early magnet", "6:source1:f", 0)] {
        let swarm = swarm(described, allow).await;
        let gid = add(&s, &swarm.magnet, folder).await;
        cases.push(Case { folder, gid, name: NAME, data: swarm.seed.data.clone(), kept: Vec::new() });
        swarms.push(swarm);
    }

    interruptible(&s, &cases, "before the restart").await;
    s.rpc.save_session().await.unwrap();
    let mut missing = lacks(&dir, &cases, "running");

    // A link list, added only now: after a save its file cannot be stopped while its server is silent. The name of its file is not the one in the address, and it has a checksum.
    let data = content(40 * KIB);
    let (mirror, go) = held(data.clone()).await;
    let sum = hex::encode(Sha256::digest(&data));
    let page = local_swarm::site(Some(list(format!("<file name=\"list.bin\"><size>{}</size><hash type=\"sha-256\">{sum}</hash><url>{mirror}/by-address.bin</url></file>", data.len())))).await;
    let gid = follow(&s, format!("{page}/set.meta4"), "list").await;
    let mut kept = asked();
    kept.extend([("aria2-rust-output-name", "list.bin".to_string()), ("checksum", format!("sha-256={sum}"))]);
    cases.push(Case { folder: "list", gid, name: "list.bin", data, kept });
    interruptible(&s, &cases, "with the list, before the restart").await;
    s.end().await;
    missing.extend(lacks(&dir, &cases, "stopped"));
    assert!(missing.is_empty(), "the saved rows lack:\n{}", missing.join("\n"));

    std::fs::remove_dir(dir.out().join("failed").join(NAME)).unwrap();
    for swarm in &swarms {
        swarm.seed.allow.send_replace(ALL);
    }
    go.send_replace(true);
    let s = Service::start_with(&dir, &site, 4, engine).await;
    for case in &cases {
        reaches(&s, case, "after the restart", |row| row["status"] == "complete").await;
        assert!(std::fs::read(s.out.join(case.folder).join(case.name)).unwrap() == case.data, "{}", case.folder);
    }
    for name in [NAME, "list.bin", "by-address.bin", "in.torrent"] {
        for folder in [std::env::current_dir().unwrap(), s.out.clone()] {
            assert!(!folder.join(name).exists(), "{name} is in {}", folder.display());
        }
    }
    s.end().await;
}

/// #876: the name a link list was added with is that of the list, not of its files.
#[tokio::test]
async fn the_files_of_a_list_with_a_name_keep_their_own_over_a_restart() {
    const LIST: &str = "list.meta4";
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let engine = engine_options(&dir, port);
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;

    let both = content(90 * KIB);
    let (one, two) = both.split_at(40 * KIB);
    let files = [("one.bin", one), ("two.bin", two)];
    let (mut inside, mut servers) = (String::new(), Vec::new());
    for (name, data) in files {
        let (mirror, go) = held(data.to_vec()).await;
        inside += &format!("<file name=\"{name}\"><size>{}</size><url>{mirror}/by-address.bin</url></file>", data.len());
        servers.push(go);
    }
    let list = format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\">{inside}</metalink>").into_bytes();
    let options = |folder: &str| json!({ "dir": s.out.join(folder).to_string_lossy(), "out": LIST, "follow-metalink": "mem" });
    let page = local_swarm::site(Some(list.clone())).await;
    s.rpc.call("aria2.addUri", vec![json!([format!("{page}/set.meta4")]), options("followed")]).await.unwrap();
    s.rpc.add_file(true, STANDARD.encode(&list), options("given").as_object().unwrap()).await.unwrap();

    let gids: Vec<String> = until("all four files have begun", async || {
        let rows = s.rpc.call("aria2.tellActive", vec![]).await.ok()?;
        let begun = rows.as_array()?.iter().filter(|row| row["totalLength"] != "0");
        let gids: Vec<String> = begun.filter_map(|row| row["gid"].as_str().map(str::to_string)).collect();
        (gids.len() == 4).then_some(gids)
    })
    .await;
    s.end().await;

    for go in &servers {
        go.send_replace(true);
    }
    let s = Service::start_with(&dir, &site, 4, engine).await;
    let mut ends = Vec::new();
    for gid in &gids {
        ends.push(until("it ends", async || s.rpc.tell_status(gid).await.ok().filter(|row| row["status"] == "complete" || row["status"] == "error")).await);
    }
    for folder in ["followed", "given"] {
        let folder = s.out.join(folder);
        // The parts go just after the download is told as complete.
        until("no owned metalink staging leftovers", async || (names_in(&folder) == files.map(|(name, _)| name)).then_some(())).await;
        for (name, data) in files {
            assert!(std::fs::read(folder.join(name)).unwrap() == data, "the bytes of {name}");
        }
    }
    assert!(ends.iter().all(|row| row["status"] == "complete"), "{ends:?}");
    s.end().await;
}

/// An FTP proxy that gives one byte after the other until it may give the rest, as one that is silent holds a stop up.
async fn trickling(body: Vec<u8>) -> (String, watch::Sender<bool>) {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let (go, wait) = watch::channel(false);
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (body, wait) = (body.clone(), wait.clone());
            tokio::spawn(async move {
                let mut request = [0u8; 4096];
                let _ = stream.read(&mut request).await;
                let _ = stream.write_all(format!("HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", body.len()).as_bytes()).await;
                let mut given = 0;
                while !*wait.borrow() && given < body.len() && stream.write_all(&body[given..=given]).await.is_ok() {
                    given += 1;
                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
                let _ = stream.write_all(&body[given..]).await;
            });
        }
    });
    (address, go)
}

fn names_in(folder: &Path) -> Vec<String> {
    let mut names: Vec<String> = std::fs::read_dir(folder).unwrap().map(|file| file.unwrap().file_name().into_string().unwrap()).collect();
    names.sort();
    names
}

/// #885: a restored file of a list removes the part it was interrupted in, over the web and FTP. Another download touches no
/// file that only has such a name.
#[tokio::test]
async fn the_part_of_an_interrupted_list_file_goes_and_a_pair_with_such_a_name_stays() {
    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let engine = engine_options(&dir, port);
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;

    // An ordinary download with a name of its own, beside files that are named as its part would be.
    const GID: &str = "0000000000000375";
    let plain = s.out.join("plain");
    std::fs::create_dir_all(&plain).unwrap();
    let part = format!(".plain.bin.metalink-{}-0.part", 0x375);
    let others = [part.clone(), format!("{part}.aria2")];
    for name in &others {
        std::fs::write(plain.join(name), name).unwrap();
    }
    let page = local_swarm::site(Some(content(KIB))).await;
    let options = json!({ "dir": plain.to_string_lossy(), "out": "plain.bin", "gid": GID });
    s.rpc.call("aria2.addUri", vec![json!([format!("{page}/x.bin")]), options]).await.unwrap();
    until("the ordinary download ends", async || s.rpc.tell_status(GID).await.ok().filter(|row| row["status"] == "complete")).await;

    // The list: one file from a web server, one over FTP.
    let (web, ftp) = (content(90 * KIB), content(50 * KIB));
    let (mirror, go) = held(web.clone()).await;
    let (proxy, go_ftp) = trickling(ftp.clone()).await;
    let file = |name: &str, size: usize, url: String| format!("<file name=\"{name}\"><size>{size}</size><url>{url}</url></file>");
    let list = format!(
        "<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\">{}{}</metalink>",
        // #915: neither address has the name the list gives.
        file("ftp.bin", ftp.len(), "ftp://192.0.2.1/by-address.bin".into()),
        file("web.bin", web.len(), format!("{mirror}/by-address.bin")),
    );
    let folder = s.out.join("list");
    let options = json!({ "dir": folder.to_string_lossy(), "ftp-proxy": proxy });
    s.rpc.add_file(true, STANDARD.encode(&list), options.as_object().unwrap()).await.unwrap();
    let parts = || {
        let mut left = if folder.exists() { names_in(&folder) } else { Vec::new() };
        left.retain(|file| file.contains(".bin.metalink-") && file.ends_with(".part"));
        left
    };
    let (mut gids, mut seen) = (Vec::new(), Value::Null);
    for _ in 0..200 {
        seen = json!([s.rpc.call("aria2.tellActive", vec![]).await.ok(), s.rpc.call("aria2.tellStopped", vec![json!(0), json!(9)]).await.ok()]);
        gids = seen[0].as_array().into_iter().flatten().filter_map(|row| row["gid"].as_str().map(str::to_string)).collect::<Vec<String>>();
        if gids.len() == 2 && parts().len() == 2 {
            break;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    assert!(gids.len() == 2 && parts().len() == 2, "both files are being fetched into a part: {:?} {seen}", parts());
    s.end().await;
    assert_eq!(parts().len(), 2, "both were interrupted in a part");

    go.send_replace(true);
    go_ftp.send_replace(true);
    let s = Service::start_with(&dir, &site, 4, engine).await;
    for gid in &gids {
        let row = until("it ends", async || s.rpc.tell_status(gid).await.ok().filter(|row| row["status"] == "complete" || row["status"] == "error")).await;
        assert_eq!(row["status"], "complete", "{row}");
    }
    until("the parts are gone", async || parts().is_empty().then_some(())).await;
    until("only the files are left", async || (names_in(&folder) == ["ftp.bin", "web.bin"]).then_some(())).await;
    assert!(std::fs::read(folder.join("ftp.bin")).unwrap() == ftp);
    assert!(std::fs::read(folder.join("web.bin")).unwrap() == web);
    for name in &others {
        assert_eq!(std::fs::read_to_string(plain.join(name)).unwrap(), *name, "a file of someone else");
    }
    s.end().await;
}

/// #885: a restored file of a list that fails goes on under a new id, more than once. The last one still removes the part.
#[tokio::test]
async fn the_part_of_an_interrupted_list_file_goes_when_the_file_ends_under_another_id() {
    #[derive(Clone, Copy, PartialEq)]
    enum Gives { Start, Nothing, All }
    let body = content(90 * KIB);
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let mirror = format!("http://{}", listener.local_addr().unwrap());
    let (gives, now) = watch::channel(Gives::Start);
    let file = body.clone();
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (file, mut now) = (file.clone(), now.clone());
            tokio::spawn(async move {
                let mut request = [0u8; 4096];
                let _ = stream.read(&mut request).await;
                if *now.borrow() == Gives::Nothing {
                    let _ = stream.write_all(b"HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").await;
                    return;
                }
                let _ = stream.write_all(format!("HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", file.len()).as_bytes()).await;
                if request.starts_with(b"HEAD") {
                    return;
                }
                let _ = stream.write_all(&file[..1000]).await;
                if now.wait_for(|gives| *gives != Gives::Start).await.is_ok_and(|gives| *gives == Gives::All) {
                    let _ = stream.write_all(&file[1000..]).await;
                }
            });
        }
    });

    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let engine = engine_options(&dir, port);
    let s = Service::start_with(&dir, &site, 4, engine.clone()).await;
    let list = format!(
        "<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"web.bin\"><size>{}</size><url>{mirror}/web.bin</url></file></metalink>",
        body.len()
    );
    let folder = s.out.join("list");
    let options = json!({ "dir": folder.to_string_lossy() });
    s.rpc.add_file(true, STANDARD.encode(&list), options.as_object().unwrap()).await.unwrap();
    let parts = || {
        let mut left = if folder.exists() { names_in(&folder) } else { Vec::new() };
        left.retain(|file| file.contains(".metalink-"));
        left
    };
    let mut gid = until("the file is fetched into a part", async || {
        let rows = s.rpc.call("aria2.tellActive", vec![]).await.ok()?;
        rows.as_array()?.iter().find_map(|row| row["gid"].as_str()).filter(|_| !parts().is_empty()).map(str::to_string)
    })
    .await;
    s.end().await;

    gives.send_replace(Gives::Nothing);
    let s = Service::start_with(&dir, &site, 4, engine).await;
    for retry in 1..=2 {
        until("it fails", async || s.rpc.tell_status(&gid).await.ok().filter(|row| row["status"] == "error")).await;
        assert!(!parts().is_empty(), "retry {retry}: its part is still there");
        if retry == 2 {
            gives.send_replace(Gives::All);
        }
        let next = s.links.add_again(&gid).await.unwrap();
        assert_ne!(next, gid);
        gid = next;
        let options = s.rpc.get_option(&gid).await.unwrap();
        let told = |name: &String| name.starts_with("aria2-rust-") || name == "pathweft-reuse-metadata";
        assert!(!options.keys().any(told), "retry {retry}: {options:?}");
    }
    until("it ends", async || s.rpc.tell_status(&gid).await.ok().filter(|row| row["status"] == "complete")).await;
    until("only the file is left", async || (names_in(&folder) == ["web.bin"]).then_some(())).await;
    assert!(std::fs::read(folder.join("web.bin")).unwrap() == body);
    s.end().await;
}

/// Shared assertion for #824: a resumed torrent (whether originally a peer-fetched
/// magnet or an uploaded .torrent, resumed via `add_again` or `resume_all`) must
/// already know its files without asking a peer, keep its destination, file choice,
/// exact web seed URL, and (when expected) its tracker.
fn assert_resumed_torrent(
    row: &Value,
    expected_dir: &Path,
    expected_seed: &str,
    expected_tracker: Option<&str>,
    label: &str,
) {
    assert_eq!(
        row["dir"],
        expected_dir.to_string_lossy().as_ref(),
        "{label}: destination dir"
    );
    let files = row["files"].as_array().expect("files array");
    assert_eq!(
        files.len(),
        2,
        "{label}: resumed torrent must know its 2 files without asking a peer"
    );
    assert_eq!(files[0]["selected"], "false", "{label}: file 1 unselected");
    assert_eq!(files[1]["selected"], "true", "{label}: file 2 selected");
    fn uris_for(file: &Value) -> Vec<&str> {
        file["uris"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(|u| u["uri"].as_str())
            .filter(|u| u.starts_with("http://") || u.starts_with("https://"))
            .collect()
    }
    let expected_a = format!("{expected_seed}set/a.bin");
    let expected_b = format!("{expected_seed}set/b.bin");
    assert_eq!(
        uris_for(&files[0]),
        vec![expected_a.as_str()],
        "{label}: file 1 must have exact resolved web seed URL without path doubling"
    );
    assert_eq!(
        uris_for(&files[1]),
        vec![expected_b.as_str()],
        "{label}: file 2 must have exact resolved web seed URL without path doubling"
    );
    assert_eq!(row["pathweftWebSeeds"], json!([expected_seed]), "{label}: its web seeds as they were given");
    if let Some(tracker) = expected_tracker {
        let tiers: Vec<Vec<&str>> = row["pathweftTrackers"]
            .as_array()
            .into_iter()
            .flatten()
            .map(|tier| {
                tier.as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
                    .collect()
            })
            .collect();
        assert_eq!(
            tiers,
            vec![vec![tracker]],
            "{label}: expected tracker {tracker:?} in pathweftTrackers"
        );
    }
}

/// Set up both a failed peer-fetched magnet (with 1 tracker + 1 ws=) and a failed
/// web-seed-only .torrent, returning their old GIDs, expected dirs, seeds, tracker,
/// and the peer swarm (with `allow` already set to 0 and metadata count recorded).
async fn setup_failed_magnet_and_torrent(
    s: &Service,
) -> (String, String, PathBuf, PathBuf, String, String, String, Swarm, usize) {
    use std::sync::atomic::Ordering;

    let files_bencode = format!(
        "5:filesld6:lengthi{BLOCK}e4:pathl5:a.bineed6:lengthi{BLOCK}e4:pathl5:b.bineee4:name3:set"
    );
    let swarm = swarm_with(
        &files_bencode,
        "",
        2 * BLOCK,
        BLOCK,
        Duration::from_millis(1),
        1,
    )
    .await;
    let tracker_url = swarm
        .magnet
        .split('&')
        .find_map(|p| p.strip_prefix("tr="))
        .map(|raw| {
            reqwest::Url::parse(&format!("http://x.invalid/?v={raw}"))
                .unwrap()
                .query_pairs()
                .next()
                .unwrap()
                .1
                .into_owned()
        })
        .expect("tracker url from swarm magnet");

    let magnet_seed = "http://127.0.0.1:1/magnet-seed/".to_string();
    let magnet_with_ws = format!(
        "{}&ws=http%3A%2F%2F127.0.0.1%3A1%2Fmagnet-seed%2F",
        swarm.magnet
    );
    let magnet_dir = s.out.join("magnet-chosen");
    let old_magnet_gid = s
        .rpc
        .call(
            "aria2.addUri",
            vec![
                json!([magnet_with_ws]),
                json!({
                    "dir": magnet_dir.to_string_lossy(),
                    "select-file": "2",
                }),
            ],
        )
        .await
        .unwrap()
        .as_str()
        .unwrap()
        .to_string();

    // Wait until the peer has delivered the description, then silence the peer so
    // the download fails on bt-stop-timeout.
    until("magnet description arrives from peer", async || {
        let row = s.rpc.tell_status(&old_magnet_gid).await.ok()?;
        (row["bittorrent"]["info"]["name"] == "set").then_some(())
    })
    .await;
    swarm.seed.allow.send_replace(0);
    let described_before = swarm.seed.described.load(Ordering::SeqCst);
    assert!(described_before >= 1, "peer must have served description");

    let torrent_seed = "http://127.0.0.1:1/torrent-seed/".to_string();
    let torrent = format!(
        "d8:announce0:8:url-list{}:{torrent_seed}4:infod5:filesld6:lengthi16384e4:pathl5:a.bineed6:lengthi16384e4:pathl5:b.bineee4:name3:set12:piece lengthi16384e6:pieces40:0123456789012345678901234567890123456789ee",
        torrent_seed.len()
    )
    .into_bytes();
    let torrent_dir = s.out.join("torrent-chosen");
    let opts = json!({
        "dir": torrent_dir.to_string_lossy(),
        "select-file": "2",
    });
    let old_torrent_gid = s
        .rpc
        .add_file(false, STANDARD.encode(&torrent), opts.as_object().unwrap())
        .await
        .unwrap();

    for (label, gid) in [
        ("magnet stops with error", &old_magnet_gid),
        ("torrent stops with error", &old_torrent_gid),
    ] {
        until(label, async || {
            let row = s.rpc.tell_status(gid).await.ok()?;
            (row["status"] == "error").then_some(row)
        })
        .await;
    }

    (
        old_magnet_gid,
        old_torrent_gid,
        magnet_dir,
        torrent_dir,
        magnet_seed,
        torrent_seed,
        tracker_url,
        swarm,
        described_before,
    )
}

/// #824 (2a): resuming a failed peer-fetched magnet (tracker + ws=) and a failed
/// web-seed-only .torrent via `links/replacement.rs` (`add_again`) when the peer
/// is gone reuses their known metadata and preserves web seeds, trackers, folder,
/// and file selection.
#[tokio::test]
async fn resume_failed_magnet_and_torrent_keep_metadata_trackers_and_web_seeds() {
    use std::sync::atomic::Ordering;

    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.insert("bt-stop-timeout".into(), "2".into());
    let s = Service::start_with(&dir, &site, 4, engine).await;

    let (
        old_magnet_gid,
        old_torrent_gid,
        magnet_dir,
        torrent_dir,
        magnet_seed,
        torrent_seed,
        tracker_url,
        swarm,
        described_before,
    ) = setup_failed_magnet_and_torrent(&s).await;

    let new_magnet_gid = s
        .links
        .add_again(&old_magnet_gid)
        .await
        .expect("add_again magnet");
    let new_torrent_gid = s
        .links
        .add_again(&old_torrent_gid)
        .await
        .expect("add_again torrent");

    let magnet_row = s.rpc.tell_status(&new_magnet_gid).await.expect("magnet status");
    let torrent_row = s.rpc.tell_status(&new_torrent_gid).await.expect("torrent status");
    assert_resumed_torrent(
        &magnet_row,
        &magnet_dir,
        &magnet_seed,
        Some(&tracker_url),
        "add_again magnet",
    );
    assert_resumed_torrent(
        &torrent_row,
        &torrent_dir,
        &torrent_seed,
        None,
        "add_again torrent",
    );
    assert_eq!(
        swarm.seed.described.load(Ordering::SeqCst),
        described_before,
        "resumed magnet must not ask peer for description again"
    );
    s.end().await;
}

/// #824 (2b): the same peer-fetched magnet and web-seed-only .torrent resumed
/// through `s.links.resume_all()`.
#[tokio::test]
async fn resume_all_failed_magnet_and_torrent_keep_metadata_trackers_and_web_seeds() {
    use std::sync::atomic::Ordering;

    let (dir, site, (port, _)) = (Scratch::new(), Site::start().await, observer().await);
    let mut engine = engine_options(&dir, port);
    engine.insert("bt-stop-timeout".into(), "2".into());
    let s = Service::start_with(&dir, &site, 4, engine).await;

    let (
        _old_magnet_gid,
        _old_torrent_gid,
        magnet_dir,
        torrent_dir,
        magnet_seed,
        torrent_seed,
        tracker_url,
        swarm,
        described_before,
    ) = setup_failed_magnet_and_torrent(&s).await;

    let (errors, _) = s.links.resume_all().await.expect("resume_all");
    assert!(errors.is_empty(), "resume_all errors: {errors:?}");

    let mut rows = s.rpc.tell_active().await.unwrap();
    if let Some(waiting) = s
        .rpc
        .call("aria2.tellWaiting", vec![json!(0), json!(100)])
        .await
        .unwrap()
        .as_array()
    {
        rows.extend(waiting.iter().cloned());
    }
    let magnet_row = rows
        .iter()
        .find(|r| r["dir"] == magnet_dir.to_string_lossy().as_ref())
        .expect("resumed magnet row");
    let torrent_row = rows
        .iter()
        .find(|r| r["dir"] == torrent_dir.to_string_lossy().as_ref())
        .expect("resumed torrent row");

    assert_resumed_torrent(
        magnet_row,
        &magnet_dir,
        &magnet_seed,
        Some(&tracker_url),
        "resume_all magnet",
    );
    assert_resumed_torrent(
        torrent_row,
        &torrent_dir,
        &torrent_seed,
        None,
        "resume_all torrent",
    );
    assert_eq!(
        swarm.seed.described.load(Ordering::SeqCst),
        described_before,
        "resume_all magnet must not ask peer for description again"
    );
    s.end().await;
}
