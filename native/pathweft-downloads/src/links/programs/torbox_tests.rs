use super::*;
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::torbox::{Entry, File as TbFile, Section};

fn entry(id: u64, files: Vec<TbFile>) -> Entry {
    Entry { id, hash: String::new(), name: "pack".into(), size: files.iter().map(|f| f.size).sum(), progress: Some(1.0), speed: 0, ready: true, state: "ready".into(), error: None, source: None, files }
}

fn tb_file(id: u64, name: &str, size: u64) -> TbFile {
    TbFile { id, name: name.into(), folder: Vec::new(), size, infected: false }
}

#[tokio::test]
async fn shared_exact_torbox_member_preserves_other_demands_and_interactive_hold() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    l.enable_test_torbox("both", &[]);
    let mut ids = Vec::new();
    for (key, interactive) in [("a", false), ("b", false), ("c", true)] {
        let mut f = Found::default();
        (f.kind, f.url) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into());
        let o = Order { program: key.into(), name: key.into(), key: key.into(), fingerprint: "f".into(), folder: dir.clone() };
        let plan = Plan { dir: Some(dir.clone()), start: "now".into(), choose: interactive, torrent_select: (!interactive).then(|| crate::links::TorrentSelect { path: "b.bin".into(), size: Some(4) }), ..Default::default() };
        let result = l.clone().submission_add(o, vec![Take { source: "s".into(), found: f, files: vec![] }], plan, Routes { upload: false, torbox: true }, Go::Add(None, None)).await.unwrap();
        ids.push(result["submission"]["id"].as_str().unwrap().to_string());
    }
    let ready = entry(7, vec![tb_file(80, "a.bin", 4), tb_file(99, "b.bin", 4)]);
    let jobs = l.store().jobs.clone();
    for job in &jobs { l.split(job, Section::Torrents, &ready).await; }
    let member = {
        let b = l.programs.book();
        let a = &b.submissions[0].items[0];
        let other = &b.submissions[1].items[0];
        assert_eq!((&a.id, a.alone, a.inside.as_str()), (&other.id, true, "b.bin"));
        a.id.clone()
    };
    l.program_change(&ids[0], "pause", &[]).await.unwrap();
    assert!(l.store().jobs.iter().any(|j| j.id == member && !j.paused));
    l.program_change(&ids[1], "pause", &[]).await.unwrap();
    l.program_change(&ids[0], "resume", &[]).await.unwrap();
    assert!(l.store().jobs.iter().any(|j| j.id == member && !j.paused));
    let waiting = l.program_status(&ids[2]).await.unwrap();
    assert_eq!(waiting["submission"]["state"], "choose_files");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn plain_torbox_split_updates_submission_and_controls() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    l.enable_test_torbox("both", &["pixeldrain.com"]);
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-859-1".into(), fingerprint: "fp-859-1".into(), folder: dir.clone() };
    let added = Arc::clone(&l).program_add(o, vec![Some(f)], true, None).await.unwrap();
    let sub_id = added["submission"]["id"].as_str().unwrap().to_string();
    let orig_job = l.store().jobs[0].clone();
    assert!(orig_job.asked.is_some());
    l.split(&orig_job, Section::Webdl, &entry(7, vec![tb_file(1, "file.bin", 100)])).await;
    let new_id = l.store().jobs[0].id.clone();
    assert_ne!(new_id, orig_job.id);
    let paused = l.program_change(&sub_id, "pause", &[]).await.unwrap();
    assert_eq!(paused["submission"]["state"], "paused");
    assert!(l.store().jobs[0].paused);
    let resumed = l.program_change(&sub_id, "resume", &[]).await.unwrap();
    assert_eq!(resumed["submission"]["state"], "waiting");
    assert!(!l.store().jobs[0].paused);
    let cancelled = l.program_change(&sub_id, "cancel", &[]).await.unwrap();
    assert_eq!(cancelled["submission"]["state"], "cancelled");
    assert!(l.store().jobs.is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn plain_torbox_split_survives_restart_after_and_during_registration() {
    let rpc = mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await;
    let (l, dir) = test_links(rpc.clone());
    l.enable_test_torbox("both", &["pixeldrain.com"]);
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-859-r1".into(), fingerprint: "fp-859-r1".into(), folder: dir.clone() };
    let added = Arc::clone(&l).program_add(o, vec![Some(f.clone())], true, None).await.unwrap();
    let sub1 = added["submission"]["id"].as_str().unwrap().to_string();
    let orig1 = l.store().jobs[0].clone();
    l.split(&orig1, Section::Webdl, &entry(7, vec![tb_file(1, "after.bin", 100)])).await;
    // Reopen Links on the same folder after finished registration + real split.
    let reopen = || Links::new(rpc.clone(), Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap())), Arc::new(std::sync::RwLock::new(crate::settings::Settings::default())), Default::default(), &dir, Default::default()).unwrap();
    let reopened1 = reopen();
    let st1 = reopened1.program_status(&sub1).await.unwrap();
    assert_eq!(st1["submission"]["state"], "waiting");
    assert_eq!(st1["submission"]["files"][0]["name"], "after.bin");

    // Now simulate a crash BEFORE program_added finishes, with follow_programs() and another submission splitting in between.
    let o_other = Order { program: "p1".into(), name: "Example".into(), key: "k-859-other".into(), fingerprint: "fp-859-other".into(), folder: dir.clone() };
    let _ = Arc::clone(&l).program_add(o_other, vec![Some(f.clone())], true, None).await.unwrap();
    let orig_other = l.store().jobs.last().unwrap().clone();
    let o2 = Order { program: "p1".into(), name: "Example".into(), key: "k-859-r2".into(), fingerprint: "fp-859-r2".into(), folder: dir.clone() };
    let sub2 = l.programs.book().begin(o2, &[f.clone()]);
    l.programs.save().unwrap();
    let mut plan = Plan { dir: Some(dir.clone()), plain: true, start: "now".into(), by_program: true, torbox: true, ..Default::default() };
    plan.asked.insert(0, super::super::Asked { mark: lists::mark(&sub2, 0), upload: false, choose: false, torrent_select: None });
    l.add(vec![(0, Some(f))], plan).await;
    let orig2 = l.store().jobs.iter().find(|j| j.asked.as_ref().is_some_and(|a| a.mark == lists::mark(&sub2, 0))).unwrap().clone();
    l.split(&orig2, Section::Webdl, &entry(9, vec![tb_file(1, "mid.bin", 200)])).await;
    // Both follow_programs() and another submission's split must leave s.parted intact while adding.is_some().
    l.follow_programs().await;
    l.split(&orig_other, Section::Webdl, &entry(10, vec![tb_file(1, "other.bin", 50)])).await;
    assert!(!l.store().parted.is_empty());
    // Restart on the same folder without ever calling program_added.
    let reopened2 = reopen();
    let st2 = reopened2.program_status(&sub2).await.unwrap();
    assert_eq!(st2["submission"]["state"], "waiting");
    assert_eq!(st2["submission"]["files"][0]["name"], "mid.bin");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn plain_torbox_split_before_registration_is_replayed() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-859-3".into(), fingerprint: "fp-859-3".into(), folder: dir.clone() };
    let sub_id = l.programs.book().begin(o, &[f]);
    let parted = super::super::Parted {
        from: "job-orig".into(),
        mark: Some(lists::mark(&sub_id, 0)),
        choose: false,
        files: vec![super::super::PartedFile { id: "job-after".into(), wanted: String::new(), shown: "done.bin".into(), size: 50, at: String::new() }],
    };
    l.programs.book().parted(&parted);
    l.program_added(&sub_id, &[(0, "job-orig".into())], &[]);
    let st = l.programs.told(&sub_id, &HashMap::new());
    assert_eq!(st["submission"]["files"][0]["name"], "done.bin");
    assert_eq!(l.programs.book().submissions.iter().find(|s| s.id == sub_id).unwrap().items[0].id, "job-after");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn plain_torbox_split_into_two_files() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    l.enable_test_torbox("both", &["pixeldrain.com"]);
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-859-4".into(), fingerprint: "fp-859-4".into(), folder: dir.clone() };
    let added = Arc::clone(&l).program_add(o, vec![Some(f)], true, None).await.unwrap();
    let sub_id = added["submission"]["id"].as_str().unwrap().to_string();
    let orig_job = l.store().jobs[0].clone();
    l.split(&orig_job, Section::Webdl, &entry(8, vec![tb_file(1, "a.bin", 10), tb_file(2, "b.bin", 20)])).await;
    let st = l.program_status(&sub_id).await.unwrap();
    let files = st["submission"]["files"].as_array().unwrap();
    assert_eq!(files.len(), 2);
    assert_eq!(files[0]["name"], "a.bin");
    assert_eq!(files[1]["name"], "b.bin");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn cold_site_list_is_fetched_with_sites_true_and_no_content_lookup() {
    use crate::resolver::web::{Req, Resp, Web};
    struct StubWeb(std::sync::Mutex<Vec<String>>);
    #[async_trait::async_trait]
    impl Web for StubWeb {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            self.0.lock().unwrap().push(req.url.clone());
            if req.url.contains("/webdl/hosters") {
                return Ok(Resp { status: 200, body: br#"{"success":true,"data":[{"name":"Rapid","domains":["rapid.example"],"status":true,"type":"hoster"}]}"#.to_vec(), ..Default::default() });
            }
            Err(format!("unexpected call: {}", req.url))
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { String::new() }
    }
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    l.settings.write().unwrap().torbox.enabled = true;
    let web = Arc::new(StubWeb(Default::default()));
    let account = crate::torbox::TorBox::new(Arc::clone(&web) as Arc<dyn Web>, "k".into());
    let scope = l.scope_with(true, Some(account)).await;
    assert!(scope.has(&url::Url::parse("https://rapid.example/file.bin").unwrap()));
    let seen = web.0.lock().unwrap();
    assert_eq!(seen.len(), 1);
    assert!(seen[0].contains("/webdl/hosters"));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resolve_with_sites_true_and_lookup_false_never_queries_cached_hashes() {
    use crate::resolver::web::{Req, Resp, Web};
    struct CountingTorBoxWeb {
        cached_calls: std::sync::atomic::AtomicUsize,
        hoster_calls: std::sync::atomic::AtomicUsize,
    }
    #[async_trait::async_trait]
    impl Web for CountingTorBoxWeb {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            if req.url.contains("checkcached") {
                self.cached_calls.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
                return Ok(Resp { status: 200, body: br#"{"success":true,"data":{}}"#.to_vec(), ..Default::default() });
            }
            if req.url.contains("/webdl/hosters") {
                self.hoster_calls.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
                return Ok(Resp { status: 200, body: br#"{"success":true,"data":[]}"#.to_vec(), ..Default::default() });
            }
            Ok(Resp { status: 200, body: br#"{"success":true,"data":[]}"#.to_vec(), ..Default::default() })
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { String::new() }
    }
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let web = Arc::new(CountingTorBoxWeb { cached_calls: Default::default(), hoster_calls: Default::default() });
    l.set_test_torbox_account(crate::torbox::TorBox::new(Arc::clone(&web) as Arc<dyn Web>, "test-key".into()), "both");
    let api = crate::server::Api::new("sec", Arc::clone(&l), Arc::new(std::sync::RwLock::new(crate::server::ServiceState::default())), String::new());
    let magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=x";

    // lookup: false -> fetches site list, makes ZERO checkcached calls.
    let id1 = api.call("pathweft.resolve", &json!({ "text": magnet, "torbox": true, "lookup": false })).await.unwrap()["id"].as_str().unwrap().to_string();
    for _ in 0..100 {
        if api.call("pathweft.resolveStatus", &json!({ "id": id1 })).await.unwrap()["state"] == "done" { break; }
        tokio::time::sleep(std::time::Duration::from_millis(10)).await;
    }
    assert_eq!(web.cached_calls.load(std::sync::atomic::Ordering::SeqCst), 0);
    assert_eq!(web.hoster_calls.load(std::sync::atomic::Ordering::SeqCst), 1);

    // Control: lookup: true -> DOES call checkcached.
    let id2 = api.call("pathweft.resolve", &json!({ "text": magnet, "torbox": true, "lookup": true })).await.unwrap()["id"].as_str().unwrap().to_string();
    for _ in 0..100 {
        if api.call("pathweft.resolveStatus", &json!({ "id": id2 })).await.unwrap()["state"] == "done" { break; }
        tokio::time::sleep(std::time::Duration::from_millis(10)).await;
    }
    assert_eq!(web.cached_calls.load(std::sync::atomic::Ordering::SeqCst), 1);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn submission_recomputes_torbox_eligibility_from_current_settings_and_guards_route_change() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-862".into(), fingerprint: "fp-862".into(), folder: dir.clone() };
    let plan = Plan { dir: Some(dir.clone()), start: "now".into(), ..Default::default() };
    let routes = Routes { upload: true, torbox: true };

    // 1. Found with both (torbox=true), switched to hosters only -> NOT through TorBox.
    l.enable_test_torbox("hosters", &["pixeldrain.com"]);
    let mut mag = Found::default();
    (mag.kind, mag.url, mag.torbox) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567".into(), true);
    let look = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: mag.clone(), files: vec![] }], plan.clone(), routes, Go::Look).await.unwrap();
    assert_eq!(look["torbox"], json!([]));

    // 2. Inverse: found with hosters (torbox=false), switched to both -> through TorBox.
    l.enable_test_torbox("both", &["pixeldrain.com"]);
    mag.torbox = false;
    let look2 = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: mag.clone(), files: vec![] }], plan.clone(), routes, Go::Look).await.unwrap();
    assert_eq!(look2["torbox"], json!(["s1"]));

    // 3. Route changes between Look (["s1"]) and Add (now hosters only) -> refused with route_changed, adds nothing.
    l.enable_test_torbox("hosters", &["pixeldrain.com"]);
    let changed = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: mag, files: vec![] }], plan.clone(), routes, Go::Add(Some(vec![dir.clone()]), Some(vec!["s1".into()]))).await.unwrap();
    assert_eq!(changed["refused"], "route_changed");
    assert!(l.store().jobs.is_empty());

    // 4. TorBoxOnly link refused when setting switched to torrents only.
    l.enable_test_torbox("torrents", &["share.example"]);
    let mut only = Found::default();
    (only.kind, only.url, only.torbox) = (Kind::TorBoxOnly, "https://share.example/file.bin".into(), true);
    let ref_only = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s2".into(), found: only, files: vec![] }], plan, routes, Go::Look).await.unwrap();
    assert_eq!(ref_only["refused"], "not_supported");

    // 5. Plain program_add recomputes eligibility and guards route_changed when expected torbox_links differs.
    let mut host = Found::default();
    (host.kind, host.url, host.torbox) = (Kind::Host("pixeldrain".into()), "https://pixeldrain.com/u/abc12345".into(), true);
    let plain_changed = Arc::clone(&l).program_add(Order { key: "k-862-plain-chg".into(), ..o.clone() }, vec![Some(host.clone())], true, Some(vec![0])).await.unwrap();
    assert_eq!(plain_changed["refused"], "route_changed");
    assert!(l.store().jobs.is_empty());
    let plain_res = Arc::clone(&l).program_add(Order { key: "k-862-plain".into(), ..o }, vec![Some(host)], true, None).await.unwrap();
    assert!(plain_res["refused"].is_null());
    assert!(matches!(l.store().jobs[0].work, super::super::Work::File { source: super::super::Source::Host { .. } }));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn real_resolver_and_settled_kept_found_agree_for_all_address_types() {
    use crate::links::torbox::settle_torbox;
    use crate::resolver::web::{Req, Resp, Web};
    use crate::resolver::{Request, Sessions, TorBoxScope};
    struct FixtureWeb(std::sync::atomic::AtomicUsize);
    #[async_trait::async_trait]
    impl Web for FixtureWeb {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            self.0.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            if req.url.contains("offline.example") {
                return Ok(Resp { status: 404, url: req.url, ..Default::default() });
            }
            if req.url.contains("stream.example") {
                return Ok(Resp { status: 200, url: req.url, headers: vec![("content-type".into(), "text/html".into())], body: b"<html><p>video</p></html>".to_vec(), ..Default::default() });
            }
            Ok(Resp { status: 200, url: req.url, headers: vec![("content-type".into(), "application/octet-stream".into()), ("content-length".into(), "4096".into())], ..Default::default() })
        }
        fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
        fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
        fn cookie_header(&self, _url: &str) -> Option<String> { None }
        fn user_agent(&self, _url: &str) -> String { String::new() }
    }
    let scope = TorBoxScope { torrents: true, domains: vec!["covered.example".into()], streams: vec!["stream.example".into()] };
    let empty = TorBoxScope::default();
    async fn run_resolve(web: Arc<FixtureWeb>, text: &str, sc: TorBoxScope) -> Found {
        let sessions = Sessions::default();
        let id = sessions.start(Arc::clone(&web) as Arc<dyn Web>, Arc::clone(&web) as Arc<dyn Web>, Request { text: text.into(), ..Default::default() }, &HashSet::new(), async move { sc }, |_| async move { None }).unwrap();
        let s = sessions.get(&id).unwrap();
        for _ in 0..100 {
            if s.done() { break; }
            tokio::time::sleep(std::time::Duration::from_millis(10)).await;
        }
        assert!(s.done());
        s.take(&[0]).into_iter().next().and_then(|(_, f)| f).unwrap()
    }
    let urls = [
        "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=m",
        "https://covered.example/file.bin",
        "https://stream.example/watch?v=1",
        "https://uncovered.example/file.bin",
        "ftp://covered.example/file.bin",
        "https://offline.example/gone.bin",
    ];
    for url in urls {
        let fresh = run_resolve(Arc::new(FixtureWeb(Default::default())), url, scope.clone()).await;
        let mut kept = run_resolve(Arc::new(FixtureWeb(Default::default())), url, empty.clone()).await;
        settle_torbox(&mut kept, &scope);
        assert_eq!((&kept.kind, kept.torbox), (&fresh.kind, fresh.torbox), "mismatch for {url}");
        if url.contains("stream.example") {
            assert!(fresh.detail.is_none() && kept.detail.is_none(), "stream detail not cleared: fresh={:?} kept={:?}", fresh.detail, kept.detail);
        }
    }
    // Shared folder unread-files remark stays torbox=false while a real file on the same covered host gets torbox=true.
    let mut unread = Found::default();
    (unread.kind, unread.url, unread.state, unread.no_file, unread.detail) = (Kind::Host("h".into()), "https://covered.example/folder".into(), crate::resolver::State::Unknown, true, Some("3 files of this folder could not be read".into()));
    let mut real = Found::default();
    (real.kind, real.url, real.state) = (Kind::Host("h".into()), "https://covered.example/folder/a.bin".into(), crate::resolver::State::Online);
    settle_torbox(&mut unread, &scope);
    settle_torbox(&mut real, &scope);
    assert!(!unread.torbox && real.torbox);
}

#[tokio::test]
async fn kept_direct_file_on_covered_host_promotes_to_torbox_work_link_and_controls_stay_direct() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "gid-direct" })).await);
    let mut kept = Found::default();
    (kept.kind, kept.url, kept.name, kept.size, kept.state, kept.explicit) = (Kind::Direct, "https://covered.example/movie.mkv".into(), Some("movie.mkv".into()), Some(8192), crate::resolver::State::Online, true);
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-862-direct".into(), fingerprint: "fp-862-direct".into(), folder: dir.clone() };
    let plan = Plan { dir: Some(dir.clone()), start: "now".into(), ..Default::default() };

    // Setting switched torrents -> both: full submission look names it and add creates Work::Link.
    l.enable_test_torbox("both", &["covered.example"]);
    let routes = Routes { upload: false, torbox: true };
    let look = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: kept.clone(), files: vec![] }], plan.clone(), routes, Go::Look).await.unwrap();
    assert_eq!(look["torbox"], json!(["s1"]));
    let added = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: kept.clone(), files: vec![] }], plan.clone(), routes, Go::Add(Some(vec![dir.clone()]), Some(vec!["s1".into()]))).await.unwrap();
    assert!(added["refused"].is_null());
    assert!(matches!(l.store().jobs[0].work, super::super::Work::Link { ref link, .. } if link == "https://covered.example/movie.mkv"));

    // Plain program_add also promotes kept Direct to Work::Link.
    let plain_res = Arc::clone(&l).program_add(Order { key: "k-862-direct-plain".into(), ..o.clone() }, vec![Some(kept.clone())], true, None).await.unwrap();
    assert!(plain_res["refused"].is_null());
    assert!(matches!(l.store().jobs[1].work, super::super::Work::Link { ref link, .. } if link == "https://covered.example/movie.mkv"));

    // Controls: routes.torbox = false (opt-out or no right) goes through Go::Add as a direct download with its name and size, no TorBox job.
    let jobs_before = l.store().jobs.len();
    let optout_order = Order { key: "k-862-optout".into(), ..o.clone() };
    let no_tb_look = Arc::clone(&l).submission_add(optout_order.clone(), vec![Take { source: "s2".into(), found: kept.clone(), files: vec![] }], plan.clone(), Routes { upload: false, torbox: false }, Go::Look).await.unwrap();
    assert_eq!(no_tb_look["torbox"], json!([]));
    let no_tb_add = Arc::clone(&l).submission_add(optout_order, vec![Take { source: "s2".into(), found: kept.clone(), files: vec![] }], plan.clone(), Routes { upload: false, torbox: false }, Go::Add(Some(vec![dir.clone()]), Some(vec![]))).await.unwrap();
    assert!(no_tb_add["refused"].is_null());
    assert_eq!(l.store().jobs.len(), jobs_before);
    assert_eq!((&no_tb_add["submission"]["files"][0]["name"], &no_tb_add["submission"]["files"][0]["size"]), (&json!("movie.mkv"), &json!(8192)));
    let mut uncov = kept.clone();
    uncov.url = "https://uncovered.example/movie.mkv".into();
    let uncov_look = Arc::clone(&l).submission_add(Order { key: "k-862-uncov".into(), ..o }, vec![Take { source: "s3".into(), found: uncov, files: vec![] }], plan, routes, Go::Look).await.unwrap();
    assert_eq!(uncov_look["torbox"], json!([]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn delayed_torbox_refusal_recovers_locally_after_engine_read_failure_even_when_remote_row_disappears() {
    use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
    let engine_up = Arc::new(AtomicBool::new(false));
    let added_locally = Arc::new(AtomicUsize::new(0));
    let up = Arc::clone(&engine_up);
    let added = Arc::clone(&added_locally);
    let added_mark = Arc::new(std::sync::Mutex::new(String::new()));
    let mark_w = Arc::clone(&added_mark);
    let mark_r = Arc::clone(&added_mark);
    let rpc = mock_rpc(move |method, params| {
        if !up.load(Ordering::SeqCst) {
            return json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": -1, "message": "engine down" } });
        }
        match method {
            "aria2.addUri" => {
                added.fetch_add(1, Ordering::SeqCst);
                if let Some(m) = params.get(2).and_then(|o| o.get("pathweft-mark")).and_then(|v| v.as_str()) {
                    *mark_w.lock().unwrap() = m.to_string();
                }
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "0000000000000866" })
            }
            "system.multicall" => {
                let m = mark_r.lock().unwrap().clone();
                let waiting = if m.is_empty() {
                    json!([])
                } else {
                    json!([{ "gid": "0000000000000866", "status": "waiting", "pathweftMark": m, "dir": "D:/Out", "files": [] }])
                };
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [[[]], [waiting], [[]]] })
            }
            "aria2.tellWaiting" => {
                let m = mark_r.lock().unwrap().clone();
                let waiting = if m.is_empty() {
                    json!([])
                } else {
                    json!([{ "gid": "0000000000000866", "status": "waiting", "pathweftMark": m, "dir": "D:/Out", "files": [] }])
                };
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": waiting })
            }
            "aria2.tellActive" | "aria2.tellStopped" => {
                json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })
            }
            _ => json!({ "jsonrpc": "2.0", "id": "pathweft", "result": "OK" }),
        }
    }).await;
    let (l, dir) = test_links(rpc);
    l.enable_test_torbox("torrents", &[]);
    let mut magnet = Found::default();
    (magnet.kind, magnet.url, magnet.name) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Refused".into(), Some("Refused".into()));
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-866".into(), fingerprint: "fp-866".into(), folder: dir.clone() };
    let plan = Plan { dir: Some(dir.clone()), start: "now".into(), ..Default::default() };
    let routes = Routes { upload: true, torbox: true };
    let res = Arc::clone(&l).submission_add(o, vec![Take { source: "s1".into(), found: magnet, files: vec![] }], plan, routes, Go::Add(Some(vec![dir.clone()]), Some(vec!["s1".into()]))).await.unwrap();
    assert!(res["refused"].is_null());

    // Simulate job already in Fetching on TorBox, then delayed refusal while engine list read fails.
    let job_id = l.store().jobs[0].id.clone();
    l.edit(&job_id, |j| { j.step = super::super::Step::Fetching; j.remote = Some(99); j.after = 0; });
    let job = l.store().jobs[0].clone();
    l.refused_by_torbox(&job, "private torrent not allowed").await;

    // Engine was down, so job stays queued for local handoff (Step::Waiting, remote cleared, Hand::Asked persisted).
    assert_eq!(l.store().jobs.len(), 1);
    assert_eq!(l.store().jobs[0].step, super::super::Step::Waiting);
    assert_eq!(l.store().jobs[0].remote, None);
    let a = l.store().jobs[0].asked.clone().unwrap();
    assert!(matches!(l.stands(&a, &job_id), super::Stands::Here));

    // Engine comes back; failed remote row is gone. send_to_torbox reconciles locally without touching TorBox.
    engine_up.store(true, Ordering::SeqCst);
    l.edit(&job_id, |j| j.after = 0);
    l.send_to_torbox().await;
    assert_eq!(added_locally.load(Ordering::SeqCst), 1);
    assert!(l.store().jobs.is_empty(), "job should be handed off locally and dropped");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn reviewed_full_magnet_with_no_upload_right_returns_route_changed_when_coverage_drops_torrents() {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let mut magnet = Found::default();
    (magnet.kind, magnet.url, magnet.name) = (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234873&dn=Pack".into(), Some("Pack".into()));
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k-873".into(), fingerprint: "fp-873".into(), folder: dir.clone() };
    let plan = Plan { dir: Some(dir.clone()), start: "now".into(), ..Default::default() };
    let routes = Routes { upload: false, torbox: true };

    // Preview with both kinds on: magnet routes through TorBox, so no upload right is needed.
    l.enable_test_torbox("both", &[]);
    let look = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: magnet.clone(), files: vec![] }], plan.clone(), routes, Go::Look).await.unwrap();
    assert_eq!(look["torbox"], json!(["s1"]));

    // Coverage changes to hosters before apply: reviewed add must report route_changed (not needs_upload)
    // so the caller re-previews, and the fresh preview then reports needs_upload.
    l.enable_test_torbox("hosters", &[]);
    let add = Arc::clone(&l).submission_add(o.clone(), vec![Take { source: "s1".into(), found: magnet.clone(), files: vec![] }], plan.clone(), routes, Go::Add(Some(vec![dir.clone()]), Some(vec!["s1".into()]))).await.unwrap();
    assert_eq!(add["refused"], "route_changed");
    let re_look = Arc::clone(&l).submission_add(o, vec![Take { source: "s1".into(), found: magnet, files: vec![] }], plan, routes, Go::Look).await.unwrap();
    assert_eq!(re_look["refused"], "needs_upload");
    let _ = std::fs::remove_dir_all(&dir);
}
