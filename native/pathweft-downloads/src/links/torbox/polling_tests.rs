use super::tests::test_job;
use super::super::replacement::tests::{mock_rpc, test_links};
use super::*;
use crate::resolver::web::{Req, Resp, Web};

struct PollReplies {
    main: &'static str,
    queue: &'static str,
    replies: Mutex<(Resp, Resp)>,
    calls: Mutex<Vec<String>>,
}

#[async_trait::async_trait]
impl Web for PollReplies {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        assert_eq!(req.method, "GET", "poll recovery must not submit a download");
        self.calls.lock().unwrap().push(req.url.clone());
        let replies = self.replies.lock().unwrap();
        match req.url.strip_prefix("https://api.torbox.app/v1/api/") {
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
        let web = Arc::new(PollReplies { main, queue, replies: Mutex::new((main_ok.clone(), rate_limited)), calls: Mutex::default() });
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
        let visible = json!({"id": 12, "hash":"def", "download_state":"downloading", "progress":0.75});
        let main_ok = ok_list(json!([visible.clone()]));
        let queue_ok = ok_list(json!([{"hash":"ABC"}]));
        let rate_limited = Resp { status: 429, headers: vec![("retry-after".into(), "120".into())], body: br#"{"success":false,"error":"RATE_LIMIT_EXCEEDED"}"#.to_vec(), ..Default::default() };
        let web = Arc::new(PollReplies { main, queue, replies: Mutex::new((main_ok.clone(), rate_limited)), calls: Mutex::default() });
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
        assert_eq!(l.view(vec![], vec![]).await.unwrap()["jobs"][0]["state"], "fetching");
        assert!((before + 120..=now() + 120).contains(&l.store().jobs[0].after));
        l.ask_torbox().await;
        assert_eq!(web.calls.lock().unwrap().iter().filter(|url| url.ends_with(queue)).count(), 1);
        assert!(web.calls.lock().unwrap().iter().filter(|url| url.ends_with(main)).count() >= 2);

        *web.replies.lock().unwrap() = (main_ok.clone(), queue_ok.clone());
        release();
        l.ask_torbox().await;
        assert_jobs();
        assert!(l.store().jobs[0].note.contains("free place"));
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
