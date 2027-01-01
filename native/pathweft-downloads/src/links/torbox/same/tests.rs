use super::*;
use crate::links::programs::{Go, Order, Routes, Take};
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::links::torrent_copies::Look;
use crate::resolver::web::{Req, Resp, Web};
use crate::resolver::{Found, Kind};
use std::path::PathBuf;

const HASH: &str = "0123456789abcdef0123456789abcdef01234567";

/// An account that gets one torrent of three files, ready when it is told so. It counts how often one is added.
#[derive(Default)]
struct Account {
    added: Mutex<usize>,
    ready: Mutex<bool>,
    refuses: Mutex<bool>,
}

#[async_trait::async_trait]
impl Web for Account {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        let there = || *self.added.lock().unwrap() > 0;
        let body = if req.url.contains("createtorrent") {
            *self.added.lock().unwrap() += 1;
            if *self.refuses.lock().unwrap() {
                let body = json!({ "success": false, "error": "DOWNLOAD_TOO_LARGE", "detail": "Too large for your plan" });
                return Ok(Resp { status: 400, body: body.to_string().into_bytes(), ..Default::default() });
            }
            json!({ "success": true, "data": { "torrent_id": 7, "hash": HASH } })
        } else if req.url.contains("torrents/mylist") && there() {
            let ready = *self.ready.lock().unwrap();
            let files: Vec<Value> = (0..3).map(|n| json!({ "id": n, "name": format!("Set/{n}.bin"), "short_name": format!("{n}.bin"), "size": 4 })).collect();
            json!({ "success": true, "data": [{ "id": 7, "hash": HASH, "name": "Set", "size": 12, "download_present": ready, "download_finished": ready, "files": files }] })
        } else {
            json!({ "success": true, "data": [] })
        };
        Ok(Resp { status: 200, body: body.to_string().into_bytes(), ..Default::default() })
    }
    fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
    fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
    fn cookie_header(&self, _url: &str) -> Option<String> { None }
    fn user_agent(&self, _url: &str) -> String { String::new() }
}

async fn links() -> (Arc<Links>, PathBuf, Arc<Account>) {
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let account = Arc::new(Account::default());
    l.set_test_torbox_account(TorBox::new(Arc::clone(&account) as Arc<dyn Web>, "key".into()), "both");
    (l, dir, account)
}

async fn submit(l: &Arc<Links>, program: &str, folder: &Path, so: &str) -> String {
    submit_with(l, program, folder, so, &[], false, false).await
}

async fn submit_with(l: &Arc<Links>, program: &str, folder: &Path, so: &str, files: &[usize], choose: bool, upload: bool) -> String {
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Magnet, format!("magnet:?xt=urn:btih:{HASH}{so}"), true);
    let o = Order { program: program.into(), name: program.into(), key: "k".into(), fingerprint: "f".into(), folder: folder.into() };
    let plan = Plan { dir: Some(folder.into()), start: "now".into(), choose, ..Default::default() };
    let v = Arc::clone(l).submission_add(o, vec![Take { source: "s".into(), found: f, files: files.into() }], plan, Routes { torbox: true, upload }, Go::Add(None, None)).await.unwrap();
    v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).into()
}

async fn files(l: &Links, id: &str) -> Vec<(u64, String, String)> {
    let v = l.program_status(id).await.unwrap();
    v["submission"]["files"].as_array().unwrap().iter().map(|f| {
        assert_eq!(f["torbox"], true);
        (f["file"].as_u64().unwrap_or(0), f["torrent_path"].as_str().unwrap_or("").to_string(), f["state"].as_str().unwrap().to_string())
    }).collect()
}

fn row(n: u64, state: &str) -> (u64, String, String) {
    (n, format!("{}.bin", n - 1), state.into())
}

/// The job is a download now, complete at once. Gives where its file lies.
fn fetched(l: &Links, job: &str, gid: &str, bytes: &[u8]) -> PathBuf {
    let mut s = l.store();
    let at = s.jobs.iter().find(|j| j.id == job).map(|j| j.dir.join(&j.name)).unwrap();
    l.change_id(&mut s, job, gid, |s| {
        s.jobs.retain(|j| j.id != job);
        Ok(())
    }).unwrap();
    drop(s);
    std::fs::create_dir_all(at.parent().unwrap()).unwrap();
    std::fs::write(&at, bytes).unwrap();
    let file = TorrentFile { place: at.clone(), length: bytes.len() as u64, ..Default::default() };
    l.finished.note_file(gid.into(), &file, now(), "", Look::File(0));
    at
}

fn job_of(l: &Links, number: u64) -> String {
    let is = |j: &&Job| matches!(&j.work, Work::File { source: Source::TorBox { file, .. } } if *file == number);
    let s = l.store();
    let all: Vec<_> = s.jobs.iter().filter(is).map(|j| j.id.clone()).collect();
    assert_eq!(all.len(), 1, "fetched once");
    all[0].clone()
}

#[tokio::test]
async fn a_file_for_two_folders_is_fetched_once_and_copied() {
    let (l, dir, account) = links().await;
    let (one, two) = (dir.join("one"), dir.join("two"));
    let a = submit(&l, "p1", &one, "&so=0,1").await;
    let b = submit(&l, "p2", &two, "&so=1").await;
    let c = submit(&l, "p3", &dir.join("three"), "&so=1").await;
    l.send_to_torbox().await;
    *account.ready.lock().unwrap() = true;
    l.ask_torbox().await;
    assert_eq!(l.store().jobs.len(), 2);
    // Paused by the first it goes on for the others.
    l.program_change(&a, "pause", &[]).await.unwrap();
    assert!(l.store().jobs.iter().any(|j| !j.paused));
    l.program_change(&c, "cancel", &[]).await.unwrap();
    assert_eq!(fetched(&l, &job_of(&l, 1), "g1", b"abcd"), one.join("Set").join("1.bin"));
    // Another file has the name in the other folder.
    std::fs::create_dir_all(two.join("Set")).unwrap();
    std::fs::write(two.join("Set/1.bin"), b"else").unwrap();
    l.follow_programs().await;
    assert_eq!(files(&l, &b).await, [row(2, "waiting")]);
    l.make_copies().await;
    let v = l.program_status(&b).await.unwrap();
    let at = two.join("Set").join("1 (2).bin");
    assert_eq!((&v["submission"]["files"][0]["state"], v["submission"]["files"][0]["path"].as_str()), (&json!("complete"), at.to_str()));
    assert_eq!((std::fs::read(at).unwrap(), std::fs::read(two.join("Set/1.bin")).unwrap()), (b"abcd".to_vec(), b"else".to_vec()));
    assert!(!dir.join("three").join("Set/1.bin").exists() && l.store().through.copies.is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn what_waits_for_a_choice_is_not_fetched_a_second_time() {
    let (l, dir, account) = links().await;
    let (one, two) = (dir.join("one"), dir.join("two"));
    let a = submit_with(&l, "p1", &one, "", &[], true, false).await;
    let b = submit(&l, "p2", &two, "&so=1").await;
    l.send_to_torbox().await;
    *account.ready.lock().unwrap() = true;
    l.ask_torbox().await;
    // The one that wants it now gets it into its folder; the choice of the other is still open.
    let run: Vec<bool> = l.store().jobs.iter().map(|j| !j.paused).collect();
    assert_eq!((run.len(), run.iter().filter(|r| **r).count()), (3, 1));
    assert_eq!(fetched(&l, &job_of(&l, 1), "g1", b"abcd"), two.join("Set").join("1.bin"));
    l.follow_programs().await;
    assert_eq!(files(&l, &b).await, [row(2, "complete")]);
    let held = l.program_status(&a).await.unwrap();
    assert_eq!(held["submission"]["state"], "choose_files");
    let shared = held["submission"]["files"].as_array().unwrap().iter().find(|f| f["file"] == 2).unwrap();
    assert_eq!(shared["download"], "g1");
    assert_eq!(shared["choice_actor"], "requesting_program");
    assert!(shared["note"].as_str().unwrap().contains("change/take"));
    let committed = l.program_status(&b).await.unwrap();
    assert!(committed["submission"]["files"][0]["choice_actor"].is_null());
    assert!(!one.join("Set/1.bin").exists());
    let v = l.program_take(&a, &[("s".into(), vec![2, 3])]).await.unwrap();
    assert_eq!(v["errors"], json!([]));
    l.make_copies().await;
    assert_eq!(files(&l, &a).await.into_iter().filter(|f| f.2 != "cancelled").collect::<Vec<_>>(), [row(2, "complete"), row(3, "waiting")]);
    assert_eq!(std::fs::read(one.join("Set/1.bin")).unwrap(), b"abcd");
    assert_eq!(l.store().jobs.len(), 1);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_choice_beside_the_link_wins_through_torbox_too() {
    let (l, dir, account) = links().await;
    let a = submit_with(&l, "p1", &dir.join("one"), "&so=0", &[3], false, false).await;
    let b = submit_with(&l, "p2", &dir.join("two"), "", &[2], false, false).await;
    l.send_to_torbox().await;
    *account.ready.lock().unwrap() = true;
    l.ask_torbox().await;
    assert_eq!((files(&l, &a).await, files(&l, &b).await), (vec![row(3, "waiting")], vec![row(2, "waiting")]));
    assert_eq!(l.store().jobs.len(), 2);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn one_refusal_is_the_answer_for_all_that_wait() {
    let here = Arc::new(Mutex::new(0));
    let count = Arc::clone(&here);
    let (l, dir) = test_links(mock_rpc(move |method, _| {
        let result = match method {
            "aria2.addUri" | "aria2.addTorrent" => json!("g9"),
            "pathweft.addUri" | "pathweft.addTorrent" => json!({ "gid": "g9", "joined": false }),
            _ => json!([]),
        };
        *count.lock().unwrap() += usize::from(result != json!([]));
        json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
    }).await);
    let account = Arc::new(Account::default());
    *account.refuses.lock().unwrap() = true;
    l.set_test_torbox_account(TorBox::new(Arc::clone(&account) as Arc<dyn Web>, "key".into()), "both");
    let mut ids = Vec::new();
    for (program, upload) in [("p1", false), ("p2", true), ("p3", false)] {
        ids.push(submit_with(&l, program, &dir.join(program), "", &[], false, upload).await);
    }
    for _ in 0..3 {
        l.send_to_torbox().await;
    }
    assert_eq!((*account.added.lock().unwrap(), *here.lock().unwrap()), (1, 1));
    for id in [&ids[0], &ids[2]] {
        let v = l.program_status(id).await.unwrap();
        let f = &v["submission"]["files"][0];
        assert!(f["state"] == "failed" && f["error"].as_str().is_some_and(|e| e.contains("Too large")), "{v}");
    }
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_second_add_while_torbox_still_fetches_joins_the_first() {
    let (l, dir, account) = links().await;
    let a = submit(&l, "p1", &dir.join("one"), "&so=0,1").await;
    l.send_to_torbox().await;
    let b = submit(&l, "p2", &dir.join("one"), "&so=1,2").await;
    let c = submit(&l, "p3", &dir.join("two"), "&so=1").await;
    l.send_to_torbox().await;
    l.ask_torbox().await;
    assert_eq!((l.store().jobs.len(), *account.added.lock().unwrap()), (1, 1));
    assert_eq!(files(&l, &b).await, [(0, String::new(), "waiting".into())]);
    *account.ready.lock().unwrap() = true;
    l.ask_torbox().await;
    assert_eq!((files(&l, &a).await, files(&l, &b).await), (vec![row(1, "waiting"), row(2, "waiting")], vec![row(2, "waiting"), row(3, "waiting")]));
    assert_eq!(files(&l, &c).await, [row(2, "waiting")]);
    // The file that three want is fetched once.
    assert_eq!((l.store().jobs.len(), *account.added.lock().unwrap()), (3, 1));
    assert!(l.store().through.aside.is_empty());
    let sets = Links::torbox_sets(&l.store());
    assert_eq!((&sets["7"]["name"], &sets["7"]["hash"], sets["7"]["files"].as_object().unwrap().len()), (&json!("Set"), &json!(HASH), 3));
    // Paused by one it goes on for the other, and so when one lets go.
    l.program_change(&a, "pause", &[]).await.unwrap();
    assert_eq!((files(&l, &a).await, files(&l, &b).await), (vec![row(1, "paused"), row(2, "paused")], vec![row(2, "waiting"), row(3, "waiting")]));
    l.program_change(&a, "cancel", &[]).await.unwrap();
    assert_eq!(files(&l, &b).await, [row(2, "waiting"), row(3, "waiting")]);
    assert_eq!(l.store().jobs.len(), 2);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn whoever_is_left_goes_on_when_the_first_pauses_or_leaves() {
    let (l, dir, account) = links().await;
    let a = submit(&l, "p1", &dir, "").await;
    let b = submit(&l, "p2", &dir, "&so=2").await;
    l.send_to_torbox().await;
    assert_eq!((l.store().jobs.len(), *account.added.lock().unwrap()), (1, 1));
    let v = l.program_change(&a, "pause", &[]).await.unwrap();
    assert_eq!((&v["errors"], &v["submission"]["state"]), (&json!([]), &json!("paused")));
    assert!(!l.store().jobs[0].paused && l.store().jobs[0].remote == Some(7));
    assert_eq!(files(&l, &b).await, [(0, String::new(), "waiting".into())]);
    // Written down: after a restart both are there.
    let kept: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert_eq!((kept.jobs.len(), kept.through.rows(&kept.jobs).count()), (1, 1));
    *account.ready.lock().unwrap() = true;
    l.ask_torbox().await;
    assert_eq!(files(&l, &b).await, [row(3, "waiting")]);
    // The paused one gets its files when it goes on, without a second add.
    l.program_change(&a, "resume", &[]).await.unwrap();
    l.ask_torbox().await;
    assert_eq!(files(&l, &a).await.len(), 3);
    assert_eq!(*account.added.lock().unwrap(), 1);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn the_owner_takes_the_row_off_for_all() {
    let (l, dir, _) = links().await;
    submit(&l, "p1", &dir, "").await;
    submit(&l, "p2", &dir, "").await;
    l.send_to_torbox().await;
    let first = l.store().jobs[0].id.clone();
    assert!(l.remove(&first));
    l.ask_torbox().await;
    assert!(l.store().jobs.is_empty() && l.store().through.is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn a_number_of_a_link_is_never_another_file() {
    let file = |id: u64| crate::torbox::File { id, name: format!("{id}.bin"), ..Default::default() };
    let ids = |ids: &[u64], named: &[usize]| files_by_number(&ids.iter().map(|n| file(*n)).collect::<Vec<_>>(), named).map(|l| l.iter().map(|f| f.id).collect::<Vec<_>>());
    assert_eq!(ids(&[2, 0, 1], &[1, 3]), Some(vec![0, 2]));
    assert_eq!((ids(&[1, 2, 3], &[1]), ids(&[0, 1], &[3])), (None, None));
}
