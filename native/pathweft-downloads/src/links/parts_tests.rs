//! A long folder that a program takes in several submissions (MEGA-R4), and the limit that holds through everything (MEGA-R1, MEGA-R9).

use super::super::super::LATER;
use super::*;
use crate::server::Api;

/// The next submission of "a program": its key, what it takes, and whether the list stays.
fn order(s: &Service, program: &str, key: &str, id: &str, take: &[&str], keep: bool) -> Value {
    let take: Vec<Value> = take.iter().map(|t| json!({ "source": t })).collect();
    json!({ "program": program, "name": program, "key": key, "fingerprint": json!(take).to_string(), "folder": s.out.to_string_lossy(), "id": id, "take": take, "keep": keep })
}

fn api(s: &Service) -> Arc<Api> {
    Api::new("s", Arc::clone(&s.links), Default::default(), String::new())
}

/// A finished list: its id, and the source of each link by its name.
async fn listed(api: &Arc<Api>, text: &str) -> (String, HashMap<String, String>) {
    let id = api.call("pathweft.resolve", &json!({ "text": text, "torbox": false })).await.unwrap()["id"].as_str().unwrap().to_string();
    let v = until("the links are read", async || Some(api.call("pathweft.resolveStatus", &json!({ "id": id })).await.unwrap()).filter(|v| v["state"] == "done")).await;
    let links = v["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap());
    (id, links.map(|l| (l["name"].as_str().unwrap().to_string(), l["source"].as_str().unwrap().to_string())).collect())
}

fn submission(v: &Value) -> &str {
    v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}"))
}

#[tokio::test]
async fn a_long_folder_is_taken_in_parts_and_each_file_once() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    site.many.store(20_001, SeqCst);
    let s = Service::start(&dir, &site, 4).await;
    let api = api(&s);
    let (id, of) = listed(&api, &format!("{}\n{}", folder_link(), file_link("AAAAbbbb", &site.files["AAAAbbbb"].key))).await;
    // The ordinary link beside the folder has kept its place.
    assert_eq!(of.len(), 20_004);
    let asked = site.questions.load(SeqCst);
    let first = order(&s, "one", "k1", &id, &[&of["20000.bin"], &of["film.bin"]], true);
    // The same request twice at once, as when the first answer was lost.
    let (a, b) = tokio::join!(api.call("pathweft.submissionAdd", &first), api.call("pathweft.submissionAdd", &first));
    let (a, b) = (a.unwrap(), b.unwrap());
    assert_eq!(submission(&a), submission(&b));
    assert_eq!(a["submission"]["files"].as_array().unwrap().len(), 2);
    let mut other = first.clone();
    other["fingerprint"] = json!("other");
    assert_eq!(api.call("pathweft.submissionAdd", &other).await.unwrap()["refused"], "key_used");
    let again = api.call("pathweft.submissionAdd", &order(&s, "one", "k2", &id, &[&of["7.bin"], &of["20000.bin"]], true)).await.unwrap();
    assert!(again["refused"] == "taken_already" && again["message"].as_str().unwrap().contains("20000.bin"), "{again}");
    // Nothing of the refused one was added. The next is the last: the list ends with it.
    let second = api.call("pathweft.submissionAdd", &order(&s, "one", "k3", &id, &[&of["7.bin"]], false)).await.unwrap();
    assert_ne!(submission(&second), submission(&a));
    assert_eq!(api.call("pathweft.submissionAdd", &order(&s, "one", "k4", &id, &[&of["8.bin"]], true)).await.unwrap()["refused"], "session_expired");
    assert_eq!(submission(&api.call("pathweft.submissionAdd", &first).await.unwrap()), submission(&a));
    s.ended("complete", 3).await;
    let mut there: Vec<String> = walk(&dir.out());
    there.sort();
    assert_eq!(there, ["20000.bin", "7.bin", "film.bin"]);
    // Each file asked for its address, and nobody for the list.
    assert_eq!(site.questions.load(SeqCst) - asked, 3);
    s.end().await;
}

#[tokio::test]
async fn a_whole_long_folder_is_added_in_time() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    site.many.store(20_001, SeqCst);
    let s = Service::start(&dir, &site, 4).await;
    let api = api(&s);
    let (id, of) = listed(&api, &folder_link()).await;
    let began = std::time::Instant::now();
    let r = api.call("pathweft.addResolved", &json!({ "id": id, "links": (0..of.len()).collect::<Vec<_>>(), "start": "paused" })).await.unwrap();
    // Pathweft's window waits a minute for the answer.
    assert!(began.elapsed() < Duration::from_secs(20), "{:?}", began.elapsed());
    assert_eq!((r["jobs"].as_array().unwrap().len(), r["errors"].as_array().unwrap().len()), (of.len(), 0));
    println!("{} files in {:?}", of.len(), began.elapsed());
    s.end().await;
}

fn walk(dir: &std::path::Path) -> Vec<String> {
    let inside = std::fs::read_dir(dir).unwrap().map(|e| e.unwrap());
    inside.flat_map(|e| if e.path().is_dir() { walk(&e.path()) } else { vec![e.file_name().to_string_lossy().into_owned()] }).collect()
}

#[tokio::test]
async fn a_pages_list_stays_with_the_program_that_began_it() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let api = api(&s);
    let (id, of) = listed(&api, &folder_link()).await;
    api.from_pages.add(id.clone(), None);
    // Refused, it is still everybody's.
    assert_eq!(api.call("pathweft.submissionAdd", &order(&s, "one", "k0", &id, &["none"], true)).await.unwrap()["refused"], "not_in_list");
    assert_eq!(api.from_pages.count(), 1);
    submission(&api.call("pathweft.submissionAdd", &order(&s, "one", "k1", &id, &[&of["one.bin"]], true)).await.unwrap());
    assert_eq!(api.from_pages.count(), 0);
    let rest = [of["two.bin"].as_str()];
    assert_eq!(api.call("pathweft.submissionAdd", &order(&s, "two", "k1", &id, &rest, true)).await.unwrap()["refused"], "session_expired");
    assert!(api.call("pathweft.addResolved", &json!({ "id": id, "links": [1] })).await.is_err());
    assert_eq!(api.call("pathweft.resolveCancel", &json!({ "id": id, "program": "two" })).await.unwrap(), json!({ "cancelled": false, "waits": false }));
    // A refusal in between gives nothing back.
    assert_eq!(api.call("pathweft.submissionAdd", &order(&s, "one", "k2", &id, &[&of["one.bin"]], true)).await.unwrap()["refused"], "taken_already");
    assert_eq!(api.from_pages.count(), 0);
    // With its last file it ends, whatever was asked for.
    submission(&api.call("pathweft.submissionAdd", &order(&s, "one", "k3", &id, &rest, true)).await.unwrap());
    assert!(api.call("pathweft.resolveStatus", &json!({ "id": id })).await.is_err());
    s.end().await;
}

#[tokio::test]
async fn nothing_shortens_the_wait_at_the_limit() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
    *site.limit.lock().unwrap() = Some((7200, "-17"));
    s.add(&session, 1).await;
    let waits = async |s: &Service| until("it waits", async || s.links.store().jobs.iter().find(|j| j.step == Step::Waiting && j.after > now() + 60).map(|j| (j.id.clone(), j.after))).await;
    let (job, ends) = waits(&s).await;
    let asked = site.questions.load(SeqCst);
    *site.limit.lock().unwrap() = None;
    for _ in 0..2 {
        s.links.pause(Some(&job), true).unwrap();
        s.links.pause(Some(&job), false).unwrap();
        let (_, again) = waits(&s).await;
        assert!(again.abs_diff(ends) <= 5, "{again} for {ends}");
    }
    s.end().await;
    // The same after a restart, also when it is resumed at once.
    let s = Service::start(&dir, &site, 4).await;
    s.links.pause(Some(&job), false).unwrap();
    let (_, again) = waits(&s).await;
    assert!(again.abs_diff(ends) <= 5 && site.questions.load(SeqCst) == asked && site.sent.lock().unwrap().is_empty());
    // Then it goes on by itself, once.
    LATER.set(7300);
    s.ended("complete", 1).await;
    assert_eq!((site.questions.load(SeqCst), site.given.load(SeqCst)), (asked + 1, 1));
    LATER.set(0);
    s.end().await;
}

#[tokio::test]
async fn only_more_than_five_gib_waits_for_a_paid_account() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
    let plan = Plan { dir: Some(s.out.clone()), start: "paused".into(), ..Default::default() };
    s.links.add(session.take(&[0]), plan).await;
    let Work::File { source } = s.links.store().jobs[0].work.clone() else { unreachable!() };
    let limit = 5u64 << 30;
    for (on, size, held) in [(false, limit + 1, false), (true, limit, false), (true, limit + 1, true)] {
        s.links.settings.write().unwrap().mega.large_need_paid = on;
        assert_eq!(s.links.large_file_gate_before(&source, size, s.links.signed_in("mega").as_ref()).await.is_err(), held, "{on} {size}");
    }
    s.end().await;
}
