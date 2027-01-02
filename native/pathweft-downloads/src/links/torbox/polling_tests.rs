use super::tests::test_job;
use super::super::replacement::tests::{mock_rpc, test_links};
use super::*;
use crate::resolver::web::{Req, Resp, Web};

struct PollReplies {
    main: &'static str,
    queue: &'static str,
    replies: Mutex<(Resp, Resp)>,
    calls: Mutex<Vec<String>>,
    create: Mutex<Option<(&'static str, Resp)>>,
}

#[async_trait::async_trait]
impl Web for PollReplies {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        if req.method == "POST" {
            let (path, response) = self.create.lock().unwrap().take().expect("unexpected or duplicate TorBox create");
            assert_eq!(req.url.strip_prefix("https://api.torbox.app/v1/api/"), Some(path));
            return Ok(response);
        }
        assert_eq!(req.method, "GET");
        self.calls.lock().unwrap().push(req.url.clone());
        let replies = self.replies.lock().unwrap();
        match req.url.strip_prefix("https://api.torbox.app/v1/api/") {
            Some(path) if path.starts_with("torrents/requestdl?") || path.starts_with("webdl/requestdl?") => Ok(replies.0.clone()),
            Some(path) if path == self.main => Ok(replies.0.clone()),
            Some(path) if path == self.queue => Ok(replies.1.clone()),
            _ => panic!("unexpected TorBox request: {}", req.url),
        }
    }
    fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
    fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
    fn cookie_header(&self, _url: &str) -> Option<String> { None }
    fn user_agent(&self, _url: &str) -> String { String::new() }
}

#[tokio::test]
async fn file_link_cooldowns_do_not_use_up_torbox_recovery() {
    for (is_web, item_id, status, body, reason) in [
        (false, "torrent_id", 429, r#"{"success":false,"error":"RATE_LIMIT_EXCEEDED","detail":"Provider cooldown"}"#, "TorBox: Provider cooldown"),
        (true, "web_id", 429, r#"{"success":false,"error":"RATE_LIMIT_EXCEEDED","detail":"Provider cooldown"}"#, "TorBox: Provider cooldown"),
        (false, "torrent_id", 503, "Service unavailable", "TorBox answered HTTP 503"),
        (true, "web_id", 503, "Service unavailable", "TorBox answered HTTP 503"),
        (true, "web_id", 403, r#"{"success":false,"error":"COOLDOWN_LIMIT","detail":"Provider cooldown"}"#, "TorBox: Provider cooldown"),
    ] {
        let refused = Resp { status, headers: vec![("retry-after".into(), "120".into())], body: body.as_bytes().to_vec(), ..Default::default() };
        let added = Arc::new(Mutex::new(Vec::new()));
        let seen = added.clone();
        let (l, dir) = test_links(mock_rpc(move |method, params| {
            if method == "aria2.addUri" { seen.lock().unwrap().push(params.clone()); }
            let result = match method {
                "aria2.addUri" => params[2]["gid"].clone(),
                "aria2.tellStatus" => json!({"gid": params[1], "status":"waiting"}),
                "aria2.tellWaiting" | "aria2.tellActive" | "aria2.tellStopped" => json!([]),
                _ => json!("OK"),
            };
            json!({"jsonrpc":"2.0","id":"pathweft","result":result})
        }).await);
        let web = Arc::new(PollReplies { main: "unexpected", queue: "unexpected", replies: Mutex::new((refused, ok_list(json!([])))), calls: Mutex::default(), create: Mutex::default() });
        l.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
        let section = if is_web { Section::Webdl } else { Section::Torrents };
        let mut job = test_job("job-file", &dir, Work::File { source: Source::TorBox { section, id: 21, file: 7 } }, None, Vec::new());
        job.size = 800;
        job.had = 300;
        l.store().jobs.push(job.clone());
        let submission = l.programs.with_file(&job.id);
        let tick = || async {
            l.admit_tick().await;
            tokio::time::timeout(Duration::from_secs(5), async {
                while !l.on_the_way().is_empty() { tokio::task::yield_now().await; }
            }).await.unwrap();
        };
        for attempt in 1..=10 {
            tick().await;
            let row = l.view(vec![], vec![]).await.unwrap()["jobs"][0].clone();
            assert_eq!((&row["phase"], &row["note"], &row["done"]), (&json!("retry"), &json!(reason), &json!(300)));
            let after = l.store().jobs[0].after;
            assert!(after > now() + 110);
            if attempt == 1 {
                let result = l.program_status(&submission).await.unwrap();
                let visible = &result["submission"]["files"][0];
                assert_eq!((&visible["phase"], &visible["retry_at"], &visible["note"]), (&json!("retry"), &json!(after), &json!(reason)));
            }
            tick().await;
            assert_eq!(web.calls.lock().unwrap().len(), attempt);
            l.store().jobs[0].after = now();
            let due = l.view(vec![], vec![]).await.unwrap()["jobs"][0].clone();
            assert_eq!((&due["phase"], &due["note"], &due["again"]), (&json!("retry"), &json!(reason), &json!(0)));
        }
        l.store().jobs[0].paused = true;
        tick().await;
        assert_eq!(web.calls.lock().unwrap().len(), 10);
        l.store().jobs[0].paused = false;
        web.replies.lock().unwrap().0 = ok_list(json!("https://file.example/same-file"));
        tick().await;
        let calls = web.calls.lock().unwrap().clone();
        assert_eq!(calls.len(), 11);
        assert!(calls.iter().all(|u| u.contains(&format!("&{item_id}=21&file_id=7&"))));
        assert_eq!(added.lock().unwrap()[0][1], json!(["https://file.example/same-file"]));
        let mut denied = job.clone();
        denied.id = "job-denied".into();
        l.store().jobs.push(denied);
        web.replies.lock().unwrap().0 = Resp { status: 403, body: br#"{"success":false,"error":"FORBIDDEN","detail":"Not permitted"}"#.to_vec(), ..Default::default() };
        tick().await;
        assert_eq!(l.store().jobs.iter().find(|j| j.id == "job-denied").unwrap().step, Step::Failed);
        assert!(l.remove("job-denied"));
        tick().await;
        assert_eq!(web.calls.lock().unwrap().len(), 12);
        l.store().jobs.push(job);
        for attempt in 1..=10 {
            web.replies.lock().unwrap().0 = if attempt % 2 == 0 { ok_list(json!("http://")) } else { ok_list(Value::Null) };
            tick().await;
            let mut store = l.store();
            let job = store.jobs.iter_mut().find(|j| j.id == "job-file").unwrap();
            assert_eq!(job.step == Step::Failed, attempt == 10);
            assert_eq!(job.note, "TorBox gave no usable link");
            job.after = now();
        }
        tick().await;
        assert_eq!(web.calls.lock().unwrap().len(), 22);
        assert_eq!(added.lock().unwrap().len(), 1);
        let _ = std::fs::remove_dir_all(&dir);
    }
}

const TORRENT_HASH: &str = "0123456789abcdef0123456789abcdef01234567";
const WEB_URL: &str = "https://share.example/one";

#[tokio::test]
async fn retired_group_recovers_association_without_releasing_any_follower() {
    let (l, dir, web) = new_add(false, ok_list(json!([])), ok_list(json!(null))).await;
    // Any POST from this point is unexpected, including a follower's.
    web.create.lock().unwrap().take();
    let work = {
        let mut s = l.store();
        let parent = &mut s.jobs[0];
        parent.id = "job-parent".into();
        (parent.step, parent.remote, parent.hash) = (Step::Fetching, Some(41), TORRENT_HASH.into());
        parent.work.clone()
    };
    l.store().jobs.extend([
        test_job("job-active", &dir.join("job-active"), work.clone(), None, vec!["a.bin".into()]),
        test_job("job-paused", &dir.join("job-paused"), work, None, vec!["b.bin".into()]),
    ]);
    let claim = l.programs.with_file("job-paused");
    let representative = l.programs.with_file("job-parent");
    l.join_same();
    assert!(l.pause_shared_job("job-paused", true).unwrap());
    for _ in 0..MISSING_POLLS { l.ask_torbox().await; }
    assert_eq!(l.store().jobs[0].step, Step::Failed);
    l.save().unwrap();
    let reopened = Links::new(l.rpc.clone(), Arc::new(RwLock::new(Clients::new(Default::default()).unwrap())), Arc::new(RwLock::new(Settings::default())), Default::default(), &dir, Default::default()).unwrap();
    reopened.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
    for id in ["job-parent", "job-active", "job-paused"] {
        assert_eq!(reopened.resume(id).await, Err(Links::SAVED_TORBOX_HOLD.into()));
    }
    let mut sibling = test_job("job-eligible", &dir, Work::Link { link: WEB_URL.into(), key: None }, None, vec![]);
    sibling.paused = true;
    reopened.store().jobs.push(sibling);
    let resumed = reopened.resume_many(&["job-parent".into(), "job-paused".into(), "job-eligible".into()]).await.unwrap();
    assert_eq!(resumed["errors"], json!([
        {"id":"job-parent","message":Links::SAVED_TORBOX_HOLD},
        {"id":"job-paused","message":Links::SAVED_TORBOX_HOLD},
    ]));
    assert_eq!(resumed["left"], json!([]));
    assert!(!reopened.store().jobs[1].paused);
    reopened.edit("job-eligible", |j| j.paused = true);
    let (errors, _) = reopened.resume_all().await.unwrap();
    assert_eq!(errors.iter().filter(|e| e.ends_with(Links::SAVED_TORBOX_HOLD)).count(), 3);
    assert!(!reopened.store().jobs[1].paused);
    assert!(reopened.remove("job-eligible"));
    for sub in [&representative, &claim] {
        let status = reopened.program_status(sub).await.unwrap();
        assert_eq!(status["submission"]["files"][0]["phase"], "remote_missing");
    }
    let resumed = reopened.program_change(&claim, "resume", &[]).await.unwrap();
    assert_eq!(resumed["errors"][0]["message"], "The saved TorBox download is on hold");
    reopened.send_to_torbox().await;
    assert_eq!(reopened.view(vec![], vec![]).await.unwrap()["jobs"][0]["phase"], "remote_missing");
    web.replies.lock().unwrap().1 = ok_list(json!([{"hash":TORRENT_HASH}]));
    reopened.ask_torbox().await;
    assert_eq!(reopened.store().jobs[0].remote, None);
    assert!(reopened.store().jobs[0].note.contains("queued"));
    web.replies.lock().unwrap().0 = ok_list(json!([{"id":41,"hash":TORRENT_HASH,"download_present":true,"download_finished":true,"files":[{"id":1,"name":"a.bin","size":3},{"id":2,"name":"b.bin","size":4}]}]));
    reopened.ask_torbox().await;
    assert_eq!(reopened.resume("job-parent").await, Err(Links::SAVED_TORBOX_HOLD.into()));
    for sub in [&representative, &claim] {
        let status = reopened.program_status(sub).await.unwrap();
        let row = &status["submission"]["files"][0];
        assert_eq!(row["phase"], "remote_recovered");
        assert_eq!(row["state"], "paused");
        assert!(row["note"].as_str().unwrap().contains("still on hold"));
    }
    reopened.ask_torbox().await;
    reopened.send_to_torbox().await;
    {
        let s = reopened.store();
        assert_eq!(s.jobs.len(), 1);
        assert_eq!(s.jobs[0].remote, Some(41));
        let mut ids = Vec::new();
        for (f, parent) in s.through.rows(&s.jobs) {
            assert_eq!(parent.unwrap().id, "job-parent");
            assert_eq!(f.paused, f.id == "job-paused");
            assert_eq!(f.dir, dir.join(&f.id));
            assert_eq!(f.selected_paths, [if f.paused { "b.bin" } else { "a.bin" }]);
            ids.push(f.id.as_str());
        }
        assert_eq!(ids, ["job-active", "job-paused"]);
    }
    let visible = reopened.view(vec![], vec![]).await.unwrap();
    assert_eq!(visible["jobs"][0]["phase"], "remote_recovered");
    assert_eq!(visible["jobs"][0]["state"], "paused");
    assert!(web.calls.lock().unwrap().iter().all(|url| !url.contains("/requestdl")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn retired_web_needs_a_complete_unique_and_consistent_identity() {
    let (l, dir, web) = new_add(true, ok_list(json!([])), ok_list(json!(null))).await;
    web.create.lock().unwrap().take();
    l.edit("new", |j| {
        (j.step, j.remote, j.hash, j.missing_polls) = (Step::Fetching, Some(61), "web-hash".into(), MISSING_POLLS - 1);
    });
    l.ask_torbox().await;
    assert_eq!(l.pause(Some("new"), false), Err(Links::SAVED_TORBOX_HOLD.into()));
    let positive = json!({"id":61,"hash":"web-hash","original_url":WEB_URL});
    let refused = Resp { status: 403, body: br#"{"success":false,"error":"FORBIDDEN"}"#.to_vec(), ..Default::default() };
    let full = std::iter::once(positive.clone()).chain((100..1099).map(|id| json!({"id":id,"hash":"other"}))).collect::<Vec<_>>();
    for main in [
        refused,
        ok_list(json!([])),
        ok_list(json!([positive.clone(), {"hash":"missing-id"}])),
        ok_list(json!(full)),
        ok_list(json!([positive.clone(), {"id":62,"hash":"web-hash"}])),
        ok_list(json!([{"id":61,"hash":"changed","original_url":WEB_URL}])),
        ok_list(json!([{"id":61,"hash":"web-hash","original_url":"https://wrong.example/"}])),
        ok_list(json!([{"id":61,"hash":"web-hash","download_state":"failed"}])),
        ok_list(json!([{"id":61,"hash":"web-hash","download_present":true,"download_finished":true,"files":[{"name":"bad.bin","size":4}]}])),
    ] {
        l.edit("new", |j| j.after = 0);
        web.replies.lock().unwrap().0 = main;
        l.ask_torbox().await;
        l.send_to_torbox().await;
        assert_eq!(l.store().jobs[0].step, Step::Failed);
        assert_eq!(l.view(vec![], vec![]).await.unwrap()["jobs"][0]["phase"], "remote_missing");
    }
    web.replies.lock().unwrap().0 = ok_list(json!([positive]));
    l.ask_torbox().await;
    assert_eq!(l.store().jobs[0].remote, Some(61));
    web.replies.lock().unwrap().0 = ok_list(json!([{"id":61,"hash":"replacement","original_url":WEB_URL}]));
    l.ask_torbox().await;
    assert_eq!(l.store().jobs[0].remote, None);
    assert_eq!(l.view(vec![], vec![]).await.unwrap()["jobs"][0]["phase"], "remote_missing");
    assert!(web.calls.lock().unwrap().iter().all(|url| !url.contains("/requestdl")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn legacy_missing_reason_migrates_but_an_ordinary_failure_can_still_send() {
    let (l, dir, web) = new_add(true, ok_list(json!([])), ok_list(json!({"webdownload_id":82,"hash":"fresh"}))).await;
    l.edit("new", |j| j.fail("A genuine new request was refused"));
    let mut legacy = test_job("legacy", &dir, Work::Link { link: "https://share.example/legacy".into(), key: None }, None, vec![]);
    // The old writer kept this reason and URL but erased the ID; a URL alone
    // is not enough to adopt a subsequent item at the same address.
    legacy.fail("TorBox no longer has this download");
    l.store().jobs.push(legacy);
    l.save().unwrap();
    let reopened = Links::new(l.rpc.clone(), Arc::new(RwLock::new(Clients::new(Default::default()).unwrap())), Arc::new(RwLock::new(Settings::default())), Default::default(), &dir, Default::default()).unwrap();
    reopened.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
    web.replies.lock().unwrap().0 = ok_list(json!([{"id":81,"hash":"not-known","original_url":"https://share.example/legacy"}]));
    assert_eq!(reopened.pause(Some("legacy"), false), Err(Links::SAVED_TORBOX_HOLD.into()));
    reopened.ask_torbox().await;
    reopened.send_to_torbox().await;
    assert!(web.create.lock().unwrap().is_some());
    assert_eq!(reopened.store().jobs[1].remote, None);
    reopened.pause(Some("new"), false).unwrap();
    reopened.send_to_torbox().await;
    assert!(web.create.lock().unwrap().is_none());
    assert_eq!(reopened.store().jobs[0].remote, Some(82));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn recovery_pins_learned_identifiers_and_clears_only_current_confirmation() {
    for is_web in [false, true] {
        let (l, dir, web) = new_add(is_web, ok_list(json!([])), ok_list(json!(null))).await;
        web.create.lock().unwrap().take();
        let hash = if is_web { "web-hash" } else { TORRENT_HASH };
        l.edit("new", |j| {
            j.remote = is_web.then_some(41);
            if !is_web { j.hash = hash.into(); }
            j.retire_torbox();
        });
        let row = |id, hash| json!({"id":id,"hash":hash,"original_url":WEB_URL});
        web.replies.lock().unwrap().0 = ok_list(json!([row(41, hash), row(41, "different")]));
        l.ask_torbox().await;
        assert_eq!(l.store().jobs[0].remote, None);
        web.replies.lock().unwrap().0 = ok_list(json!([row(41, hash), row(42, hash)]));
        l.ask_torbox().await;
        assert_eq!(l.store().jobs[0].remote, None);
        web.replies.lock().unwrap().0 = ok_list(json!([row(41, hash)]));
        l.ask_torbox().await;
        assert_eq!(l.store().jobs[0].remote, Some(41));
        let reopened = Links::new(l.rpc.clone(), Arc::new(RwLock::new(Clients::new(Default::default()).unwrap())), Arc::new(RwLock::new(Settings::default())), Default::default(), &dir, Default::default()).unwrap();
        reopened.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
        for observation in [json!([row(41, hash), {"hash":"no-id"}]), json!([]), json!([row(42, hash)]), json!([row(41, "different")]), json!([row(41, hash)])] {
            let expected = if observation[0]["hash"] == hash && observation[0]["id"] == 41 { Some(41) } else { None };
            web.replies.lock().unwrap().0 = ok_list(observation);
            reopened.ask_torbox().await;
            assert_eq!(reopened.store().jobs[0].remote, expected);
        }
        assert!(web.calls.lock().unwrap().iter().all(|url| !url.contains("/requestdl")));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn recovery_shares_queue_cooldown_and_only_writes_durable_changes() {
    for mixed in [false, true] {
        let (l, dir, web) = new_add(false, ok_list(json!([])), ok_list(json!(null))).await;
        web.create.lock().unwrap().take();
        let refused = Resp { status: 429, headers: vec![("retry-after".into(), "120".into())], body: br#"{"success":false,"error":"RATE_LIMIT_EXCEEDED"}"#.to_vec(), ..Default::default() };
        l.edit("new", |j| { j.hash = TORRENT_HASH.into(); j.retire_torbox(); });
        if mixed {
            let mut active = test_job("job-mixed", &dir, Work::Magnet { link: "magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb".into() }, None, vec![]);
            (active.step, active.remote, active.hash) = (Step::Fetching, Some(92), "other".into());
            l.store().jobs.push(active);
        }
        l.save().unwrap();
        let file = dir.join("links.json");
        let mut sentinel = std::fs::read(&file).unwrap();
        sentinel.push(b' ');
        std::fs::write(&file, &sentinel).unwrap();
        web.replies.lock().unwrap().0 = refused.clone();
        l.ask_torbox().await;
        l.ask_torbox().await;
        assert_eq!(web.calls.lock().unwrap().len(), 1);
        if !mixed { assert_eq!(std::fs::read(&file).unwrap(), sentinel); }
        for j in &mut l.store().jobs { j.after = 0; }
        *web.replies.lock().unwrap() = (ok_list(json!([])), refused);
        l.ask_torbox().await;
        l.ask_torbox().await;
        assert_eq!(web.calls.lock().unwrap().len(), 3); // one shared queue attempt
        if !mixed {
            assert_eq!(std::fs::read(&file).unwrap(), sentinel);
            l.edit("new", |j| j.after = 0);
            web.replies.lock().unwrap().0 = ok_list(json!([{"id":91,"hash":TORRENT_HASH}]));
            std::fs::remove_file(&file).unwrap();
            std::fs::create_dir(&file).unwrap();
            l.ask_torbox().await;
            assert!(l.store().torbox_recovery_dirty);
            std::fs::remove_dir(&file).unwrap();
            l.ask_torbox().await;
            assert!(!l.store().torbox_recovery_dirty);
            let saved: Store = serde_json::from_slice(&std::fs::read(&file).unwrap()).unwrap();
            assert_eq!(saved.jobs[0].remote, Some(91));
        }
        let _ = std::fs::remove_dir_all(&dir);
    }
}

async fn new_add(is_web: bool, main: Resp, reply: Resp) -> (Arc<Links>, PathBuf, Arc<PollReplies>) {
    let (main_path, queue, create, work) = if is_web {
        ("webdl/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=webdl&bypass_cache=true", "webdl/createwebdownload", Work::Link { link: WEB_URL.into(), key: None })
    } else {
        ("torrents/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=torrent&bypass_cache=true", "torrents/createtorrent", Work::Magnet { link: format!("magnet:?xt=urn:btih:{TORRENT_HASH}") })
    };
    let (l, dir) = test_links(mock_rpc(|method, _| {
        assert!(!matches!(method, "aria2.addUri" | "aria2.addTorrent"), "unexpected local handoff");
        json!({"jsonrpc":"2.0","id":"pathweft","result":[]})
    }).await);
    l.store().jobs.push(test_job("new", &dir, work, None, Vec::new()));
    let web = Arc::new(PollReplies { main: main_path, queue, replies: Mutex::new((main, ok_list(json!([])))), calls: Mutex::default(), create: Mutex::new(Some((create, reply))) });
    l.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
    (l, dir, web)
}

#[tokio::test]
async fn an_unreadable_create_with_retry_after_does_not_send_a_second_post() {
    for is_web in [false, true] {
        let reply = Resp { status: 502, headers: vec![("retry-after".into(), "120".into())], body: b"upstream response lost".to_vec(), ..Default::default() };
        let (l, dir, web) = new_add(is_web, ok_list(json!([])), reply).await;
        let before = now();
        l.send_to_torbox().await;
        assert!(web.create.lock().unwrap().is_none());
        {
            let s = l.store();
            assert_eq!(s.jobs[0].step, Step::Sending);
            let job = &s.jobs[0];
            assert!((before + 120..=now() + 120).contains(&job.after));
            assert_eq!(job.again_in(job.after - 120), 120);
            assert_eq!(job.again_in(job.after - 15), 15);
            assert_eq!(job.again_in(job.after), 0);
            assert_eq!(job.torbox_phase(), Some("recheck"));
            assert_eq!(job.note, "TorBox answered HTTP 502");
        }
        assert_eq!(l.view(vec![], vec![]).await.unwrap()["jobs"][0]["phase"], "recheck");
        l.send_to_torbox().await;
        assert_eq!(web.calls.lock().unwrap().len(), 1);
        l.store().jobs[0].paused = true;
        l.store().jobs[0].after = 0;
        l.send_to_torbox().await;
        assert_eq!(web.calls.lock().unwrap().len(), 1);
        l.store().jobs[0].paused = false;
        {
            let mut s = l.store();
            s.jobs[0].after = now();
            let mut removed = s.jobs[0].clone();
            removed.id = "job-removed".into();
            s.jobs.push(removed);
        }
        assert!(l.remove("job-removed"));
        let due = l.view(vec![], vec![]).await.unwrap();
        assert_eq!((&due["jobs"][0]["phase"], &due["jobs"][0]["again"]), (&json!("recheck"), &json!(0)));
        web.replies.lock().unwrap().1 = ok_list(json!([{"hash": if is_web { " web-hash " } else { TORRENT_HASH }}]));
        l.send_to_torbox().await;
        assert_eq!(l.store().jobs[0].step, if is_web { Step::Sending } else { Step::Fetching });
        let _ = std::fs::remove_dir_all(&dir);
    }
    let refused = Resp { status: 429, body: br#"{"success":false,"error":"RATE_LIMIT_EXCEEDED"}"#.to_vec(), ..Default::default() };
    let (l, dir, web) = new_add(false, ok_list(json!([])), refused).await;
    l.send_to_torbox().await;
    assert!(web.create.lock().unwrap().is_none());
    assert_eq!(l.store().jobs[0].step, Step::Waiting);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_full_valid_history_allows_a_fresh_create_but_not_an_uncertain_recreate() {
    let rows = (0..1000).map(|id| json!({"id": id, "hash":"unrelated", "original_url":"https://share.example/unrelated"})).collect::<Vec<_>>();
    for is_web in [false, true] {
        let (l, dir, web) = new_add(is_web, ok_list(json!(rows)), ok_list(json!({"torrent_id":2001,"webdownload_id":2001,"hash":" CREATED "}))).await;
        l.store().jobs[0].step = Step::Sending;
        l.send_to_torbox().await;
        assert!(web.create.lock().unwrap().is_some());
        {
            let mut s = l.store();
            assert_eq!(s.jobs[0].step, Step::Sending);
            s.jobs[0].step = Step::Waiting;
            s.jobs[0].after = 0;
        }
        l.send_to_torbox().await;
        assert!(web.create.lock().unwrap().is_none());
        {
            let s = l.store();
            assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str()), (Step::Fetching, Some(2001), "created"));
        }
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn a_reopened_web_job_without_create_identity_waits_for_a_unique_original_url() {
    let (l, dir, web) = new_add(true, ok_list(json!([])), ok_list(json!({"hash":"  "}))).await;
    l.send_to_torbox().await;
    assert!(web.create.lock().unwrap().is_none());
    let reopened = Links::new(l.rpc.clone(), l.clients.clone(), l.settings.clone(), Default::default(), &dir, Default::default()).unwrap();
    reopened.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
    {
        let s = reopened.store();
        assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str()), (Step::Fetching, None, ""));
    }
    let found = json!({"id":71,"hash":" ABC ","original_url":WEB_URL,"progress":0.5});
    web.replies.lock().unwrap().0 = ok_list(json!([found.clone(), {"id":72,"hash":"wrong","original_url":WEB_URL}]));
    reopened.ask_torbox().await;
    assert_eq!(reopened.store().jobs[0].remote, None);
    web.replies.lock().unwrap().0 = ok_list(json!([found]));
    reopened.store().jobs[0].after = 0;
    reopened.ask_torbox().await;
    reopened.send_to_torbox().await;
    {
        let s = reopened.store();
        assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str(), s.jobs[0].progress), (Step::Fetching, Some(71), "abc", 0.5));
    }
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn an_old_failed_web_row_does_not_claim_a_newly_accepted_job_by_url() {
    let old_failure = json!({"id":70,"hash":"old","original_url":WEB_URL,"download_state":"failed"});
    let (l, dir, web) = new_add(true, ok_list(json!([old_failure.clone()])), ok_list(json!({}))).await;
    l.send_to_torbox().await;
    assert!(web.create.lock().unwrap().is_none());
    web.replies.lock().unwrap().1 = ok_list(json!([{"hash":"new"}]));
    l.ask_torbox().await;
    {
        let s = l.store();
        let job = &s.jobs[0];
        assert_eq!((job.step, job.remote, job.hash.as_str()), (Step::Fetching, None, ""));
        assert!(matches!(&job.work, Work::Link { link, .. } if link == WEB_URL));
    }
    assert!(web.calls.lock().unwrap().iter().any(|url| url.ends_with(web.queue)));

    let healthy = json!({"id":71,"hash":"new","original_url":WEB_URL,"progress":0.5});
    web.replies.lock().unwrap().0 = ok_list(json!([old_failure.clone(), healthy]));
    l.store().jobs[0].after = 0;
    l.ask_torbox().await;
    l.send_to_torbox().await;
    {
        let s = l.store();
        assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str(), s.jobs[0].progress), (Step::Fetching, Some(71), "new", 0.5));
    }

    // Now a failure actually tied to the tracked identity still takes the refusal path.
    web.replies.lock().unwrap().0 = ok_list(json!([old_failure, {"id":71,"hash":"new","original_url":WEB_URL,"error":"The tracked item failed"}]));
    l.ask_torbox().await;
    assert_eq!(l.store().jobs[0].step, Step::Failed);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn blank_hashes_are_unknown_but_padded_hashes_and_valid_ids_still_match() {
    let (l, dir, web) = new_add(false, ok_list(json!([])), ok_list(json!({"hash":"  "}))).await;
    l.send_to_torbox().await;
    {
        let s = l.store();
        assert_eq!((s.jobs[0].remote, s.jobs[0].hash.as_str()), (None, TORRENT_HASH));
    }
    let mut sibling = test_job("id-only", &dir, Work::Magnet { link: "magnet:?xt=urn:btih:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb".into() }, None, Vec::new());
    (sibling.step, sibling.remote) = (Step::Fetching, Some(12));
    l.store().jobs.push(sibling);
    let blank = ok_list(json!([{"id":11,"hash":"  "},{"id":12,"hash":"  ","progress":0.75}]));
    for (main, queue) in [(blank.clone(), ok_list(json!([]))), (ok_list(json!([{"id":12,"hash":"id-only","progress":0.75}])), ok_list(json!([{"hash":"  "}])))] {
        {
            let mut s = l.store();
            s.jobs[0].missing_polls = 18;
            s.jobs[0].after = 0;
        }
        *web.replies.lock().unwrap() = (main, queue);
        l.ask_torbox().await;
        let s = l.store();
        assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].missing_polls), (Step::Fetching, None, 0));
        assert_eq!((s.jobs[1].remote, s.jobs[1].progress), (Some(12), 0.75));
    }
    *web.replies.lock().unwrap() = (blank, ok_list(json!([{"hash":format!(" {} ", TORRENT_HASH.to_ascii_uppercase())}])));
    l.store().jobs[0].after = 0;
    l.ask_torbox().await;
    assert!(l.store().jobs[0].note.contains("free place"));
    web.replies.lock().unwrap().0 = ok_list(json!([{"id":11,"hash":format!(" {TORRENT_HASH} ")} ]));
    l.ask_torbox().await;
    assert_eq!(l.store().jobs[0].remote, Some(11));
    let _ = std::fs::remove_dir_all(&dir);
}

fn ok_list(data: Value) -> Resp {
    Resp { status: 200, body: json!({"success": true, "data": data}).to_string().into_bytes(), ..Default::default() }
}

#[tokio::test]
async fn an_uncertain_create_stays_in_reconciliation_until_the_existing_item_is_found() {
    const HASH: &str = "0123456789abcdef0123456789abcdef01234567";
    const URL: &str = "https://share.example/previous";
    for (is_web, saved_hash, main, queue) in [
        (false, HASH, "torrents/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=torrent&bypass_cache=true"),
        (true, "abc", "webdl/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=webdl&bypass_cache=true"),
        (true, "", "webdl/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=webdl&bypass_cache=true"),
    ] {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let (missed, visible) = if is_web {
            (Work::Link { link: URL.into(), key: None }, Work::Link { link: "https://share.example/visible".into(), key: None })
        } else {
            (Work::Magnet { link: format!("magnet:?xt=urn:btih:{HASH}") }, Work::Magnet { link: "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa".into() })
        };
        let mut missed = test_job("missed", &dir, missed, None, Vec::new());
        (missed.step, missed.hash) = (Step::Sending, saved_hash.into());
        let mut visible = test_job("visible", &dir, visible, None, Vec::new());
        visible.step = Step::Sending;
        l.store().jobs.extend([missed, visible]);
        let main_ok = ok_list(json!([{"id": 12, "hash":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "original_url":"https://share.example/visible"}]));
        let rate_limited = Resp { status: 429, headers: vec![("retry-after".into(), "120".into())], body: br#"{"success":false,"error":"RATE_LIMIT_EXCEEDED"}"#.to_vec(), ..Default::default() };
        let web = Arc::new(PollReplies { main, queue, replies: Mutex::new((main_ok.clone(), rate_limited)), calls: Mutex::default(), create: Mutex::default() });
        l.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
        let before = now();
        l.send_to_torbox().await;
        {
            let s = l.store();
            assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str()), (Step::Sending, None, saved_hash));
            assert!((before + 120..=now() + 120).contains(&s.jobs[0].after));
            assert_eq!((s.jobs[1].step, s.jobs[1].remote), (Step::Fetching, Some(12)));
        }
        l.send_to_torbox().await;
        assert_eq!(web.calls.lock().unwrap().iter().filter(|url| url.ends_with(queue)).count(), 1);
        let queued_hash = if saved_hash.is_empty() { "abc" } else { saved_hash };
        *web.replies.lock().unwrap() = (main_ok, ok_list(json!([{"hash":queued_hash}])));
        l.store().jobs[0].after = 0;
        l.send_to_torbox().await;
        if saved_hash.is_empty() {
            // A web create whose reply was lost has no known hash. Do not guess which queue row is ours.
            assert_eq!(l.store().jobs[0].step, Step::Sending);
            web.replies.lock().unwrap().0 = ok_list(json!([{"id":11,"hash":"abc","original_url":URL}]));
            l.store().jobs[0].after = 0;
            l.send_to_torbox().await;
        }
        {
            let s = l.store();
            assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str()), (Step::Fetching, saved_hash.is_empty().then_some(11), queued_hash));
        }
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn restored_disagreeing_accepted_group_keeps_waiting_followers_off_the_create_route() {
    const HASH: &str = "0123456789abcdef0123456789abcdef01234567";
    let rpc = mock_rpc(|method, _| {
        assert!(!method.starts_with("aria2.add") && !method.starts_with("aria2.unpause"));
        json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })
    }).await;
    let (l, dir) = test_links(rpc.clone());
    l.enable_test_torbox("both", &[]);
    for key in ["leader", "follower"] {
        let mut f = crate::resolver::Found::default();
        (f.kind, f.url) = (crate::resolver::Kind::Magnet, format!("magnet:?xt=urn:btih:{HASH}"));
        let order = Order { program: key.into(), name: key.into(), key: key.into(), fingerprint: "f".into(), folder: dir.clone() };
        let plan = Plan { dir: Some(dir.clone()), start: "now".into(), torrent_select: Some(TorrentSelect { path: "b.bin".into(), size: Some(4) }), ..Default::default() };
        let response = l.clone().submission_add(order, vec![Take { source: "s".into(), found: f, files: vec![] }], plan, Routes { upload: true, torbox: true }, Go::Add(None, None)).await.unwrap();
        assert!(response["submission"]["id"].is_string(), "{response}");
    }
    let leader = {
        let mut s = l.store();
        let first = &mut s.jobs[0];
        (first.step, first.remote, first.hash) = (Step::Fetching, Some(7), HASH.into());
        first.id.clone()
    };
    l.join_same();
    {
        let mut s = l.store();
        assert!(s.through.rows(&s.jobs).any(|(follower, parent)| follower.step == Step::Waiting && parent.is_some_and(|p| p.id == leader)));
        s.jobs[0].asked.as_mut().unwrap().torrent_select.as_mut().unwrap().path = "stale.bin".into();
        let mut other = test_job("unrelated", &dir, Work::Magnet { link: "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa".into() }, None, Vec::new());
        (other.step, other.remote, other.hash) = (Step::Fetching, Some(8), "other".into());
        s.jobs.push(other);
    }
    l.save().unwrap();
    let resumed = Links::new(rpc, Arc::new(RwLock::new(Clients::new(Default::default()).unwrap())), Arc::new(RwLock::new(Settings::default())), Default::default(), &dir, Default::default()).unwrap();
    let main = ok_list(json!([{"id":8,"hash":"other","download_present":true,"download_finished":true,"files":[{"id":1,"name":"unrelated.bin","size":4}]}]));
    let queued = ok_list(json!([{"hash":HASH}]));
    let web = Arc::new(PollReplies { main: "torrents/mylist?bypass_cache=true&limit=1000", queue: "queued/getqueued?type=torrent&bypass_cache=true", replies: Mutex::new((main, queued)), calls: Mutex::default(), create: Mutex::default() });
    resumed.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
    resumed.send_to_torbox().await;
    resumed.ask_torbox().await;
    let s = resumed.store();
    assert!(s.through.rows(&s.jobs).any(|(follower, parent)| follower.step == Step::Waiting && parent.is_some_and(|p| p.id == leader)));
    assert!(s.jobs.iter().any(|j| j.id == leader && j.step == Step::Fetching && j.remote == Some(7)));
    assert!(s.jobs.iter().any(|j| j.name == "unrelated.bin"));
    drop(s);
    assert!(web.calls.lock().unwrap().iter().all(|url| !url.contains("/requestdl")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_partial_ready_member_array_keeps_the_parent_in_both_sections() {
    for (is_web, main, queue) in [
        (false, "torrents/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=torrent&bypass_cache=true"),
        (true, "webdl/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=webdl&bypass_cache=true"),
    ] {
        let rpc = mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await;
        let (l, dir) = test_links(rpc);
        let work = if is_web { Work::Link { link: "https://example.invalid/f".into(), key: None } } else { Work::Magnet { link: "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into() } };
        for (id, remote, hash) in [("parent", 7, "abc"), ("other", 8, "def")] {
            let mut j = test_job(id, &dir, work.clone(), None, Vec::new());
            (j.step, j.remote, j.hash) = (Step::Fetching, Some(remote), hash.into());
            l.store().jobs.push(j);
        }
        let ready = |id, hash, files| json!({"id": id, "hash": hash, "download_present":true, "download_finished":true, "files": files});
        let files = |bad: bool| json!([if bad { json!({"name":"Set/A.bin","size":3}) } else { json!({"id":4,"name":"Set/A.bin","size":3}) }, {"id":5,"name":"Set/.note","size":2}]);
        let mixed = ok_list(json!([ready(7, "abc", files(true)), ready(8, "def", json!([{"id":1,"name":"independent.bin","size":1}]))]));
        let web = Arc::new(PollReplies { main, queue, replies: Mutex::new((mixed, ok_list(json!([])))), calls: Mutex::default(), create: Mutex::default() });
        l.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
        l.ask_torbox().await;
        let mut saved: Job = {
            let s = l.store();
            let j = s.jobs.iter().find(|j| j.id == "parent").unwrap();
            assert_eq!((j.step, j.remote, j.torbox_phase()), (Step::Fetching, Some(7), Some("recheck")));
            assert!(s.jobs.iter().any(|j| j.name == "independent.bin") && !s.jobs.iter().any(|j| j.name == ".note"));
            serde_json::from_value(serde_json::to_value(j).unwrap()).unwrap()
        };
        saved.after = 0;
        l.store().jobs.retain(|j| j.id != "parent");
        l.store().jobs.push(saved);
        web.replies.lock().unwrap().0 = ok_list(json!([ready(7, "abc", files(false))]));
        l.ask_torbox().await;
        assert!(l.store().jobs.iter().all(|j| j.id != "parent"));
        assert!(l.store().jobs.iter().any(|j| j.name == ".note" || matches!(j.work, Work::File { source: Source::TorBox { id: 7, file: 5, .. } })));
        assert!(web.calls.lock().unwrap().iter().all(|url| !url.contains("/requestdl")));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn inconclusive_polls_preserve_remote_jobs_and_do_not_submit_them_again() {
    for (is_web, main, queue) in [
        (false, "torrents/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=torrent&bypass_cache=true"),
        (true, "webdl/mylist?bypass_cache=true&limit=1000", "queued/getqueued?type=webdl&bypass_cache=true"),
    ] {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        let work = if is_web { Work::Link { link: "https://share.example/f".into(), key: None } } else { Work::Magnet { link: "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into() } };
        for (id, remote, hash) in [("queued", 11, "abc"), ("visible", 12, "def"), ("absent", 13, "fed")] {
            let mut job = test_job(id, &dir, work.clone(), None, Vec::new());
            (job.step, job.remote, job.hash) = (Step::Fetching, Some(remote), hash.into());
            // A saved job from before the fix, not seen in the main list for a long time.
            let mut saved = serde_json::to_value(job).unwrap();
            saved["since"] = json!(1);
            l.store().jobs.push(serde_json::from_value(saved).unwrap());
        }
        let visible = json!({"id": 12, "hash":"def", "download_state":"downloading", "progress":0.75, "size":800, "download_speed":1234});
        let main_ok = ok_list(json!([visible.clone()]));
        let queue_ok = ok_list(json!([{"hash":"ABC"}]));
        let rate_limited = Resp { status: 429, headers: vec![("retry-after".into(), "120".into())], body: br#"{"success":false,"error":"RATE_LIMIT_EXCEEDED"}"#.to_vec(), ..Default::default() };
        let web = Arc::new(PollReplies { main, queue, replies: Mutex::new((main_ok.clone(), rate_limited)), calls: Mutex::default(), create: Mutex::default() });
        l.set_test_torbox_account(TorBox::new(web.clone(), "test-key".into()), "both");
        let assert_jobs = || {
            let s = l.store();
            assert_eq!((s.jobs[0].step, s.jobs[0].remote, s.jobs[0].hash.as_str()), (Step::Fetching, Some(11), "abc"));
            assert_eq!((s.jobs[1].step, s.jobs[1].progress), (Step::Fetching, 0.75));
        };
        let absent = || {
            let s = l.store();
            (s.jobs[2].step, s.jobs[2].remote)
        };
        let release = || l.store().jobs.iter_mut().for_each(|j| j.after = 0);
        let before = now();
        l.ask_torbox().await;
        assert_jobs();
        let initially = l.view(vec![], vec![]).await.unwrap();
        assert_eq!((&initially["jobs"][0]["state"], &initially["jobs"][0]["phase"]), (&json!("fetching"), &json!("recheck")));
        assert_eq!((&initially["jobs"][1]["speed"], &initially["jobs"][1]["phase"]), (&json!(1234), &json!("remote_fetching")));
        {
            let s = l.store();
            let Some(RemoteSample::Fetching { at, .. }) = s.jobs[1].remote_sample else { panic!("expected a rate sample") };
            assert_eq!(s.jobs[1].remote_speed(at + 10), 0);
        }
        assert!((before + 120..=now() + 120).contains(&l.store().jobs[0].after));
        l.ask_torbox().await;
        assert_eq!(web.calls.lock().unwrap().iter().filter(|url| url.ends_with(queue)).count(), 1);
        assert!(web.calls.lock().unwrap().iter().filter(|url| url.ends_with(main)).count() >= 2);

        *web.replies.lock().unwrap() = (main_ok.clone(), queue_ok.clone());
        release();
        l.ask_torbox().await;
        assert_jobs();
        assert!(l.store().jobs[0].note.contains("free place"));
        let mut main_queued = json!({"id":12,"hash":"def","download_state":"queued","download_speed":1234});
        *web.replies.lock().unwrap() = (ok_list(json!([main_queued])), queue_ok.clone());
        l.ask_torbox().await;
        let snapshot = l.view(vec![], vec![]).await.unwrap();
        let row = &snapshot["jobs"][1];
        assert_eq!((&row["speed"], &row["done"], &row["size"], &row["phase"]), (&json!(0), &json!(600), &json!(800), &json!("remote_wait")));
        main_queued["progress"] = json!(0);
        web.replies.lock().unwrap().0 = ok_list(json!([main_queued]));
        l.ask_torbox().await;
        let snapshot = l.view(vec![], vec![]).await.unwrap();
        assert_eq!((&snapshot["jobs"][1]["done"], &snapshot["jobs"][1]["size"]), (&json!(0), &json!(800)));
        web.replies.lock().unwrap().0 = main_ok.clone();
        l.ask_torbox().await;
        *web.replies.lock().unwrap() = (ok_list(json!([])), ok_list(json!([{"hash":"abc"}, {"hash":"def"}])));
        l.ask_torbox().await;
        let queued = l.view(vec![], vec![]).await.unwrap();
        assert_eq!((&queued["jobs"][1]["speed"], &queued["jobs"][1]["done"], &queued["jobs"][1]["phase"]), (&json!(0), &json!(600), &json!("remote_wait")));
        l.send_to_torbox().await;

        // Missing data, malformed rows, and a full page cannot prove absence.
        let capped = (0..1000).map(|id| json!({"id": 100 + id, "hash": "other"})).collect::<Vec<_>>();
        for replies in [
            (main_ok.clone(), ok_list(json!(null))),
            (main_ok.clone(), ok_list(json!([{"name":"no hash"}]))),
            (ok_list(json!({})), queue_ok.clone()),
            (ok_list(json!([visible.clone(), {"hash":"no-id"}])), queue_ok.clone()),
            (ok_list(json!(capped)), queue_ok.clone()),
        ] {
            // A reliable sequence touching the limit must be broken by unknown, not aged by it.
            l.store().jobs[2].missing_polls = 18;
            *web.replies.lock().unwrap() = replies;
            release();
            l.ask_torbox().await;
            assert_jobs();
            assert_eq!(absent(), (Step::Fetching, Some(13)));
            *web.replies.lock().unwrap() = (main_ok.clone(), queue_ok.clone());
            release();
            l.ask_torbox().await;
            assert_eq!(l.store().jobs[2].step, Step::Fetching);
        }
        for _ in 0..18 { l.ask_torbox().await; }
        assert_eq!(absent(), (Step::Failed, None));
        l.send_to_torbox().await;
        l.ask_torbox().await;
        assert_jobs();
        assert_eq!(l.store().jobs[2].step, Step::Failed);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
