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
        let mut names: Vec<String> = std::fs::read_dir(&folder).unwrap().map(|file| file.unwrap().file_name().into_string().unwrap()).collect();
        names.sort();
        assert_eq!(names, files.map(|(name, _)| name), "no owned metalink staging leftovers in {}", folder.display());
        for (name, data) in files {
            assert!(std::fs::read(folder.join(name)).unwrap() == data, "the bytes of {name}");
        }
    }
    assert!(ends.iter().all(|row| row["status"] == "complete"), "{ends:?}");
    s.end().await;
}

/// #824: resuming a failed web-seed-only .torrent through links/replacement.rs
/// reuses its known metadata without asking a peer and preserves its web seed,
/// destination folder, and file selection.
#[tokio::test]
async fn resume_failed_web_seed_torrent_keeps_metadata_and_web_seed() {
    let dir = Scratch::new();
    let site = local_swarm::site(None).await;
    let port = free_port();
    let mut engine = engine_options(&dir, port);
    engine.push(("bt-stop-timeout", "1".into()));
    let s = Service::start_with(&dir, &site, 2, engine).await;

    let seed_url = "http://127.0.0.1:1/seed/";
    let torrent = format!(
        "d8:announce0:8:url-list{}:{seed_url}4:infod5:filesld6:lengthi16384e4:pathl5:a.bineed6:lengthi16384e4:pathl5:b.bineee4:name3:set12:piece lengthi16384e6:pieces40:0123456789012345678901234567890123456789ee",
        seed_url.len()
    )
    .into_bytes();
    let chosen_dir = s.out.join("chosen");
    let opts = json!({
        "dir": chosen_dir.to_string_lossy(),
        "select-file": "2",
    });
    let old_gid = s
        .rpc
        .add_file(false, STANDARD.encode(&torrent), opts.as_object().unwrap())
        .await
        .unwrap();

    until("failed torrent stops with error", async || {
        let row = s.rpc.tell_status(&old_gid).await.ok()?;
        (row["status"] == "error").then_some(row)
    })
    .await;

    let new_gid = s.links.add_again(&old_gid).await.expect("resume via replacement.rs");
    let row = s.rpc.tell_status(&new_gid).await.expect("tellStatus new row");
    assert_eq!(row["dir"], chosen_dir.to_string_lossy().as_ref());
    let files = row["files"].as_array().expect("files array");
    assert_eq!(files.len(), 2, "resumed torrent must know its files without asking a peer");
    assert_eq!(files[0]["selected"], "false");
    assert_eq!(files[1]["selected"], "true");
    let uris: Vec<&str> = files
        .iter()
        .flat_map(|f| f["uris"].as_array().into_iter().flatten())
        .filter_map(|u| u["uri"].as_str())
        .collect();
    assert!(
        uris.iter().any(|u| u.starts_with(seed_url)),
        "resumed torrent must keep its web seed: {uris:?}"
    );
    s.end().await;
}
