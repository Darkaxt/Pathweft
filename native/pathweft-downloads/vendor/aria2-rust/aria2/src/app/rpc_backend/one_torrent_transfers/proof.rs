//! What a torrent may call its own (#971, #979, #981, #982), what a forced stop leaves (#986), and files that are whole as it starts (#985).
use super::places::{EVEN, SECOND, at, runs, with};
use super::*;

impl Host {
    async fn settled(&self, gid: &str) {
        for _ in 0..1000 {
            if self.files_of(gid).await["settled"] == json!(true) {
                return;
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        panic!("the change did not reach the disk");
    }

    async fn pause(&self, gid: &str) {
        self.call(BackendRequest::Pause { gid: gid.to_string() }).await;
        let group = self.app.request_man.group_by_hex(gid).unwrap();
        // Its command has ended too, or it could still take a place after the list was saved.
        within("the pause", || {
            let group = group.recover();
            group.status() == DownloadStatus::Paused && group.num_commands() == 0
        })
        .await;
    }

    async fn unpause(&self, gid: &str) {
        self.call(BackendRequest::Unpause { gid: gid.to_string() }).await;
    }
}

/// A torrent of which a piece of the second file is there, while the first one waits.
async fn part_of_the_second(options: &[(&str, &str)]) -> (Host, Swarm, String) {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 5).await);
    let mut own = host.options("2");
    for (key, value) in options {
        own = with(&own, key, value);
    }
    let gid = host.add_torrent(&swarm.torrent, own).await.gid;
    host.checked(&gid, PIECE).await;
    assert!(host.add_torrent(&swarm.torrent, host.options("1")).await.joined);
    host.settled(&gid).await;
    (host, swarm, gid)
}

fn again(swarm: &Swarm) -> usize {
    swarm.seed.again.load(Ordering::SeqCst)
}

/// The place that a file had is another file's when that one came while the file was not chosen. What the download wrote goes on.
#[tokio::test]
async fn a_file_that_is_chosen_again_looks_who_lies_at_its_place() {
    for foreign in [None, Some(vec![7; SECOND]), Some(vec![7; SECOND + 5000]), Some(b"short".to_vec())] {
        for restart in [false, true] {
            let case = format!("{:?}, restart: {restart}", foreign.as_ref().map(Vec::len));
            let (mut host, swarm, gid) = part_of_the_second(&[]).await;
            host.change(&gid, json!({ "select-file": "1" })).await;
            host.settled(&gid).await;
            let place = host.file("two.bin");
            if let Some(foreign) = &foreign {
                std::fs::remove_file(&place).unwrap();
                std::fs::write(&place, foreign).unwrap();
            }
            if restart {
                host.pause(&gid).await;
                let second = with(&host.options("2"), "pause", "true");
                assert!(host.add_torrent(&swarm.torrent, second).await.joined);
                host = Host::start_in(host.end().await).await;
                host.unpause(&gid).await;
            } else {
                assert!(host.add_torrent(&swarm.torrent, host.options("2")).await.joined);
            }
            swarm.seed.allow.send_replace(ALL);
            host.all_done().await;
            let told = host.told(&gid, 2).await;
            assert_eq!(told["delivered"], json!(true), "{case}: {told}");
            let real_place = if foreign.is_some() { host.file("two.1.bin") } else { place.clone() };
            assert_eq!(Path::new(told["path"].as_str().unwrap()), real_place, "{case}");
            assert!(read(&real_place) == real(&swarm.seed, &EVEN, 2), "{case}");
            if let Some(foreign) = &foreign {
                assert!(read(&place) == *foreign, "{case}");
                assert_eq!(told["askedPath"], json!(place.to_string_lossy()), "{case}");
            } else {
                assert!(told["askedPath"].is_null(), "{case}: {told}");
                assert!(again(&swarm) <= 1, "{case}: fetched again");
                assert_eq!(host.left("downloads"), names(&["set/one.bin", "set/two.bin"]), "{case}");
            }
            host.stop().await;
        }
    }
}

/// Another version of the file: what was fetched is the same, the rest is not. Nothing but the file itself tells that it is not ours.
fn same_start(place: &Path) -> Vec<u8> {
    let mut bytes = read(place);
    bytes.resize(SECOND, 0);
    for byte in bytes.iter_mut().filter(|byte| **byte == 0) {
        *byte = 7;
    }
    std::fs::remove_file(place).unwrap();
    std::fs::write(place, &bytes).unwrap();
    bytes
}

/// The same file, written to by somebody else, who then puts its write time back.
fn edited(place: &Path) -> Vec<u8> {
    let mut bytes = read(place);
    bytes[SECOND - 1] = 7;
    let time = std::fs::metadata(place).unwrap().modified().unwrap();
    std::fs::write(place, &bytes).unwrap();
    std::fs::File::options().write(true).open(place).unwrap().set_modified(time).unwrap();
    bytes
}

/// #971: chosen again live, and after the program ended while it was written.
#[tokio::test]
async fn right_pieces_do_not_make_a_file_ours() {
    for (active, same_start) in [(false, same_start as fn(&Path) -> _), (true, same_start), (false, edited), (true, edited)] {
        let (mut host, swarm, gid) = part_of_the_second(&[]).await;
        let place = host.file("two.bin");
        let there;
        if active {
            let dir = host.stop().await;
            there = same_start(&place);
            host = Host::start_in(dir).await;
        } else {
            host.change(&gid, json!({ "select-file": "1" })).await;
            host.settled(&gid).await;
            there = same_start(&place);
            assert!(host.add_torrent(&swarm.torrent, host.options("2")).await.joined);
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == there, "active: {active}: the other file has changed");
        assert!(read(&host.file("two.1.bin")) == real(&swarm.seed, &EVEN, 2), "active: {active}");
        host.stop().await;
    }
}

/// #971: between two batches, while the torrent runs. Its own file goes on under a number.
#[tokio::test]
async fn a_file_that_is_replaced_while_it_is_fetched_stays() {
    for (name, change) in [("replaced", same_start as fn(&Path) -> _), ("edited", edited)] {
        let (host, swarm, gid) = part_of_the_second(&[]).await;
        let place = host.file("two.bin");
        let there = change(&place);
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == there, "{name}: the other file has changed");
        assert_eq!(host.place_of(&gid, 2).await, host.file("two.1.bin"), "{name}");
        assert!(read(&host.file("two.1.bin")) == real(&swarm.seed, &EVEN, 2), "{name}");
        assert!(read(&host.file("one.bin")) == real(&swarm.seed, &EVEN, 1), "{name}");
        host.stop().await;
    }
}

/// The program ended while it wrote: the list was saved before, and nobody has touched the file since.
#[tokio::test]
async fn a_file_goes_on_after_an_end_without_a_word() {
    let (host, swarm, gid) = part_of_the_second(&[]).await;
    let host = Host::start_in(host.stop().await).await;
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(host.place_of(&gid, 2).await, host.file("two.bin"));
    assert!(read(&host.file("two.bin")) == real(&swarm.seed, &EVEN, 2));
    assert!(!host.left("downloads").contains("set/two.1.bin"));
    host.stop().await;
}

/// #982: the same for the clean-up.
#[tokio::test]
async fn the_clean_up_leaves_a_file_with_right_pieces() {
    // Also when it came while the file was chosen, before anything was saved.
    for before in [false, true] {
        let (host, swarm, gid) = part_of_the_second(&[("bt-remove-unselected-file", "true")]).await;
        let place = host.file("two.bin");
        let mut there = if before { same_start(&place) } else { Vec::new() };
        host.change(&gid, json!({ "select-file": "1" })).await;
        host.settled(&gid).await;
        if !before {
            there = same_start(&place);
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == there, "before: {before}");
        host.stop().await;
    }
}

/// What the engine says of the second file.
async fn claimed(host: &Host, gid: &str) -> Option<Value> {
    let request = BackendRequest::TellStatus { gid: gid.to_string(), keys: vec!["pathweftClaimed".to_string()] };
    let told = host.call(request).await.into_json_value().unwrap()["pathweftClaimed"].clone();
    told.as_array().unwrap().iter().find(|file| file["index"] == json!(2)).cloned()
}

/// #996: the row was read with one place, and the next batch gives the file another one.
#[tokio::test]
async fn a_claim_names_the_place_whose_file_it_proves() {
    use std::os::windows::fs::MetadataExt;
    let (host, swarm, gid) = part_of_the_second(&[]).await;
    let (first, second) = (host.place_of(&gid, 2).await, host.file("two.1.bin"));
    assert_eq!(claimed(&host, &gid).await.unwrap()["path"], json!(first.to_string_lossy()));
    let there = same_start(&first);
    assert_eq!(claimed(&host, &gid).await, None, "it is another file");
    swarm.seed.allow.send_replace(ALL);
    let is_ours = |file: &Value| {
        assert_eq!(file["path"], json!(second.to_string_lossy()), "{file}");
        let id: Vec<u64> = file["id"].as_str().unwrap().split('-').map(|part| part.parse().unwrap()).collect();
        assert_eq!(id.len(), 3);
        assert!(file["changed"].as_str().unwrap().parse::<i64>().unwrap() > 0);
    };
    while !host.live().is_empty() {
        claimed(&host, &gid).await.iter().for_each(is_ours);
        tokio::time::sleep(Duration::from_millis(1)).await;
    }
    let file = claimed(&host, &gid).await.unwrap();
    is_ours(&file);
    let written = std::fs::metadata(&second).unwrap().last_write_time();
    assert_eq!(file["written"], json!(written.to_string()));
    assert!(read(&first) == there);
    host.stop().await;
}

/// #996: asked by name, the engine looks at the disk whose files these are.
#[tokio::test]
async fn only_files_that_nobody_touched_are_claimed() {
    for replace in [false, true] {
        for ended in [false, true] {
            let case = format!("replace: {replace}, ended: {ended}");
            let (host, swarm, gid) = part_of_the_second(&[]).await;
            assert!(claimed(&host, &gid).await.is_some(), "{case}: it runs");
            if ended {
                swarm.seed.allow.send_replace(ALL);
                host.all_done().await;
            } else {
                host.pause(&gid).await;
            }
            assert!(claimed(&host, &gid).await.is_some(), "{case}: unchanged");
            let place = host.file("two.bin");
            if replace {
                same_start(&place);
            } else {
                edited(&place);
            }
            assert!(!claimed(&host, &gid).await.is_some(), "{case}: touched");
            host.stop().await;
        }
    }
}

/// It got a number, was let go and is asked for at the first name again: its number is still its own.
#[tokio::test]
async fn a_numbered_file_that_is_chosen_again_keeps_its_number() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 5).await);
    let place = host.put("two.bin", b"another");
    let second = at(&host.options("2"), &format!("2={}", place.display()));
    let gid = host.add_torrent(&swarm.torrent, second.clone()).await.gid;
    host.checked(&gid, PIECE).await;
    assert!(host.add_torrent(&swarm.torrent, host.options("1")).await.joined);
    host.settled(&gid).await;
    host.change(&gid, json!({ "select-file": "1" })).await;
    host.settled(&gid).await;
    assert!(host.add_torrent(&swarm.torrent, second).await.joined);
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(host.left("other"), names(&["two.1.bin", "two.bin"]));
    assert!(read(&place.with_file_name("two.1.bin")) == real(&swarm.seed, &EVEN, 2));
    host.stop().await;
}

/// The state beside the torrent has the evidence of the first file only. That one goes on; the second name is somebody else's.
#[tokio::test]
async fn a_state_without_a_list_of_places_speaks_for_no_other_file() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 5).await);
    let gid = host.add_torrent(&swarm.torrent, host.options("1")).await.gid;
    host.checked(&gid, PIECE).await;
    let dir = host.stop().await;
    std::fs::remove_file(dir.path().join("session.txt")).unwrap();
    let host = Host::start_in(dir).await;
    let foreign = vec![7; SECOND];
    std::fs::write(host.file("two.bin"), &foreign).unwrap();
    let gid = host.add_torrent(&swarm.torrent, host.options("1,2")).await.gid;
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert!(read(&host.file("two.bin")) == foreign);
    assert_eq!(host.left("downloads"), names(&["set/one.bin", "set/two.1.bin", "set/two.bin"]));
    assert!(read(&host.file("one.bin")) == real(&swarm.seed, &EVEN, 1));
    assert_eq!(host.place_of(&gid, 2).await, host.file("two.1.bin"));
    assert!(again(&swarm) <= 1, "fetched again");
    host.stop().await;
}

/// It ended before any piece of the file was whole, and only the state beside the torrent is left. That has the blocks and the evidence.
#[tokio::test]
async fn a_file_with_blocks_only_keeps_its_name() {
    for foreign in [false, true] {
        let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 3).await);
        // One piece only, so that no other one is begun.
        swarm.seed.have.send_replace(vec![2]);
        let gid = host.add_torrent(&swarm.torrent, host.options("2")).await.gid;
        within("three blocks", || sent(&swarm.seed) == 3).await;
        tokio::time::sleep(Duration::from_millis(300)).await;
        host.pause(&gid).await;
        let dir = host.stop().await;
        std::fs::remove_file(dir.path().join("session.txt")).unwrap();
        let host = Host::start_in(dir).await;
        let place = host.file("two.bin");
        let mut there = std::fs::read(&place).unwrap_or_default();
        if foreign {
            there.resize(SECOND, 0);
            there[SECOND - 1] = 7;
            std::fs::write(&place, &there).unwrap();
        }
        swarm.seed.have.send_replace((0..6).collect());
        let gid = host.add_torrent(&swarm.torrent, host.options("2")).await.gid;
        swarm.seed.allow.send_replace(ALL);
        for _ in 0..2000 {
            if host.live().is_empty() {
                break;
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        assert!(host.live().is_empty(), "foreign: {foreign}, {} sent, {}", sent(&swarm.seed), host.files_of(&gid).await);
        host.all_done().await;
        let real_place = if foreign { host.file("two.1.bin") } else { place.clone() };
        assert_eq!(host.place_of(&gid, 2).await, real_place);
        assert!(read(&real_place) == real(&swarm.seed, &EVEN, 2));
        assert!(!foreign || read(&place) == there, "the other file has changed");
        host.stop().await;
    }
}

/// #979: to look at what is there is no permission to write into it.
#[tokio::test]
async fn a_check_does_not_overwrite_another_file() {
    for check in ["check-integrity", "bt-seed-unverified", "hash-check-only"] {
        let (host, swarm) = (Host::start().await, torrent_of(&EVEN, ALL).await);
        let foreign = vec![7; SECOND];
        let place = host.put("two.bin", &foreign);
        let options = at(&host.options("2"), &format!("2={}", place.display()));
        host.add_torrent(&swarm.torrent, with(&options, check, "true")).await;
        if check == "hash-check-only" {
            within("the end", || host.live().is_empty()).await;
            assert_eq!(host.left("other"), names(&["two.bin"]));
        } else {
            host.all_done().await;
            assert!(read(&place.with_file_name("two.1.bin")) == real(&swarm.seed, &EVEN, 2), "{check}");
        }
        assert!(read(&place) == foreign, "{check}");
        host.stop().await;
    }
}

/// #981: a piece of the second file waits where it was until that file is chosen and its new place is settled.
#[tokio::test]
async fn a_moved_file_that_is_not_chosen_is_not_made() {
    for restart in [false, true] {
        let (mut host, swarm, gid) = part_of_the_second(&[]).await;
        host.pause(&gid).await;
        let foreign = vec![7; SECOND];
        let place = host.put("two.bin", &foreign);
        let places = format!("2={}", place.display());
        host.change(&gid, json!({ "pathweft-file-places": places, "select-file": "1" })).await;
        if restart {
            host = Host::start_in(host.end().await).await;
        }
        host.unpause(&gid).await;
        runs(&host, &gid).await;
        host.settled(&gid).await;
        tokio::time::sleep(Duration::from_millis(300)).await;
        assert!(read(&place) == foreign, "restart: {restart}");
        assert_eq!(host.left("other"), names(&["two.bin"]), "restart: {restart}");

        host.change(&gid, json!({ "select-file": "1,2" })).await;
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == foreign, "restart: {restart}");
        assert!(read(&place.with_file_name("two.1.bin")) == real(&swarm.seed, &EVEN, 2), "restart: {restart}");
        assert!(again(&swarm) <= 1, "restart: {restart}: fetched again");
        host.stop().await;
    }
}

/// #982: with `bt-remove-unselected-file` only what the download wrote goes.
#[tokio::test]
async fn the_clean_up_leaves_files_of_others() {
    for moved in [false, true] {
        let (host, swarm, gid) = part_of_the_second(&[("bt-remove-unselected-file", "true")]).await;
        // Nobody ever chose the third one.
        std::fs::write(host.file("three.bin"), b"another").unwrap();
        let place = host.put("two.bin", b"another");
        host.change(&gid, json!({ "select-file": "1" })).await;
        host.settled(&gid).await;
        if moved {
            host.change(&gid, json!({ "pathweft-file-places": format!("2={}", place.display()) })).await;
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert_eq!(read(&place), b"another", "moved: {moved}");
        assert_eq!(host.left("downloads"), names(&["set/one.bin", "set/three.bin"]), "moved: {moved}");
        host.stop().await;
    }
}

/// #986: the shared bytes of a paused torrent, and the torrent itself, are there after a forced stop.
#[tokio::test]
async fn a_forced_stop_keeps_what_a_paused_torrent_has() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    // The end of the first file and the start of the second one.
    swarm.seed.have.send_replace(vec![2]);
    let gid = host.add_torrent(&swarm.torrent, host.options("1")).await.gid;
    host.checked(&gid, 1000).await;
    host.pause(&gid).await;
    let part = host.part_file(&swarm);
    assert!(part.exists());

    host.call(BackendRequest::Shutdown { force: true }).await;
    let Host { app, task, dir, _stop, .. } = host;
    tokio::time::timeout(Duration::from_secs(10), task).await.unwrap().unwrap();
    let session = ActiveSessionManager::new(dir.path().join("session.txt"));
    assert_eq!(session.save_session_of(&app.request_man).await.unwrap(), 1);
    drop(app);
    assert!(part.exists(), "the shared bytes are gone");

    let host = Host::start_in(dir).await;
    assert_eq!(host.status(&gid), Some(DownloadStatus::Paused));
    swarm.seed.have.send_replace((0..FOUR.iter().map(|(_, l)| l).sum::<usize>().div_ceil(PIECE)).collect());
    host.unpause(&gid).await;
    assert!(host.add_torrent(&swarm.torrent, host.options("2")).await.joined);
    host.all_done().await;
    assert!(read(&host.file("two")) == real(&swarm.seed, &FOUR, 2));
    assert_eq!(again(&swarm), 0, "fetched again");
    host.stop().await;
}

/// The files of this download that were told until now.
async fn told_files(events: &mut tokio::sync::mpsc::UnboundedReceiver<DownloadNotification>, gid: &str) -> Vec<usize> {
    let mut told = Vec::new();
    while let Ok(event) = tokio::time::timeout(Duration::from_millis(300), events.recv()).await {
        match event.expect("events were lost") {
            DownloadNotification::FileComplete { gid: of, file_index } if of == gid => told.push(file_index + 1),
            _ => {}
        }
    }
    told.sort_unstable();
    told
}

/// #985: one that lies there whole is told once, while the other one still runs, and not after a restart.
#[tokio::test]
async fn a_file_that_is_whole_at_the_start_is_told_once() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
    let mut events = events_from_now();
    std::fs::create_dir_all(host.file("")).unwrap();
    std::fs::write(host.file("two.bin"), real(&swarm.seed, &EVEN, 2)).unwrap();
    let gid = host.add_torrent(&swarm.torrent, host.options("1,2")).await.gid;
    runs(&host, &gid).await;
    host.checked(&gid, SECOND).await;
    assert_eq!(told_files(&mut events, &gid).await, [2]);
    let host = Host::start_in(host.end().await).await;
    runs(&host, &gid).await;
    assert!(told_files(&mut events, &gid).await.is_empty());
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(told_files(&mut events, &gid).await, [1]);
    host.stop().await;
}

/// The start finds everything and ends at once.
#[tokio::test]
async fn files_are_told_also_when_the_check_ends_the_torrent() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
    let mut events = events_from_now();
    std::fs::create_dir_all(host.file("")).unwrap();
    for (number, (name, _)) in EVEN.iter().enumerate() {
        std::fs::write(host.file(name), real(&swarm.seed, &EVEN, number + 1)).unwrap();
    }
    let options = with(&host.options("1,2,3"), "bt-hash-check-seed", "false");
    let gid = host.add_torrent(&swarm.torrent, options).await.gid;
    host.all_done().await;
    assert_eq!(told_files(&mut events, &gid).await, [1, 2, 3]);
    assert_eq!(sent(&swarm.seed), 0);
    host.stop().await;
}

/// `askedPath` lasts over a restart and the end, until another place is asked for.
#[tokio::test]
async fn the_place_that_was_asked_for_is_told_until_there_is_a_new_one() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
    let place = host.put("two.bin", b"another");
    let gid = host.add_torrent(&swarm.torrent, at(&host.options("1,2"), &format!("2={}", place.display()))).await.gid;
    let asked = json!(place.to_string_lossy());
    let mut told = Value::Null;
    for _ in 0..1000 {
        told = host.told(&gid, 2).await;
        if told["askedPath"] == asked {
            break;
        }
        tokio::time::sleep(Duration::from_millis(5)).await;
    }
    assert_eq!(told["askedPath"], asked, "{told}");
    assert!(host.told(&gid, 1).await["askedPath"].is_null());
    let host = Host::start_in(host.end().await).await;
    runs(&host, &gid).await;
    assert_eq!(host.told(&gid, 2).await["askedPath"], asked);
    let free = place.with_file_name("free.bin");
    host.change(&gid, json!({ "pathweft-file-places": format!("2={}", free.display()) })).await;
    let told = host.told(&gid, 2).await;
    assert!(told["askedPath"].is_null() && told["path"] == json!(free.to_string_lossy()), "{told}");
    host.settled(&gid).await;
    let back = json!({ "pathweft-file-places": format!("2={}", place.display()) });
    host.change(&gid, back).await;
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    let told = host.told(&gid, 2).await;
    assert_eq!((&told["askedPath"], &told["delivered"]), (&asked, &json!(true)), "{told}");
    host.stop().await;
}
