//! #971: a file gets a place where another file lies. #974: the place of a torrent with one file changes while it is written.
use super::*;

/// Each file has pieces of its own.
pub(super) const EVEN: [(&str, usize); 3] = [("one.bin", 2 * PIECE), ("two.bin", 2 * PIECE), ("three.bin", 2 * PIECE)];
pub(super) const SECOND: usize = 2 * PIECE;

pub(super) fn at(options: &Value, places: &str) -> Value {
    with(options, "pathweft-file-places", places)
}

pub(super) fn with(options: &Value, key: &str, value: &str) -> Value {
    let mut options = options.clone();
    options[key] = json!(value);
    options
}

impl Host {
    /// Another file, in a folder of its own.
    pub(super) fn put(&self, name: &str, bytes: &[u8]) -> PathBuf {
        let place = self.dir.path().join("other").join(name);
        std::fs::create_dir_all(place.parent().unwrap()).unwrap();
        std::fs::write(&place, bytes).unwrap();
        place
    }

    /// What the answer says of this file of the torrent.
    pub(super) async fn told(&self, gid: &str, number: usize) -> Value {
        let of_it = |file: &&Value| file["index"] == json!(number.to_string());
        let mut files = Value::Null;
        // One from the saved list has no files before it starts.
        for _ in 0..1000 {
            files = self.files_of(gid).await;
            if let Some(file) = files["selected"].as_array().and_then(|all| all.iter().find(of_it)) {
                return file.clone();
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        panic!("no file {number}: {files}, {:?}", self.status(gid));
    }

    pub(super) async fn place_of(&self, gid: &str, number: usize) -> PathBuf {
        PathBuf::from(self.told(gid, number).await["path"].as_str().unwrap())
    }

    pub(super) async fn checked(&self, gid: &str, bytes: usize) {
        for _ in 0..4000 {
            if self.progress(gid).await.0 >= bytes {
                return;
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        panic!("{bytes} bytes did not come");
    }
}

pub(super) async fn runs(host: &Host, gid: &str) {
    within("the start", || host.status(gid) == Some(DownloadStatus::Active)).await;
}

/// No piece and no source; longer, or as long but with other content.
#[tokio::test]
async fn a_joined_file_leaves_the_file_at_its_place_alone() {
    for foreign in [vec![7; SECOND + 5000], vec![7; SECOND], b"short".to_vec()] {
        let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
        let gid = host.add_torrent(&swarm.torrent, host.options("1")).await.gid;
        runs(&host, &gid).await;
        let place = host.put("two.bin", &foreign);
        let second = at(&host.options("2"), &format!("2={}", place.display()));
        assert!(host.add_torrent(&swarm.torrent, second).await.joined);
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == foreign, "{} bytes", foreign.len());
        let told = host.told(&gid, 2).await;
        assert_eq!((&told["delivered"], told["error"].is_null()), (&json!(true), true), "{told}");
        assert_eq!(host.place_of(&gid, 2).await, place.with_file_name("two.1.bin"));
        assert!(read(&place.with_file_name("two.1.bin")) == real(&swarm.seed, &EVEN, 2));
        assert!(read(&host.file("one.bin")) == real(&swarm.seed, &EVEN, 1));
        host.stop().await;
    }
}

#[tokio::test]
async fn the_first_start_leaves_the_file_at_its_place_alone() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, ALL).await);
    std::fs::create_dir_all(host.file("")).unwrap();
    std::fs::write(host.file("one.bin"), [7; 100]).unwrap();
    let gid = host.add_uri(&swarm.magnet, host.options("1,2")).await.gid;
    host.all_done().await;
    assert_eq!(read(&host.file("one.bin")), [7; 100]);
    assert_eq!(host.left("downloads"), names(&["set/one.1.bin", "set/one.bin", "set/two.bin"]));
    let row = host.app.request_man.get_stopped_results(0, 100).pop().unwrap();
    assert!(row.files.iter().any(|file| file.path.ends_with("one.1.bin")), "{gid}");
    host.stop().await;
}

/// The right file is taken, and nobody sends it again.
#[tokio::test]
async fn the_right_file_is_taken_without_a_write() {
    for ended in [false, true] {
        let (host, swarm) = (Host::start().await, torrent_of(&EVEN, if ended { ALL } else { 0 }).await);
        let first = host.add_torrent(&swarm.torrent, host.options("1")).await;
        if ended {
            host.all_done().await;
        } else {
            runs(&host, &first.gid).await;
        }
        let place = host.put("two.bin", real(&swarm.seed, &EVEN, 2));
        let long_ago = std::time::SystemTime::UNIX_EPOCH + Duration::from_secs(1_000_000_000);
        std::fs::File::options().write(true).open(&place).unwrap().set_modified(long_ago).unwrap();
        let second = at(&host.options("2"), &format!("2={}", place.display()));
        let gid = host.add_torrent(&swarm.torrent, second).await.gid;
        if !ended {
            for _ in 0..1000 {
                if host.told(&gid, 2).await["delivered"] == json!(true) {
                    break;
                }
                tokio::time::sleep(Duration::from_millis(5)).await;
            }
            assert_eq!(host.told(&gid, 2).await["delivered"], json!(true));
            assert_eq!(sent(&swarm.seed), 0);
            swarm.seed.allow.send_replace(ALL);
        }
        host.all_done().await;
        assert!(!sent_pieces(&swarm.seed).contains(&2) && !sent_pieces(&swarm.seed).contains(&3), "ended: {ended}");
        assert_eq!(host.place_of(&gid, 2).await, place);
        assert_eq!(std::fs::metadata(&place).unwrap().modified().unwrap(), long_ago, "ended: {ended}");
        assert_eq!(host.left("other"), names(&["two.bin"]));
        host.stop().await;
    }
}

/// A restart with a part of the file there makes up no further name, and one between the join and its application settles the place.
#[tokio::test]
async fn a_restart_goes_on_with_the_name_and_settles_a_new_place() {
    for applied in [true, false] {
        let (mut host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
        let gid = host.add_torrent(&swarm.torrent, host.options("1")).await.gid;
        runs(&host, &gid).await;
        if !applied {
            host.call(BackendRequest::Pause { gid: gid.clone() }).await;
            within("the pause", || host.status(&gid) == Some(DownloadStatus::Paused)).await;
        }
        let foreign = vec![7; SECOND + 5000];
        let place = host.put("two.bin", &foreign);
        let second = at(&host.options("2"), &format!("2={}", place.display()));
        assert!(host.add_torrent(&swarm.torrent, with(&second, "pause", if applied { "false" } else { "true" })).await.joined);
        if applied {
            swarm.seed.allow.send_replace(13);
            host.checked(&gid, 3 * PIECE).await;
        }
        host = Host::start_in(host.stop().await).await;
        if host.status(&gid) == Some(DownloadStatus::Paused) {
            host.call(BackendRequest::Unpause { gid: gid.clone() }).await;
        }
        swarm.seed.allow.send_replace(ALL);
        host.all_done().await;
        assert!(read(&place) == foreign, "applied: {applied}");
        assert_eq!(host.left("other"), names(&["two.1.bin", "two.bin"]), "applied: {applied}");
        assert!(read(&place.with_file_name("two.1.bin")) == real(&swarm.seed, &EVEN, 2));
        assert_eq!(host.place_of(&gid, 2).await, place.with_file_name("two.1.bin"));
        host.stop().await;
    }
}

/// "Overwrite" replaces the file; without that and without a new name only this file ends.
#[tokio::test]
async fn the_owners_rule_for_files_that_are_there_counts() {
    for overwrite in ["true", "false"] {
        let (host, swarm) = (Host::start().await, torrent_of(&EVEN, 0).await);
        let rule = with(&with(&host.options("1"), "auto-file-renaming", "false"), "allow-overwrite", overwrite);
        let gid = host.add_torrent(&swarm.torrent, rule).await.gid;
        runs(&host, &gid).await;
        let foreign = vec![7; SECOND + 5000];
        let place = host.put("two.bin", &foreign);
        let second = at(&host.options("2"), &format!("2={}", place.display()));
        assert!(host.add_torrent(&swarm.torrent, second).await.joined);
        swarm.seed.allow.send_replace(ALL);
        within("the end", || host.live().is_empty()).await;
        let told = host.told(&gid, 2).await;
        if overwrite == "true" {
            assert!(read(&place) == real(&swarm.seed, &EVEN, 2), "{told}");
        } else {
            assert!(read(&place) == foreign);
            let error = told["error"].as_str().unwrap_or("");
            assert!(error.contains(&place.display().to_string()), "{told}");
            assert_eq!((&told["delivered"], &told["claimed"]), (&json!(false), &json!(false)), "{told}");
        }
        assert_eq!(host.left("other"), names(&["two.bin"]));
        assert!(read(&host.file("one.bin")) == real(&swarm.seed, &EVEN, 1));
        host.stop().await;
    }
}

#[tokio::test]
async fn two_torrents_get_two_names_at_one_place() {
    let (host, one, two) = (Host::start().await, torrent_of(&EVEN, 0).await, torrent_of(&FOUR, 0).await);
    let first = host.add_torrent(&one.torrent, host.options("1")).await.gid;
    let second = host.add_torrent(&two.torrent, host.options("1")).await.gid;
    runs(&host, &first).await;
    runs(&host, &second).await;
    let place = host.put("same.bin", b"another");
    let places = json!({ "pathweft-file-places": format!("1={}", place.display()) });
    tokio::join!(host.change(&first, places.clone()), host.change(&second, places));
    one.seed.allow.send_replace(ALL);
    two.seed.allow.send_replace(ALL);
    host.all_done().await;
    let (a, b) = (host.place_of(&first, 1).await, host.place_of(&second, 1).await);
    assert_eq!(host.left("other"), names(&["same.1.bin", "same.2.bin", "same.bin"]));
    assert_eq!(read(&place), b"another");
    assert!(a != b && read(&a) == real(&one.seed, &EVEN, 1) && read(&b) == real(&two.seed, &FOUR, 1));
    host.stop().await;
}

const ALONE: usize = 5 * PIECE + 77;

/// The place of the only file changes before its first piece, after some, and while it is shared; also when the engine starts anew right then.
#[tokio::test]
async fn a_single_file_is_written_where_it_is_told() {
    for (pieces, restart, taken) in [(0, false, false), (0, false, true), (2, false, true), (2, true, false), (6, false, false), (6, true, true)] {
        let case = format!("{pieces} pieces, restart: {restart}, taken: {taken}");
        let (mut host, swarm) = (Host::start().await, swarm_of(&format!("6:lengthi{ALONE}e4:name8:file.bin"), ALONE, PIECE, Duration::from_millis(1), 0).await);
        let gid = host.add_torrent(&swarm.torrent, with(&host.options("1"), "seed-time", "10")).await.gid;
        runs(&host, &gid).await;
        let old = host.downloads().join("file.bin");
        if pieces > 0 {
            swarm.seed.allow.send_replace(if pieces == 6 { ALL } else { pieces * PIECE / BLOCK });
            host.checked(&gid, (pieces * PIECE).min(ALONE)).await;
        }
        let place = host.dir.path().join("other").join("file.bin");
        if taken {
            host.put("file.bin", &[7; ALONE + 9]);
        }
        host.change(&gid, json!({ "pathweft-file-places": format!("1={}", place.display()) })).await;
        let real_place = if taken { place.with_file_name("file.1.bin") } else { place.clone() };
        let now = host.place_of(&gid, 1).await;
        assert!(now == old || now == real_place, "{case}: {}", now.display());
        if restart {
            host = Host::start_in(host.stop().await).await;
        }
        swarm.seed.allow.send_replace(ALL);
        let mut told = Value::Null;
        for _ in 0..1000 {
            told = host.told(&gid, 1).await;
            if told["delivered"] == json!(true) && Path::new(told["path"].as_str().unwrap()) == real_place {
                break;
            }
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        assert_eq!(Path::new(told["path"].as_str().unwrap()), real_place, "{case}: {told}");
        assert_eq!(told["delivered"], json!(true), "{case}: {told}, {:?}, {:?}", host.status(&gid), host.left(""));
        assert!(read(&real_place) == swarm.seed.data, "{case}");
        if taken {
            assert_eq!(read(&place), [7; ALONE + 9], "{case}");
        }
        if pieces == 6 {
            assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0, "{case}: fetched again");
        }
        host.stop().await;
    }
}

/// One of several files, while the whole torrent is only shared.
#[tokio::test]
async fn a_file_of_a_shared_torrent_goes_to_its_new_place() {
    let (host, swarm) = (Host::start().await, torrent_of(&EVEN, ALL).await);
    let gid = host.add_torrent(&swarm.torrent, with(&host.options("1,2"), "seed-time", "10")).await.gid;
    host.checked(&gid, 4 * PIECE).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    let place = host.put("two.bin", b"another");
    host.change(&gid, json!({ "pathweft-file-places": format!("2={}", place.display()) })).await;
    let beside = place.with_file_name("two.1.bin");
    let mut told = Value::Null;
    for _ in 0..1000 {
        told = host.told(&gid, 2).await;
        if told["delivered"] == json!(true) && Path::new(told["path"].as_str().unwrap()) == beside {
            break;
        }
        tokio::time::sleep(Duration::from_millis(5)).await;
    }
    assert_eq!((Path::new(told["path"].as_str().unwrap()), &told["delivered"]), (beside.as_path(), &json!(true)), "{told}, {:?}", host.left(""));
    assert!(read(&beside) == real(&swarm.seed, &EVEN, 2));
    assert_eq!(read(&place), b"another");
    assert_eq!(host.place_of(&gid, 1).await, host.file("one.bin"));
    assert_eq!(swarm.seed.again.load(Ordering::SeqCst), 0);
    host.stop().await;
}
