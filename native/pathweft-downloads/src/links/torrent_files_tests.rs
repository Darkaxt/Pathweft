//! Files of one torrent by themselves (docs/DOWNLOADS-TORRENTS.md), through the real engine and a peer on this PC.

use super::*;
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::links::torrent_copies::{Copy, PARTS};
use crate::links::torrent_files::evidence::claim_of;
use crate::links::torrent_files::{FileId, Want};
use crate::settings::FolderRule;

#[path = "change_files_tests.rs"]
mod changes;
#[path = "list_files_tests.rs"]
mod lists;
#[path = "torrent_disk_tests.rs"]
mod disk;
#[path = "torrent_joins_tests.rs"]
mod joins;
#[path = "torrent_pack_tests.rs"]
mod pack;

/// `Set` with files of so many bytes, each named `N.bin`.
async fn set_of(count: usize, length: usize, allow: usize) -> Swarm {
    let files: String = (1..=count).map(|n| format!("n{n}.bin")).map(|name| format!("d6:lengthi{length}e4:pathl{}:{name}ee", name.len())).collect();
    swarm_with(&format!("5:filesl{files}e4:name3:Set"), "", count * length, BLOCK, Duration::from_millis(1), allow).await
}

fn bytes_of(swarm: &Swarm, index: usize, length: usize) -> &[u8] {
    &swarm.seed.data[(index - 1) * length..index * length]
}

fn quiet() -> BTreeMap<String, String> {
    [("enable-dht", "false"), ("enable-public-trackers", "false"), ("disable-ipv6", "true"), ("bt-request-timeout", "2"), ("file-allocation", "none")].map(|(n, v)| (n.to_string(), v.to_string())).into()
}

async fn start(dir: &Scratch) -> Service {
    Service::start_with(dir, &*Site::start().await, 4, quiet()).await
}

/// As the owner adds a torrent file, with these files chosen.
async fn give_by(s: &Links, swarm: &Swarm, files: &[usize], dir: Option<PathBuf>) -> crate::links::add::Added {
    let sessions = Sessions::default();
    let web = s.web();
    let public: Arc<dyn Web> = Arc::new(web.public());
    let request = Request { files: vec![("set.torrent".into(), swarm.torrent.clone())], ..Default::default() };
    let id = sessions.start(Arc::new(web), public, request, &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
    let session = sessions.get(&id).unwrap();
    until("the torrent is read", async || session.done().then_some(())).await;
    let links = session.take(&[0]);
    let plan = Plan { dir, start: "now".into(), files: HashMap::from([(0, files.to_vec())]), ..Default::default() };
    s.add(links, plan).await
}

async fn give(s: &Service, swarm: &Swarm, files: &[usize], folder: &str) -> crate::links::Joined {
    let mut added = give_by(&s.links, swarm, files, Some(s.out.join(folder))).await;
    assert!(added.errors.is_empty() && added.torrents.len() == 1, "{added:?}");
    added.torrents.remove(0)
}

async fn rows_of(s: &Service) -> Vec<Value> {
    s.links.everything().await.unwrap()
}

/// The states of the files, once they are these.
async fn states(s: &Service, gid: &str, wanted: &[(usize, &str)]) {
    let mut last = String::new();
    for _ in 0..500 {
        let files = s.links.torrent_files(gid).await;
        if files.as_ref().is_ok_and(|all| all.len() >= wanted.len() && wanted.iter().all(|(n, state)| all.iter().any(|f| f.index == *n && f.state == *state))) {
            return;
        }
        last = format!("{files:?}");
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("not {wanted:?}: {}", &last[..last.len().min(3000)]);
}

fn finished(s: &Service) -> Vec<String> {
    s.links.finished(0)["finished"].as_array().unwrap().iter().map(|f| f["id"].as_str().unwrap().to_string()).collect()
}

const LENGTH: usize = 2 * BLOCK;

#[tokio::test]
async fn what_the_owner_adds_twice_is_one_download_and_nothing_comes_twice() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let first = give(&s, &swarm, &[1, 2], "").await;
    assert!(!first.joined);
    let second = give(&s, &swarm, &[2, 3], "").await;
    assert_eq!((second.gid.as_str(), second.joined, second.added, second.present), (first.gid.as_str(), true, Some(vec![3]), Some(vec![2])));
    // The same once more: nothing changes, and the answer says so.
    let third = give(&s, &swarm, &[2, 3], "").await;
    assert_eq!((third.joined, third.added, third.present), (true, Some(vec![]), Some(vec![2, 3])));
    assert_eq!(rows_of(&s).await.len(), 1);
    let view = s.links.view(Vec::new(), Vec::new()).await.unwrap();
    assert_eq!((&view["torrents"][&first.gid]["own"], &view["torboxSets"]), (&json!([1, 2, 3]), &json!({})));
    swarm.seed.allow.send_replace(ALL);
    states(&s, &first.gid, &[(1, "complete"), (2, "complete"), (3, "complete")]).await;
    assert_eq!(swarm.seed.again.load(SeqCst), 0);
    for n in 1..=3 {
        assert!(std::fs::read(s.out.join(format!("Set/n{n}.bin"))).unwrap() == bytes_of(&swarm, n, LENGTH), "{n}");
    }
    let mut ids = until("all are noted", async || Some(finished(&s)).filter(|f| f.len() >= 3)).await;
    ids.sort();
    assert_eq!(ids, [1, 2, 3].map(|n| format!("{}#{n}", first.gid)));
    s.end().await;
}

/// TORR-14: of a magnet that names its files only these are the owner's.
#[tokio::test]
async fn a_magnet_that_names_its_files_makes_only_these_his() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let hash = aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&swarm.torrent).unwrap().info_hash.as_hex();
    let mut told = Vec::new();
    for so in ["&so=0,2", "&so=1", ""] {
        let mut f = crate::resolver::Found::default();
        (f.kind, f.url) = (crate::resolver::Kind::Magnet, format!("magnet:?xt=urn:btih:{hash}{so}"));
        let added = s.links.add(vec![(0, Some(f))], Plan { dir: Some(s.out.clone()), start: "now".into(), ..Default::default() }).await;
        assert!(added.errors.is_empty() && added.torrents.len() == 1, "{added:?}");
        let view = s.links.view(Vec::new(), Vec::new()).await.unwrap();
        let rows = rows_of(&s).await;
        assert_eq!(rows.len(), 1, "it failed for want of a peer, and goes on in one row: {so} {rows:?}");
        let of = &view["torrents"][&added.torrents[0].gid];
        told.push((of["own"].clone(), of["whole"].clone()));
    }
    assert_eq!(told, [(json!([1, 3]), json!(false)), (json!([1, 2, 3]), json!(false)), (json!([]), json!(true))]);
    s.end().await;
}

/// The one torrent of the saved session once more, as an earlier version could leave it: `select` of it in `folder`, running or as the first.
fn second_saved(dir: &Scratch, second_gid: &str, select: &str, folder: &Path, runs: bool) {
    let session = dir.0.join("session.txt");
    let saved = std::fs::read_to_string(&session).unwrap();
    let second: Vec<String> = saved.lines().filter(|l| !runs || !l.to_ascii_lowercase().starts_with(" pause=")).map(|l| match l.trim().split_once('=') {
        Some(("GID", _)) => format!(" GID={second_gid}"),
        Some(("select-file", _)) => format!(" select-file={select}"),
        Some(("dir", _)) => format!(" dir={}", folder.to_string_lossy()),
        Some(("STATUS", _)) if runs => " STATUS=waiting".into(),
        _ => l.into(),
    }).collect();
    let second = second.join("\n");
    assert!(second.contains(&format!(" select-file={select}")) && second.contains(second_gid) && second.contains(" dir="), "{saved}");
    std::fs::write(&session, format!("{saved}\n{second}\n")).unwrap();
}

/// TORR-11: two downloads of one torrent in the saved list of an earlier version, file 1 paused and file 3 running in the folder `second`.
/// The first is paused, so the list of the engine has the second first.
async fn two_saved(dir: &Scratch, swarm: &Swarm) -> (Service, String, String) {
    two_saved_of(dir, swarm, &[1], "3", |_, _| ()).await
}

/// The same with these files in each. `with`: what else that version knew of the second.
async fn two_saved_of(dir: &Scratch, swarm: &Swarm, first: &[usize], select: &str, with: impl FnOnce(&Service, &str)) -> (Service, String, String) {
    let s = start(dir).await;
    let paused = give(&s, swarm, first, "").await.gid;
    s.rpc.call_checked("aria2.pause", vec![json!(paused)]).await.unwrap();
    states(&s, &paused, &first.iter().map(|n| (*n, "paused")).collect::<Vec<_>>()).await;
    let running = format!("{:016x}", u64::from_str_radix(&paused, 16).unwrap() + 1);
    with(&s, &running);
    s.end().await;
    // That version kept nothing beside the engine's list.
    let _ = std::fs::remove_file(dir.0.join("links.json"));

    second_saved(dir, &running, select, &dir.out().join("second"), true);
    let s = start(dir).await;
    until("the second runs", async || s.rpc.tell_active().await.ok()?.iter().any(|d| d["gid"] == running.as_str()).then_some(())).await;
    (s, paused, running)
}

#[tokio::test]
async fn two_saved_downloads_of_one_torrent_stay_and_another_add_joins_one() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let hash = &swarm.hash;
    let (s, paused, running) = two_saved(&dir, &swarm).await;
    let choice = async |gid: &str| s.links.torrent_files(gid).await.unwrap().iter().map(|f| f.index).collect::<Vec<_>>();
    assert_eq!((rows_of(&s).await.len(), choice(&paused).await, choice(&running).await), (2, vec![1], vec![3]));

    let mut f = crate::resolver::Found::default();
    (f.kind, f.url) = (crate::resolver::Kind::Magnet, format!("magnet:?xt=urn:btih:{hash}&so=1"));
    let by_magnet = s.links.add(vec![(0, Some(f))], Plan { dir: Some(s.out.clone()), start: "now".into(), ..Default::default() }).await;
    assert!(by_magnet.errors.is_empty() && by_magnet.torrents.len() == 1 && by_magnet.torrents[0].joined, "{by_magnet:?}");
    let by_file = give(&s, &swarm, &[1, 2, 4], "").await;
    assert_eq!((by_file.gid.as_str(), by_file.joined, by_file.added, by_file.present), (by_magnet.torrents[0].gid.as_str(), true, Some(vec![4]), Some(vec![1, 2])));
    assert_eq!((by_file.gid.as_str(), rows_of(&s).await.len(), choice(&paused).await, choice(&running).await), (paused.as_str(), 2, vec![1, 2, 4], vec![3]));
    // Its files lie where they were asked for: nothing is to be copied from the other one's place.
    let view = s.links.view(Vec::new(), Vec::new()).await.unwrap();
    assert_eq!(view["torrents"][&paused]["copies"], json!({}));

    swarm.seed.allow.send_replace(ALL);
    states(&s, &running, &[(3, "complete")]).await;
    if s.rpc.tell_status(&paused).await.unwrap()["status"] == "paused" {
        s.links.resume(&paused).await.unwrap();
    }
    states(&s, &paused, &[(1, "complete"), (2, "complete"), (4, "complete")]).await;
    for (place, n) in [("Set/n1.bin", 1), ("Set/n2.bin", 2), ("Set/n4.bin", 4), ("second/Set/n3.bin", 3)] {
        assert!(std::fs::read(s.out.join(place)).unwrap() == bytes_of(&swarm, n, LENGTH), "{place}");
    }
    // Each has its own state, also after a restart.
    s.links.clear_files(&paused, &[1]).await.unwrap();
    let kept = |s: &Service, gid: &str| s.links.store().torrent(gid).map(|t| t.cleared.clone()).unwrap_or_default();
    s.links.keep_torrent(&running, hash, |t| t.cleared.extend([3])).unwrap();
    assert_eq!((kept(&s, &paused), kept(&s, &running)), ([1].into(), [3].into()));
    s.end().await;
    let s = start(&dir).await;
    assert_eq!((kept(&s, &paused), kept(&s, &running)), ([1].into(), [3].into()));
    s.end().await;
}

#[tokio::test]
async fn one_of_many_stays_paused_over_a_restart_while_the_others_run() {
    const MANY: usize = 500;
    let (dir, swarm) = (Scratch::new(), set_of(MANY, BLOCK, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[], "").await.gid;
    let seventh = FileId { gid: gid.clone(), index: 7 }.to_string();
    let answer = s.links.file_change(std::slice::from_ref(&seventh), "pause", false, "").await.unwrap();
    assert_eq!(answer, json!({ "changed": [seventh], "errors": {}, "moved": {} }));
    s.end().await;

    let s = start(&dir).await;
    states(&s, &gid, &[(7, "paused")]).await;
    swarm.seed.allow.send_replace(ALL);
    let all = until("the others are complete", async || {
        let files = s.links.torrent_files(&gid).await.ok()?;
        (files.iter().filter(|f| f.state == "complete").count() == MANY - 1).then_some(files)
    })
    .await;
    assert_eq!((all.len(), all[6].state, all[6].done), (MANY, "paused", 0));
    s.links.resume(&seventh).await.unwrap();
    states(&s, &gid, &[(7, "complete")]).await;
    s.end().await;
}

#[tokio::test]
async fn the_last_file_takes_the_download_along() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    s.links.let_go_files(&gid, &[1], true).await.unwrap();
    let left: Vec<usize> = s.links.torrent_files(&gid).await.unwrap().iter().map(|f| f.index).collect();
    assert_eq!(left, [2]);
    s.links.let_go_files(&gid, &[2], true).await.unwrap();
    assert!(rows_of(&s).await.is_empty() && s.links.store().torrents.is_empty());
    s.end().await;
}

#[tokio::test]
async fn a_second_place_is_a_whole_copy_also_after_a_stop_between_copy_and_rename() {
    let (dir, swarm) = (Scratch::new(), set_of(2, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "a").await.gid;
    let second = give(&s, &swarm, &[1], "b").await;
    assert_eq!((second.gid.as_str(), second.present), (gid.as_str(), Some(vec![1])));
    // The service ends with the copy not yet under its name.
    s.links.torrents.stop.store(true, SeqCst);
    swarm.seed.allow.send_replace(ALL);
    states(&s, &gid, &[(1, "complete"), (2, "complete")]).await;
    until("the copy is due", async || s.links.store().torrents.iter().any(|t| t.copies.iter().any(|c| c.ready)).then_some(())).await;
    s.end().await;
    let copy = dir.out().join("b/Set/n1.bin");
    std::fs::create_dir_all(copy.parent().unwrap()).unwrap();
    let half = copy.with_file_name(".half.pathweft-copy");
    std::fs::write(&half, b"half").unwrap();
    let list = dir.0.join("links.json");
    let mut kept: Value = serde_json::from_slice(&std::fs::read(&list).unwrap()).unwrap();
    kept["torrents"][0]["copies"][0]["unfinished"] = json!(half);
    std::fs::write(&list, kept.to_string()).unwrap();
    assert!(!copy.exists());

    let s = start(&dir).await;
    until("the copy is made", async || copy.exists().then_some(())).await;
    assert!(std::fs::read(&copy).unwrap() == bytes_of(&swarm, 1, LENGTH));
    assert!(!half.exists() && !copy.with_file_name("n2.bin").exists());
    s.end().await;
}

#[tokio::test]
async fn a_drive_that_is_gone_fails_its_copy_and_nothing_else() {
    let (dir, swarm) = (Scratch::new(), set_of(2, LENGTH, 0).await);
    let gone = ('D'..='Z').map(|d| PathBuf::from(format!("{d}:\\"))).find(|d| !d.exists()).expect("a letter without a drive");
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    let place = |at: PathBuf| Want { index: 1, place: Some(at), own: true };
    let own = s.links.torrent_files(&gid).await.unwrap()[0].place.clone();
    s.links.want_files(&gid, &[place(own)]).await.unwrap();
    assert!(s.links.store().torrents.iter().all(|t| t.copies.is_empty()), "its own place is no copy");
    s.links.want_files(&gid, &[place(gone.join("n1.bin")), place(s.out.join("c/n1.bin"))]).await.unwrap();
    swarm.seed.allow.send_replace(ALL);
    until("the copy failed", async || s.links.copies_of(&gid, 1).iter().any(|c| c.error.is_some()).then_some(())).await;
    // It is the error of that place, not of the file or of the other place.
    let files = s.links.torrent_files(&gid).await.unwrap();
    assert_eq!((files[0].state, files[0].error.as_str(), files[1].error.as_str()), ("complete", "", ""));
    assert_eq!(s.links.copies_of(&gid, 1).iter().filter(|c| c.error.is_some()).count(), 1);
    until("the other copy is made", async || s.out.join("c/n1.bin").exists().then_some(())).await;
    s.ended("complete", 1).await;
    s.end().await;
}

#[tokio::test]
async fn a_finished_file_is_cleared_while_another_runs_also_after_a_restart() {
    let (dir, swarm) = (Scratch::new(), set_of(2, LENGTH, ALL).await);
    // The peer has the first file only.
    swarm.seed.have.send_replace(vec![0, 1]);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    states(&s, &gid, &[(1, "complete"), (2, "running")]).await;
    let ids = [1, 2].map(|index| FileId { gid: gid.clone(), index }.to_string());
    until("it is noted", async || (finished(&s) == ids[..1]).then_some(())).await;
    let answer = s.links.file_change(&ids, "clear", false, "").await.unwrap();
    assert_eq!(answer["changed"], json!([]), "one that runs cannot be cleared: {answer}");
    s.links.file_change(&ids[..1], "clear", false, "").await.unwrap();
    s.end().await;

    let s = start(&dir).await;
    states(&s, &gid, &[(1, "complete")]).await;
    let view = s.links.view(Vec::new(), Vec::new()).await.unwrap();
    assert_eq!(view["torrents"][&gid]["cleared"], json!([1]));
    swarm.seed.have.send_replace((0..4).collect());
    until("the second is noted and the first not again", async || (finished(&s) == ids).then_some(())).await;
    s.ended("complete", 1).await;
    s.links.file_change(&ids[1..], "clear", false, "").await.unwrap();
    assert!(rows_of(&s).await.is_empty());
    assert!(s.out.join("Set/n1.bin").exists() && s.out.join("Set/n2.bin").exists());
    s.end().await;
}

#[tokio::test]
async fn pause_all_and_resume_all_leave_a_file_alone_that_was_paused_by_itself() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[], "").await.gid;
    s.links.pause_files(&gid, &[2], true).await.unwrap();
    s.links.pause_all().await.unwrap();
    s.rpc.call("aria2.pauseAll", vec![]).await.unwrap();
    states(&s, &gid, &[(1, "paused"), (2, "paused"), (3, "paused")]).await;
    // While it still stops, a resume would end it as failed.
    until("it has stopped", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["stopping"] != "true")).await;
    s.links.resume_all().await.unwrap();
    swarm.seed.allow.send_replace(ALL);
    states(&s, &gid, &[(1, "complete"), (2, "paused"), (3, "complete")]).await;
    s.end().await;
}

/// Hands each request on to the engine; the answer to the first call of `method` is lost.
async fn losing(engine: String, method: &'static str) -> (u16, Arc<AtomicU64>) {
    holding(engine, method, None).await
}

/// The same, or that answer comes when `held` is told.
async fn holding(engine: String, method: &'static str, held: Option<Arc<tokio::sync::Notify>>) -> (u16, Arc<AtomicU64>) {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let (port, adds) = (listener.local_addr().unwrap().port(), Arc::new(AtomicU64::new(0)));
    let counted = Arc::clone(&adds);
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let (engine, adds, held) = (engine.clone(), Arc::clone(&counted), held.clone());
            tokio::spawn(async move {
                let (mut request, mut part) = (Vec::new(), vec![0u8; 16 * KIB]);
                let body = loop {
                    match stream.read(&mut part).await {
                        Ok(n) if n > 0 => request.extend_from_slice(&part[..n]),
                        _ => return,
                    }
                    let Some(end) = request.windows(4).position(|w| w == b"\r\n\r\n") else { continue };
                    let head = String::from_utf8_lossy(&request[..end]).to_ascii_lowercase();
                    let length = head.split_once("content-length:").and_then(|(_, r)| r.lines().next()?.trim().parse().ok()).unwrap_or(0);
                    if request.len() >= end + 4 + length {
                        break request[end + 4..].to_vec();
                    }
                };
                let is_add = String::from_utf8_lossy(&body).contains(method);
                let answer = reqwest::Client::builder().no_proxy().build().unwrap().post(&engine).header("Content-Type", "application/json").body(body).send().await.unwrap();
                let (status, answer) = (answer.status().as_u16(), answer.bytes().await.unwrap());
                if is_add && adds.fetch_add(1, SeqCst) == 0 {
                    let Some(held) = held else { return };
                    held.notified().await;
                }
                let _ = stream.write_all(format!("HTTP/1.1 {status} X\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n", answer.len()).as_bytes()).await;
                let _ = stream.write_all(&answer).await;
            });
        }
    });
    (port, adds)
}

#[tokio::test]
async fn an_add_whose_answer_was_lost_is_asked_again_and_is_one_download() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let (port, adds) = losing(s.rpc.url().to_string(), "pathweft.addTorrent").await;
    let (links, other) = test_links(RpcClient::new(port, "s").unwrap());
    let added = give_by(&links, &swarm, &[1, 2], Some(s.out.clone())).await;
    assert!(added.errors.is_empty(), "{added:?}");
    assert_eq!((adds.load(SeqCst), added.torrents[0].present.clone()), (2, Some(vec![1, 2])));
    let rows = rows_of(&s).await;
    assert_eq!((rows.len(), &rows[0]["gid"]), (1, &json!(added.torrents[0].gid)));
    assert_eq!(links.store().torrents[0].own, [1, 2].into());
    std::fs::remove_dir_all(other).unwrap();
    s.end().await;
}

#[tokio::test]
async fn an_add_that_meets_an_end_is_sent_once_more_and_no_further() {
    for ends in [1, 9] {
        let sent = Arc::new(AtomicU64::new(0));
        let counted = Arc::clone(&sent);
        let rpc = mock_rpc(move |method, _| match method {
            "pathweft.addTorrent" if counted.fetch_add(1, SeqCst) < ends => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID 00ab is just finished" } }),
            "pathweft.addTorrent" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": "00cd", "joined": false, "added": [1], "present": [] } }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
        })
        .await;
        let (links, dir) = test_links(rpc);
        let added = give_by(&links, &set_of(2, LENGTH, 0).await, &[1], Some(dir.join("out"))).await;
        assert_eq!((sent.load(SeqCst), added.errors.len(), added.gids.len()), if ends == 1 { (2, 0, 1) } else { (2, 1, 0) }, "{added:?}");
        assert_eq!(links.store().torrents.len(), added.gids.len(), "nothing is kept of one that was refused");
        std::fs::remove_dir_all(dir).unwrap();
    }
}

#[tokio::test]
async fn what_nobody_chose_goes_into_the_services_folder_and_leaves_with_the_download() {
    // Each piece has the end of one file and the start of the next.
    let length = BLOCK + 1000;
    let (dir, swarm) = (Scratch::new(), set_of(3, length, ALL).await);
    swarm.seed.have.send_replace(vec![1]);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    let part = dir.0.join(PARTS).join(format!("{}.part", swarm.hash));
    until("a piece brought some of its neighbour", async || part.exists().then_some(())).await;
    assert!(!s.out.join("Set/n2.bin").exists());
    // One of a download that failed and was cleared long ago.
    let stray = dir.0.join(PARTS).join(format!("{}.part", "ab".repeat(20)));
    std::fs::write(&stray, b"x").unwrap();
    s.links.drop_parts().await;
    assert!(part.exists() && !stray.exists());
    s.links.let_go_files(&gid, &[1], true).await.unwrap();
    until("nothing of it is left", async || (!part.exists()).then_some(())).await;
    s.end().await;
}

/// A folder stands where its first file goes, so it fails.
async fn failing(s: &Service, swarm: &Swarm, files: &[usize]) -> String {
    std::fs::create_dir_all(s.out.join("Set/n1.bin")).unwrap();
    let gid = give(s, swarm, files, "").await.gid;
    until("it fails", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["status"] == "error")).await;
    std::fs::remove_dir(s.out.join("Set/n1.bin")).unwrap();
    gid
}

#[tokio::test]
async fn the_part_file_of_a_failed_download_goes_with_its_row() {
    let length = BLOCK + 1000;
    let (dir, swarm) = (Scratch::new(), set_of(3, length, ALL).await);
    let s = start(&dir).await;
    let gid = failing(&s, &swarm, &[1]).await;
    let part = dir.0.join(PARTS).join(format!("{}.part", swarm.hash));
    std::fs::create_dir_all(part.parent().unwrap()).unwrap();
    std::fs::write(&part, b"what was there when it failed").unwrap();
    s.links.drop_parts().await;
    assert!(part.exists(), "it may be started again");
    s.rpc.remove_download_result(&gid).await.unwrap();
    until("it is gone", async || (!part.exists()).then_some(())).await;
    s.end().await;
}

#[tokio::test]
async fn another_add_of_an_ended_torrent_goes_on_with_its_row() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, ALL).await);
    let s = start(&dir).await;
    let old = failing(&s, &swarm, &[1]).await;
    // One that failed gets the new file and is tried again.
    let second = give(&s, &swarm, &[3], "").await;
    assert_eq!((second.joined, second.replaced.as_ref(), second.added.clone()), (true, Some(&old), Some(vec![3])));
    until("one row is left", async || (rows_of(&s).await.len() == 1).then_some(())).await;
    states(&s, &second.gid, &[(1, "complete"), (3, "complete")]).await;
    s.ended("complete", 1).await;
    // All of it is there: the same once more changes nothing, also not as a magnet.
    let again = give(&s, &swarm, &[1, 3], "").await;
    assert_eq!((again.gid.as_str(), again.added, again.present, again.replaced), (second.gid.as_str(), Some(vec![]), Some(vec![1, 3]), None));
    let by_magnet = give_magnet(&s, &format!("{}&so=2", swarm.magnet), &[], "").await;
    assert_eq!((by_magnet.gid.as_str(), by_magnet.added, by_magnet.present), (second.gid.as_str(), Some(vec![]), Some(vec![3])));
    assert_eq!(rows_of(&s).await.len(), 1);
    // A finished one gets another file.
    let third = give(&s, &swarm, &[2], "").await;
    assert_eq!(third.added, Some(vec![2]));
    until("one row is left again", async || (rows_of(&s).await.len() == 1).then_some(())).await;
    states(&s, &third.gid, &[(1, "complete"), (2, "complete"), (3, "complete")]).await;
    for n in 1..=3 {
        assert!(std::fs::read(s.out.join(format!("Set/n{n}.bin"))).unwrap() == bytes_of(&swarm, n, LENGTH), "{n}");
    }
    s.end().await;
}

#[tokio::test]
async fn resume_of_one_file_of_a_failed_torrent_fetches_it() {
    let (dir, swarm) = (Scratch::new(), set_of(2, LENGTH, ALL).await);
    let s = start(&dir).await;
    let old = failing(&s, &swarm, &[1]).await;
    let first = format!("{old}#1");
    let answer = s.links.file_change(std::slice::from_ref(&first), "resume", false, "").await.unwrap();
    assert_eq!((&answer["changed"], &answer["errors"]), (&json!([first]), &json!({})));
    let new = answer["moved"][&old].as_str().unwrap_or_else(|| panic!("{answer}"));
    states(&s, new, &[(1, "complete")]).await;
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    s.end().await;
}

async fn give_magnet(s: &Service, magnet: &str, files: &[usize], folder: &str) -> crate::links::Joined {
    let mut f = crate::resolver::Found::default();
    (f.kind, f.url) = (crate::resolver::Kind::Magnet, magnet.to_string());
    let files = if files.is_empty() { HashMap::new() } else { HashMap::from([(0, files.to_vec())]) };
    let mut added = s.links.add(vec![(0, Some(f))], Plan { dir: Some(s.out.join(folder)), start: "now".into(), files, ..Default::default() }).await;
    assert!(added.errors.is_empty() && added.torrents.len() == 1, "{added:?}");
    added.torrents.remove(0)
}

#[tokio::test]
async fn magnets_without_names_keep_their_folders_and_their_picks() {
    // With nothing allowed the peer does not even give the description.
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let first = give_magnet(&s, &format!("{}&so=0", swarm.magnet), &[], "a").await;
    // What he picked counts, not what the magnet names.
    let second = give_magnet(&s, &format!("{}&so=0", swarm.magnet), &[2], "b").await;
    let third = give_magnet(&s, &swarm.magnet, &[1], "c").await;
    assert!(second.joined && third.joined && second.gid == first.gid);
    s.end().await;

    let s = start(&dir).await;
    assert_eq!(s.links.store().torrents.iter().map(|t| t.own.clone()).collect::<Vec<_>>(), [[1, 2].into()]);
    swarm.seed.have.send_replace(Vec::new());
    swarm.seed.allow.send_replace(ALL);
    let gid = until("the folders are taken over", async || s.links.store().torrents.iter().find(|t| t.requests.is_empty()).map(|t| t.gid.clone())).await;
    swarm.seed.have.send_replace((0..6).collect());
    states(&s, &gid, &[(1, "complete"), (2, "complete")]).await;
    let copy = s.out.join("c/Set/n1.bin");
    until("the third folder has its copy", async || copy.exists().then_some(())).await;
    for (place, n) in [("a/Set/n1.bin", 1), ("b/Set/n2.bin", 2), ("c/Set/n1.bin", 1)] {
        assert!(std::fs::read(s.out.join(place)).unwrap() == bytes_of(&swarm, n, LENGTH), "{place}");
    }
    assert!(!s.out.join("a/Set/n2.bin").exists() && !s.out.join("b/Set/n1.bin").exists());
    assert!(s.links.torrent_files(&gid).await.unwrap().iter().all(|f| f.own));
    s.end().await;
}

#[tokio::test]
async fn a_copy_never_touches_another_file_and_its_real_place_is_told() {
    let (dir, swarm) = (Scratch::new(), set_of(1, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    let asked = |folder: &str| s.out.join(folder).join("n1.bin");
    // The same length, but another file.
    let (others, beside) = (vec![7u8; LENGTH], asked("b").with_file_name("n1.bin.pathweft-copy"));
    std::fs::create_dir_all(s.out.join("b")).unwrap();
    std::fs::write(asked("b"), &others).unwrap();
    std::fs::write(&beside, b"not ours").unwrap();
    let want = |folder: &str, own: bool| Want { index: 1, place: Some(asked(folder)), own };
    s.links.want_files(&gid, &[want("b", false), want("c", false), want("d", false), want("d", true)]).await.unwrap();
    assert!(s.links.copies_of(&gid, 1).iter().all(|c| !c.done && c.path.is_none()));
    // Nobody wants c any more; d is the owner's too.
    s.links.withdraw_place(&gid, 1, &asked("c")).unwrap();
    s.links.withdraw_place(&gid, 1, &asked("d")).unwrap();
    swarm.seed.allow.send_replace(ALL);
    until("both copies are made", async || Some(s.links.copies_of(&gid, 1)).filter(|c| c.len() == 2 && c.iter().all(|c| c.done))).await;
    // One that was withdrawn while it was being written gets no name.
    let file = s.links.torrent_files(&gid).await.unwrap().remove(0);
    let (links, late, id) = (Arc::clone(&s.links), Copy::new(1, asked("c"), &file, false), gid.clone());
    let unfinished = s.out.join("late");
    tokio::task::spawn_blocking(move || links.make_copy(&id, &late, &unfinished)).await.unwrap().unwrap();
    assert!(!asked("c").exists() && !s.out.join("late").exists());
    s.end().await;

    let s = start(&dir).await;
    let told: Vec<_> = s.links.copies_of(&gid, 1).into_iter().map(|c| (c.asked, c.path.unwrap(), c.done, c.error)).collect();
    let real = dir.out().join("b").join("n1 (2).bin");
    let d = dir.out().join("d").join("n1.bin");
    assert_eq!(told, [(dir.out().join("b").join("n1.bin"), real.clone(), true, None), (d.clone(), d.clone(), true, None)]);
    assert!(std::fs::read(dir.out().join("b/n1.bin")).unwrap() == others && std::fs::read(&beside).unwrap() == b"not ours");
    assert!([real, d].iter().all(|p| std::fs::read(p).unwrap() == swarm.seed.data));
    s.end().await;
}

#[tokio::test]
async fn the_reader_of_finished_files_stops_without_an_engine() {
    let (links, dir) = test_links(RpcClient::new(crate::pick_free_loopback_port().unwrap(), "s").unwrap());
    let (stop, stopped) = watch::channel(false);
    let reader = tokio::spawn(Arc::clone(&links).torrent_loop(Links::engine_events(), stopped));
    tokio::time::sleep(Duration::from_millis(1500)).await;
    stop.send(true).unwrap();
    tokio::time::timeout(Duration::from_secs(5), reader).await.expect("it still waits for the engine").unwrap();
    std::fs::remove_dir_all(dir).unwrap();
}

/// An engine with one running torrent of two files; `more` changes its first file.
fn running(place: &Path, more: Value, settled: bool) -> Value {
    let file = |n: usize, path: PathBuf| json!({ "index": n, "name": format!("n{n}.bin"), "path": path, "length": 8, "completedLength": 0, "paused": false });
    let mut first = file(1, place.into());
    more.as_object().unwrap().iter().for_each(|(k, v)| first[k] = v.clone());
    let second = place.with_file_name("n2.bin");
    let own: Vec<Value> = [(1, place), (2, &second)].into_iter().filter_map(|(n, p)| claim_of(n, p)).collect();
    json!({ "gid": "00ab", "status": "active", "infoHash": "ab".repeat(20), "pathweftClaimed": own, "bittorrent": { "info": { "name": "Set" } }, "pathweftFiles": { "count": 2, "settled": settled, "selected": [first, file(2, second.clone())] } })
}

fn answer(result: Value) -> Value {
    json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
}

/// The engine has a write of the file left when it takes the change, and does it a moment later.
#[tokio::test]
async fn a_file_is_deleted_only_after_the_last_write_of_it() {
    let scratch = Scratch::new();
    let place = scratch.0.join("n1.bin");
    std::fs::write(&place, b"old").unwrap();
    let (file, changed, looks) = (place.clone(), AtomicBool::new(false), AtomicU64::new(0));
    let rpc = mock_rpc(move |method, _| match method {
        "aria2.tellStatus" => {
            let mut settled = true;
            if changed.load(SeqCst) {
                settled = looks.fetch_add(1, SeqCst) >= 3;
                if !settled {
                    std::fs::write(&file, b"late").unwrap();
                }
            }
            let mut d = running(&file, json!({}), settled);
            if changed.load(SeqCst) {
                d["pathweftFiles"]["selected"].as_array_mut().unwrap().remove(0);
            }
            answer(d)
        }
        "aria2.changeOption" => {
            changed.store(true, SeqCst);
            answer(json!("OK"))
        }
        "aria2.getOption" => answer(json!({})),
        "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => answer(json!([])),
        _ => answer(json!("OK")),
    })
    .await;
    let (links, dir) = test_links(rpc);
    links.let_go_files("00ab", &[1], true).await.unwrap();
    assert!(!place.exists());
    std::fs::remove_dir_all(dir).unwrap();
}

#[tokio::test]
async fn resume_of_a_failed_file_starts_its_running_torrent_over() {
    let asked = Arc::new(Mutex::new(Vec::new()));
    let (log, paused) = (Arc::clone(&asked), AtomicBool::new(false));
    let rpc = mock_rpc(move |method, _| {
        if matches!(method, "aria2.pause" | "aria2.unpause") {
            paused.store(method == "aria2.pause", SeqCst);
            log.lock().unwrap().push(method.to_string());
        }
        match method {
            "aria2.tellStatus" => {
                // Its bytes came with the pieces of the other file, but it could not be written.
                let mut d = running(Path::new("C:/none/n1.bin"), json!({ "completedLength": 8, "delivered": false, "error": "Access is denied" }), true);
                if paused.load(SeqCst) {
                    d["status"] = json!("paused");
                }
                answer(d)
            }
            "aria2.getOption" => answer(json!({})),
            _ => answer(json!("OK")),
        }
    })
    .await;
    let (links, dir) = test_links(rpc);
    assert_eq!(links.torrent_files("00ab").await.unwrap()[0].state, "error");
    links.pause_files("00ab", &[1], false).await.unwrap();
    assert_eq!(*asked.lock().unwrap(), ["aria2.pause", "aria2.unpause"]);
    std::fs::remove_dir_all(dir).unwrap();
}

#[tokio::test]
async fn an_ended_torrent_gets_another_file_and_a_removed_one_comes_back() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, ALL).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    s.ended("complete", 1).await;
    s.links.let_go_files(&gid, &[2], true).await.unwrap();
    assert!(!s.out.join("Set/n2.bin").exists() && s.links.torrent_files(&gid).await.unwrap().len() == 1);
    // Again on the row that was removed says which file is meant.
    let again = s.links.again(&format!("{gid}#2")).await.unwrap();
    assert_eq!((again.index, again.text.contains(&swarm.hash)), (Some(2), true));
    let place = |index: usize| Want { index, place: Some(s.out.join(format!("Set/n{index}.bin"))), own: true };
    let wanted = s.links.want_files(&gid, &[place(1), place(2), place(3)]).await.unwrap();
    assert_eq!((wanted.added, wanted.present), (vec![2, 3], vec![1]));
    states(&s, &wanted.gid, &[(1, "complete"), (2, "complete"), (3, "complete")]).await;
    for n in 1..=3 {
        assert!(std::fs::read(s.out.join(format!("Set/n{n}.bin"))).unwrap() == bytes_of(&swarm, n, LENGTH), "{n}");
    }
    assert_eq!(rows_of(&s).await.len(), 1);
    s.end().await;
}

#[tokio::test]
async fn each_file_goes_into_the_folder_of_its_own_type() {
    let (dir, length) = (Scratch::new(), LENGTH);
    let files = format!("5:filesld6:lengthi{length}e4:pathl5:a.mkveed6:lengthi{length}e4:pathl5:b.txteee4:name3:Set");
    let swarm = swarm_with(&files, "", 2 * length, BLOCK, Duration::from_millis(1), ALL).await;
    let s = start(&dir).await;
    {
        let shared = &s.links.settings;
        let mut settings = shared.write().unwrap();
        settings.folders.enabled = true;
        settings.folders.rules = vec![FolderRule { name: "Films".into(), types: vec!["mkv".into()], dir: "Films".into() }];
    }
    let added = give_by(&s.links, &swarm, &[], None).await;
    assert!(added.errors.is_empty(), "{added:?}");
    s.ended("complete", 1).await;
    let mut places: Vec<PathBuf> = s.links.torrent_files(&added.gids[0]).await.unwrap().into_iter().map(|f| f.place).collect();
    places.sort();
    assert!(places.iter().all(|p| p.exists()), "{places:?}");
    assert!(places.iter().any(|p| p.starts_with(s.out.join("Films")) && p.ends_with("a.mkv")) && places.iter().any(|p| !p.starts_with(s.out.join("Films")) && p.ends_with("b.txt")), "{places:?}");
    s.end().await;
}
