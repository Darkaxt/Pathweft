//! Two saved downloads of one torrent (TORR-11), of which the second fails and joins the first when it is started again.

use super::*;

/// `first` is paused in the service's folder; `select` failed in the folder `second`, where a folder stood in the place of file `bad`.
async fn second_failed(dir: &Scratch, swarm: &Swarm, first: &[usize], select: &str, bad: usize) -> (Service, String, String) {
    second_failed_with(dir, swarm, first, select, bad, |_, _| ()).await
}

async fn second_failed_with(dir: &Scratch, swarm: &Swarm, first: &[usize], select: &str, bad: usize, with: impl FnOnce(&Service, &str)) -> (Service, String, String) {
    let (s, paused, failed) = two_saved_of(dir, swarm, first, select, with).await;
    let place = dir.out().join(format!("second/Set/n{bad}.bin"));
    std::fs::create_dir_all(&place).unwrap();
    swarm.seed.allow.send_replace(ALL);
    s.ended("error", 1).await;
    std::fs::remove_dir(&place).unwrap();
    (s, paused, failed)
}

async fn joined(s: &Service) {
    until("one row is left", async || (rows_of(s).await.len() == 1 && s.links.store().moving.is_empty()).then_some(())).await;
}

async fn go_on(s: &Service, gid: &str) {
    if s.rpc.tell_status(gid).await.unwrap()["status"] == "paused" {
        s.links.resume(gid).await.unwrap();
    }
}

/// Each lies whole at its place, and one copy was enough.
async fn all_there(s: &Service, swarm: &Swarm, gid: &str, files: &[(usize, &str)]) {
    for (n, folder) in files {
        let place = s.out.join(folder).join(format!("Set/n{n}.bin"));
        until(&format!("{} is whole", place.display()), async || std::fs::read(&place).is_ok_and(|b| b == bytes_of(swarm, *n, LENGTH)).then_some(())).await;
    }
    let copies: Vec<(usize, bool)> = s.links.store().torrent(gid).unwrap().copies.iter().map(|c| (c.index, c.own)).collect();
    assert_eq!(copies.len(), 1, "{copies:?}");
    assert_eq!(std::fs::read_dir(s.out.join("second/Set")).unwrap().count(), files.iter().filter(|(_, folder)| *folder == "second").count());
}

/// #972: file 1 is wanted in both folders.
#[tokio::test]
async fn a_file_that_both_want_comes_to_both_places() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1], "1,3", 1).await;
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (3, "complete")]).await;
    all_there(&s, &swarm, &paused, &[(1, ""), (1, "second"), (3, "second")]).await;
    assert!(s.links.store().torrent(&paused).unwrap().copies[0].own, "it was the owner's");
    s.end().await;
}

/// #972: the engine has the add, its answer is lost, and the service starts again.
#[tokio::test]
async fn both_places_survive_a_lost_answer_and_a_restart() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1], "1,3", 1).await;
    let Service { rpc, links, stop, engine, rounds, .. } = s;
    stop.send(true).unwrap();
    rounds.await.unwrap();
    drop(links);
    let (port, adds) = losing(rpc.url().to_string(), "aria2.addUri").await;
    let clients = Arc::new(RwLock::new(Clients::new(Default::default()).unwrap()));
    let settings = crate::settings::Settings { dir: dir.out().to_string_lossy().into_owned(), ..Default::default() };
    let links = Links::new(RpcClient::new(port, "s").unwrap(), clients, Arc::new(RwLock::new(settings)), Default::default(), &dir.0, Default::default()).unwrap();
    links.resume(&failed).await.unwrap_err();
    assert_eq!((adds.load(SeqCst), links.store().moving.len()), (1, 1));
    drop(links);
    let _ = rpc.shutdown().await;
    tokio::time::timeout(Duration::from_secs(20), engine).await.expect("the engine does not stop").unwrap();

    let s = start(&dir).await;
    joined(&s).await;
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (3, "complete")]).await;
    all_there(&s, &swarm, &paused, &[(1, ""), (1, "second"), (3, "second")]).await;
    s.end().await;
}

/// #972: a program had the second one. It gets the copy, and what it deletes stays with the owner's.
#[tokio::test]
async fn a_program_follows_its_file_to_the_copy() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let mut id = String::new();
    let (s, paused, failed) = second_failed_with(&dir, &swarm, &[1, 2], "1", 1, |s, second| id = s.links.programs.with_file(&format!("{second}#1"))).await;
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (2, "complete")]).await;
    all_there(&s, &swarm, &paused, &[(1, ""), (2, ""), (1, "second")]).await;
    assert!(!s.links.store().torrent(&paused).unwrap().copies[0].own, "it is the program's");
    let copy = s.out.join("second/Set/n1.bin");
    let file = until("the program is told", async || {
        let file = s.links.program_status(&id).await.unwrap()["submission"]["files"][0].take();
        (file["state"] == "complete").then_some(file)
    })
    .await;
    assert!(file["path"].as_str().is_some_and(|p| p.replace('/', "\\").ends_with("second\\Set\\n1.bin")), "{file}");
    let answer = s.links.program_change(&id, "delete", &[]).await.unwrap();
    assert_eq!(answer["errors"], json!([]), "{answer}");
    assert_eq!(answer["submission"]["files"][0]["state"], "cancelled", "{answer}");
    // The torrent has others: the program is told that its file is kept.
    assert!(copy.exists() && s.out.join("Set/n1.bin").exists() && s.out.join("Set/n2.bin").exists());
    assert_eq!(s.links.torrent_files(&paused).await.unwrap().len(), 2);
    s.end().await;
}

/// #973: file 1 is hidden on the ended one, and still runs in the other.
async fn hidden_on_the_ended(clear: bool) {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1], "1,2", 2).await;
    if clear {
        s.links.clear_files(&failed, &[1]).await.unwrap();
    } else {
        s.links.let_go_files(&failed, &[1], false).await.unwrap();
    }
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    let hidden = |n: usize| s.links.store().torrent(&paused).is_some_and(|t| t.cleared.contains(&n) || t.gone.contains(&n));
    assert!(!hidden(1) && !hidden(2));
    s.links.let_go_files(&paused, &[2], false).await.unwrap();
    let left: Vec<usize> = s.links.torrent_files(&paused).await.unwrap_or_default().iter().map(|f| f.index).collect();
    assert_eq!(left, [1]);
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete")]).await;
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    assert!(s.links.store().torrent(&paused).unwrap().copies.is_empty(), "nobody wants it in the other folder");
    s.end().await;
}

#[tokio::test]
async fn what_was_cleared_from_the_ended_one_goes_on_in_the_other() {
    hidden_on_the_ended(true).await;
}

#[tokio::test]
async fn what_the_ended_one_let_go_goes_on_in_the_other() {
    hidden_on_the_ended(false).await;
}

/// #973, the other way round: the one that goes on has cleared file 1, and the failed one still wants it.
#[tokio::test]
async fn what_the_other_one_hides_comes_back_when_the_failed_one_wants_it() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1, 2], "1", 1).await;
    s.links.pause_files(&paused, &[2], true).await.unwrap();
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (2, "paused")]).await;
    s.links.clear_files(&paused, &[1]).await.unwrap();
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    let cleared = s.links.store().torrent(&paused).unwrap().cleared.clone();
    assert!(cleared.is_empty(), "{cleared:?}");
    all_there(&s, &swarm, &paused, &[(1, ""), (1, "second")]).await;
    s.end().await;
}

/// #973: the one that goes on let file 1 go after an end, and does not fetch it.
#[tokio::test]
async fn what_the_other_one_let_go_is_fetched_for_the_failed_one() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[2], "1", 1).await;
    s.links.keep_torrent(&paused, &swarm.hash, |t| t.gone.extend([1])).unwrap();
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (2, "complete")]).await;
    assert!(std::fs::read(s.out.join("second/Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    s.end().await;
}

/// #973: file 2 is out of his sight, and a program still waits for it.
#[tokio::test]
async fn a_hidden_file_that_a_program_waits_for_keeps_the_download() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    let id = s.links.programs.with_file(&format!("{gid}#2"));
    s.links.keep_torrent(&gid, &swarm.hash, |t| t.cleared.extend([2])).unwrap();
    s.links.let_go_files(&gid, &[1], false).await.unwrap();
    let left: Vec<usize> = s.links.torrent_files(&gid).await.unwrap().iter().map(|f| f.index).collect();
    assert_eq!(left, [2]);
    swarm.seed.allow.send_replace(ALL);
    until("the program has it", async || (s.links.program_status(&id).await.unwrap()["submission"]["files"][0]["state"] == "complete").then_some(())).await;
    assert!(std::fs::read(s.out.join("Set/n2.bin")).unwrap() == bytes_of(&swarm, 2, LENGTH));
    s.end().await;
}

/// The saved list of an earlier version: a paused download of file 1, which knows its files or, as a magnet, does not, and a magnet of files
/// 1 and 2 for the folder `second`, which fails before its description comes.
async fn unnamed_failed(dir: &Scratch, swarm: &Swarm, named: bool, places: &str) -> (Service, String, String) {
    let s = start(dir).await;
    let there = if named {
        let gid = give(&s, swarm, &[1], "").await.gid;
        s.rpc.call_checked("aria2.pause", vec![json!(gid)]).await.unwrap();
        states(&s, &gid, &[(1, "paused")]).await;
        gid
    } else {
        let options = json!({ "dir": s.out.to_string_lossy(), "select-file": "1", "pause": "true" });
        s.rpc.call_checked("aria2.addUri", vec![json!([swarm.magnet]), options]).await.unwrap().as_str().unwrap().to_string()
    };
    s.end().await;
    let _ = std::fs::remove_file(dir.0.join("links.json"));
    let failed = format!("{:016x}", u64::from_str_radix(&there, 16).unwrap() + 1);
    let session = dir.0.join("session.txt");
    let saved = std::fs::read_to_string(&session).unwrap();
    assert!(saved.contains(&there), "{saved}");
    let mut second = format!("{}\n GID={failed}\n dir={}\n select-file=1,2\n bt-stop-timeout=2\n", swarm.magnet, dir.out().join("second").to_string_lossy());
    if !places.is_empty() {
        second.push_str(&format!(" pathweft-file-places={places}\n"));
    }
    std::fs::write(&session, format!("{saved}\n{second}")).unwrap();
    let s = start(dir).await;
    let ended = s.ended("error", 1).await;
    assert!(ended[0]["gid"] == failed.as_str() && !ended[0]["bittorrent"]["info"].is_object(), "{ended:?}");
    assert_eq!(rows_of(&s).await.len(), 2);
    (s, there, failed)
}

/// #972: the failed one never had its description, the other one has.
#[tokio::test]
async fn files_without_names_come_to_the_folder_they_were_asked_for() {
    for numbered in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let third = dir.out().join("third").join("other.bin");
        let places = if numbered { format!("2={}", third.display()) } else { String::new() };
        let (s, there, failed) = unnamed_failed(&dir, &swarm, true, &places).await;
        s.links.resume(&failed).await.unwrap();
        joined(&s).await;
        swarm.seed.allow.send_replace(ALL);
        go_on(&s, &there).await;
        states(&s, &there, &[(1, "complete"), (2, "complete")]).await;
        if numbered {
            all_there(&s, &swarm, &there, &[(1, ""), (1, "second")]).await;
            assert!(std::fs::read(&third).unwrap() == bytes_of(&swarm, 2, LENGTH));
        } else {
            all_there(&s, &swarm, &there, &[(1, ""), (1, "second"), (2, "second")]).await;
        }
        assert!(!s.out.join("Set/n2.bin").exists(), "numbered: {numbered}");
        s.end().await;
    }
}

/// #972: neither has it.
#[tokio::test]
async fn files_that_nobody_can_name_yet_find_their_folders_later() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let (s, there, failed) = unnamed_failed(&dir, &swarm, false, "").await;
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    swarm.seed.have.send_replace(Vec::new());
    swarm.seed.allow.send_replace(ALL);
    go_on(&s, &there).await;
    let gid = until("the folders are taken over", async || s.links.store().torrents.iter().find(|t| t.requests.is_empty()).map(|t| t.gid.clone())).await;
    swarm.seed.have.send_replace((0..6).collect());
    states(&s, &gid, &[(1, "complete"), (2, "complete")]).await;
    all_there(&s, &swarm, &gid, &[(1, ""), (1, "second"), (2, "second")]).await;
    assert!(!s.out.join("Set/n2.bin").exists());
    s.end().await;
}

/// #972: the add never arrived, and its time is over.
#[tokio::test]
async fn a_join_that_never_came_can_be_tried_again() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1], "1,3", 1).await;
    {
        let had = [1, 3].map(|n| Want { index: n, place: Some(s.out.join(format!("second/Set/n{n}.bin"))), own: true });
        let mut store = s.links.store();
        store.joins.insert(failed.clone(), had.into());
        store.moving.insert(failed.clone(), crate::links::Moving { to: paused.clone(), since: 1, row: None });
    }
    until("it is given up", async || { let s = s.links.store(); (s.moving.is_empty() && s.joins.is_empty()).then_some(()) }).await;
    assert_eq!((s.rpc.tell_status(&failed).await.unwrap()["status"].clone(), rows_of(&s).await.len()), (json!("error"), 2));
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    go_on(&s, &paused).await;
    states(&s, &paused, &[(1, "complete"), (3, "complete")]).await;
    all_there(&s, &swarm, &paused, &[(1, ""), (1, "second"), (3, "second")]).await;
    s.end().await;
}
