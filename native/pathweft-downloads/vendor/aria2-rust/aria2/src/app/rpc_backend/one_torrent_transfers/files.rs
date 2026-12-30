//! The files of one torrent: their places, the space they take, and what is done with one of them.
use super::*;

const BIG: usize = 1024 * 1024;
/// Only `small` is chosen: it shares its first piece with `before` and its last with `behind`.
const LARGE: [(&str, usize); 3] = [
    ("before", BIG + 1000),
    ("small", 3 * PIECE),
    ("behind", BIG),
];

/// 4d, 4h and 4i: two requests, each with a folder and a name of its own.
#[tokio::test]
async fn each_file_is_at_its_own_place_and_reported_once() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
    let seed = &swarm.seed;
    let mut events = DownloadEventHooks::shared().subscribe();
    let mine = host.dir.path().join("mine");
    let mut options = host.options("1");
    options["pathweft-file-places"] = json!(format!("1={}", mine.join("a.bin").display()));
    let first = host.add_torrent(&swarm.torrent, options).await;
    within("five blocks", || sent(seed) == 5).await;
    let theirs = host.dir.path().join("theirs").join("deep");
    let mut options = host.options("3");
    options["pathweft-file-places"] = json!(format!("3={}", theirs.join("c.bin").display()));
    let second = host.add_uri(&swarm.magnet, options).await;
    assert_eq!((second.joined, &second.gid), (true, &first.gid));

    // Seven bytes short of the last block: everything but one block of the third file.
    seed.allow.send_replace(6 * 4 - 1);
    within("all but one", || sent(seed) == 6 * 4 - 1).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    let part = host.part_file(&swarm);
    assert!(part.exists(), "the shared bytes are nowhere");
    let held = read(&part);
    let two = real(seed, &FOUR, 2);
    let shared = &two[..PIECE - 1000];
    assert!(
        held.windows(shared.len()).any(|bytes| bytes == shared),
        "the start of the second file is not in the part file"
    );
    assert_eq!(host.left("downloads"), names(&[]));
    assert_eq!(host.left("mine"), names(&["a.bin"]));
    assert_eq!(host.left("theirs"), names(&["deep/c.bin"]));

    seed.allow.send_replace(ALL);
    let mut reported = Vec::new();
    loop {
        let event = tokio::time::timeout(Duration::from_secs(20), events.recv());
        match event.await.expect("no end").expect("events were lost") {
            DownloadNotification::FileComplete { gid, file_index } if gid == first.gid => {
                let (path, number) = match file_index {
                    0 => (mine.join("a.bin"), 1),
                    2 => (theirs.join("c.bin"), 3),
                    other => panic!("file {other} was not chosen"),
                };
                assert!(read(&path) == real(seed, &FOUR, number), "not checked yet");
                reported.push(file_index);
            }
            _ => {}
        }
        if reported.len() == 2 {
            break;
        }
    }
    reported.sort_unstable();
    assert_eq!(reported, [0, 2]);
    host.all_done().await;
    while let Ok(Ok(event)) = tokio::time::timeout(Duration::from_millis(100), events.recv()).await
    {
        let again =
            matches!(&event, DownloadNotification::FileComplete { gid, .. } if *gid == first.gid);
        assert!(!again, "{event:?} came again");
    }
    assert_eq!(host.left("downloads"), names(&[]));
    assert_eq!(host.left("mine"), names(&["a.bin"]));
    assert_eq!(host.left("theirs"), names(&["deep/c.bin"]));
    assert_eq!(host.left("parts"), names(&[]), "the part file is left");
    host.stop().await;
}

/// 4d: a place set while the torrent runs is told, by the running download and by the ended one.
#[tokio::test]
async fn a_place_set_while_running_is_told_before_and_after_the_end() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 1).await);
    let first = host.add_torrent(&swarm.torrent, host.options("3")).await;
    within("one block", || sent(&swarm.seed) == 1).await;
    let mine = host.dir.path().join("mine");
    let theirs = host.dir.path().join("theirs");
    let mut options = host.options("1,4");
    options["pathweft-file-places"] = json!(format!(
        "1={}\n4={}",
        mine.join("a.bin").display(),
        theirs.join("d.bin").display()
    ));
    let second = host.add_uri(&swarm.magnet, options).await;
    assert_eq!((second.joined, &second.gid), (true, &first.gid));

    for ended in [false, true] {
        if ended {
            swarm.seed.allow.send_replace(ALL);
            host.all_done().await;
        }
        let request = BackendRequest::TellStatus {
            gid: first.gid.clone(),
            keys: vec!["pathweftFiles".to_string()],
        };
        let row = host.call(request).await.into_json_value().unwrap();
        let files = row["pathweftFiles"]["selected"].as_array().unwrap();
        let path = |at: usize| Path::new(files[at]["path"].as_str().unwrap());
        assert_eq!(files.len(), 3);
        assert_eq!(path(0), mine.join("a.bin"), "ended: {ended}");
        assert_eq!(path(2), theirs.join("d.bin"), "ended: {ended}");
    }
    assert_eq!(host.left("mine"), names(&["a.bin"]));
    assert_eq!(host.left("theirs"), names(&["d.bin"]));
    host.stop().await;
}

/// 4e: by the space that the disk really gave.
#[cfg(windows)]
#[tokio::test]
async fn a_small_file_beside_large_ones_takes_only_its_own_space() {
    fn taken(path: &Path) -> usize {
        use std::os::windows::ffi::OsStrExt;
        let name = path.as_os_str().encode_wide().chain([0]);
        let name = name.collect::<Vec<_>>();
        let mut high = 0;
        // SAFETY: the name ends with a zero and `high` outlives the call.
        let low = unsafe {
            windows_sys::Win32::Storage::FileSystem::GetCompressedFileSizeW(
                name.as_ptr(),
                &mut high,
            )
        };
        assert!(low != u32::MAX, "{}", std::io::Error::last_os_error());
        (high as usize) << 32 | low as usize
    }
    let taken_by_all = |host: &Host| {
        let all = host.left("");
        let sizes = all.iter().map(|name| taken(&host.dir.path().join(name)));
        sizes.sum::<usize>()
    };

    for allocation in ["prealloc", "falloc", "none"] {
        let (host, swarm) = (Host::start().await, torrent_of(&LARGE, 0).await);
        let seed = &swarm.seed;
        let mut options = host.options("2");
        options["file-allocation"] = json!(allocation);
        host.add_torrent(&swarm.torrent, options).await;
        // Four pieces, of which the first and the last are shared; one block is missing.
        seed.allow.send_replace(4 * 4 - 1);
        within("all but one", || sent(seed) == 4 * 4 - 1).await;
        tokio::time::sleep(Duration::from_millis(300)).await;
        let now = taken_by_all(&host);
        assert!(now <= 6 * PIECE, "{allocation}: {now} bytes while it runs");
        seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&host.file("small")) == real(seed, &LARGE, 2));
        assert_eq!(host.left("downloads"), names(&["set/small"]));
        let end = taken_by_all(&host);
        assert!(
            end <= 3 * PIECE + 8192,
            "{allocation}: {end} bytes at the end"
        );
        host.stop().await;
    }
}

/// 4g: pause and resume of one file.
#[tokio::test]
async fn a_paused_file_waits_while_the_others_run() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 2).await);
    let seed = &swarm.seed;
    let first = host.add_torrent(&swarm.torrent, host.options("1,4")).await;
    within("two blocks", || sent(seed) == 2).await;
    host.change(&first.gid, json!({"pathweft-file-pause": "4"}))
        .await;
    seed.allow.send_replace(ALL);
    within("the first file", || {
        std::fs::read(host.file("one")).is_ok_and(|now| now == real(seed, &FOUR, 1))
    })
    .await;
    // With nothing but a paused file left the download waits; it is not finished.
    within("the pause", || {
        host.status(&first.gid) == Some(DownloadStatus::Paused)
    })
    .await;
    assert!(sent_pieces(seed).is_subset(&(0..=2).collect()));
    assert_eq!(
        host.progress(&first.gid).await,
        (FOUR[0].1, FOUR[0].1 + FOUR[3].1)
    );

    host.change(&first.gid, json!({"pathweft-file-pause": ""}))
        .await;
    let gid = first.gid.clone();
    host.call(BackendRequest::Unpause { gid }).await;
    host.all_done().await;
    assert!(read(&host.file("four")) == real(seed, &FOUR, 4));
    assert_eq!(seed.again.load(Ordering::SeqCst), 0);
    host.stop().await;
}

/// 4g: priority of one file.
#[tokio::test]
async fn a_file_with_priority_comes_first() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
    let seed = &swarm.seed;
    let mut options = host.options("1,2,3,4");
    options["pathweft-file-priority"] = json!("4=high\n1=low");
    host.add_torrent(&swarm.torrent, options).await;
    seed.allow.send_replace(8);
    within("eight blocks", || sent(seed) == 8).await;
    assert_eq!(sent_pieces(seed), [6, 7].into());
    seed.allow.send_replace(6 * 4);
    within("six pieces", || sent(seed) == 6 * 4).await;
    assert_eq!(sent_pieces(seed), (2..8).collect());
    seed.allow.send_replace(ALL);
    host.all_done().await;
    for (n, (name, _)) in FOUR.iter().enumerate() {
        assert!(read(&host.file(name)) == real(seed, &FOUR, n + 1), "{name}");
    }
    host.stop().await;
}

/// The peers that have everything are let go of while a torrent is shared, and the tracker is asked again only much later.
#[tokio::test]
async fn a_file_added_while_the_torrent_is_shared_comes_at_once() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    let seed = &swarm.seed;
    let mut options = host.options("1");
    options["seed-time"] = json!("5");
    let first = host.add_torrent(&swarm.torrent, options).await;
    within("the first file", || {
        std::fs::read(host.file("one")).is_ok_and(|now| now == real(seed, &FOUR, 1))
    })
    .await;
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert_eq!(host.status(&first.gid), Some(DownloadStatus::Active));
    let second = host.add_torrent(&swarm.torrent, host.options("3")).await;
    assert_eq!((second.joined, &second.gid), (true, &first.gid));
    within("the added file", || {
        std::fs::read(host.file("three")).is_ok_and(|now| now == real(seed, &FOUR, 3))
    })
    .await;
    let wanted = FOUR[0].1 + FOUR[2].1;
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert_eq!(host.progress(&first.gid).await, (wanted, wanted));
    assert_eq!(host.status(&first.gid), Some(DownloadStatus::Active));
    assert_eq!(seed.again.load(Ordering::SeqCst), 0, "fetched twice");
    host.stop().await;
}

/// 4g: one file is taken out of the choice.
#[tokio::test]
async fn a_file_that_is_let_go_leaves_the_others_running() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 2).await);
    let seed = &swarm.seed;
    let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
    within("two blocks", || sent(seed) == 2).await;
    host.change(&first.gid, json!({"select-file": "3"})).await;
    assert_eq!(host.progress(&first.gid).await.1, FOUR[2].1);
    seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(host.progress(&first.gid).await, (FOUR[2].1, FOUR[2].1));
    assert!(read(&host.file("three")) == real(seed, &FOUR, 3));
    assert_eq!(seed.met.load(Ordering::SeqCst), 1, "it connected again");
    host.stop().await;
}

/// The whole download is removed while it runs.
#[tokio::test]
async fn a_removed_torrent_leaves_no_part_file() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 11).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
    let part = host.part_file(&swarm);
    within("the part file", || part.exists()).await;
    let gid = first.gid;
    host.call(BackendRequest::Remove { gid }).await;
    within("the end", || host.live().is_empty()).await;
    within("the part file to go", || !part.exists()).await;
    tokio::time::sleep(Duration::from_millis(200)).await;
    assert!(!part.exists(), "it came back");
    host.stop().await;
}

/// Every file is chosen in the end, and that is also what a restart reads.
#[tokio::test]
async fn a_torrent_of_which_all_files_get_chosen_goes_on_after_a_restart() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 4).await);
    let first = host
        .add_torrent(&swarm.torrent, host.options("1,2,4"))
        .await;
    let second = host.add_torrent(&swarm.torrent, host.options("3")).await;
    assert_eq!((second.joined, second.added), (true, Some(vec![3])));
    let all = swarm.seed.data.len();
    within("four blocks", || sent(&swarm.seed) == 4).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert_eq!(host.progress(&first.gid).await.1, all);
    let host = Host::start_in(host.stop().await).await;
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    for (n, (name, _)) in FOUR.iter().enumerate() {
        assert!(
            read(&host.file(name)) == real(&swarm.seed, &FOUR, n + 1),
            "{name}"
        );
    }
    assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0);
    host.stop().await;
}

/// 4g: a restart in the middle.
#[tokio::test]
async fn a_restart_keeps_choice_places_and_progress() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 12).await);
    let seed = &swarm.seed;
    let place = host.dir.path().join("mine").join("c.bin");
    let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
    let gid = &first.gid;
    let mut options = host.options("3");
    options["pathweft-file-places"] = json!(format!("3={}", place.display()));
    host.add_torrent(&swarm.torrent, options).await;
    // Three pieces, whichever they are.
    within("twelve blocks", || sent(seed) == 12).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    let before = host.progress(gid).await;
    assert!(before.0 > 0);
    let dir = host.stop().await;

    let host = Host::start_in(dir).await;
    let live = host.live();
    assert_eq!(live.len(), 1);
    let gid = live[0].to_hex_string();
    within("the peer", || seed.met.load(Ordering::SeqCst) == 2).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert_eq!(host.progress(&gid).await, before);
    seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(seed.again.load(Ordering::SeqCst), 0, "fetched twice");
    assert_eq!(sent_pieces(seed), [0, 1, 2, 4, 5, 6].into());
    assert!(read(&host.file("one")) == real(seed, &FOUR, 1));
    assert!(read(&place) == real(seed, &FOUR, 3));
    assert_eq!(host.left("downloads"), names(&["set/one"]));
    assert_eq!(host.left("parts"), names(&[]));
    host.stop().await;
}
