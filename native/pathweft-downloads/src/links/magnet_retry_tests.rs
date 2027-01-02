//! A magnet that failed before its description came is tried again by itself while its torrent is in the list by then (#984).

use super::*;
use crate::links::LATER;

/// It has failed and waits for its next try.
async fn waits(s: &Service, failed: &str) {
    s.ended("error", 1).await;
    until("it waits", async || (s.links.magnets.next(failed) > 0).then_some(())).await;
    let view = s.links.view(vec![failed.into()], Vec::new()).await.unwrap();
    assert!(view["returning"][failed].as_str().is_some_and(|why| why.contains("again in")) && view["jobs"] == json!([]), "{view}");
    assert_eq!(rows_of(s).await.len(), 2);
}

async fn both_places(s: &Service, swarm: &Swarm, there: &str, program: Option<&str>) {
    swarm.seed.allow.send_replace(ALL);
    go_on(s, there).await;
    // A program's file that is chosen after the torrent has ended brings it back under another id.
    let there = until("both files are complete", async || {
        let now = s.links.store().moved.get(there).map_or_else(|| there.to_string(), |(to, _)| to.clone());
        let files = s.links.torrent_files(&now).await.ok()?;
        [1, 2].iter().all(|n| files.iter().any(|f| f.index == *n && f.state == "complete")).then_some(now)
    })
    .await;
    let there = there.as_str();
    all_there(s, swarm, there, &[(1, ""), (1, "second"), (2, "second")]).await;
    let Some(id) = program else { return };
    let files = until("the program has its files", async || {
        let files = s.links.program_status(id).await.ok()?["submission"]["files"].as_array()?.clone();
        (files.len() == 2 && files.iter().all(|f| f["state"] == "complete")).then_some(files)
    })
    .await;
    for (n, file) in (1..).zip(&files) {
        assert_eq!(file["download"], *there, "{file}");
        assert!(file["path"].as_str().is_some_and(|p| p.replace('/', "\\").ends_with(&format!("second\\Set\\n{n}.bin"))), "{file}");
    }
}

#[tokio::test]
async fn an_automatic_retry_joins_the_torrent_with_both_places() {
    for by_program in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let mut id = None;
        let (there, failed) = unnamed_saved(&dir, &swarm, true, "select-file=1,2", |s, second| id = by_program.then(|| s.links.programs.with_file(second))).await;
        LATER.set(0);
        let s = start(&dir).await;
        waits(&s, &failed).await;
        LATER.set(130);
        joined(&s).await;
        let plain = { let store = s.links.store(); (store.jobs.len(), store.downloads.len()) };
        assert_eq!(plain, (0, 0), "it is no plain link");
        both_places(&s, &swarm, &there, id.as_deref()).await;
        s.end().await;
    }
}

#[tokio::test]
async fn an_automatic_retry_whose_answer_is_lost_still_joins() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let (there, failed) = unnamed_saved(&dir, &swarm, true, "select-file=1,2", |_, _| ()).await;
    let s = unnamed_started(&dir, &failed).await;
    // The same service, but for one answer of its engine.
    let Service { rpc, links, stop, engine, rounds, out } = s;
    stop.send(true).unwrap();
    rounds.await.unwrap();
    let (permits, settings) = (Arc::clone(&links.permits), Arc::clone(&links.settings));
    drop(links);
    let (port, adds) = losing(rpc.url().to_string(), "aria2.addUri").await;
    let clients = Arc::new(RwLock::new(Clients::new(Default::default()).unwrap()));
    let links = Links::new(RpcClient::new(port, "s").unwrap(), clients, settings, permits, &dir.0, Default::default()).unwrap();
    let (stop, stopped) = watch::channel(false);
    let rounds = tokio::spawn(Arc::clone(&links).run(stopped));
    let s = Service { rpc, links, stop, engine, rounds, out };
    waits(&s, &failed).await;
    LATER.set(130);
    joined(&s).await;
    assert_eq!(adds.load(SeqCst), 1, "it was not added a second time");
    both_places(&s, &swarm, &there, None).await;
    s.end().await;
}

#[tokio::test]
async fn a_paused_one_is_not_tried_again_by_itself() {
    for by_program in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let mut id = None;
        let (there, failed) = unnamed_saved(&dir, &swarm, true, "select-file=1,2", |s, second| id = by_program.then(|| s.links.programs.with_file(second))).await;
        LATER.set(0);
        let s = start(&dir).await;
        waits(&s, &failed).await;
        if let Some(id) = &id {
            let v = s.links.program_change(id, "pause", &[]).await.unwrap();
            assert_eq!((&v["errors"], &v["submission"]["files"][0]["state"]), (&json!([]), &json!("paused")), "{v}");
        } else {
            assert_eq!(s.links.pause_all().await.unwrap()["changed"], 1);
        }
        LATER.set(1000);
        tokio::time::sleep(Duration::from_secs(5)).await;
        assert!(rows_of(&s).await.len() == 2 && s.links.store().moving.is_empty());
        if let Some(id) = &id {
            let v = s.links.program_change(id, "resume", &[]).await.unwrap();
            assert_eq!(v["errors"], json!([]), "{v}");
        } else {
            s.links.resume(&failed).await.unwrap();
        }
        joined(&s).await;
        both_places(&s, &swarm, &there, id.as_deref()).await;
        s.end().await;
    }
}

#[tokio::test]
async fn a_paused_exact_magnet_retry_resumes_only_the_verified_member() {
    for (pause, program_resume) in [(false, false), (true, false), (true, true)] {
        exact_magnet_retry(pause, program_resume).await;
    }
}

async fn exact_magnet_retry(pause: bool, program_resume: bool) {
    use crate::links::{Go, Order, Routes, Take, TorrentSelect};
    use crate::resolver::{Found, Kind};
    let (dir, swarm) = (Scratch::new(), set_of(3, BLOCK, 0).await);
    LATER.set(0);
    let s = start(&dir).await;
    let mut f = Found::default();
    (f.kind, f.url) = (Kind::Magnet, swarm.magnet.clone());
    let o = Order { program: "p".into(), name: "Exact".into(), key: "k".into(), fingerprint: "f".into(), folder: s.out.clone() };
    let plan = Plan { dir: Some(s.out.clone()), start: "now".into(), options: serde_json::Map::from_iter([("bt-stop-timeout".into(), json!("2"))]), torrent_select: Some(TorrentSelect { path: "n2.bin".into(), size: Some(BLOCK as u64) }), ..Default::default() };
    let v = s.links.clone().submission_add(o, vec![Take { source: "s".into(), found: f, files: vec![] }], plan, Routes { upload: true, torbox: false }, Go::Add(None, None)).await.unwrap();
    let id = v["submission"]["id"].as_str().unwrap().to_string();
    let failed = until("the metadata error is queued for retry", async || {
        let d = s.ended("error", 1).await[0]["gid"].as_str()?.to_owned();
        (s.links.magnets.next(&d) > 0).then_some(d)
    }).await;
    assert!(s.links.magnets.next(&failed) > 0);
    assert!(!s.links.visible_automatic_torrent_holds().await.contains_key(&failed), "a scheduled metadata retry offers Resume");
    if pause {
        let paused = s.links.program_change(&id, "pause", &[]).await.unwrap();
        assert_eq!((&paused["errors"], &paused["submission"]["state"]), (&json!([]), &json!("paused")), "{paused}");
        assert!(s.links.magnets.held(&failed));
        assert!(!s.links.visible_automatic_torrent_holds().await.contains_key(&failed), "a deliberately held metadata retry still offers Resume");
    }
    assert_eq!(swarm.seed.asked.load(SeqCst), 0);
    swarm.seed.allow.send_replace(ALL);
    if program_resume {
        let resumed = s.links.program_change(&id, "resume", &[]).await.unwrap();
        assert_eq!(resumed["errors"], json!([]), "{resumed}");
    } else {
        assert_ne!(s.links.resume(&failed).await.unwrap(), failed);
    }
    let v = until("the one requested member completes", async || {
        let v = s.links.program_status(&id).await.ok()?["submission"].clone();
        (v["state"] == "complete").then_some(v)
    }).await;
    assert_eq!(v["files"].as_array().unwrap().len(), 1, "{v}");
    assert_eq!(v["files"][0]["torrent_path"], "n2.bin");
    assert_eq!(std::fs::read(s.out.join("Set/n2.bin")).unwrap(), bytes_of(&swarm, 2, BLOCK));
    assert!(!s.out.join("Set/n1.bin").exists() && !s.out.join("Set/n3.bin").exists());
    s.end().await;
}

/// An earlier version kept such a magnet as a waiting job.
#[tokio::test]
async fn a_magnet_that_waits_as_a_job_joins_the_torrent_with_both_places() {
    for by_program in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let s = start(&dir).await;
        let there = give(&s, &swarm, &[1], "").await.gid;
        s.rpc.call_checked("aria2.pause", vec![json!(there)]).await.unwrap();
        states(&s, &there, &[(1, "paused")]).await;
        let id = by_program.then(|| s.links.programs.with_file("job-old"));
        let job = json!({ "id": "job-old", "work": { "kind": "file", "source": { "kind": "direct", "url": swarm.magnet } }, "name": "download", "unnamed": true, "again": true, "dir": s.out.join("second"), "options": { "select-file": "1,2" } });
        s.links.store().jobs.push(serde_json::from_value(job).unwrap());
        s.links.wake_all();
        until("it is no job any more", async || s.links.store().jobs.is_empty().then_some(())).await;
        joined(&s).await;
        both_places(&s, &swarm, &there, id.as_deref()).await;
        s.end().await;
    }
}
