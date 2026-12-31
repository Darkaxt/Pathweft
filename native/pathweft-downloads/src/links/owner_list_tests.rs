//! #966: the files that a link list of the owner chose are his, whatever a program does with the torrent that it shares with him.

use super::*;

/// The owner's list with file 2 of the torrent, into the folder `list`. Gives the torrent's row.
async fn give_list(s: &Service, swarm: &Swarm) {
    let links = found(&s.links, "set.meta4", list_of(Some(swarm.torrent.clone())).await).await;
    let added = s.links.add(links, Plan { dir: Some(s.out.join("list")), start: "now".into(), files: HashMap::from([(0, vec![3])]), ..Default::default() }).await;
    assert!(added.errors.is_empty(), "{added:?}");
}

async fn row_with(s: &Service, files: &[usize]) -> String {
    let mut last = Vec::new();
    for _ in 0..200 {
        last = rows_of(s).await;
        last.retain(|d| !d["belongsTo"].is_string());
        if let [row] = last.as_slice() {
            let gid = row["gid"].as_str().unwrap();
            if s.links.torrent_files(gid).await.is_ok_and(|there| there.iter().map(|f| f.index).eq(files.iter().copied())) {
                return gid.into();
            }
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("not {files:?}: {last:?}");
}

async fn own(s: &Service, gid: &str) -> Vec<usize> {
    s.links.torrent_files(gid).await.unwrap().iter().filter(|f| f.own).map(|f| f.index).collect()
}

/// Two programs join the torrent, one with his file and one with another. Gives their submissions.
async fn joined(s: &Service, swarm: &Swarm, gid: &str) -> (String, String) {
    let same = submit(s, "p1", "set.torrent", swarm.torrent.clone(), 2).await;
    let other = submit(s, "p2", "set.torrent", swarm.torrent.clone(), 1).await;
    for id in [&same, &other] {
        file(s, id, |f| f["download"] == gid && f["state"] == "downloading").await;
    }
    (same, other)
}

/// Both delete what they have: his bytes stay, and the file that only a program had goes.
async fn his_stays(s: &Service, swarm: &Swarm, gid: &str, same: &str, other: &str) {
    let (his, theirs) = (s.out.join("list").join("b.bin"), s.out.join("p2/Set/n1.bin"));
    for id in [same, other] {
        file(s, id, |f| f["state"] == "complete").await;
    }
    assert!(is_second(swarm, &his) && theirs.exists());
    for id in [same, other] {
        let v = s.links.program_change(id, "delete", &[]).await.unwrap();
        assert_eq!(v["errors"], json!([]), "{v}");
    }
    assert!(his.exists(), "his file is deleted");
    assert!(is_second(swarm, &his) && !theirs.exists());
    assert_eq!(only_row(s).await, (gid.to_string(), vec![2]));
}

#[tokio::test]
async fn a_program_neither_pauses_nor_deletes_what_the_owners_list_chose() {
    for restart in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let mut s = start(&dir).await;
        give_list(&s, &swarm).await;
        let gid = row_with(&s, &[2]).await;
        let (same, other) = joined(&s, &swarm, &gid).await;
        if restart {
            s.end().await;
            s = start(&dir).await;
            states(&s, &gid, &[(1, "running"), (2, "running")]).await;
        }
        for id in [&same, &other] {
            s.links.program_change(id, "pause", &[]).await.unwrap();
        }
        states(&s, &gid, &[(1, "paused"), (2, "running")]).await;
        assert_eq!(own(&s, &gid).await, [2]);
        for id in [&same, &other] {
            s.links.program_change(id, "resume", &[]).await.unwrap();
        }
        swarm.seed.allow.send_replace(ALL);
        his_stays(&s, &swarm, &gid, &same, &other).await;
        s.end().await;
    }
}

/// Let go before anything came, it goes on for him.
#[tokio::test]
async fn the_owners_list_goes_on_when_a_program_deletes_its_part_early() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    give_list(&s, &swarm).await;
    let gid = row_with(&s, &[2]).await;
    let (same, other) = joined(&s, &swarm, &gid).await;
    for id in [&same, &other] {
        s.links.program_change(id, "delete", &[]).await.unwrap();
    }
    assert_eq!(only_row(&s).await, (gid.clone(), vec![2]));
    swarm.seed.allow.send_replace(ALL);
    states(&s, &gid, &[(2, "complete")]).await;
    assert!(is_second(&swarm, &s.out.join("list").join("b.bin")));
    s.end().await;
}

/// His list comes to the torrent of a program, which lets its file go at the same moment.
#[tokio::test]
async fn a_list_that_just_joined_a_programs_torrent_keeps_its_file() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, ALL).await);
    let s = start(&dir).await;
    let id = submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 2).await;
    let gid = file(&s, &id, |f| f["state"] == "complete").await["download"].as_str().unwrap().to_string();
    let keys = ["gid", "status", "followedBy", "infoHash", "belongsTo"];
    give_list(&s, &swarm).await;
    until("the list has joined", async || {
        let rows = s.rpc.tell_stopped_all_keys(&keys).await.unwrap();
        let on_its_way = rows.iter().any(|d| d["infoHash"].is_string() && d["followedBy"].is_array());
        // Or the service was faster.
        (on_its_way || s.links.store().torrents.iter().any(|t| t.own.contains(&2))).then_some(())
    })
    .await;
    s.links.program_change(&id, "delete", &[]).await.unwrap();
    let place = s.out.join("list").join("b.bin");
    until("his file is there", async || place.exists().then_some(())).await;
    let (now, files) = only_row(&s).await;
    assert_eq!((files, own(&s, &now).await), (vec![2], vec![2]), "{gid} went on as {now}");
    assert!(is_second(&swarm, &place));
    s.end().await;
}

/// An earlier version kept nothing beside the list of the engine, where a torrent of a link list is one as any other.
#[tokio::test]
async fn a_list_that_an_earlier_version_saved_is_the_owners() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    give_list(&s, &swarm).await;
    let gid = row_with(&s, &[2]).await;
    s.end().await;
    let (session, links) = (dir.0.join("session.txt"), dir.0.join("links.json"));
    let saved = std::fs::read_to_string(&session).unwrap();
    std::fs::write(&session, saved.lines().filter(|l| !l.starts_with(" pathweft-listed=")).map(|l| format!("{l}\n")).collect::<String>()).unwrap();
    std::fs::write(&links, "{}").unwrap();

    let s = start(&dir).await;
    assert_eq!(row_with(&s, &[2]).await, gid);
    let (same, other) = joined(&s, &swarm, &gid).await;
    swarm.seed.allow.send_replace(ALL);
    his_stays(&s, &swarm, &gid, &same, &other).await;
    s.end().await;
}

/// The same of a program's torrent, which has only the mark: that one goes with its program.
#[tokio::test]
async fn a_programs_torrent_that_an_earlier_version_saved_stays_the_programs() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let id = submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 2).await;
    row_with(&s, &[2]).await;
    s.end().await;
    std::fs::write(dir.0.join("links.json"), "{}").unwrap();

    let s = start(&dir).await;
    let gid = row_with(&s, &[2]).await;
    assert!(own(&s, &gid).await.is_empty());
    swarm.seed.allow.send_replace(ALL);
    file(&s, &id, |f| f["state"] == "complete").await;
    s.links.program_change(&id, "delete", &[]).await.unwrap();
    assert!(!s.out.join("p1/Set/n2.bin").exists());
    s.end().await;
}

/// The engine itself opens the list at this address.
#[tokio::test]
async fn a_list_that_the_engine_follows_is_the_owners() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let page = local_swarm::site(Some(list_of(Some(swarm.torrent.clone())).await)).await;
    let options = json!({ "dir": s.out.join("list").to_string_lossy(), "follow-metalink": "mem" });
    s.rpc.call("aria2.addUri", vec![json!([format!("{page}/set.meta4")]), options]).await.unwrap();
    let gid = until("its torrent is there", async || {
        rows_of(&s).await.iter().find(|d| d["bittorrent"].is_object() && d["status"] == "active" && !d["belongsTo"].is_string()).map(|d| d["gid"].as_str().unwrap().to_string())
    })
    .await;
    assert_eq!(own(&s, &gid).await, [1, 2]);
    s.end().await;
}

/// It fails, and he starts it again: it has another id then.
#[tokio::test]
async fn a_list_that_is_started_again_is_still_the_owners() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, ALL).await);
    let s = start(&dir).await;
    let place = s.out.join("list").join("b.bin");
    std::fs::create_dir_all(&place).unwrap();
    give_list(&s, &swarm).await;
    let failed = until("it fails", async || {
        rows_of(&s).await.iter().find(|d| d["status"] == "error" && d["infoHash"].is_string()).map(|d| d["gid"].as_str().unwrap().to_string())
    })
    .await;
    std::fs::remove_dir(&place).unwrap();
    s.links.resume(&failed).await.unwrap();
    let gid = row_with(&s, &[2]).await;
    let (same, other) = (submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 2).await, submit(&s, "p2", "set.torrent", swarm.torrent.clone(), 1).await);
    for id in [&same, &other] {
        file(&s, id, |f| f["state"] == "complete").await;
    }
    let now = only_row(&s).await.0;
    assert_ne!(gid, failed);
    his_stays(&s, &swarm, &now, &same, &other).await;
    s.end().await;
}

/// A list of a program is the program's, and goes with it.
#[tokio::test]
async fn the_list_of_a_program_stays_the_programs() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, ALL).await);
    let s = start(&dir).await;
    let id = submit(&s, "p1", "set.meta4", list_of(Some(swarm.torrent.clone())).await, 3).await;
    let told = file(&s, &id, |f| f["state"] == "complete").await;
    let place = s.out.join("p1").join("b.bin");
    assert!(is_second(&swarm, &place) && own(&s, told["download"].as_str().unwrap()).await.is_empty());
    let v = s.links.program_change(&id, "delete", &[]).await.unwrap();
    assert_eq!(v["errors"], json!([]), "{v}");
    assert!(!place.exists());
    s.end().await;
}
