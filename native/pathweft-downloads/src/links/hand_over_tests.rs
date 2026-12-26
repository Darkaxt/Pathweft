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

#[tokio::test]
async fn a_pause_during_the_add_goes_with_the_download() {
    let (links, dir, asked) = engine(|_| json!("OK")).await;
    links.permits.enable();
    let taken = job(&[]);
    links.store().jobs.push(Job { step: Step::Adding, ..taken.clone() });
    assert_eq!(links.pause(Some("job-1"), true), 1);
    links.handed(&taken, A.into(), true);
    assert!(!links.permits.has(id(A)) && links.store().downloads[A].pausing);
    let saved: Store = serde_json::from_value(serde_json::to_value(&*links.store()).unwrap()).unwrap();
    assert!(saved.downloads[A].pausing, "a stop of the service does not lose it");
    links.pause_handed().await;
    links.pause_handed().await;
    assert_eq!(*asked.lock().unwrap(), ["aria2.pause"]);
    assert!(!links.store().downloads[A].pausing);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn only_the_decision_that_started_a_job_starts_its_download() {
    let (links, dir, _) = engine(|_| json!("OK")).await;
    links.permits.enable();
    links.handed(&job(&[]), A.into(), false);
    links.handed(&job(&[]), B.into(), true);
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
    links.handed(&taken, A.into(), false);
    assert!(links.store().note_unresolved("job-1", &first, after, "a.example"));
    assert!(links.store().waits_for("job-1", &second).is_none());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_page_in_place_of_the_file_is_not_a_finished_download() {
    let (links, dir, _) = engine(|_| json!([{ "gid": A, "status": "complete", "completedLength": "20", "totalLength": "20" }])).await;
    links.handed(&job(&["https://b.example/f.zip"]), A.into(), false);
    let returning = async || links.view(vec![], vec![A.into()]).await.unwrap()["returning"].clone();
    assert_eq!(returning().await[A], "Going on with another address");
    links.store().downloads.get_mut(A).unwrap().size = 20;
    assert_eq!(returning().await, json!({}));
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
