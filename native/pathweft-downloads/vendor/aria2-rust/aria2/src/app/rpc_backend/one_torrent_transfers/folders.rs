//! #975: a folder that cannot be made fails only the files in it. A plain file stands where the folder has to be.
use super::*;

/// The first file lies in the torrent's own folder, the third in another one.
fn apart(host: &Host) -> Value {
    let mut options = host.options("1,3");
    options["pathweft-file-places"] = json!(format!("3={}", elsewhere(host).display()));
    options
}

fn elsewhere(host: &Host) -> PathBuf {
    host.dir.path().join("other").join("c.bin")
}

/// Where the file with this number belongs, and the folder it needs.
fn place(host: &Host, number: usize) -> (PathBuf, PathBuf) {
    match number {
        1 => (host.file("one"), host.downloads()),
        _ => (elsewhere(host), host.dir.path().join("other")),
    }
}

/// It ended with an error, of these files only, and the others are whole.
async fn failed_only(host: &Host, swarm: &Swarm, gid: &str, bad: &[usize], when: &str) {
    within("the end", || host.live().is_empty()).await;
    let result = host.app.request_man.find_stopped_result(gid).unwrap();
    assert!(matches!(result.status, DownloadStatus::Error(_)), "{when}");
    let files = host.files_of(gid).await;
    for (at, number) in [1, 3].into_iter().enumerate() {
        let (file, fails) = (&files["selected"][at], bad.contains(&number));
        assert_eq!(file["delivered"], json!(!fails), "{when}, file {number}: {files}");
        assert_eq!(file["error"].is_string(), fails, "{when}, file {number}: {files}");
        if !fails {
            let found = read(&place(host, number).0);
            assert!(found == real(&swarm.seed, &FOUR, number), "{when}, file {number}");
        }
    }
}

/// The folders can be made again, and the same request comes once more.
async fn mended(host: &Host, swarm: &Swarm, gid: &str, bad: &[usize]) {
    let before = swarm.seed.again.load(Ordering::SeqCst);
    for &number in bad {
        std::fs::remove_file(place(host, number).1).unwrap();
    }
    let again = host.add_uri(&swarm.magnet, apart(host)).await;
    assert_eq!((again.joined, again.gid.as_str()), (true, gid));
    assert_eq!(again.added, Some(bad.to_vec()));
    host.all_done().await;
    for number in [1, 3] {
        assert!(read(&place(host, number).0) == real(&swarm.seed, &FOUR, number), "file {number}");
    }
    assert_eq!(swarm.seed.again.load(Ordering::SeqCst), before, "mended {bad:?}: fetched twice");
}

#[tokio::test]
async fn a_folder_that_cannot_be_made_fails_only_its_file() {
    for bad in [3, 1] {
        let (mut host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
        std::fs::write(place(&host, bad).1, "in the way").unwrap();
        let gid = host.add_torrent(&swarm.torrent, apart(&host)).await.gid;
        failed_only(&host, &swarm, &gid, &[bad], "start").await;
        host = Host::start_in(host.stop().await).await;
        failed_only(&host, &swarm, &gid, &[bad], "restart").await;
        if bad == 1 {
            // There is no saved progress, so the files were checked.
            assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0, "fetched twice");
        }
        mended(&host, &swarm, &gid, &[bad]).await;
        host.stop().await;
    }
}

#[tokio::test]
async fn when_no_folder_can_be_made_nothing_is_fetched() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, ALL).await);
    for number in [1, 3] {
        std::fs::write(place(&host, number).1, "in the way").unwrap();
    }
    let gid = host.add_torrent(&swarm.torrent, apart(&host)).await.gid;
    failed_only(&host, &swarm, &gid, &[1, 3], "start").await;
    assert_eq!(sent(&swarm.seed), 0);
    mended(&host, &swarm, &gid, &[1, 3]).await;
    host.stop().await;
}

/// The second request comes while the first one runs, or is paused and goes on after a restart.
#[tokio::test]
async fn a_request_goes_on_when_the_folder_of_another_is_gone() {
    for (paused, bad) in [(false, 3), (true, 3), (true, 1)] {
        let when = format!("paused: {paused}, bad: {bad}");
        let (mut host, swarm) = (Host::start().await, torrent_of(&FOUR, 0).await);
        let gid = host.add_torrent(&swarm.torrent, host.options("1")).await.gid;
        within("the start", || host.status(&gid) == Some(DownloadStatus::Active)).await;
        within("the peer", || swarm.seed.met.load(Ordering::SeqCst) == 1).await;
        if paused {
            host.call(BackendRequest::Pause { gid: gid.clone() }).await;
            within("the pause", || host.status(&gid) == Some(DownloadStatus::Paused)).await;
        }
        let mut options = apart(&host);
        options["select-file"] = json!("3");
        let folder = place(&host, bad).1;
        if !paused {
            std::fs::write(&folder, "in the way").unwrap();
        }
        let second = host.add_uri(&swarm.magnet, options).await;
        assert_eq!((second.joined, &second.gid), (true, &gid), "{when}");
        if paused {
            host = Host::start_in(host.stop().await).await;
            within("the pause", || host.status(&gid) == Some(DownloadStatus::Paused)).await;
            if folder.exists() {
                std::fs::remove_dir_all(&folder).unwrap();
            }
            std::fs::write(&folder, "in the way").unwrap();
            host.call(BackendRequest::Unpause { gid: gid.clone() }).await;
        }
        swarm.seed.allow.send_replace(ALL);
        failed_only(&host, &swarm, &gid, &[bad], &when).await;
        mended(&host, &swarm, &gid, &[bad]).await;
        host.stop().await;
    }
}

/// The torrent's own folder is where its progress is noted.
#[tokio::test]
async fn without_the_torrents_folder_it_can_be_saved_paused_and_restarted() {
    let (host, swarm) = (Host::start().await, torrent_of(&FOUR, 4).await);
    std::fs::write(host.downloads(), "in the way").unwrap();
    let gid = host.add_torrent(&swarm.torrent, apart(&host)).await.gid;
    within("four blocks", || sent(&swarm.seed) == 4).await;
    while host.progress(&gid).await.0 == 0 {
        tokio::time::sleep(Duration::from_millis(5)).await;
    }
    let group = host.app.request_man.group_by_hex(&gid).unwrap();
    assert!(group.recover().save_control_file());
    within("the save", || !group.recover().is_save_control_file_requested()).await;
    assert_eq!(host.status(&gid), Some(DownloadStatus::Active));
    host.call(BackendRequest::Pause { gid: gid.clone() }).await;
    within("the pause", || host.status(&gid) == Some(DownloadStatus::Paused)).await;
    // An error would come with the end of the run.
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert_eq!(host.status(&gid), Some(DownloadStatus::Paused));
    host.call(BackendRequest::Unpause { gid: gid.clone() }).await;
    within("the peer", || swarm.seed.met.load(Ordering::SeqCst) == 2).await;
    drop(group);

    let host = Host::start_in(host.stop().await).await;
    within("the peer", || swarm.seed.met.load(Ordering::SeqCst) == 3).await;
    swarm.seed.allow.send_replace(ALL);
    failed_only(&host, &swarm, &gid, &[1], "restart").await;
    assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0, "fetched twice");
    mended(&host, &swarm, &gid, &[1]).await;
    host.stop().await;
}
