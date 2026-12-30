use super::*;
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::torbox::{Entry, File as TbFile, Section};

fn entry(id: u64, files: Vec<TbFile>) -> Entry {
    Entry { id, hash: String::new(), name: "pack".into(), size: files.iter().map(|f| f.size).sum(), progress: 1.0, speed: 0, ready: true, state: "ready".into(), error: None, source: None, files }
}

fn tb_file(id: u64, name: &str, size: u64) -> TbFile {
    TbFile { id, name: name.into(), folder: Vec::new(), size, infected: false }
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
    l.split(&orig_job, Section::Webdl, &entry(7, vec![tb_file(1, "file.bin", 100)]));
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
    l.split(&orig1, Section::Webdl, &entry(7, vec![tb_file(1, "after.bin", 100)]));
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
    plan.asked.insert(0, super::super::Asked { mark: lists::mark(&sub2, 0), upload: false, choose: false });
    l.add(vec![(0, Some(f))], plan).await;
    let orig2 = l.store().jobs.iter().find(|j| j.asked.as_ref().is_some_and(|a| a.mark == lists::mark(&sub2, 0))).unwrap().clone();
    l.split(&orig2, Section::Webdl, &entry(9, vec![tb_file(1, "mid.bin", 200)]));
    // Both follow_programs() and another submission's split must leave s.parted intact while adding.is_some().
    l.follow_programs().await;
    l.split(&orig_other, Section::Webdl, &entry(10, vec![tb_file(1, "other.bin", 50)]));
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
        files: vec![super::super::PartedFile { id: "job-after".into(), wanted: String::new(), shown: "done.bin".into(), size: 50 }],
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
    l.split(&orig_job, Section::Webdl, &entry(8, vec![tb_file(1, "a.bin", 10), tb_file(2, "b.bin", 20)]));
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

#[test]
fn can_use_torbox_matches_resolver_for_all_kinds_and_states() {
    use crate::links::torbox::can_use_torbox;
    use crate::resolver::{State as Look, TorBoxScope};
    let scope = TorBoxScope { torrents: true, domains: vec!["host.example".into()], streams: vec!["stream.example".into()] };
    let no_torrents = TorBoxScope { torrents: false, domains: vec!["host.example".into()], streams: vec!["stream.example".into()] };
    let cases = [
        (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567", Look::Unknown, &scope, true),
        (Kind::Magnet, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567", Look::Unknown, &no_torrents, false),
        (Kind::Torrent(vec![1]), "https://a.example/x.torrent", Look::Online, &scope, true),
        (Kind::Torrent(vec![1]), "https://a.example/x.torrent", Look::Offline, &scope, false),
        (Kind::Host("h".into()), "https://host.example/f", Look::Online, &scope, true),
        (Kind::Host("h".into()), "https://host.example/f", Look::Offline, &scope, false),
        // Unreadable host page (Unknown) matches resolver/mod.rs:375 (has || has_stream); Online host only uses has (resolver/mod.rs:387).
        (Kind::Host("h".into()), "https://stream.example/v", Look::Unknown, &scope, true),
        (Kind::Host("h".into()), "https://stream.example/v", Look::Online, &scope, false),
        (Kind::TorBoxOnly, "https://host.example/f", Look::Unknown, &scope, true),
        (Kind::TorBoxOnly, "https://stream.example/v", Look::Unknown, &scope, true),
        (Kind::TorBoxOnly, "https://other.example/f", Look::Unknown, &scope, false),
        (Kind::Metalink(vec![1]), "https://a.example/x.metalink", Look::Online, &scope, false),
        (Kind::Direct, "https://host.example/f.zip", Look::Online, &scope, false),
    ];
    for (kind, url, state, sc, expected) in cases {
        let mut f = Found::default();
        (f.kind, f.url, f.state) = (kind, url.into(), state);
        assert_eq!(can_use_torbox(&f, sc), expected, "url={url} state={state:?}");
    }
}
