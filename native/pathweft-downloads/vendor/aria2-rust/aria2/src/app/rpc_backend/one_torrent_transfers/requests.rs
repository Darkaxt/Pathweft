//! Several requests for one torrent.
use super::*;

/// 4a: the second comes while the description is still being fetched.
#[tokio::test]
async fn a_second_choice_joins_a_magnet_whose_description_is_being_fetched() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
    let first = host.add_uri(&swarm.magnet, host.options("1")).await;
    assert!(!first.joined);
    within("the peer", || swarm.seed.met.load(Ordering::SeqCst) > 0).await;
    let second = host.add_uri(&swarm.magnet, host.options("3")).await;
    assert!(second.joined);
    assert_eq!(second.gid, first.gid);
    assert_eq!(host.live().len(), 1);

    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
    assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
    assert_eq!(host.left("downloads"), names(&["set/one", "set/three"]));
    assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0);
    host.stop().await;
}

/// 4a: both at the same moment, each from its own thread.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn two_choices_at_the_same_moment_are_one_download() {
    for _ in 0..5 {
        let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
        let start = Arc::new(tokio::sync::Barrier::new(2));
        let adds = ["1", "3"].map(|select| {
            let (start, backend) = (Arc::clone(&start), Arc::clone(&host.backend));
            let request = BackendRequest::PathweftAddUri {
                uris: vec![swarm.magnet.clone()],
                options: serde_json::from_value(host.options(select)).unwrap(),
                position: None,
            };
            tokio::spawn(async move {
                start.wait().await;
                added(backend.execute(request).await.unwrap().response)
            })
        });
        let [first, second] = adds;
        let (first, second) = (first.await.unwrap(), second.await.unwrap());
        assert!(first.joined != second.joined, "{first:?} {second:?}");
        assert_eq!(first.gid, second.gid);

        host.all_done().await;
        assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
        assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
        assert_eq!(host.left("downloads"), names(&["set/one", "set/three"]));
        host.stop().await;
    }
}

/// 4b and 4f: the peer keeps its connection and its open requests, and the row counts the new file at once.
#[tokio::test]
async fn a_file_added_to_a_running_torrent_stops_nothing_and_is_counted() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
    let seed = &swarm.seed;
    let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
    let gid = &first.gid;
    // One piece is checked, the next one is on its way.
    within("five blocks", || sent(seed) == 5).await;
    tokio::time::sleep(Duration::from_millis(200)).await;
    assert_eq!(host.progress(gid).await, (PIECE, FOUR[0].1));
    let open = seed.asked.load(Ordering::SeqCst);
    assert!(open > 5, "nothing is open");

    let second = host.add_torrent(&swarm.torrent, host.options("3")).await;
    assert_eq!((second.joined, &second.gid), (true, gid));
    assert_eq!(
        (second.added, second.present),
        (Some(vec![3]), Some(vec![]))
    );
    let wanted = FOUR[0].1 + FOUR[2].1;
    assert_eq!(host.progress(gid).await, (PIECE, wanted));
    tokio::time::sleep(Duration::from_millis(200)).await;
    assert_eq!(host.status(gid), Some(DownloadStatus::Active));
    assert_eq!(seed.met.load(Ordering::SeqCst), 1);

    seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(host.progress(gid).await, (wanted, wanted));
    assert_eq!(seed.met.load(Ordering::SeqCst), 1, "it connected again");
    // Pieces 0 to 2 of the first and 4 to 6 of the third, each block asked for once.
    assert_eq!(seed.asked.load(Ordering::SeqCst), 6 * 4);
    assert!(read(&host.file("one")) == real(seed, &FOUR, 1));
    assert!(read(&host.file("three")) == real(seed, &FOUR, 3));
    host.stop().await;
}

/// 4c
#[tokio::test]
async fn a_request_for_files_that_are_there_adds_nothing() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
    within("five blocks", || sent(&swarm.seed) == 5).await;
    let before = host.progress(&first.gid).await;
    for select in ["3", "1,3"] {
        let again = host.add_uri(&swarm.magnet, host.options(select)).await;
        assert_eq!((again.joined, &again.gid), (true, &first.gid));
        assert_eq!(again.added, Some(vec![]));
        let present = select.split(',').map(|n| n.parse().unwrap()).collect();
        assert_eq!(again.present, Some(present));
    }
    assert_eq!(host.live().len(), 1);
    assert_eq!(host.progress(&first.gid).await.1, before.1);
    swarm.seed.allow.send_replace(ALL);
    host.all_done().await;
    assert_eq!(host.left("downloads"), names(&["set/one", "set/three"]));
    host.stop().await;
}

/// Resume of a failed torrent whose hash is in the list again.
#[tokio::test]
async fn resume_of_a_failed_torrent_joins_the_one_in_the_list() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 5).await);
    let failed = host.add_torrent(&swarm.torrent, host.options("1")).await;
    within("five blocks", || sent(&swarm.seed) == 5).await;
    let man = &host.app.request_man;
    let group = man.group_by_hex(&failed.gid).unwrap();
    group.recover().mark_error("a test".into());
    group.recover().notify_activity_changed();
    within("the end", || man.find_stopped_result(&failed.gid).is_some()).await;

    let now = host.add_torrent(&swarm.torrent, host.options("3")).await;
    assert!(!now.joined);
    let mut options = host.options("1");
    options["pathweft-reuse-metadata"] = json!(failed.gid);
    let resumed = host.add_uri(&swarm.magnet, options).await;
    assert_eq!((resumed.joined, &resumed.gid), (true, &now.gid));
    assert_eq!(resumed.added, Some(vec![1]));
    assert_eq!(host.live().len(), 1);

    swarm.seed.allow.send_replace(ALL);
    within("the end", || host.live().is_empty()).await;
    assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
    assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
    host.stop().await;
}
