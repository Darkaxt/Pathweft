//! A torrent whose download has ended is asked for again (#941), and places of files that nobody knows yet (#931).
use super::*;

/// The ids of all rows of the list.
fn rows(host: &Host) -> Vec<String> {
    let ended = host.app.request_man.get_stopped_results(0, 100);
    let ended = ended.into_iter().map(|result| result.gid);
    host.live().into_iter().chain(ended).map(|gid| gid.to_hex_string()).collect()
}

#[tokio::test]
async fn a_repeat_of_what_is_there_starts_nothing() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
    host.all_done().await;
    let asked = swarm.seed.asked.load(Ordering::SeqCst);
    for torrent in [false, true] {
        let again = match torrent {
            true => host.add_torrent(&swarm.torrent, host.options("3")).await,
            false => host.add_uri(&swarm.magnet, host.options("3")).await,
        };
        assert_eq!((again.joined, &again.gid), (true, &first.gid));
        assert_eq!((again.added, again.present), (Some(vec![]), Some(vec![3])));
        assert_eq!(again.replaced, None);
        assert!(host.live().is_empty());
        assert_eq!(rows(&host), [first.gid.clone()]);
    }
    assert_eq!(swarm.seed.asked.load(Ordering::SeqCst), asked);
    host.stop().await;
}

#[tokio::test]
async fn another_file_of_an_ended_torrent_goes_on_in_its_row() {
    for torrent in [false, true] {
        let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
        let mine = host.dir.path().join("mine").join("a.bin");
        let mut options = host.options("1");
        options["pathweft-file-places"] = json!(format!("1={}", mine.display()));
        let first = host.add_uri(&swarm.magnet, options).await;
        host.all_done().await;

        let again = match torrent {
            true => host.add_torrent(&swarm.torrent, host.options("3")).await,
            false => host.add_uri(&swarm.magnet, host.options("3")).await,
        };
        assert_eq!((again.joined, &again.gid), (true, &first.gid));
        assert_eq!((again.added, again.present), (Some(vec![3]), Some(vec![])));
        host.all_done().await;
        assert_eq!(rows(&host), [first.gid.clone()]);
        let both = FOUR[0].1 + FOUR[2].1;
        assert_eq!(host.progress(&first.gid).await, (both, both));
        assert!(read(&mine) == real(&swarm.seed, &FOUR, 1));
        assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
        assert_eq!(host.left("downloads"), names(&["set/three"]));
        host.stop().await;
    }
}

#[tokio::test]
async fn a_finished_file_that_is_gone_from_the_disk_is_fetched_again() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1,3")).await;
    host.all_done().await;
    std::fs::remove_file(host.file("one")).unwrap();
    std::fs::remove_file(host.file("three")).unwrap();
    let again = host.add_uri(&swarm.magnet, host.options("3")).await;
    assert_eq!((again.joined, &again.gid), (true, &first.gid));
    assert_eq!(again.added, Some(vec![3]));
    host.all_done().await;
    assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
    // Nobody asked for the other one again.
    assert_eq!(host.left("downloads"), names(&["set/three"]));
    host.stop().await;
}

/// The caller chose an id: the row gets it, and whoever keeps something under the old one is told.
#[tokio::test]
async fn a_repeat_under_a_chosen_id_tells_the_old_one() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
    host.all_done().await;
    let mut events = DownloadEventHooks::shared().subscribe();
    let new = GroupId::new(host.app.request_man.next_available_gid().value() + (1 << 24));
    let mut options = host.options("3");
    options["gid"] = json!(new.to_hex_string());
    let again = host.add_uri(&swarm.magnet, options).await;
    assert_eq!((again.joined, &again.gid), (true, &new.to_hex_string()));
    assert_eq!(again.replaced.as_ref(), Some(&first.gid));
    let old = GroupId::from_hex_string(&first.gid).unwrap();
    let told = async {
        loop {
            if let DownloadNotification::MetadataResolved(event) = events.recv().await.unwrap()
                && event.metadata_gid == old
            {
                return event.download_gids;
            }
        }
    };
    let told = tokio::time::timeout(Duration::from_secs(5), told).await;
    assert_eq!(told.expect("nobody was told"), [new]);
    host.all_done().await;
    assert_eq!(rows(&host), [new.to_hex_string()]);
    assert_eq!(host.left("downloads"), names(&["set/one", "set/three"]));
    host.stop().await;
}

/// An address that turns out to be a torrent: its own row names the one that goes on.
#[tokio::test]
async fn an_address_that_leads_to_an_ended_torrent_goes_on_in_its_row() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
    host.all_done().await;
    let site = local_swarm::site(Some(swarm.torrent.clone())).await;
    host.add_uri(&format!("{site}/set.torrent"), host.options("3")).await;
    within("the third file", || {
        host.live().is_empty()
            && std::fs::read(host.file("three"))
                .is_ok_and(|bytes| bytes == real(&swarm.seed, &FOUR, 3))
    })
    .await;
    host.all_done().await;
    let results = host.app.request_man.get_stopped_results(0, 100);
    let of_torrent = results.iter().filter(|result| result.followed_by.is_empty());
    let of_torrent: Vec<String> = of_torrent.map(|result| result.gid.to_hex_string()).collect();
    assert_eq!(of_torrent, [first.gid.clone()]);
    let both = FOUR[0].1 + FOUR[2].1;
    assert_eq!(host.progress(&first.gid).await, (both, both));
    assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
    host.stop().await;
}

/// I4: two requests name places by number while nobody knows the files, and the service starts again in between.
#[tokio::test]
async fn places_named_before_the_description_is_there_are_used() {
    for restart in [false, true] {
        let (mut host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
        for (number, folder) in [(1, "mine"), (3, "theirs")] {
            let mut options = host.options(&number.to_string());
            let place = host.dir.path().join(folder).join("file.bin");
            options["pathweft-file-places"] = json!(format!("{number}={}", place.display()));
            host.add_uri(&swarm.magnet, options).await;
        }
        assert_eq!(host.live().len(), 1);
        if restart {
            host = Host::start_in(host.stop().await).await;
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert_eq!(host.left("downloads"), names(&[]), "restart: {restart}");
        for (number, folder) in [(1, "mine"), (3, "theirs")] {
            let place = host.dir.path().join(folder).join("file.bin");
            assert!(read(&place) == real(&swarm.seed, &FOUR, number), "restart: {restart}");
        }
        host.stop().await;
    }
}

/// It failed before anybody knew its files, so only its address tells which torrent it is.
#[tokio::test]
async fn a_magnet_that_failed_without_a_description_goes_on_in_its_row() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
    let first = host.add_uri(&swarm.magnet, host.options("1")).await;
    within("the peer", || swarm.seed.met.load(Ordering::SeqCst) > 0).await;
    let group = host.app.request_man.group_by_hex(&first.gid).unwrap();
    group.recover().mark_error("nobody has it".to_string());
    drop(group);
    within("the failure", || host.live().is_empty()).await;
    let result = host.app.request_man.find_stopped_result(&first.gid).unwrap();
    assert!(matches!(result.status, DownloadStatus::Error(_)), "{:?}", result.status);
    assert!(result.files.iter().all(|file| file.name.is_empty()));

    swarm.seed.allow.send_replace(ALL);
    let again = host.add_torrent(&swarm.torrent, host.options("3")).await;
    assert_eq!((again.joined, &again.gid), (true, &first.gid));
    host.all_done().await;
    assert_eq!(rows(&host), [first.gid.clone()]);
    assert!(read(&host.file("one")) == real(&swarm.seed, &FOUR, 1));
    assert!(read(&host.file("three")) == real(&swarm.seed, &FOUR, 3));
    host.stop().await;
}
