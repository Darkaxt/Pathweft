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

pub(super) fn job(mirrors: &[&str]) -> Job {
    let h: Handed = serde_json::from_value(json!({ "source": { "kind": "direct", "url": "https://a.example/f.zip" }, "key": "k", "size": 100_000 })).unwrap();
    let mut j = replacement::job_for("job-1".into(), h, 0, Path::new("out"), "f.zip", Map::new(), replacement::Next::Restart);
    j.mirrors.add(Mirror::new(plain("https://a.example/f.zip"), None), mirrors.iter().map(|m| Mirror::new(plain(m), None)).collect());
    j
}

/// An error that leaves open whether the engine did it.
const LOST: &str = "The answer was lost";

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
            Err(e) => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": if e == LOST { -32000 } else { 1 }, "message": e } }),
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
                links.pause(Some("job-1"), true).unwrap();
                Ok(params[2]["gid"].clone())
            }
            // Resume all, before the engine has answered the pause.
            "aria2.pause" => {
                links.pause(None, false).unwrap();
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
    assert_eq!(*asked.lock().unwrap(), ["aria2.addUri", "aria2.pause", "aria2.unpauseChosen", "aria2.saveSession", "aria2.tellStatus"]);
    assert!(!early.load(std::sync::atomic::Ordering::SeqCst), "it is in one of the two saved lists at every moment");
    let s = links.store();
    let gid = s.downloads.keys().next().unwrap();
    assert!(s.jobs.is_empty() && links.permits.has(id(gid)));
    drop(s);
    let _ = std::fs::remove_dir_all(&dir);
}

async fn recovered(links: &Arc<Links>) {
    for going in links.after_restart() {
        going.await.unwrap();
    }
}

/// Nothing can be written over a folder.
pub(super) fn list_cannot_be_written(dir: &Path, so: bool) {
    let list = dir.join("links.json");
    if so {
        let _ = std::fs::remove_file(&list);
        std::fs::create_dir(&list).unwrap();
    } else {
        std::fs::remove_dir(&list).unwrap();
    }
}

#[tokio::test]
async fn what_cannot_be_written_down_did_not_happen() {
    use std::sync::atomic::{AtomicBool, AtomicU32, Ordering::SeqCst};
    let (saves, early) = (AtomicU32::new(0), Arc::new(AtomicBool::new(false)));
    let seen = Arc::clone(&early);
    let (links, dir, _) = engine_with(move |links, method, _| {
        if method == "aria2.saveSession" {
            match saves.fetch_add(1, SeqCst) {
                0 => list_cannot_be_written(&links.dir, true),
                1 => {
                    let s = links.store();
                    seen.store(s.jobs.len() != 1 || !s.downloads.is_empty() || links.permits.has(id(A)), SeqCst);
                    drop(s);
                    list_cannot_be_written(&links.dir, false);
                }
                _ => {}
            }
        }
        Ok(json!({ "gid": A, "status": "waiting" }))
    })
    .await;
    let j = adding(A, false);
    links.store().jobs.push(j.clone());
    list_cannot_be_written(&dir, true);
    assert!(links.pause(Some("job-1"), true).is_err(), "the user is told");
    assert!(!links.store().jobs[0].paused);
    list_cannot_be_written(&dir, false);
    links.permits.enable();
    links.settle(&j, A, Some(false), true).await;
    assert!(!early.load(SeqCst), "it was let go, or started, before that was written down");
    let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert!(saved.jobs.is_empty() && saved.downloads.contains_key(A) && links.permits.has(id(A)));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_page_goes_only_once_the_next_address_is_written_down() {
    let (links, dir, _) = engine(|_| json!({})).await;
    let file = dir.join("f.zip");
    std::fs::write(&file, b"page").unwrap();
    let row = json!({ "gid": A, "status": "complete", "completedLength": "4", "totalLength": "4", "writtenFile": bad_output::said_of(&file), "files": [{ "path": file }] });
    let j = Job { step: Step::Adding, gid: A.into(), ..job(&["https://b.example/f.zip"]) };
    let Work::File { source } = &j.work else { panic!() };
    links.store().jobs.push(j.clone());
    list_cannot_be_written(&dir, true);
    assert!(!links.job_again(&j, source, A, &row, true).await);
    assert!(file.exists() && links.store().jobs[0].step == Step::Adding);
    list_cannot_be_written(&dir, false);
    assert!(links.job_again(&j, source, A, &row, true).await);
    let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert!(!file.exists() && matches!(&saved.jobs[0].work, Work::File { source } if *source == plain("https://b.example/f.zip")));
    assert!(!saved.jobs[0].options.contains_key("auto-file-renaming"), "the name is free again");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_program_finds_its_file_again_after_a_stop_between_the_two_lists() {
    // The engine knows A only, paused.
    let rpc = mock_rpc(|method, params| match method {
        "aria2.tellWaiting" => answer(json!([{ "gid": A, "status": "paused", "totalLength": "100000", "completedLength": "7", "files": [{ "path": "D:/Out/f.zip" }] }])),
        "aria2.tellActive" | "aria2.tellStopped" => answer(json!([])),
        "aria2.tellStatus" if params[1] == B => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID b is not found" } }),
        _ => answer(json!({})),
    })
    .await;
    let (links, dir) = test_links(rpc.clone());
    let file = dir.join("programs.json");
    // The programs' list cannot be saved during the change, and the service stops right after it.
    let stopped_in = |links: &Arc<Links>, change: &dyn Fn(&Arc<Links>)| {
        let before = std::fs::read(&file).unwrap();
        std::fs::remove_file(&file).unwrap();
        std::fs::create_dir(&file).unwrap();
        change(links);
        std::fs::remove_dir(&file).unwrap();
        std::fs::write(&file, before).unwrap();
        Links::new(rpc.clone(), Arc::clone(&links.clients), Arc::clone(&links.settings), Default::default(), &dir, Default::default()).unwrap()
    };
    let sub = links.programs.with_file("job-1");
    links.store().jobs.push(job(&[]));
    let links = stopped_in(&links, &|l| assert!(l.handed(&job(&[]), A, false, false)));
    assert_eq!(links.programs.file_id(), A);
    assert!(links.store().renamed.is_empty() && std::fs::read_to_string(&file).unwrap().contains(A));
    assert_eq!(links.program_status(&sub).await.unwrap()["submission"]["state"], "paused");
    // The way back, a download that is a job once more.
    let links = stopped_in(&links, &|l| {
        let mut s = l.store();
        let job_2 = |h| replacement::job_for("job-2".into(), h, 7, Path::new("out"), "f.zip", Map::new(), replacement::Next::Restart);
        l.change_id(&mut s, A, "job-2", |s| s.replace_handed(A, job_2)).unwrap();
    });
    assert_eq!(links.programs.file_id(), "job-2");
    assert_eq!(links.program_status(&sub).await.unwrap()["submission"]["state"], "waiting");
    // It finished right before the stop: the engine forgot it, the history did not.
    assert!(links.keep_finish(&json!({ "gid": B, "status": "complete", "totalLength": "100000", "files": [{ "path": "D:/Out/f.zip" }] })));
    links.store().jobs = vec![Job { id: "job-2".into(), ..adding(B, false) }];
    recovered(&links).await;
    let told = links.program_status(&sub).await.unwrap();
    assert_eq!((&told["submission"]["state"], &told["submission"]["files"][0]["path"]), (&json!("complete"), &json!("D:\\Out\\f.zip")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_job_becomes_another_ones_mirror_in_one_saved_step() {
    let (links, dir, _) = engine(|_| json!("OK")).await;
    links.programs.with_file("job-2");
    let mut named = Job { id: "job-2".into(), unnamed: true, ..job(&[]) };
    links.store().jobs = vec![Job { paused: true, ..job(&[]) }, named.clone()];
    let key = path_key(Path::new("out"), "f.zip");
    let mine = || vec![Mirror::new(plain("https://b.example/f.zip"), None)];
    list_cannot_be_written(&dir, true);
    links.join(&[], &key, Some((100_000, None)), mine(), Some((&mut named, "f.zip"))).await.unwrap();
    {
        let s = links.store();
        assert!(s.jobs.len() == 2 && !s.jobs[0].mirrors.several() && s.jobs[1].after > now() && s.renamed.is_empty());
    }
    assert_eq!(links.programs.file_id(), "job-2");
    list_cannot_be_written(&dir, false);
    // The programs' list cannot be saved now: what is written down with the change brings it there at the next start.
    std::fs::remove_file(dir.join("programs.json")).unwrap();
    std::fs::create_dir(dir.join("programs.json")).unwrap();
    assert_eq!(links.join(&[], &key, Some((100_000, None)), mine(), Some((&mut named, "f.zip"))).await.as_deref(), Some("job-1"));
    let saved: Store = serde_json::from_slice(&std::fs::read(dir.join("links.json")).unwrap()).unwrap();
    assert!(saved.jobs.len() == 1 && saved.jobs[0].mirrors.several());
    assert_eq!(saved.renamed, [("job-2".to_string(), "job-1".to_string())]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resume_all_that_cannot_be_written_down_starts_nothing() {
    let (links, dir, asked) = engine(|_| json!("OK")).await;
    links.store().jobs.push(adding(A, true));
    list_cannot_be_written(&dir, true);
    assert!(links.resume_all().await.is_err());
    assert!(links.store().jobs[0].paused && asked.lock().unwrap().is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_hand_over_that_cannot_be_looked_up_holds_up_no_other() {
    let (links, dir, _) = engine_with(|_, method, params| if method == "aria2.tellStatus" && params[1] == A { Err(LOST) } else { Ok(json!({ "gid": B, "status": "waiting" })) }).await;
    links.store().jobs = vec![adding(A, false), Job { id: "job-2".into(), ..adding(B, false) }];
    let mut going = links.after_restart();
    assert_eq!(links.in_flight.lock().unwrap().len(), 2, "their rows get no start meanwhile");
    going.pop().unwrap().await.unwrap();
    going.pop().unwrap().abort();
    let s = links.store();
    assert!(s.downloads.contains_key(B) && s.jobs.len() == 1 && s.jobs[0].gid == A);
    drop(s);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_restart_finds_out_by_the_id_what_became_of_a_hand_over() {
    let paused = std::sync::atomic::AtomicBool::new(false);
    let (links, dir, asked) = engine_with(move |_, method, params| match method {
        "aria2.tellStatus" if params[1] == A => Ok(json!({ "status": if paused.load(std::sync::atomic::Ordering::SeqCst) { "paused" } else { "waiting" } })),
        "aria2.pause" => {
            paused.store(true, std::sync::atomic::Ordering::SeqCst);
            Ok(json!("OK"))
        }
        "aria2.tellStatus" => Err("GID 000000000000000b is not found"),
        _ => Ok(json!("OK")),
    })
    .await;
    links.store().jobs.push(adding(A, true));
    recovered(&links).await;
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.pause", "aria2.saveSession", "aria2.tellStatus"]);
    assert!(links.store().jobs.is_empty() && links.store().downloads.contains_key(A));
    links.store().jobs.push(adding(B, true));
    recovered(&links).await;
    let s = links.store();
    assert!(s.jobs[0].step == Step::Waiting && s.jobs[0].gid.is_empty() && s.jobs[0].paused && s.downloads.len() == 1);
    drop(s);
    // One whose finish is noted does not start over.
    links.store().jobs = vec![adding(B, false)];
    assert!(links.keep_finish(&json!({ "gid": B, "status": "complete", "files": [{ "path": "D:/Out/f.zip" }] })));
    recovered(&links).await;
    assert!(links.store().jobs.is_empty() && links.store().downloads.len() == 1);
    let _ = std::fs::remove_dir_all(&dir);
}

/// An engine with one row in the given state, whose pause works.
fn row_in(state: Arc<Mutex<Value>>) -> impl Fn(&str) -> Result<Value, &'static str> + Send + Sync + 'static {
    move |method| {
        let mut row = state.lock().unwrap();
        let turn = |row: &mut Value, from: &[&str], to: &str| {
            if !from.contains(&row["status"].as_str().unwrap()) {
                return Err("GID#a cannot be changed now");
            }
            row["status"] = json!(to);
            Ok(json!(A))
        };
        match method {
            "aria2.pause" => turn(&mut row, &["active", "waiting"], "paused"),
            "aria2.unpause" | "aria2.unpauseChosen" => turn(&mut row, &["paused"], "waiting"),
            "aria2.tellStatus" => Ok(row.clone()),
            "aria2.getOption" | "aria2.getGlobalOption" => Ok(json!({})),
            _ => Ok(json!("OK")),
        }
    }
}

#[tokio::test]
async fn a_lost_answer_to_a_pause_is_no_answer() {
    let state = Arc::new(Mutex::new(json!({ "gid": A, "status": "waiting" })));
    let row = row_in(Arc::clone(&state));
    let (links, dir, _) = engine_with(move |links, method, _| {
        let answer = row(method);
        if method == "aria2.pause" {
            // It is paused, nobody is told, and the user resumes it.
            links.pause(Some("job-1"), false).unwrap();
            return Err(LOST);
        }
        answer
    })
    .await;
    let j = adding(A, true);
    links.store().jobs.push(j.clone());
    links.settle(&j, A, Some(false), false).await;
    assert_eq!(state.lock().unwrap()["status"], "waiting");
    assert!(links.store().jobs.is_empty() && links.store().downloads.contains_key(A));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn it_stays_a_job_as_long_as_the_engine_cannot_save_it_and_nobody_else_adds_it_again() {
    let saves = std::sync::atomic::AtomicU32::new(0);
    let (links, dir, _) = engine_with(move |links, method, _| {
        let s = links.store();
        let here = s.jobs.first().is_some_and(|j| j.step == Step::Adding && j.gid == A) && s.downloads.is_empty();
        drop(s);
        match method {
            _ if !here || links.reserve_replacement(A).is_some() => Err("It was let go too early"),
            "aria2.saveSession" if saves.fetch_add(1, std::sync::atomic::Ordering::SeqCst) < 2 => Err("disk full"),
            "aria2.saveSession" if links.store().jobs[0].note.is_empty() => Err("Nobody says why"),
            _ => Ok(json!({ "gid": A, "status": "error", "errorCode": "29" })),
        }
    })
    .await;
    let j = Job { step: Step::Adding, gid: A.into(), ..job(&["https://b.example/f.zip"]) };
    links.store().jobs.push(j.clone());
    links.settle(&j, A, Some(false), false).await;
    assert!(links.store().downloads[A].mirrors.several() && links.store().jobs.is_empty());
    assert!(links.reserve_replacement(A).is_some(), "now its failure is looked at");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn what_ends_before_it_is_handed_over_is_saved_as_what_it_was() {
    let ended = |status: &str, got: &str| json!({ "gid": A, "status": status, "completedLength": got, "totalLength": got, "files": [{ "path": "D:/Pathweft-none/f.zip" }] });
    let state = Arc::new(Mutex::new(ended("complete", "100000")));
    let row = row_in(Arc::clone(&state));
    let (links, dir, _) = engine_with(move |_, method, _| row(method)).await;
    let two = |paused| Job { step: Step::Adding, gid: A.into(), paused, ..job(&["https://b.example/f.zip"]) };
    let saved = || serde_json::from_slice::<Store>(&std::fs::read(links.dir.join("links.json")).unwrap()).unwrap();
    // The file.
    links.store().jobs.push(two(false));
    links.settle(&two(false), A, Some(false), false).await;
    assert!(links.finished.has(A) == Ok(true) && links.store().jobs.is_empty() && links.store().downloads.contains_key(A));
    // A page: the next address, written down before anything else is.
    links.store().downloads.clear();
    *state.lock().unwrap() = ended("complete", "20");
    links.store().jobs.push(two(false));
    links.settle(&two(false), A, Some(false), false).await;
    let s = saved();
    assert!(s.downloads.is_empty() && s.jobs[0].step == Step::Waiting && s.jobs[0].gid.is_empty() && !s.jobs[0].paused);
    assert!(matches!(&s.jobs[0].work, Work::File { source } if *source == plain("https://b.example/f.zip")));
    // A failure the user paused.
    links.store().jobs.clear();
    *state.lock().unwrap() = ended("error", "20");
    links.store().jobs.push(two(true));
    links.settle(&two(true), A, Some(false), false).await;
    let s = saved();
    assert!(s.downloads.is_empty() && s.jobs[0].paused && s.jobs[0].step == Step::Waiting && s.jobs[0].had == 20);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_page_is_told_also_when_its_row_is_handed_over_while_the_list_is_read() {
    let (links, dir, _) = engine_with(|links, method, _| {
        if method == "aria2.tellStopped" {
            links.handed(&job(&["https://b.example/f.zip"]), A, false, false);
        }
        Ok(json!([{ "gid": A, "status": "complete", "completedLength": "20", "totalLength": "20" }]))
    })
    .await;
    links.store().jobs.push(adding(A, false));
    // Both addresses are the job's own by the time it is handed over.
    links.store().jobs[0].mirrors = job(&["https://b.example/f.zip"]).mirrors;
    let seen = links.view(vec![], vec![A.into()]).await.unwrap();
    assert!(seen["jobs"] == json!([]) && seen["returning"][A] == "Going on with another address", "{seen}");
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

/// A row that could start said "525" for an hour after the site had said it, and 0 % of a file that was half here.
#[tokio::test]
async fn a_row_without_a_place_says_so_and_shows_what_is_already_here() {
    let active: Vec<Value> = (0..16).map(|i| json!({ "gid": format!("{i:016x}"), "status": "active", "downloadSpeed": "1" })).collect();
    let (links, dir, _) = engine(move |method| match method {
        "aria2.tellActive" => json!(active),
        "aria2.getGlobalStat" => json!({ "downloadSpeed": "16" }),
        _ => json!([]),
    })
    .await;
    links.store().jobs.push(Job { note: "a.example has a fault at the moment (525)".into(), size: 100, had: 40, ..job(&[]) });
    let sub = links.programs.with_file("job-1");
    links.settings.write().unwrap().max_concurrent = 3;
    let row = || async { links.view(vec![], vec![]).await.unwrap()["jobs"][0].clone() };
    let first = row().await;
    assert!(first["note"] == "for its turn, 3 at once" && first["done"] == 40, "{first}");
    let told = links.program_status(&sub).await.unwrap()["submission"]["files"][0].clone();
    assert!(told["note"] == first["note"] && told["done"] == 40, "{told}");
    links.settings.write().unwrap().concurrent_below_kbps = 5000;
    assert_eq!(row().await["note"], "for its turn");
    links.admit_tick().await;
    assert_eq!(row().await["note"], "for its turn, 16 at once is the most");
    // One that waits for the site, is on its way or is paused keeps its own words.
    let own = "a.example has a fault at the moment (525)";
    links.store().jobs[0].after = now() + 300;
    assert_eq!(row().await["note"], own);
    links.store().jobs[0].after = 0;
    links.in_flight.lock().unwrap().insert("job-1".into(), watch::channel(false).0);
    assert_eq!(row().await["note"], own);
    links.in_flight.lock().unwrap().clear();
    links.store().jobs[0].paused = true;
    assert_eq!(row().await["note"], own);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn force_start_keeps_its_word_when_the_rule_changes_under_it() {
    let (links, dir, asked) = engine_with(|links, method, _| {
        if method == "aria2.unpauseChosen" {
            links.permits.end_at(5);
            links.permits.settle(5);
        }
        Ok(if method == "aria2.tellStatus" { json!({ "status": "paused" }) } else { json!(0) })
    })
    .await;
    links.permits.enable();
    assert_eq!(links.force_start(A, false).await, Ok((true, false)));
    assert!(!links.permits.is_enabled());
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.unpauseChosen", "aria2.changePosition"]);
    let _ = std::fs::remove_dir_all(&dir);
    // Refused its place in the line: done only if it runs.
    for (then, done) in [("active", true), ("waiting", false)] {
        let resumed = std::sync::atomic::AtomicBool::new(false);
        let (links, dir, _) = engine_with(move |links, method, _| match method {
            "aria2.unpauseChosen" => {
                resumed.store(true, std::sync::atomic::Ordering::SeqCst);
                links.permits.end_at(5);
                links.permits.settle(5);
                Ok(json!(A))
            }
            "aria2.tellStatus" => Ok(json!({ "status": if resumed.load(std::sync::atomic::Ordering::SeqCst) { then } else { "paused" } })),
            _ => Err("GID#a not found in the waiting queue"),
        })
        .await;
        links.permits.enable();
        assert_eq!(links.force_start(A, false).await.is_ok(), done);
        let _ = std::fs::remove_dir_all(&dir);
    }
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
    assert_eq!(links.force_start(A, false).await, Ok((false, false)));
    assert!(asked.lock().unwrap().is_empty());
    links.permits.enable();
    assert_eq!(links.force_start(A, false).await, Ok((true, false)));
    assert_eq!(*asked.lock().unwrap(), ["aria2.tellStatus", "aria2.unpauseChosen"], "its place in the queue stays");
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
    let mut h = links.store().downloads.remove(A).unwrap();
    h.after_a_start(); // also after the service was started again meanwhile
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

/// DL-38 (#607): a typed name is one name like the others.
/// #612: a download that waited once already has a size in the list, and the site declares another one before it fails again.
#[tokio::test]
async fn a_later_try_keeps_the_size_the_site_declared() {
    for (total, mirrors, by_hand, size) in [("8", &[][..], false, 8), ("8", &[][..], true, 8), ("0", &[][..], false, 10), ("8", &["https://b.example/f.zip"][..], false, 10)] {
        let (links, dir, _) = engine_with(move |links, method, _| {
            let row = json!({ "gid": A, "status": "error", "errorCode": "29", "errorMessage": "Recoverable error: Server returned error: 503", "completedLength": "3", "totalLength": total, "files": [{ "path": links.data_dir().join("f.zip"), "uris": [{ "uri": "https://a.example/f.zip" }] }] });
            Ok(match method {
                "aria2.tellStopped" => json!([row]),
                "aria2.tellActive" | "aria2.tellWaiting" => json!([]),
                "aria2.tellStatus" => row,
                "aria2.getOption" => json!({ "out": "f.zip", "pathweft-size": "10" }),
                "aria2.getGlobalStat" => json!({ "numStopped": "1", "numStoppedTotal": "1" }),
                "aria2.getGlobalOption" => json!({}),
                _ => json!("OK"),
            })
        })
        .await;
        links.handed(&job(mirrors), A, false, false);
        links.store().downloads.get_mut(A).unwrap().size = 10;
        if by_hand {
            links.add_again(A).await.unwrap();
        } else {
            links.freshen().await;
        }
        let s = links.store();
        let j = &s.jobs[0];
        assert_eq!((s.jobs.len(), j.known_size(&plain("https://a.example/f.zip")), j.had), (1, Some((size, None)), 3), "{total} {by_hand}");
        drop(s);
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// #612: a plain link no list has a record of, tried again by the user, by itself, or by Byparr and the site sign-ins.
#[tokio::test]
async fn every_next_try_of_a_plain_link_has_the_size_the_site_declared() {
    let one: &'static [&'static str] = &["https://a.example/f.zip"];
    let two: &'static [&'static str] = &["https://a.example/f.zip", "https://b.example/f.zip"];
    let video: &'static [&'static str] = &["https://a.example/f.M3U8?x=1"];
    for (total, found, from, size) in [
        ("8", Some("10"), one, Some("8")),
        ("8", Some("0"), one, Some("8")),
        ("8", None, one, Some("8")),
        ("0", Some("10"), one, Some("10")),
        ("0", Some("0"), one, Some("0")),
        ("0", None, one, None),
        ("8", Some("10"), two, Some("10")),
        ("8", None, video, None),
    ] {
        let found = found.map(|f| json!({ "out": "f.zip", "pathweft-size": f })).unwrap_or(json!({ "out": "f.zip" }));
        let options = found.as_object().unwrap().clone();
        for way in 0..3 {
            let (sent, found) = (Arc::<Mutex<Vec<Value>>>::default(), found.clone());
            let kept = Arc::clone(&sent);
            let (links, dir, _) = engine_with(move |links, method, params| {
                let uris: Vec<Value> = from.iter().map(|u| json!({ "uri": u })).collect();
                let row = json!({ "gid": A, "status": "error", "errorCode": "29", "errorMessage": "Recoverable error: Server returned error: 503", "completedLength": "3", "totalLength": total, "files": [{ "path": links.data_dir().join("f.zip"), "uris": uris }] });
                Ok(match method {
                    "aria2.addUri" => {
                        kept.lock().unwrap().push(params[2].clone());
                        params[2]["gid"].clone()
                    }
                    "aria2.tellStopped" => json!([row]),
                    "aria2.tellActive" | "aria2.tellWaiting" => json!([]),
                    "aria2.tellStatus" => row,
                    "aria2.getOption" => found.clone(),
                    "aria2.getGlobalStat" => json!({ "numStopped": "1", "numStoppedTotal": "1" }),
                    "aria2.getGlobalOption" => json!({}),
                    _ => json!("OK"),
                })
            })
            .await;
            let said = format!("{total} {from:?} {way}");
            match way {
                0 => drop(links.add_again(A).await.unwrap()),
                1 => drop(links.replace_if_failed(A, &[from[0].into()], &options).await.unwrap()),
                _ => links.freshen().await,
            }
            if way < 2 {
                assert_eq!(sent.lock().unwrap()[0].get("pathweft-size").and_then(Value::as_str), size, "{said}");
            } else {
                let s = links.store();
                assert_eq!(s.jobs[0].options.get("pathweft-size").and_then(Value::as_str), size, "{said}");
                assert_eq!(s.jobs[0].known_size(&plain(from[0])), size.map(|n| (n.parse().unwrap(), None)), "{said}");
                drop(s);
            }
            let _ = std::fs::remove_dir_all(&dir);
        }
    }
}

/// #612: it failed before it was handed over, while the user had paused it.
#[tokio::test]
async fn a_job_that_failed_before_its_hand_over_has_the_size_the_site_declared() {
    for (mirrors, size) in [(&[][..], 8), (&["https://b.example/f.zip"][..], 10)] {
        let (links, dir, _) = engine(|method| if method == "aria2.getOption" { json!({ "pathweft-size": "10" }) } else { json!({}) }).await;
        let row = json!({ "gid": A, "status": "error", "completedLength": "3", "totalLength": "8", "files": [{ "path": dir.join("f.zip"), "uris": [{ "uri": "https://a.example/f.zip" }] }] });
        let j = Job { step: Step::Adding, gid: A.into(), paused: true, size: 10, ..job(mirrors) };
        let Work::File { source } = &j.work else { panic!() };
        links.store().jobs.push(j.clone());
        assert!(links.job_again(&j, source, A, &row, false).await);
        let s = links.store();
        let j = &s.jobs[0];
        assert_eq!((j.size, j.options["pathweft-size"].as_str(), j.paused), (size, Some(size.to_string().as_str()), true));
        drop(s);
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn a_typed_name_does_not_go_on_with_another_file() {
    let added = Arc::<Mutex<Vec<String>>>::default();
    let kept = Arc::clone(&added);
    let (links, dir, _) = engine_with(move |_, method, params| {
        if method == "aria2.addUri" {
            kept.lock().unwrap().push(params.to_string());
            return Ok(json!(A));
        }
        Ok(json!([]))
    })
    .await;
    std::fs::write(dir.join("film.zip"), b"abc").unwrap();
    for size in [9, 3] {
        let mut found = crate::resolver::Found::default();
        (found.kind, found.url, found.name) = (crate::resolver::Kind::Direct, "https://a.example/other.zip".into(), Some("other.zip".into()));
        (found.size, found.state) = (Some(size), crate::resolver::State::Online);
        let options = Map::from_iter([("out".to_string(), json!("film.zip"))]);
        links.add(vec![(0, Some(found))], super::Plan { dir: Some(dir.clone()), options, start: "now".into(), ..Default::default() }).await;
    }
    let added = added.lock().unwrap();
    assert!(added.len() == 2 && added[0].contains(r#""out":"film (2).zip""#) && added[1].contains(r#""out":"film.zip""#), "{added:?}");
    let _ = std::fs::remove_dir_all(&dir);
}
