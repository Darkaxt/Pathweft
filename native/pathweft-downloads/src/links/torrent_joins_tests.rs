//! Two saved downloads of one torrent (TORR-11), of which the second fails and joins the first when it is started again.

use super::*;

#[path = "magnet_retry_tests.rs"]
mod magnets;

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
        let whole = async || std::fs::read(&place).is_ok_and(|b| b == bytes_of(swarm, *n, LENGTH)).then_some(());
        if tokio::time::timeout(Duration::from_secs(20), until("it is whole", whole)).await.is_err() {
            let there = |folder: &str| std::fs::read_dir(s.out.join(folder)).into_iter().flatten().flatten().map(|f| (f.file_name(), f.metadata().map(|m| m.len()).unwrap_or(0))).collect::<Vec<_>>();
            let (rows, kept) = (rows_of(s).await, s.links.store().torrents.clone());
            panic!("{} is not whole: {:?}, {:?}, {kept:?}, {rows:?}", place.display(), there("Set"), there("second/Set"));
        }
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
    let more = if places.is_empty() { "select-file=1,2".into() } else { format!("select-file=1,2\n pathweft-file-places={places}") };
    let (there, failed) = unnamed_saved(dir, swarm, named, &more, |_, _| ()).await;
    let s = unnamed_started(dir, &failed).await;
    (s, there, failed)
}

/// It has failed, and is not tried again by itself.
async fn unnamed_started(dir: &Scratch, failed: &str) -> Service {
    let s = start(dir).await;
    s.links.stays(failed);
    let ended = s.ended("error", 1).await;
    assert!(ended[0]["gid"] == failed && !ended[0]["bittorrent"]["info"].is_object(), "{ended:?}");
    assert_eq!(rows_of(&s).await.len(), 2);
    s
}

/// `more`: further options of the second. `with`: what else that version knew of it.
async fn unnamed_saved(dir: &Scratch, swarm: &Swarm, named: bool, more: &str, with: impl FnOnce(&Service, &str)) -> (String, String) {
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
    let failed = format!("{:016x}", u64::from_str_radix(&there, 16).unwrap() + 1);
    with(&s, &failed);
    s.end().await;
    let _ = std::fs::remove_file(dir.0.join("links.json"));
    let session = dir.0.join("session.txt");
    let saved = std::fs::read_to_string(&session).unwrap();
    assert!(saved.contains(&there), "{saved}");
    let mut second = format!("{}\n GID={failed}\n dir={}\n bt-stop-timeout=2\n", swarm.magnet, dir.out().join("second").to_string_lossy());
    if !more.is_empty() {
        second.push_str(&format!(" {more}\n"));
    }
    std::fs::write(&session, format!("{saved}\n{second}")).unwrap();
    (there, failed)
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

/// #972: a program has the second one, by numbers or all of it, and its files at its own places as soon as they have names.
#[tokio::test]
async fn a_program_gets_its_files_of_a_torrent_without_names_at_its_places() {
    for (named, whole) in [(false, false), (false, true), (true, false), (true, true)] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let mut id = String::new();
        let (there, failed) = unnamed_saved(&dir, &swarm, named, if whole { "" } else { "select-file=1,2" }, |s, second| id = s.links.programs.with_file(second)).await;
        let s = unnamed_started(&dir, &failed).await;
        let answer = s.links.program_change(&id, "resume", &[]).await.unwrap();
        assert_eq!(answer["errors"], json!([]), "{answer}");
        joined(&s).await;
        swarm.seed.allow.send_replace(ALL);
        go_on(&s, &there).await;
        let numbers: Vec<usize> = if whole { vec![1, 2, 3] } else { vec![1, 2] };
        let mut files = Vec::new();
        for _ in 0..400 {
            files = s.links.program_status(&id).await.unwrap()["submission"]["files"].as_array().unwrap().clone();
            if files.len() == numbers.len() && files.iter().all(|f| f["state"] == "complete") {
                break;
            }
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
        assert!(files.len() == numbers.len() && files.iter().all(|f| f["state"] == "complete"), "named: {named}, whole: {whole}, {files:?}, {:?}, {:?}", rows_of(&s).await, s.links.store().torrents);
        for (n, file) in numbers.iter().zip(&files) {
            let end = format!("second\\Set\\n{n}.bin");
            assert!(file["path"].as_str().is_some_and(|p| p.replace('/', "\\").ends_with(&end)), "named: {named}, whole: {whole}, {file}");
            assert!(*n == 1 || !s.out.join(format!("Set/n{n}.bin")).exists(), "named: {named}, whole: {whole}");
        }
        let gid = rows_of(&s).await[0]["gid"].as_str().unwrap().to_string();
        let places: Vec<(usize, &str)> = std::iter::once((1, "")).chain(numbers.iter().map(|n| (*n, "second"))).collect();
        all_there(&s, &swarm, &gid, &places).await;
        s.end().await;
    }
}

/// #972: it lets go before the names are known, and nothing of its own is fetched.
#[tokio::test]
async fn a_program_that_lets_go_of_a_torrent_without_names_takes_only_its_own() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let mut id = String::new();
    let (there, failed) = unnamed_saved(&dir, &swarm, false, "select-file=1,2", |s, second| id = s.links.programs.with_file(second)).await;
    let s = unnamed_started(&dir, &failed).await;
    s.links.resume(&failed).await.unwrap();
    joined(&s).await;
    let answer = s.links.program_change(&id, "cancel", &[]).await.unwrap();
    assert!(answer["errors"] == json!([]) && answer["submission"]["state"] == "cancelled", "{answer}");
    swarm.seed.allow.send_replace(ALL);
    go_on(&s, &there).await;
    until("file 1 is whole", async || std::fs::read(s.out.join("Set/n1.bin")).is_ok_and(|b| b == bytes_of(&swarm, 1, LENGTH)).then_some(())).await;
    let gid = rows_of(&s).await[0]["gid"].as_str().unwrap().to_string();
    let left: Vec<usize> = s.links.torrent_files(&gid).await.unwrap().iter().map(|f| f.index).collect();
    assert_eq!(left, [1]);
    assert!(!s.out.join("second/Set").exists() && !s.out.join("Set/n2.bin").exists());
    s.end().await;
}

/// #972: the other one gets its description, and is done with it, before the answer to the add is there.
#[tokio::test]
async fn names_that_come_before_the_answer_to_the_add_are_not_missed() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let (there, failed) = unnamed_saved(&dir, &swarm, false, "select-file=1,2", |_, _| ()).await;
    let s = unnamed_started(&dir, &failed).await;
    // The same service, but for one answer of its engine.
    let Service { rpc, links, stop, engine, rounds, out } = s;
    stop.send(true).unwrap();
    rounds.await.unwrap();
    let (permits, settings) = (Arc::clone(&links.permits), Arc::clone(&links.settings));
    drop(links);
    let held = Arc::new(tokio::sync::Notify::new());
    let (port, adds) = holding(rpc.url().to_string(), "aria2.addUri", Some(Arc::clone(&held))).await;
    let clients = Arc::new(RwLock::new(Clients::new(Default::default()).unwrap()));
    let links = Links::new(RpcClient::new(port, "s").unwrap(), clients, settings, permits, &dir.0, Default::default()).unwrap();
    links.stays(&failed);
    let (stop, stopped) = watch::channel(false);
    let rounds = tokio::spawn(Arc::clone(&links).run(stopped));
    let s = Service { rpc, links, stop, engine, rounds, out };
    swarm.seed.have.send_replace(Vec::new());
    let retry = tokio::spawn({
        let links = Arc::clone(&s.links);
        async move { links.resume(&failed).await }
    });
    until("the engine has the add", async || (adds.load(SeqCst) == 1).then_some(())).await;
    assert!(s.links.store().torrent(&there).is_some_and(|t| !t.requests.is_empty()));
    swarm.seed.allow.send_replace(ALL);
    if s.rpc.tell_status(&there).await.unwrap()["status"] == "paused" {
        s.rpc.call_checked("aria2.unpause", vec![json!(there)]).await.unwrap();
    }
    until("the first has its names and places", async || {
        let gid = rows_of(&s).await.into_iter().find(|d| d["bittorrent"]["info"].is_object())?["gid"].as_str()?.to_string();
        s.links.store().torrent(&gid).is_none_or(|t| t.requests.is_empty()).then_some(())
    })
    .await;
    assert_eq!(s.links.store().moving.len(), 1, "the answer is still held");
    held.notify_one();
    retry.await.unwrap().unwrap();
    joined(&s).await;
    let gid = until("the folders are taken over", async || s.links.store().torrents.iter().find(|t| t.requests.is_empty()).map(|t| t.gid.clone())).await;
    swarm.seed.have.send_replace((0..6).collect());
    states(&s, &gid, &[(1, "complete"), (2, "complete")]).await;
    all_there(&s, &swarm, &gid, &[(1, ""), (1, "second"), (2, "second")]).await;
    assert!(!s.out.join("Set/n2.bin").exists());
    s.end().await;
}
