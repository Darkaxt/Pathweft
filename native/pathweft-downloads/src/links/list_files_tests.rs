//! Files of a torrent in a link list, which has other files before them (TORR-01, TORR-08): the list and the torrent number them differently.

use super::*;
use crate::links::{Go, Order, Routes, Take};
use crate::resolver::Found;

#[path = "owner_list_tests.rs"]
mod owners;

/// `plain.bin`, then two of the three files of the torrent: 2 and 3 of the list are 1 and 2 of the torrent.
async fn list_of(torrent: Option<Vec<u8>>) -> Vec<u8> {
    let (web, torrent) = (local_swarm::site(Some(vec![1; 5])).await, local_swarm::site(torrent).await);
    let inside = |name: &str, n: usize| format!("<file name=\"{name}\"><size>{LENGTH}</size><metaurl mediatype=\"torrent\" name=\"Set/n{n}.bin\">{torrent}/set.torrent</metaurl></file>");
    format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\"><file name=\"plain.bin\"><size>5</size><url>{web}/plain.bin</url></file>{}{}</metalink>", inside("a.bin", 1), inside("b.bin", 2)).into_bytes()
}

/// What the page and a program are told of this file, as both add it.
async fn found(s: &Links, name: &str, bytes: Vec<u8>) -> Vec<(usize, Option<Found>)> {
    let sessions = Sessions::default();
    let web = s.web();
    let public: Arc<dyn Web> = Arc::new(web.public());
    let request = Request { files: vec![(name.into(), bytes)], ..Default::default() };
    let id = sessions.start(Arc::new(web), public, request, &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
    let session = sessions.get(&id).unwrap();
    until("the file is read", async || session.done().then_some(())).await;
    session.take(&[0])
}

/// By a program, into a folder of its own. Gives the submission.
async fn submit(s: &Service, program: &str, name: &str, bytes: Vec<u8>, file: usize) -> String {
    let found = found(&s.links, name, bytes).await.remove(0).1.unwrap();
    let folder = s.out.join(program);
    let o = Order { program: program.into(), name: program.into(), key: "k".into(), fingerprint: "f".into(), folder: folder.clone() };
    let plan = Plan { dir: Some(folder), start: "now".into(), ..Default::default() };
    let take = vec![Take { source: "s".into(), found, files: vec![file] }];
    let v = Arc::clone(&s.links).submission_add(o, take, plan, Routes { upload: true, torbox: false }, Go::Add(None, None)).await.unwrap();
    v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).into()
}

/// The one file of the submission, once it is so.
async fn file(s: &Service, id: &str, is: impl Fn(&Value) -> bool) -> Value {
    let mut last = Value::Null;
    for _ in 0..500 {
        last = s.links.program_status(id).await.unwrap()["submission"]["files"][0].take();
        if is(&last) {
            return last;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("it never came to this: {last}");
}

/// The torrent's row, which must be the only one but for what fetched its description, and the numbers of its chosen files.
async fn only_row(s: &Service) -> (String, Vec<usize>) {
    let row = until("one row", async || {
        let mut rows = rows_of(s).await;
        rows.retain(|d| !d["belongsTo"].is_string());
        (rows.len() == 1).then(|| rows.remove(0))
    })
    .await;
    let gid = row["gid"].as_str().unwrap().to_string();
    let files = s.links.torrent_files(&gid).await.unwrap().iter().map(|f| f.index).collect();
    (gid, files)
}

fn is_second(swarm: &Swarm, place: &Path) -> bool {
    std::fs::read(place).unwrap() == bytes_of(swarm, 2, LENGTH)
}

#[tokio::test]
async fn a_file_of_a_list_is_the_one_its_torrent_has_under_that_name_also_after_a_restart() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let id = submit(&s, "p1", "set.meta4", list_of(Some(swarm.torrent.clone())).await, 3).await;
    let told = file(&s, &id, |f| f["file"].is_number()).await;
    let (gid, files) = only_row(&s).await;
    assert_eq!((&told["file"], &told["list_file"], files), (&json!(2), &json!(3), vec![2]), "told, and chosen in the engine: {told}");
    assert_eq!(told["download"], gid.as_str());
    assert_eq!(s.links.program_downloads(&id, &[]).await.unwrap()["downloads"][0]["file"], 2);
    // Another file of the torrent is chosen by its number there, and stays so.
    let place = s.out.join("third.bin");
    s.links.want_files(&gid, &[Want { index: 3, place: Some(place.clone()), own: true }]).await.unwrap();
    s.end().await;

    let s = start(&dir).await;
    swarm.seed.allow.send_replace(ALL);
    let told = file(&s, &id, |f| f["state"] == "complete").await;
    assert_eq!((&told["file"], &told["list_file"]), (&json!(2), &json!(3)), "{told}");
    states(&s, &gid, &[(2, "complete"), (3, "complete")]).await;
    assert_eq!(only_row(&s).await.1, [2, 3]);
    let at = s.out.join("p1").join("b.bin");
    assert_eq!(told["path"].as_str().map(PathBuf::from), Some(at.clone()));
    assert!(is_second(&swarm, &at) && std::fs::read(place).unwrap() == bytes_of(&swarm, 3, LENGTH));
    assert!(!s.out.join("p1").join("Set").exists(), "nothing else was fetched");
    s.end().await;
}

#[tokio::test]
async fn before_its_torrent_is_known_a_file_of_a_list_has_no_number_in_it() {
    let dir = Scratch::new();
    let s = start(&dir).await;
    let id = submit(&s, "p1", "set.meta4", list_of(None).await, 3).await;
    let told = file(&s, &id, |f| f["download"].is_string()).await;
    assert_eq!((&told["file"], &told["list_file"], &told["number"]), (&Value::Null, &json!(3), &json!(1)), "{told}");
    s.end().await;
}

#[tokio::test]
async fn a_file_of_a_list_goes_on_in_the_download_of_its_torrent_as_one_row() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let first = submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 1).await;
    let gid = file(&s, &first, |f| f["state"] == "downloading").await["download"].as_str().unwrap().to_string();
    let second = submit(&s, "p2", "set.meta4", list_of(Some(swarm.torrent.clone())).await, 3).await;
    let told = file(&s, &second, |f| f["download"] == gid.as_str() && f["state"] == "downloading").await;
    assert_eq!((&told["file"], &told["list_file"]), (&json!(2), &json!(3)), "{told}");
    assert_eq!(only_row(&s).await, (gid.clone(), vec![1, 2]));

    // The number is what a pause goes by, and the other's cancel leaves this one alone.
    s.links.program_change(&second, "pause", &[]).await.unwrap();
    states(&s, &gid, &[(1, "running"), (2, "paused")]).await;
    s.links.program_change(&second, "resume", &[]).await.unwrap();
    s.links.program_change(&first, "cancel", &[]).await.unwrap();
    until("only the list's file is left", async || (only_row(&s).await == (gid.clone(), vec![2])).then_some(())).await;
    swarm.seed.allow.send_replace(ALL);
    file(&s, &second, |f| f["state"] == "complete").await;
    assert!(is_second(&swarm, &s.out.join("p2").join("b.bin")));
    s.end().await;
}

#[tokio::test]
async fn the_owners_list_gives_the_named_file_and_joins_his_torrent() {
    for joins in [false, true] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let s = start(&dir).await;
        let there = if joins { Some(give(&s, &swarm, &[1], "").await.gid) } else { None };
        let links = found(&s.links, "set.meta4", list_of(Some(swarm.torrent.clone())).await).await;
        let folder = s.out.join("list");
        let added = s.links.add(links, Plan { dir: Some(folder.clone()), start: "now".into(), files: HashMap::from([(0, vec![3])]), ..Default::default() }).await;
        assert!(added.errors.is_empty(), "{added:?}");
        let wanted = if joins { vec![1, 2] } else { vec![2] };
        let gid = until("its file is chosen", async || Some(only_row(&s).await).filter(|(_, files)| *files == wanted)).await.0;
        if let Some(there) = there {
            assert_eq!(gid, there);
            let own = async || s.links.torrent_files(&gid).await.unwrap().iter().all(|f| f.own);
            until("both files are his", async || own().await.then_some(())).await;
        }
        swarm.seed.allow.send_replace(ALL);
        states(&s, &gid, &[(2, "complete")]).await;
        until("it is at its place", async || folder.join("b.bin").exists().then_some(())).await;
        assert!(is_second(&swarm, &folder.join("b.bin")) && !folder.join("Set").exists());
        s.end().await;
    }
}

#[tokio::test]
async fn a_programs_file_follows_its_torrent_that_goes_on_under_another_id() {
    let (dir, swarm) = (Scratch::new(), set_of(2, LENGTH, ALL).await);
    let s = start(&dir).await;
    let first = submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 1).await;
    let old = file(&s, &first, |f| f["state"] == "complete").await["download"].clone();
    s.ended("complete", 1).await;
    let second = submit(&s, "p2", "set.torrent", swarm.torrent.clone(), 2).await;
    let new = file(&s, &second, |f| f["state"] == "complete").await["download"].clone();
    assert_ne!(new, old);
    file(&s, &first, |f| f["state"] == "complete" && f["download"] == new).await;
    assert_eq!(only_row(&s).await, (new.as_str().unwrap().to_string(), vec![1, 2]));
    // Gone with its files only by its own program's word.
    s.links.program_change(&second, "cancel", &[]).await.unwrap();
    assert_eq!(s.links.program_status(&first).await.unwrap()["submission"]["files"][0]["state"], "complete");
    assert!(is_second(&swarm, &s.out.join("p2/Set/n2.bin")) && std::fs::read(s.out.join("p1/Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    s.end().await;
}

/// #975: two requests of one torrent, and the folder of one of them cannot be made any more when it goes on.
#[tokio::test]
async fn a_program_gets_its_file_when_the_folder_of_another_is_gone() {
    for bad in [1, 0] {
        let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
        let s = start(&dir).await;
        let ids = [submit(&s, "p1", "set.torrent", swarm.torrent.clone(), 1).await, submit(&s, "p2", "set.torrent", swarm.torrent.clone(), 3).await];
        let gid = file(&s, &ids[1], |f| f["state"] == "downloading").await["download"].as_str().unwrap().to_string();
        assert_eq!(only_row(&s).await, (gid.clone(), vec![1, 3]));
        s.rpc.call("aria2.pause", vec![json!(gid)]).await.unwrap();
        s.end().await;
        let s = start(&dir).await;
        until("the pause", async || (rows_of(&s).await[0]["status"] == "paused").then_some(())).await;
        let folder = s.out.join(["p1", "p2"][bad]);
        if folder.exists() {
            std::fs::remove_dir_all(&folder).unwrap();
        }
        std::fs::write(&folder, "in the way").unwrap();
        swarm.seed.allow.send_replace(ALL);
        s.links.resume(&gid).await.unwrap();
        file(&s, &ids[1 - bad], |f| f["state"] == "complete").await;
        let failed = file(&s, &ids[bad], |f| f["state"] != "downloading" && f["state"] != "waiting").await;
        assert_eq!(failed["state"], "failed", "{failed}");

        std::fs::remove_file(&folder).unwrap();
        s.links.program_change(&ids[bad], "resume", &[]).await.unwrap();
        for (id, (program, n)) in ids.iter().zip([("p1", 1), ("p2", 3)]) {
            file(&s, id, |f| f["state"] == "complete").await;
            assert!(std::fs::read(s.out.join(format!("{program}/Set/n{n}.bin"))).unwrap() == bytes_of(&swarm, n, LENGTH));
        }
        s.end().await;
    }
}
