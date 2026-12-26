//! What happens between a decision to start a download and its row in the engine's list, against an engine that answers as told.

use super::mirrors::Mirror;
use super::replacement::tests::{mock_rpc, test_links};
use super::*;
use aria2_core::request::request_group::GroupId;

const A: &str = "000000000000000a";
const B: &str = "000000000000000b";

fn answer(result: Value) -> Value {
    json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
}

fn id(gid: &str) -> GroupId {
    GroupId::from_hex_string(gid).unwrap()
}

fn plain(address: &str) -> Source {
    Source::Direct { url: address.into(), referer: None, cookie: None }
}

fn job(mirrors: &[&str]) -> Job {
    let h: Handed = serde_json::from_value(json!({ "source": { "kind": "direct", "url": "https://a.example/f.zip" }, "key": "k", "size": 100_000 })).unwrap();
    let mut j = replacement::job_for("job-1".into(), h, 0, Path::new("out"), "f.zip", Map::new(), replacement::Next::Restart);
    j.mirrors.add(Mirror::new(plain("https://a.example/f.zip"), None), mirrors.iter().map(|m| Mirror::new(plain(m), None)).collect());
    j
}

/// The methods asked for, in order.
type Asked = Arc<Mutex<Vec<String>>>;

async fn engine(reply: impl Fn(&str) -> Value + Send + Sync + 'static) -> (Arc<Links>, PathBuf, Asked) {
    let asked = Asked::default();
    let kept = Arc::clone(&asked);
    let rpc = mock_rpc(move |method, _| {
        kept.lock().unwrap().push(method.into());
        answer(reply(method))
    })
    .await;
    let (links, dir) = test_links(rpc);
    (links, dir, asked)
}

/// An engine that also sees the list, as it is when it is asked; an Err is its refusal.
async fn engine_with(reply: impl Fn(&Links, &str, &Value) -> Result<Value, &'static str> + Send + Sync + 'static) -> (Arc<Links>, PathBuf, Asked) {
    let (asked, slot) = (Asked::default(), Arc::<std::sync::OnceLock<Arc<Links>>>::default());
    let (kept, list) = (Arc::clone(&asked), Arc::clone(&slot));
    let rpc = mock_rpc(move |method, params| {
        kept.lock().unwrap().push(method.into());
        match reply(list.get().unwrap(), method, params) {
            Ok(v) => answer(v),
            Err(e) => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": e } }),
        }
    })
    .await;
    let (links, dir) = test_links(rpc);
    let _ = slot.set(Arc::clone(&links));
    (links, dir, asked)
}

fn adding(gid: &str, paused: bool) -> Job {
    Job { step: Step::Adding, gid: gid.into(), paused, ..job(&[]) }
}

#[tokio::test]
async fn the_newest_wish_wins_while_the_engine_takes_a_download_and_the_job_stays_until_it_is_saved() {
    let early = Arc::new(std::sync::atomic::AtomicBool::new(false));
    let seen = Arc::clone(&early);
    let (links, dir, asked) = engine_with(move |links, method, params| {
        if links.store().jobs.is_empty() {
            seen.store(true, std::sync::atomic::Ordering::SeqCst);
        }
        match method {
            "aria2.addUri" => {
                let saved: Store = serde_json::from_slice(&std::fs::read(links.dir.join("links.json")).unwrap()).unwrap();
                if saved.jobs[0].step != Step::Adding || params[2]["gid"] != json!(saved.jobs[0].gid) {
                    return Err("The id was not written down first");
                }
                links.pause(Some("job-1"), true);
                Ok(params[2]["gid"].clone())
            }
            // Resume all, before the engine has answered the pause.
            "aria2.pause" => {
                links.pause(None, false);
                Ok(json!("OK"))
            }
            _ => Ok(json!("OK")),
        }
    })
    .await;
    links.permits.enable();
    links.places.lock().unwrap().started.insert("job-1".into());
    links.store().jobs.push(job(&[]));
    let (_stop, cancel) = watch::channel(false);
    links.hand_over_one(job(&[]), cancel).await;
    assert_eq!(*asked.lock().unwrap(), ["aria2.addUri", "aria2.pause", "aria2.unpause", "aria2.saveSession"]);
    assert!(!early.load(std::sync::atomic::Ordering::SeqCst), "it is in one of the two saved lists at every moment");
    let s = links.store();
    let gid = s.downloads.keys().next().unwrap();
    assert!(s.jobs.is_empty() && links.permits.has(id(gid)));
    drop(s);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_restart_finds_out_by_the_id_what_became_of_a_hand_over() {
    let (links, dir, asked) = engine_with(|_, method, params| match method {
        "aria2.tellStatus" if params[1] == A => Ok(json!({ "status": "waiting" })),
        "aria2.tellStatus" => Err("GID 000000000000000b is not found"),
        _ => Ok(json!("OK")),
    })
    .await;
    links.store().jobs.push(adding(A, true));
    links.after_restart().await;
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.pause", "aria2.saveSession"]);
    assert!(links.store().jobs.is_empty() && links.store().downloads.contains_key(A));
    links.store().jobs.push(adding(B, true));
    links.after_restart().await;
    let s = links.store();
    assert!(s.jobs[0].step == Step::Waiting && s.jobs[0].gid.is_empty() && s.jobs[0].paused && s.downloads.len() == 1);
    drop(s);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_row_that_is_still_a_job_is_shown_and_counted_once() {
    let (links, dir, _) = engine(|method| if method == "aria2.tellActive" { json!([{ "gid": A, "status": "active" }]) } else { json!([]) }).await;
    links.store().jobs.push(adding(A, false));
    links.store().jobs.push(Job { id: "job-2".into(), ..job(&[]) });
    links.in_flight.lock().unwrap().insert("job-1".into(), watch::channel(false).0);
    assert_eq!(links.view(vec![], vec![A.into()]).await.unwrap()["replaced"], json!([A]));
    links.share_owned();
    assert!(links.owned.read().unwrap().contains(A));
    let started = || links.in_flight.lock().unwrap().contains_key("job-2");
    links.settings.write().unwrap().max_concurrent = 1;
    links.admit_tick().await;
    assert!(!started());
    links.settings.write().unwrap().max_concurrent = 2;
    links.admit_tick().await;
    assert!(started());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn force_start_keeps_its_word_when_the_rule_changes_under_it() {
    let (links, dir, asked) = engine_with(|links, method, _| {
        if method == "aria2.unpause" {
            links.permits.end_at(5);
            links.permits.settle(5);
        }
        Ok(if method == "aria2.tellStatus" { json!({ "status": "paused" }) } else { json!(0) })
    })
    .await;
    links.permits.enable();
    assert_eq!(links.force_start(A).await, Ok(true));
    assert!(!links.permits.is_enabled());
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.unpause", "aria2.changePosition"]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn only_the_decision_that_started_a_job_starts_its_download() {
    let (links, dir, _) = engine(|_| json!("OK")).await;
    links.permits.enable();
    links.handed(&job(&[]), A, false, false);
    links.handed(&job(&[]), B, false, true);
    assert!(!links.permits.has(id(A)) && links.permits.has(id(B)));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_start_used_while_the_lists_are_read_leaves_the_decision_to_the_next_look() {
    let permits: Arc<Mutex<Option<Arc<aria2_core::request::request_group_man::StartPermits>>>> = Arc::default();
    let engines = Arc::clone(&permits);
    let (links, dir, asked) = engine(move |method| match method {
        "aria2.tellWaiting" => {
            // The engine starts the first row right after it told of it.
            let list = json!([{ "gid": A, "status": "waiting" }, { "gid": B, "status": "waiting" }]);
            engines.lock().unwrap().as_ref().unwrap().take(id(A));
            list
        }
        "aria2.tellActive" => json!([]),
        _ => json!({ "downloadSpeed": "0" }),
    })
    .await;
    *permits.lock().unwrap() = Some(Arc::clone(&links.permits));
    links.settings.write().unwrap().concurrent_below_kbps = 100;
    links.permits.enable();
    links.permits.grant(id(A));
    links.admit_tick().await;
    assert!(links.permits.list().is_empty(), "neither a second start nor one for the other row");
    // Nothing moves any more: now one of them gets a start.
    links.admit_tick().await;
    assert_eq!(links.permits.list(), [id(A)]);
    assert!(asked.lock().unwrap().iter().any(|m| m == "aria2.tellActive"));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn force_start_does_nothing_while_the_engine_starts_by_number() {
    let (links, dir, asked) = engine(|_| json!({ "status": "paused" })).await;
    links.settings.write().unwrap().concurrent_below_kbps = 100; // saved, not in force yet
    assert_eq!(links.force_start(A).await, Ok(false));
    assert!(asked.lock().unwrap().is_empty());
    links.permits.enable();
    assert_eq!(links.force_start(A).await, Ok(true));
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.unpause"], "its place in the queue stays");
    assert!(links.permits.has(id(A)));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_name_without_an_address_stays_with_its_own_mirror() {
    let (links, dir, _) = engine(|_| json!("OK")).await;
    let (first, second) = (plain("https://a.example/f.zip"), plain("https://b.example/f.zip"));
    let mut j = job(&["https://b.example/f.zip"]);
    j.mirrors.later("The connection to a.example failed".into(), 900, now());
    j.go_to(1);
    links.store().jobs.push(j);
    let after = links.store().waits_for("job-1", &first).expect("it waits, though another one is asked");
    assert!(links.store().note_unresolved("job-1", &first, after, "a.example"));
    assert!(links.store().jobs[0].unresolved.is_empty(), "the one in use has nothing to do with it");
    assert!(!links.store().note_unresolved("job-1", &first, after + 1, "late.example"), "of an earlier wait");
    let mut there: Job = serde_json::from_value(serde_json::to_value(&links.store().jobs[0]).unwrap()).unwrap();
    there.next_mirror("gone".to_string().into());
    assert!(there.unresolved == "a.example" && there.after == after && there.step == Step::Waiting);
    // It is kept as well when the second one's download runs by now.
    let taken = links.store().jobs[0].clone();
    links.handed(&taken, A, false, false);
    assert!(links.store().note_unresolved("job-1", &first, after, "a.example"));
    assert!(links.store().waits_for("job-1", &second).is_none());
    // And when that one failed and is a job once more. Its turn come round, the first keeps the name for a look at the rules.
    let h = links.store().downloads.remove(A).unwrap();
    let mut back = replacement::job_for("job-2".into(), h, 0, Path::new("out"), "f.zip", Map::new(), replacement::Next::Mirror(1));
    links.store().jobs.push(back.clone());
    links.store().note_moved(A, "job-2");
    assert!(links.store().note_unresolved("job-1", &first, after, "newer.example"));
    let mut old = serde_json::to_value(&back.mirrors).unwrap();
    old["list"][0]["after"] = json!(now() - 1);
    back.mirrors = serde_json::from_value(old).unwrap();
    back.go_to(0);
    assert!(back.unresolved == "a.example" && back.after >= now() + 10 && back.step == Step::Waiting);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_page_in_place_of_the_file_is_not_a_finished_download() {
    let (links, dir, _) = engine(|_| json!([{ "gid": A, "status": "complete", "completedLength": "20", "totalLength": "20" }])).await;
    links.handed(&job(&["https://b.example/f.zip"]), A, false, false);
    let returning = async || links.view(vec![], vec![A.into()]).await.unwrap()["returning"].clone();
    assert_eq!(returning().await[A], "Going on with another address");
    links.store().downloads.get_mut(A).unwrap().size = 20;
    assert_eq!(returning().await, json!({}));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resume_of_a_page_in_place_of_the_file_is_no_error() {
    let (links, dir, _) = engine(|_| json!({ "gid": A, "status": "complete", "completedLength": "20", "totalLength": "20" })).await;
    links.handed(&job(&["https://b.example/f.zip"]), A, false, false);
    assert_eq!(links.resume(A).await, Ok(A.to_string()));
    links.store().downloads.get_mut(A).unwrap().size = 20;
    assert!(links.resume(A).await.is_err(), "that one is the file");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_sign_in_typed_into_a_link_is_written_nowhere() {
    let (links, dir, asked) = engine(|_| json!(A)).await;
    let found = |kind, url: &str| {
        let mut f = crate::resolver::Found::default();
        (f.kind, f.url, f.name) = (kind, url.into(), Some("f.zip".into()));
        (f.state, f.referer) = (crate::resolver::State::Online, Some("https://me:typed@a.example/list".into()));
        f
    };
    let host = crate::resolver::Kind::Host("mediafire");
    let plan = || Plan { dir: Some(dir.join("out")), start: "paused".into(), ..Default::default() };
    links.add(vec![(0, Some(found(host, "https://me:typed@www.mediafire.com/file/1")))], plan()).await;
    links.add(vec![(0, Some(found(crate::resolver::Kind::Direct, "https://me:typed@a.example/f.zip"))), (1, Some(found(crate::resolver::Kind::Direct, "https://b.example/f.zip")))], plan()).await;
    let kept = serde_json::to_string(&*links.store()).unwrap();
    assert!(kept.contains("www.mediafire.com/file/1") && !kept.contains("typed"), "{kept}");
    assert!(asked.lock().unwrap().iter().any(|m| m == "aria2.addUri"), "the plain link is the engine's alone");
    assert_eq!(text::without_sign_in("ftp://me:typed@a.example/x"), "ftp://a.example/x");
    let _ = std::fs::remove_dir_all(&dir);
}
