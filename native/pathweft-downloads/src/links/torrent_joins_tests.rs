//! Two saved downloads of one torrent (TORR-11), of which the second fails and joins the first when it is started again.

use super::*;

/// `first` is paused in the service's folder; `select` failed in the folder `second`, where a folder stood in the place of file `bad`.
async fn second_failed(dir: &Scratch, swarm: &Swarm, first: &[usize], select: &str, bad: usize) -> (Service, String, String) {
    let (s, paused, failed) = two_saved_of(dir, swarm, first, select).await;
    let place = dir.out().join(format!("second/Set/n{bad}.bin"));
    std::fs::create_dir_all(&place).unwrap();
    swarm.seed.allow.send_replace(ALL);
    s.ended("error", 1).await;
    std::fs::remove_dir(&place).unwrap();
    s.links.keep_torrent(&paused, &swarm.hash, |t| t.own.extend(first)).unwrap();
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

/// #972: a program had the second one. It gets the copy, and deletes nothing else.
#[tokio::test]
async fn a_program_follows_its_file_to_the_copy() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let (s, paused, failed) = second_failed(&dir, &swarm, &[1, 2], "1", 1).await;
    let id = s.links.programs.with_file(&format!("{failed}#1"));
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
    assert!(!copy.exists() && s.out.join("Set/n1.bin").exists() && s.out.join("Set/n2.bin").exists());
    assert!(s.links.store().torrent(&paused).unwrap().copies.is_empty());
    s.end().await;
}

/// #973: file 1 was cleared from the ended one, or let go, and still runs in the other.
#[tokio::test]
async fn what_the_ended_one_hides_goes_on_in_the_other() {
    for clear in [true, false] {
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
        assert!(!hidden(1) && !hidden(2), "clear: {clear}");
        s.links.let_go_files(&paused, &[2], false).await.unwrap();
        let left: Vec<usize> = s.links.torrent_files(&paused).await.unwrap_or_default().iter().map(|f| f.index).collect();
        assert_eq!(left, [1], "clear: {clear}");
        go_on(&s, &paused).await;
        states(&s, &paused, &[(1, "complete")]).await;
        assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
        assert!(s.links.store().torrent(&paused).unwrap().copies.is_empty(), "nobody wants it in the other folder");
        s.end().await;
    }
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
