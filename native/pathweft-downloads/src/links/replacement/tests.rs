use super::*;

fn store() -> Store {
    serde_json::from_value(json!({ "downloads": { "old": { "source": { "kind": "direct", "url": "https://a.example/f" }, "note": "a.example" } } })).unwrap()
}

#[test]
fn a_replaced_row_stays_marked_until_the_engine_let_go_of_it() {
    let mut s = store();
    let make = |h: Handed| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::new(), Next::Restart);
    s.replace_handed("old", make).unwrap();
    assert!(s.replaced.contains("old") && !s.downloads.contains_key("old") && s.jobs.len() == 1);
    // Also over a restart: Resume all must not start it a second time.
    let s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
    assert!(s.replaced.contains("old"));
}

#[test]
fn a_row_moves_with_what_came_to_it_meanwhile() {
    let mut s = store();
    s.moving.insert("old".into(), Moving { to: "new".into(), since: 5, row: None });
    // What was written down before the add is there after a crash.
    let mut s: Store = serde_json::from_value(serde_json::to_value(&s).unwrap()).unwrap();
    assert_eq!((s.moving["old"].to.as_str(), s.moving["old"].since), ("new", 5));
    s.downloads.get_mut("old").unwrap().size = 7;
    assert!(s.commit_move("old", "new") && !s.commit_move("old", "new"));
    assert_eq!((s.downloads["new"].size, s.downloads["new"].note.as_str()), (7, "a.example, fresh link"));
    assert!(!s.downloads.contains_key("old") && s.replaced.contains("old") && s.moving.is_empty());
    assert_eq!(s.moved["old"].0, "new");
    // An older list is led to the newest id.
    s.note_moved("new", "newer");
    assert_eq!((s.moved["old"].0.as_str(), s.moved["new"].0.as_str()), ("newer", "newer"));
}

#[test]
fn chosen_ids_are_the_engines_kind_and_below_its_own() {
    let id = engine_id();
    assert!(id.len() == 16 && u64::from_str_radix(&id, 16).is_ok_and(|n| (1 << 40..1 << 50).contains(&n)) && id != engine_id());
    assert!((1u64 << 50) < now() << 20);
    assert!(not_there("RPC aria2.tellStatus error: GID 00ab is not found") && !not_there("Internal error"));
}

#[test]
fn recent_moved_drops_old_entries_but_keeps_open_moving_intents() {
    let mut s = Store::default();
    s.moved.insert("old".into(), ("gone".into(), 100));
    s.moved.insert("fresh".into(), ("cur".into(), 150));
    s.moving.insert("inflight".into(), Moving { to: "next".into(), since: 1, row: None });
    let m = s.recent_moved(100 + RECENT);
    assert!(!m.contains_key("old"));
    assert_eq!(m.get("fresh").and_then(Value::as_str), Some("cur"));
    assert_eq!(m.get("inflight").and_then(Value::as_str), Some("next"));
}

/// The body of one whole request, however many pieces it comes in. None when it ends early or is longer than any test sends.
async fn request_body(stream: &mut tokio::net::TcpStream) -> Option<Vec<u8>> {
    use tokio::io::AsyncReadExt;
    const MOST: usize = 1 << 20;
    let (mut got, mut piece) = (Vec::new(), [0u8; 8192]);
    while got.len() <= MOST {
        if let Some(start) = got.windows(4).position(|w| w == b"\r\n\r\n").map(|at| at + 4) {
            let head = String::from_utf8_lossy(&got[..start]);
            let stated = head.lines().filter_map(|line| line.split_once(':')).find(|(name, _)| name.eq_ignore_ascii_case("content-length"));
            let end = start + stated.map_or(Some(0), |(_, length)| length.trim().parse().ok()).filter(|length| *length <= MOST)?;
            if got.len() >= end {
                return Some(got[start..end].to_vec());
            }
        }
        match stream.read(&mut piece).await {
            Ok(n) if n > 0 => got.extend(&piece[..n]),
            _ => return None,
        }
    }
    None
}

/// An engine that answers with what `handler` gives, and its port.
async fn mock_server(handler: impl Fn(&str, &Value) -> Value + Send + Sync + 'static) -> u16 {
    use tokio::io::AsyncWriteExt;
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = listener.local_addr().unwrap().port();
    let handler = Arc::new(handler);
    tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let handler = Arc::clone(&handler);
            tokio::spawn(async move {
                let Some(body) = request_body(&mut stream).await else { return };
                let v: Value = serde_json::from_slice(&body).unwrap_or_default();
                // A handler may wait. On a thread of the runtime it would hold up the next connection too (#846).
                let reply = tokio::task::spawn_blocking(move || handler(v["method"].as_str().unwrap_or(""), &v["params"])).await.unwrap();
                let payload = serde_json::to_string(&reply).unwrap();
                let resp = format!(
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                    payload.len(),
                    payload
                );
                let _ = stream.write_all(resp.as_bytes()).await;
            });
        }
    });
    port
}

pub(in crate::links) async fn mock_rpc(handler: impl Fn(&str, &Value) -> Value + Send + Sync + 'static) -> RpcClient {
    let _ = rustls::crypto::ring::default_provider().install_default();
    RpcClient::new(mock_server(handler).await, "s").unwrap()
}

/// #846: cut in the headers, between them and the body, and in the body.
#[tokio::test]
async fn the_simulated_engine_waits_for_the_whole_request() {
    use tokio::io::{AsyncReadExt, AsyncWriteExt};
    let port = mock_server(|method, params| json!({ "method": method, "params": params })).await;
    let body = json!({ "method": "aria2.tellStatus", "params": ["s", "b"] }).to_string();
    let head = format!("POST /jsonrpc HTTP/1.1\r\nContent-Length: {}\r\n\r\n", body.len());
    let request = format!("{head}{body}");
    for cut in [10, head.len(), head.len() + 5] {
        let mut stream = tokio::net::TcpStream::connect(("127.0.0.1", port)).await.unwrap();
        let mut answer = String::new();
        stream.write_all(&request.as_bytes()[..cut]).await.unwrap();
        let early = tokio::time::timeout(std::time::Duration::from_millis(50), stream.read_to_string(&mut answer)).await;
        assert!(early.is_err(), "answered after {cut} bytes");
        stream.write_all(&request.as_bytes()[cut..]).await.unwrap();
        stream.read_to_string(&mut answer).await.unwrap();
        assert_eq!(answer.split_once("\r\n\r\n").unwrap().1, body, "cut after {cut} bytes");
    }
}

pub(in crate::links) fn test_links(rpc: RpcClient) -> (Arc<Links>, std::path::PathBuf) {
    let dir = std::env::temp_dir().join(format!("pathweft-repl-{}", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::create_dir_all(&dir).unwrap();
    let clients = Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap()));
    let settings = Arc::new(std::sync::RwLock::new(crate::settings::Settings::default()));
    (Links::new(rpc, clients, settings, Default::default(), &dir, Default::default()).unwrap(), dir)
}

#[tokio::test]
async fn a_late_module_after_a_finished_move_adds_nothing() {
    let added = Arc::new(std::sync::atomic::AtomicUsize::new(0));
    let added_c = Arc::clone(&added);
    let rpc = mock_rpc(move |method, _| {
        if method == "aria2.addUri" {
            added_c.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
        }
        json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID old is not found" } })
    }).await;
    let (links, dir) = test_links(rpc);
    let res = links.replace_if_failed("old", &["https://a.example/f".into()], &Map::new()).await;
    assert!(matches!(res, Err(CallError::Rejected(_))));
    assert_eq!(added.load(std::sync::atomic::Ordering::SeqCst), 0);
    assert!(links.again.lock().unwrap().is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_move_whose_download_finished_before_a_stop_is_closed_and_not_undone() {
    let rpc = mock_rpc(|method, _| match method {
        "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID is not found" } }),
        "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
        _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
    }).await;
    let (links, dir) = test_links(rpc);
    assert!(links.keep_finish(&json!({ "gid": "new", "status": "complete", "totalLength": "5", "files": [{ "path": "D:/Out/f" }] })));
    let sub = links.programs.with_file("old");
    *links.store() = Store { moving: BTreeMap::from([("old".into(), Moving { to: "new".into(), since: 1, row: None })]), ..store() };
    links.settle_moving().await;
    let s = links.store();
    assert!(s.moving.is_empty() && s.downloads.contains_key("new") && !s.downloads.contains_key("old"));
    drop(s);
    assert_eq!(links.program_status(&sub).await.map(|v| v["submission"]["state"].clone()), Ok(json!("complete")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_page_that_came_before_the_move_was_closed_goes_on_with_the_next_mirror() {
    let rpc = mock_rpc(|method, _| match method {
        "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": "new", "status": "complete", "completedLength": "5", "totalLength": "5", "files": [{ "path": "D:/nowhere/f" }] } }),
        // Taken away only later: what is saved must be enough without that.
        "aria2.removeDownloadResult" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "Busy" } }),
        _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} }),
    }).await;
    let (links, dir) = test_links(rpc);
    links.programs.with_file("old");
    *links.store() = serde_json::from_value(json!({ "moving": { "old": { "to": "new", "since": 1 } }, "downloads": { "old": {
        "source": { "kind": "direct", "url": "https://a.example/f" }, "size": 100, "refreshed": true,
        "mirrors": { "at": 0, "list": [{ "source": { "kind": "direct", "url": "https://a.example/f" } }, { "source": { "kind": "direct", "url": "https://b.example/f" } }] }
    } } })).unwrap();
    links.finish_move("old", "new").await;
    let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert!(saved.moving.is_empty() && saved.downloads.is_empty() && saved.replaced.contains("old") && saved.replaced.contains("new"));
    let j = &saved.jobs[0];
    assert!(j.step == super::super::Step::Waiting && matches!(&j.work, super::super::Work::File { source: super::super::Source::Direct { url, .. } } if url == "https://b.example/f"));
    assert_eq!((links.programs.file_id(), links.finished.has("new")), (j.id.clone(), Ok(false)));
    assert!(["old", "new"].iter().all(|g| links.store().moved[*g].0 == j.id));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn an_open_move_owns_both_rows_and_starts_over_when_neither_is_left() {
    use std::sync::atomic::{AtomicU8, Ordering::SeqCst};
    // 0: the add works and the engine's list cannot be saved; 1: neither row is there any more, as after a stop.
    let phase = Arc::new(AtomicU8::new(0));
    let now_in = Arc::clone(&phase);
    let row = |gid: &str, status: &str| json!({ "gid": gid, "status": status, "completedLength": "7", "totalLength": "100", "files": [{ "path": "D:/nowhere/f", "uris": [{ "uri": "https://a.example/f" }] }] });
    let told = row;
    let rpc = mock_rpc(move |method, params| {
        let refused = |m: &str| json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": m } });
        match method {
            "aria2.tellStatus" if now_in.load(SeqCst) == 1 => refused("GID is not found"),
            "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": told(params[1].as_str().unwrap(), if params[1] == "old" { "error" } else { "active" }) }),
            "aria2.saveSession" if now_in.load(SeqCst) == 0 => refused("disk full"),
            "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] }),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": {} }),
        }
    }).await;
    let (links, dir) = test_links(rpc);
    links.programs.with_file("old");
    let to = links.move_in_engine("old", &row("old", "error"), &["https://a.example/f".into()], &Map::new()).await.unwrap();
    assert!(links.reserve_replacement("old").is_none() && links.reserve_replacement(&to).is_none(), "no second move of either");
    assert!(links.owned.read().unwrap().contains(&to));
    // Another submission's address for the same file, given while the new row runs.
    let more = ["https://a.example/f", "https://b.example/f"].map(|u| super::super::mirrors::Mirror::new(Source::Direct { url: u.into(), referer: None, cookie: None }, None));
    let key = path_key(Path::new("D:/nowhere"), "f");
    assert_eq!(links.join(&[row(&to, "active")], &key, Some((100, None)), more.into(), None).await.as_deref(), Some("old"));
    // Hours later the old row is gone from the engine's lists: it still owns the new one (#499).
    links.store().downloads.get_mut("old").unwrap().at = 1;
    links.forget_gone().await;
    assert!(links.store().downloads.contains_key("old"));
    phase.store(1, SeqCst);
    links.store().moving.get_mut("old").unwrap().since = 1;
    // While that cannot be written down it stays open, and no round is started for it (#498).
    super::super::hand_over_tests::list_cannot_be_written(&dir, true);
    links.wake.notify_one();
    links.wake.notified().await;
    links.settle_moving().await;
    assert!(links.store().moving.contains_key("old") && links.store().jobs.is_empty());
    assert!(tokio::time::timeout(std::time::Duration::from_millis(50), links.wake.notified()).await.is_err());
    super::super::hand_over_tests::list_cannot_be_written(&dir, false);
    links.settle_moving().await;
    let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert!(saved.moving.is_empty() && saved.downloads.is_empty() && saved.jobs.len() == 1);
    assert!(saved.jobs[0].mirrors.several() && saved.jobs[0].name == "f" && saved.jobs[0].step == super::super::Step::Waiting);
    assert_eq!(links.programs.file_id(), saved.jobs[0].id);
    assert_eq!(links.store().moved[&to].0, saved.jobs[0].id);
    let _ = std::fs::remove_dir_all(&dir);
}

/// #494, #497: the record needs no further answer of the engine, and holds nothing that lets somebody in.
#[tokio::test]
async fn what_it_takes_to_start_again_is_always_there_and_holds_no_secret() {
    let adds = Arc::new(std::sync::Mutex::new(Vec::new()));
    let seen = Arc::clone(&adds);
    let rpc = mock_rpc(move |method, params| {
        if method == "aria2.addUri" {
            seen.lock().unwrap().push(params[2].clone());
        }
        // Whatever else is asked is not answered.
        json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 99, "message": "The answer was lost" } })
    }).await;
    let (links, dir) = test_links(rpc);
    let d = json!({ "gid": "x", "status": "error", "dir": "D:/nowhere", "totalLength": "9", "files": [{ "path": "" }] });
    let o = Map::from_iter([("header".to_string(), json!("X-Mine: 1\nCookie: s=secret-1\nAuthorization: Basic secret-2")), ("http-passwd".to_string(), json!("secret-3"))]);
    links.store().downloads.insert("old".into(), Handed::plain(Source::Host { host: "a".into(), page: "https://a.example/page".into(), key: None }, String::new(), (9, None)));
    let uris = ["https://cdn.example/f?token=secret-4".to_string()];
    assert!(links.move_in_engine("old", &d, &uris, &o).await.is_err());
    assert!(links.move_in_engine("own", &d, &["https://a.example/f".into()], &o).await.is_err());
    assert!(adds.lock().unwrap().iter().all(|a| super::super::engine::lines(Some(a["header"].clone())).len() == 3 && a.get(super::super::in_memory::KEPT).is_none()));
    let text = std::fs::read_to_string(dir.join("links.json")).unwrap();
    let saved: Store = serde_json::from_str(&text).unwrap();
    assert!(["old", "own"].iter().all(|g| saved.moving[*g].row.is_some()) && !text.contains("secret") && text.contains("X-Mine"));
    // Without a name it is one again whose answer gives it; what was not written is there until the next start.
    let open = links.store().moving.clone();
    assert!(open.iter().all(|(g, m)| links.starts_over(g, m)));
    let text = std::fs::read_to_string(dir.join("links.json")).unwrap();
    assert!(!text.contains("secret") && links.store().jobs.len() == 2);
    assert!(links.store().jobs.iter().all(|j| j.unnamed && super::super::in_memory::whole(j.options.clone())["header"].as_array().unwrap().len() == 3));
    // A torrent, and a plain link with a sign-in, have none.
    assert!(links.row_of("t", &json!({ "infoHash": "00" }), &uris, &o).is_none());
    assert!(links.row_of("t", &d, &["https://me:pw@a.example/f".into()], &o).is_none());
    let _ = std::fs::remove_dir_all(&dir);
}

/// #501: the sign-in kept for a site is not the link's own, so the download is not lost with it, and nothing of it is written down.
#[tokio::test]
async fn a_link_signed_in_for_a_site_is_added_again_when_neither_row_is_left() {
    use std::sync::atomic::{AtomicU8, Ordering::SeqCst};
    // 0: the add works and the engine's list cannot be saved; 1: after a stop neither row is there; 2: the second add is.
    let phase = Arc::new(AtomicU8::new(0));
    let now_in = Arc::clone(&phase);
    let adds = Arc::new(std::sync::Mutex::new(Vec::new()));
    let seen = Arc::clone(&adds);
    let rpc = mock_rpc(move |method, params| {
        let refused = |m: &str| json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": m } });
        let status = if params[1] == "old" { "error" } else { "active" };
        match (method, now_in.load(SeqCst)) {
            ("aria2.addUri", _) => {
                seen.lock().unwrap().push(params[2].clone());
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": params[2]["gid"] })
            }
            ("aria2.tellStatus", 1) => refused("GID is not found"),
            ("aria2.tellStatus", _) => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": params[1], "status": status, "files": [{ "path": "D:/nowhere/f" }] } }),
            ("aria2.saveSession", 0) => refused("disk full"),
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
        }
    }).await;
    let (links, dir) = test_links(rpc);
    let o = Map::from_iter([("http-user", "me-secret"), ("http-passwd", "pw-secret"), ("split", "3"), ("out", "asked-for")].map(|(k, v)| (k.to_string(), json!(v))));
    let to = links.replace_if_failed("old", &["https://a.example/f".into()], &o).await.unwrap();
    assert!(!std::fs::read_to_string(dir.join("links.json")).unwrap().contains("secret"));
    phase.store(1, SeqCst);
    links.store().moving.get_mut("old").unwrap().since = 1;
    links.settle_moving().await;
    links.settle_moving().await;
    phase.store(2, SeqCst);
    links.settle_moving().await;
    let adds = adds.lock().unwrap();
    assert!(adds.len() == 2 && adds[0]["http-user"] == "me-secret" && adds[1].get("http-user").is_none() && adds[1]["split"] == "3" && adds[0]["out"] == "asked-for" && adds[1]["out"] == "f" && adds[1]["dir"] == "D:/nowhere" && adds[1]["gid"] == json!(to));
    let s = links.store();
    assert!(s.moving.is_empty() && s.jobs.is_empty() && s.downloads.is_empty());
    drop(s);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_row_goes_on_under_another_id_when_its_move_is_open_or_the_engine_let_go_of_it() {
    let rpc = mock_rpc(|_, params| match params[1].as_str() {
        Some("closed") => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID closed is not found" } }),
        Some("unread") => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 99, "message": "The answer was lost" } }),
        _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "status": "error" } }),
    }).await;
    let (links, dir) = test_links(rpc);
    links.store().moving.insert("open".into(), Moving { to: "new".into(), since: 1, row: None });
    let on = links.moved_on(["open", "closed", "unread", "there"].map(String::from).into()).await;
    assert_eq!(on, ["open", "closed"].map(String::from).into());
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn a_list_of_an_earlier_version_loses_the_cookie_with_its_next_save() {
    let mut s = store();
    s.replace_handed("old", |h| job_for("job-1".into(), h, 0, Path::new("out"), "f", Map::from_iter([("header".to_string(), json!("Cookie: a=1"))]), Next::Restart)).unwrap();
    s.split_headers();
    s.split_headers();
    assert!(!serde_json::to_string(&s).unwrap().contains("Cookie") && super::super::in_memory::whole(s.jobs[0].options.clone())["header"] == json!(["Cookie: a=1"]));
}

#[tokio::test]
async fn a_failed_save_keeps_the_intent_and_the_marker() {
    let rpc = mock_rpc(|method, _| match method {
        "aria2.removeDownloadResult" => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
        "aria2.saveSession" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "disk full" } }),
        _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": { "gid": "new", "status": "complete", "completedLength": "5", "totalLength": "5", "files": [{ "path": "D:/Out/f" }] } }),
    }).await;
    let (links, dir) = test_links(rpc);
    links.store().moving.insert("old".into(), Moving { to: "new".into(), since: 1, row: None });
    links.finish_move("old", "new").await;
    assert!(links.store().moving.contains_key("old") && !links.store().replaced.contains("old"));
    assert_eq!(links.finished.has("new"), Ok(true), "a finish the engine's list will not tell of any more");
    links.store().replaced.insert("old2".into());
    links.drop_result("old2").await;
    assert!(links.store().replaced.contains("old2"));
    let _ = std::fs::remove_dir_all(&dir);
}

/// #816: a torrent that ended for want of data starts again as the same torrent in the same folder, by Resume and by Resume all.
#[tokio::test]
async fn a_timed_out_torrent_starts_again_by_resume_and_resume_all() {
    const HASH: &str = "00112233445566778899aabbccddeeff00112233";
    // #841: what looks for peers elsewhere than at the torrent's trackers.
    let lookups = ["enable-dht", "enable-dht6", "enable-peer-exchange", "bt-enable-lpd"];
    // #863: the last ones waited for their turn when they ended, so their files are not listed.
    for (all, private, listed) in [(false, false, true), (true, false, true), (false, true, true), (true, true, true), (false, true, false), (true, true, false), (false, false, false)] {
        let added = Arc::new(std::sync::Mutex::new(Vec::new()));
        let log = Arc::clone(&added);
        let rpc = mock_rpc(move |method, params| {
            let mut row = json!({ "gid": "old", "status": "error", "errorCode": "2", "errorMessage": "Download timed out", "dir": "D:/Out", "infoHash": HASH,
                "totalLength": "8", "completedLength": "4", "pathweftTrackers": [["http://t.example/announce"]],
                "files": [{ "index": "1", "path": "D:/Out/Set/1.bin", "length": "8", "completedLength": "4", "selected": "true", "uris": [] }] });
            if private {
                row["pathweftPrivate"] = json!("true");
            }
            if listed {
                row["bittorrent"] = json!({ "announceList": [["http://t.example/announce"]], "info": { "name": "Set" } });
            }
            let result = match method {
                "aria2.tellStatus" if params[1] == "old" => row,
                "aria2.tellStopped" if params[1] == 0 => json!([row]),
                "aria2.tellStopped" | "aria2.tellActive" | "aria2.tellWaiting" => json!([]),
                "aria2.getOption" => json!({ "dir": "D:/Out" }),
                "aria2.getGlobalOption" => json!({ "dir": "D:/Else" }),
                "aria2.addUri" => {
                    log.lock().unwrap().push((params[1][0].clone(), params[2]["dir"].clone(), lookups.map(|name| params[2][name].clone())));
                    params[2]["gid"].clone()
                }
                _ => json!("OK"),
            };
            json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
        }).await;
        let (links, dir) = test_links(rpc);
        if all {
            assert_eq!(links.resume_all().await.unwrap().0, Vec::<String>::new());
        } else {
            assert_ne!(links.resume("old").await.unwrap(), "old");
        }
        let magnet = format!("magnet:?xt=urn:btih:{HASH}{}&tr=http%3A%2F%2Ft.example%2Fannounce{}", if listed { "&dn=Set" } else { "" }, if private { "&x.private=1" } else { "" });
        let set = if private { json!("false") } else { json!(null) };
        assert_eq!(*added.lock().unwrap(), [(json!(magnet), json!("D:/Out"), lookups.map(|_| set.clone()))], "all: {all}, private: {private}, listed: {listed}");
        let _ = std::fs::remove_dir_all(&dir);
    }
}
