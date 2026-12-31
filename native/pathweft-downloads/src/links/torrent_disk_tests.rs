//! Files of a torrent on a disk that is slow, gone or in the way, through the service.

use super::*;
use std::os::windows::fs::OpenOptionsExt;
use std::os::windows::io::AsRawHandle;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn DeviceIoControl(file: *mut std::ffi::c_void, code: u32, input: *const u8, input_size: u32, output: *mut u8, output_size: u32, returned: *mut u32, overlapped: *mut [u64; 4]) -> i32;
}

/// A file that whoever opens it for its bytes waits for, until this is dropped (a batch oplock).
struct Held {
    _file: std::fs::File,
    state: *const [u64; 4],
}

// SAFETY: `state` is never freed, and is only read.
unsafe impl Send for Held {}

impl Held {
    /// Windows ends the request when somebody opens the file.
    fn is_waited_for(&self) -> bool {
        const STILL_PENDING: u64 = 0x103;
        // SAFETY: `state` stays for the whole process.
        unsafe { std::ptr::read_volatile(self.state.cast::<u64>()) != STILL_PENDING }
    }
}

/// None while somebody has the file open. It is opened for reading only: that moves no time of it, so it stays its writer's own.
fn hold(place: &Path) -> Option<Held> {
    const OVERLAPPED: u32 = 0x4000_0000;
    const REQUEST_BATCH_OPLOCK: u32 = 0x0009_0008;
    const IN_USE: i32 = 32;
    const NOT_GRANTED: i32 = 300;
    const PENDING: i32 = 997;
    let file = match std::fs::OpenOptions::new().read(true).custom_flags(OVERLAPPED).open(place) {
        Ok(file) => file,
        Err(e) if e.raw_os_error() == Some(IN_USE) => return None,
        Err(e) => panic!("{e}"),
    };
    // Windows writes to it when the wait begins, which may be at any time.
    let state: *mut [u64; 4] = Box::leak(Box::new([0u64; 4]));
    // SAFETY: the handle is open, and `state` stays for the whole process.
    let done = unsafe { DeviceIoControl(file.as_raw_handle(), REQUEST_BATCH_OPLOCK, std::ptr::null(), 0, std::ptr::null_mut(), 0, std::ptr::null_mut(), state) };
    let error = std::io::Error::last_os_error();
    match error.raw_os_error() {
        Some(PENDING) if done == 0 => Some(Held { _file: file, state }),
        Some(NOT_GRANTED) if done == 0 => None,
        _ => panic!("no oplock: {done} {error}"),
    }
}

/// #947: the second piece has the end of one file and all of the other, and its write waits at the first file when the other is let go. The
/// engine wrote the first piece before: only a file of its own is one it waits for (#971).
#[tokio::test]
async fn a_file_let_go_during_a_real_write_does_not_come_back() {
    const FIRST: usize = BLOCK + 1000;
    let files = format!("5:filesld6:lengthi{FIRST}e4:pathl6:n1.bineed6:lengthi1000e4:pathl6:n2.bineee4:name3:Set");
    let (dir, swarm) = (Scratch::new(), swarm_with(&files, "", FIRST + 1000, BLOCK, Duration::from_millis(1), ALL).await);
    swarm.seed.have.send_replace(vec![0]);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    let (first, second) = (s.out.join("Set/n1.bin"), s.out.join("Set/n2.bin"));
    until("the first piece is written", async || {
        let row = s.rpc.tell_status(&gid).await.ok()?;
        (row["completedLength"] == BLOCK.to_string() && first.exists()).then_some(())
    })
    .await;
    let held = Arc::new(Mutex::new(Some(until("its writer has closed it", async || hold(&first)).await)));
    let waits = || held.lock().unwrap().as_ref().expect("too late").is_waited_for();
    assert!(!second.exists() && !waits());
    // A test that goes wrong must not wait for ever.
    let late = Arc::clone(&held);
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_secs(25));
        late.lock().unwrap().take();
    });
    swarm.seed.have.send_replace(vec![0, 1]);
    until("the second piece is sent", async || swarm.seed.sent.lock().unwrap().contains(&(1, 0)).then_some(())).await;
    until("its write waits at the first file", async || waits().then_some(())).await;
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(!second.exists(), "the write did not wait");

    let (links, of) = (Arc::clone(&s.links), gid.clone());
    let going = tokio::spawn(async move { links.let_go_files(&of, &[2], true).await });
    tokio::time::sleep(Duration::from_secs(1)).await;
    let row = s.rpc.tell_status_of(&gid, &["pathweftFiles"]).await.unwrap();
    assert_eq!(row["pathweftFiles"]["settled"], false, "{row}");
    assert!(!going.is_finished(), "it did not wait for the write");
    assert!(held.lock().unwrap().take().is_some(), "too late");
    going.await.unwrap().unwrap();
    states(&s, &gid, &[(1, "complete")]).await;
    assert!(!second.exists(), "it came back");
    assert!(std::fs::read(&first).unwrap() == swarm.seed.data[..FIRST]);
    let names: Vec<_> = std::fs::read_dir(first.parent().unwrap()).unwrap().map(|e| e.unwrap().file_name()).collect();
    assert_eq!(names, ["n1.bin"]);
    s.end().await;
}

/// A drive that went away: the write never ends.
#[tokio::test]
async fn a_write_that_never_ends_holds_up_no_other_torrent() {
    let scratch = Scratch::new();
    let place = scratch.0.join("n1.bin");
    std::fs::write(&place, b"old").unwrap();
    let (file, changed) = (place.clone(), AtomicBool::new(false));
    let rpc = mock_rpc(move |method, params| {
        // Only the first torrent has the write, and has the file no more once it is let go.
        let first = params.to_string().contains("00ab");
        match method {
            "aria2.tellStatus" => {
                let mut d = running(&file, json!({}), !first);
                if first && changed.load(SeqCst) {
                    d["pathweftFiles"]["selected"].as_array_mut().unwrap().remove(0);
                }
                answer(d)
            }
            "aria2.changeOption" => {
                changed.fetch_or(first, SeqCst);
                answer(json!("OK"))
            }
            "aria2.getOption" => answer(json!({})),
            _ => answer(json!("OK")),
        }
    })
    .await;
    let (links, dir) = test_links(rpc);
    let slow = Arc::clone(&links);
    let going = tokio::spawn(async move { slow.let_go_files("00ab", &[1], true).await });
    tokio::time::sleep(Duration::from_secs(1)).await;
    let other = tokio::time::timeout(Duration::from_secs(5), links.pause_files("00cd", &[1], true)).await;
    other.expect("another torrent waits for it").unwrap();
    assert!(!going.is_finished());
    let ended = tokio::time::timeout(Duration::from_secs(60), going).await.expect("it waits for ever").unwrap();
    let error = ended.unwrap_err();
    assert!(error.contains("n1.bin") && error.contains("not deleted"), "{error}");
    assert!(place.exists());
    std::fs::remove_dir_all(dir).unwrap();
}

/// #947, #971: the file has not come to its place yet, and `tell` says how its writes stand after the first look.
async fn unplaced(tell: impl Fn(Value) -> Value + Send + Sync + 'static) -> (Arc<Links>, PathBuf, Scratch) {
    let scratch = Scratch::new();
    let (file, looks) = (scratch.0.join("n1.bin"), AtomicU64::new(0));
    std::fs::write(&file, b"another").unwrap();
    let rpc = mock_rpc(move |method, params| match method {
        "aria2.tellStatus" => {
            let mut d = running(&file, json!({}), true);
            if params.to_string().contains("00ab") {
                d["pathweftFiles"]["selected"][0]["claimed"] = json!(false);
                if looks.fetch_add(1, SeqCst) > 0 {
                    d = tell(d);
                }
            }
            answer(d)
        }
        "aria2.getOption" => answer(json!({})),
        "aria2.tellActive" | "aria2.tellWaiting" | "aria2.tellStopped" => answer(json!([])),
        _ => answer(json!("OK")),
    })
    .await;
    let (links, dir) = test_links(rpc);
    (links, dir, scratch)
}

#[tokio::test]
async fn a_wait_for_the_place_of_a_file_holds_up_no_other_torrent_and_is_told() {
    let (links, dir, scratch) = unplaced(unsettled).await;
    let slow = Arc::clone(&links);
    let going = tokio::spawn(async move { slow.let_go_files("00ab", &[1], true).await });
    tokio::time::sleep(Duration::from_millis(500)).await;
    let other = tokio::time::timeout(Duration::from_secs(5), links.pause_files("00cd", &[1], true)).await;
    other.expect("another torrent waits for it").unwrap();
    assert!(!going.is_finished());
    links.torrents.stop.store(true, SeqCst);
    let error = tokio::time::timeout(Duration::from_secs(20), going).await.expect("it waits for ever").unwrap().unwrap_err();
    assert!(error.contains("n1.bin") && error.contains("not deleted"), "{error}");
    assert_eq!(std::fs::read(scratch.0.join("n1.bin")).unwrap(), b"another");
    std::fs::remove_dir_all(dir).unwrap();
}

/// Nothing writes any more: what lies there is another's, and there is nothing to delete.
#[tokio::test]
async fn a_file_that_never_got_its_place_leaves_nothing_to_delete() {
    let (links, dir, scratch) = unplaced(|d| d).await;
    links.let_go_files("00ab", &[1], true).await.unwrap();
    assert_eq!(std::fs::read(scratch.0.join("n1.bin")).unwrap(), b"another");
    std::fs::remove_dir_all(dir).unwrap();
}

/// #947: what the engine answers after the first of two files, or both, were let go. `Null`: its answer is lost.
async fn deleted_after(files: &[usize], stop: bool, tell: impl Fn(u64, Value) -> Value + Send + Sync + 'static, others: Value) -> (bool, Result<(), String>) {
    let scratch = Scratch::new();
    let place = scratch.0.join("n1.bin");
    std::fs::write(&place, b"old").unwrap();
    let (file, changed, looks) = (place.clone(), AtomicBool::new(false), AtomicU64::new(0));
    let rpc = mock_rpc(move |method, _| match method {
        "aria2.tellStatus" if changed.load(SeqCst) => {
            let mut d = running(&file, json!({}), true);
            d["pathweftFiles"]["selected"].as_array_mut().unwrap().remove(0);
            match tell(looks.fetch_add(1, SeqCst), d) {
                refused if refused.is_string() => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": refused } }),
                told => answer(told),
            }
        }
        "aria2.tellStatus" => answer(running(&file, json!({}), true)),
        "aria2.changeOption" | "aria2.removeDownloadResult" => {
            changed.store(true, SeqCst);
            answer(json!("OK"))
        }
        "aria2.getOption" => answer(json!({})),
        "aria2.tellActive" => {
            let mut rows = others.clone();
            if rows == "same place" {
                rows = json!([running(&file, json!({}), true)]);
                rows[0]["gid"] = json!("00cd");
            }
            answer(rows)
        }
        "aria2.tellWaiting" | "aria2.tellStopped" => answer(json!([])),
        _ => answer(json!("OK")),
    })
    .await;
    let (links, dir) = test_links(rpc);
    if stop {
        let later = Arc::clone(&links);
        tokio::spawn(async move {
            tokio::time::sleep(Duration::from_millis(700)).await;
            later.torrents.stop.store(true, SeqCst);
        });
    }
    let done = tokio::time::timeout(Duration::from_secs(20), links.let_go_files("00ab", files, true)).await.expect("it waits for ever");
    std::fs::remove_dir_all(dir).unwrap();
    (!place.exists(), done.map_err(|e| {
        assert!(e.contains("still on the disk") && e.contains(&place.display().to_string()), "{e}");
        e
    }))
}

fn unsettled(mut d: Value) -> Value {
    d["pathweftFiles"]["settled"] = json!(false);
    d
}

#[tokio::test]
async fn a_file_is_deleted_only_on_a_certain_answer() {
    const NOT_THERE: &str = "No such download for GID#00ab";
    let stays = |what: &str, (deleted, done): (bool, Result<(), String>), why: &str| {
        let error = done.err().unwrap_or_default();
        (deleted || !error.contains(why)).then(|| format!("{what}: deleted {deleted}, {error:?}"))
    };
    let first: &[usize] = &[1];
    let mut wrong = Vec::new();
    wrong.extend(stays("three lost answers", deleted_after(first, false, |n, d| if n < 3 { Value::Null } else { d }, json!([])).await, "still being written"));
    wrong.extend(stays("a stop", deleted_after(first, true, |_, d| unsettled(d), json!([])).await, "service stopped"));
    wrong.extend(stays("a lookup that is lost", deleted_after(first, false, |n, d| if n == 0 { d } else { Value::Null }, json!([])).await, "chosen again"));
    wrong.extend(stays("a lookup that is refused", deleted_after(first, false, |n, d| if n == 0 { d } else { json!("Unauthorized") }, json!([])).await, "chosen again"));
    wrong.extend(stays("a refusal of another kind", deleted_after(first, false, |_, _| json!("Unauthorized"), json!([])).await, "still being written"));
    wrong.extend(stays("an unreadable list", deleted_after(first, false, |_, d| d, json!("none")).await, "chosen again"));
    wrong.extend(stays("another download at its place", deleted_after(first, false, |_, d| d, json!("same place")).await, "another download"));
    wrong.extend(stays("the last file, answers lost", deleted_after(&[1, 2], false, |_, _| Value::Null, json!([])).await, "still being written"));
    assert!(wrong.is_empty(), "{wrong:#?}");

    let gone = |done: (bool, Result<(), String>)| assert_eq!(done, (true, Ok(())));
    gone(deleted_after(first, false, |_, d| d, json!([])).await);
    gone(deleted_after(first, false, |n, d| if n < 2 { Value::Null } else { d }, json!([])).await);
    gone(deleted_after(first, false, |n, d| if n < 3 { unsettled(d) } else { d }, json!([])).await);
    gone(deleted_after(&[1, 2], false, |_, _| json!(NOT_THERE), json!([])).await);
}

/// #935: two files share a piece, and a folder stands in the place of one.
#[tokio::test]
async fn a_file_that_cannot_be_written_is_told_and_comes_after_the_repair() {
    const BEFORE: usize = BLOCK + 1000;
    let files = format!("5:filesld6:lengthi{BEFORE}e4:pathl6:beforeeed6:lengthi200e4:pathl3:badeed6:lengthi300e4:pathl4:goodeee4:name3:Set");
    let (dir, swarm) = (Scratch::new(), swarm_with(&files, "", BEFORE + 500, BLOCK, Duration::from_millis(1), ALL).await);
    let s = start(&dir).await;
    let (bad, good) = (s.out.join("Set/bad"), s.out.join("Set/good"));
    std::fs::create_dir_all(&bad).unwrap();
    let gid = give(&s, &swarm, &[2, 3], "").await.gid;
    s.ended("error", 1).await;
    let told = s.links.torrent_files(&gid).await.unwrap();
    let of = |index: usize| told.iter().find(|f| f.index == index).unwrap();
    assert_eq!((of(2).state, of(3).state), ("error", "complete"), "{told:?}");
    assert!(!of(2).error.is_empty() && of(3).error.is_empty(), "{told:?}");
    s.links.follow_finished().await;
    let ids = until("the good one is noted", async || Some(finished(&s)).filter(|f| !f.is_empty())).await;
    assert_eq!(ids, [format!("{gid}#3")]);

    std::fs::remove_dir(&bad).unwrap();
    let id = format!("{gid}#2");
    let answer = s.links.file_change(std::slice::from_ref(&id), "resume", false, "").await.unwrap();
    assert_eq!((&answer["changed"], &answer["errors"]), (&json!([id]), &json!({})));
    let now = answer["moved"][&gid].as_str().unwrap_or(&gid);
    states(&s, now, &[(2, "complete"), (3, "complete")]).await;
    assert!(std::fs::read(&bad).unwrap() == swarm.seed.data[BEFORE..BEFORE + 200]);
    assert!(std::fs::read(&good).unwrap() == swarm.seed.data[BEFORE + 200..]);
    s.end().await;
}

/// TORR-11, TORR-12: the second of two saved downloads fails and is started again while the first is there.
#[tokio::test]
async fn a_failed_one_joins_the_other_download_and_keeps_its_place() {
    let (dir, swarm) = (Scratch::new(), set_of(4, LENGTH, 0).await);
    let place = dir.out().join("second/Set/n3.bin");
    let (s, paused, failed) = two_saved(&dir, &swarm).await;
    std::fs::create_dir_all(&place).unwrap();
    // Both have something kept.
    for (gid, n) in [(&paused, 1), (&failed, 3)] {
        s.links.keep_torrent(gid, &swarm.hash, |t| t.own.extend([n])).unwrap();
    }
    swarm.seed.allow.send_replace(ALL);
    s.ended("error", 1).await;
    std::fs::remove_dir(&place).unwrap();
    s.links.resume(&failed).await.unwrap();
    until("one row is left", async || (rows_of(&s).await.len() == 1).then_some(())).await;
    {
        let store = s.links.store();
        assert!(store.moving.is_empty());
        assert_eq!(store.moved.get(&failed).map(|(to, _)| to), Some(&paused));
        let kept: Vec<_> = store.torrents.iter().map(|t| (t.gid.clone(), t.own.clone())).collect();
        assert_eq!(kept, [(paused.clone(), [1, 3].into())]);
    }
    let files: Vec<usize> = s.links.torrent_files(&paused).await.unwrap().iter().map(|f| f.index).collect();
    assert_eq!(files, [1, 3]);
    if s.rpc.tell_status(&paused).await.unwrap()["status"] == "paused" {
        s.links.resume(&paused).await.unwrap();
    }
    states(&s, &paused, &[(1, "complete"), (3, "complete")]).await;
    assert!(std::fs::read(&place).unwrap() == bytes_of(&swarm, 3, LENGTH));
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    s.end().await;
}

/// #971: a program wants a file of a running torrent in a folder where another file has the name.
#[tokio::test]
async fn a_program_gets_its_file_beside_another_one_and_deletes_only_that() {
    use crate::links::programs::{Go, Order, Routes, Take};
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    let place = s.out.join("b/Set/n2.bin");
    let others = vec![7u8; LENGTH + 5000];
    std::fs::create_dir_all(place.parent().unwrap()).unwrap();
    std::fs::write(&place, &others).unwrap();
    let mut found = crate::resolver::Found::default();
    (found.kind, found.url, found.files) = (crate::resolver::Kind::Torrent(swarm.torrent.clone()), "https://a.example/set.torrent".into(), crate::resolver::opened::files_inside(&swarm.torrent));
    let folder = s.out.join("b");
    let order = Order { program: "p".into(), name: "p".into(), key: "k".into(), fingerprint: "f".into(), folder: folder.clone() };
    let plan = Plan { dir: Some(folder), start: "now".into(), ..Default::default() };
    let take = Take { source: "s".into(), found, files: vec![2] };
    let v = Arc::clone(&s.links).submission_add(order, vec![take], plan, Routes { upload: true, torbox: false }, Go::Add(None, None)).await.unwrap();
    let id = v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).to_string();
    // The torrent stays in the list over the restart.
    s.links.pause_files(&gid, &[1], true).await.unwrap();
    swarm.seed.allow.send_replace(ALL);
    states(&s, &gid, &[(1, "paused"), (2, "complete")]).await;
    let mut s = s;
    let real = place.with_file_name("n2.1.bin");
    for restart in [false, true] {
        if restart {
            s.end().await;
            s = start(&dir).await;
        }
        let told = until("the program's file is complete", async || {
            s.links.follow_programs().await;
            let v = s.links.program_status(&id).await.ok()?;
            let file = v["submission"]["files"][0].clone();
            (file["state"] == "complete").then_some(file)
        })
        .await;
        assert_eq!(told["path"].as_str().map(|p| p.replace('/', "\\")), Some(real.to_string_lossy().replace('/', "\\")), "{told}");
        assert!(std::fs::read(&real).unwrap() == bytes_of(&swarm, 2, LENGTH));
        assert!(std::fs::read(&place).unwrap() == others);
    }
    // #980: added again for another file it asks for this one by the name that it has.
    s.links.pause_files(&gid, &[1], false).await.unwrap();
    s.ended("complete", 1).await;
    let now = s.links.want_files(&gid, &[Want { index: 3, place: None, own: true }]).await.unwrap().gid;
    assert_ne!(now, gid);
    states(&s, &now, &[(1, "complete"), (2, "complete"), (3, "complete")]).await;
    s.links.follow_programs().await;
    let v = s.links.program_status(&id).await.unwrap();
    let file = &v["submission"]["files"][0];
    assert_eq!((file["state"].as_str(), file["path"].as_str().map(|p| p.replace('/', "\\"))), (Some("complete"), Some(real.to_string_lossy().replace('/', "\\"))), "{v}");
    let v = s.links.program_change(&id, "delete", &[]).await.unwrap();
    assert_eq!(v["errors"], json!([]), "{v}");
    assert!(!real.exists() && std::fs::read(&place).unwrap() == others);
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    s.end().await;
}

/// #994: the torrent has one file, and another one lies at its place. The path is still known once the engine has forgotten the torrent.
#[tokio::test]
async fn the_only_file_of_a_torrent_keeps_its_real_path_after_the_engine_forgot_it() {
    use crate::links::programs::{Go, Order, Routes, Take};
    let (dir, swarm) = (Scratch::new(), set_of(1, LENGTH, ALL).await);
    let mut s = start(&dir).await;
    let folder = s.out.join("b");
    let place = folder.join("Set/n1.bin");
    std::fs::create_dir_all(place.parent().unwrap()).unwrap();
    std::fs::write(&place, vec![7u8; LENGTH + 5000]).unwrap();
    let mut found = crate::resolver::Found::default();
    (found.kind, found.url, found.files) = (crate::resolver::Kind::Torrent(swarm.torrent.clone()), "https://a.example/set.torrent".into(), crate::resolver::opened::files_inside(&swarm.torrent));
    let order = Order { program: "p".into(), name: "p".into(), key: "k".into(), fingerprint: "f".into(), folder: folder.clone() };
    let plan = Plan { dir: Some(folder), start: "now".into(), ..Default::default() };
    let take = Take { source: "s".into(), found, files: vec![1] };
    let v = Arc::clone(&s.links).submission_add(order, vec![take], plan, Routes { upload: true, torbox: false }, Go::Add(None, None)).await.unwrap();
    let id = v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).to_string();
    let gid = s.ended("complete", 1).await[0]["gid"].as_str().unwrap().to_string();
    until("it is noted", async || (finished(&s).len() == 1).then_some(())).await;
    s.rpc.remove_download_result(&gid).await.unwrap();
    for restart in [false, true] {
        if restart {
            s.end().await;
            s = start(&dir).await;
        }
        let v = s.links.program_status(&id).await.unwrap();
        let file = &v["submission"]["files"][0];
        let path = PathBuf::from(file["path"].as_str().unwrap_or_default());
        assert!(file["state"] == "complete" && path != place && path.parent() == place.parent(), "{restart}: {v}");
        assert!(std::fs::read(&path).unwrap() == bytes_of(&swarm, 1, LENGTH));
        let told = s.links.finished(0)["finished"][0].clone();
        assert_eq!(told["path"].as_str().map(PathBuf::from), Some(path), "{told}");
    }
    s.end().await;
}

/// #1003, with the engine: one file was there whole before, one was replaced by another of the same length, and one is the download's own.
#[tokio::test]
async fn a_whole_torrent_takes_only_its_own_files_off_the_disk() {
    for count in [3, 1] {
        let (dir, swarm) = (Scratch::new(), set_of(count, LENGTH, ALL).await);
        let s = start(&dir).await;
        let place = |n: usize| s.out.join(format!("Set/n{n}.bin"));
        std::fs::create_dir_all(s.out.join("Set")).unwrap();
        std::fs::write(place(1), bytes_of(&swarm, 1, LENGTH)).unwrap();
        let all: Vec<usize> = (1..=count).collect();
        let gid = give(&s, &swarm, &all, "").await.gid;
        states(&s, &gid, &all.iter().map(|n| (*n, "complete")).collect::<Vec<_>>()).await;
        if count == 3 {
            std::fs::remove_file(place(2)).unwrap();
            std::fs::write(place(2), vec![7u8; LENGTH]).unwrap();
        }
        let told = s.links.file_change(&[gid.clone()], "remove", true, "").await.unwrap();
        let mut kept: Vec<PathBuf> = told["kept"].as_array().unwrap().iter().map(|k| k["path"].as_str().unwrap().into()).collect();
        kept.sort();
        assert_eq!(kept, if count == 3 { vec![place(1), place(2)] } else { vec![place(1)] }, "{told}");
        assert!(place(1).exists() && place(2).exists() == (count == 3) && !place(3).exists(), "{told}");
        let each: Vec<(usize, bool)> = told["files"].as_array().unwrap().iter().map(|f| (f["number"].as_u64().unwrap() as usize, f["deleted"] == true)).collect();
        assert_eq!(each, if count == 3 { vec![(1, false), (2, false), (3, true)] } else { vec![(1, false)] }, "{told}");
        assert!(rows_of(&s).await.is_empty());
        s.end().await;
    }
}

/// #1008: two rows of one torrent in one folder, which an earlier version left. The other one goes on from what the engine kept there.
#[tokio::test]
async fn what_another_row_of_the_torrent_goes_on_from_stays() {
    other_row_goes(false).await;
}

/// The same when the row that goes names that folder through a junction.
#[tokio::test]
async fn what_another_row_goes_on_from_stays_also_under_another_name_of_the_folder() {
    other_row_goes(true).await;
}

async fn other_row_goes(junction: bool) {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 1).await);
    let s = start(&dir).await;
    let paused = give(&s, &swarm, &[1], "").await.gid;
    until("it has a piece", async || (s.rpc.tell_status(&paused).await.ok()?["completedLength"] == BLOCK.to_string()).then_some(())).await;
    s.rpc.call_checked("aria2.pause", vec![json!(paused)]).await.unwrap();
    states(&s, &paused, &[(1, "paused")]).await;
    s.end().await;
    let other = format!("{:016x}", u64::from_str_radix(&paused, 16).unwrap() + 1);
    let folder = if junction { dir.0.join("alias") } else { dir.out() };
    if junction {
        let made = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(&folder).arg(dir.out()).output().unwrap();
        assert!(made.status.success() && folder.join("Set.aria2").exists(), "{made:?}");
    }
    second_saved(&dir, &other, "3", &folder, false);

    let s = start(&dir).await;
    until("both are there", async || (rows_of(&s).await.len() == 2).then_some(())).await;
    let control = s.out.join("Set.aria2");
    let before = std::fs::read(&control).unwrap();
    let told = s.links.file_change(&[other.clone()], "remove", true, "").await.unwrap();
    assert_eq!((&told["changed"], &told["errors"]), (&json!([other]), &json!({})), "{told}");
    assert!(std::fs::read(&control).unwrap() == before, "{told}");
    let kept = &told["kept"][0];
    assert!(kept["path"].as_str().is_some_and(|p| Path::new(p) == folder.join("Set.aria2")) && kept["reason"].as_str().unwrap().contains("another download of the same torrent"), "{told}");
    swarm.seed.allow.send_replace(ALL);
    s.links.resume(&paused).await.unwrap();
    states(&s, &paused, &[(1, "complete")]).await;
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
    assert_eq!(swarm.seed.again.load(SeqCst), 0, "it did not go on from what was there");
    s.end().await;
    if junction {
        // Only the junction, not what it leads to.
        std::fs::remove_dir(&folder).unwrap();
        assert!(dir.out().join("Set/n1.bin").exists());
    }
}

/// An unfinished one leaves no file: not its file, and not what the engine kept to go on with.
#[tokio::test]
async fn an_unfinished_torrent_leaves_no_file_behind() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 1).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2, 3], "").await.gid;
    until("something was written", async || std::fs::read_dir(s.out.join("Set")).is_ok_and(|mut d| d.next().is_some()).then_some(())).await;
    let told = s.links.file_change(&[gid], "remove", true, "").await.unwrap();
    assert_eq!((&told["errors"], &told["kept"]), (&json!({}), &json!([])), "{told}");
    // The file beside them is told as deleted, and is no file of the torrent.
    assert!(told["files"].as_array().unwrap().iter().map(|f| (&f["number"], &f["deleted"])).eq([(&json!(1), &json!(true)), (&json!(2), &json!(true)), (&json!(3), &json!(true))]), "{told}");
    let left: Vec<_> = [s.out.clone(), s.out.join("Set")].iter().flat_map(|d| std::fs::read_dir(d).unwrap()).map(|e| e.unwrap().path()).filter(|p| p.is_file()).collect();
    assert!(left.is_empty(), "{left:?} {told}");
    s.end().await;
}

/// The torrent is paused, so the joined file has not come to its place yet.
#[tokio::test]
async fn a_file_that_was_never_there_takes_no_other_one_along() {
    let (dir, swarm) = (Scratch::new(), set_of(3, LENGTH, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    s.rpc.call_checked("aria2.pause", vec![json!(gid)]).await.unwrap();
    states(&s, &gid, &[(1, "paused")]).await;
    let place = s.out.join("b/Set/n2.bin");
    std::fs::create_dir_all(place.parent().unwrap()).unwrap();
    std::fs::write(&place, b"another").unwrap();
    s.links.want_files(&gid, &[Want { index: 2, place: Some(place.clone()), own: true }]).await.unwrap();
    s.links.let_go_files(&gid, &[2], true).await.unwrap();
    assert_eq!(std::fs::read(&place).unwrap(), b"another");
    s.end().await;
}

/// #985: both files lie in one piece, and the ended torrent keeps no part of the second: with it the first is fetched and written again.
#[tokio::test]
async fn a_file_that_is_written_again_for_its_neighbour_is_noted_once() {
    let (dir, swarm) = (Scratch::new(), set_of(2, 5000, ALL).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1], "").await.gid;
    states(&s, &gid, &[(1, "complete")]).await;
    until("the first is noted", async || (finished(&s).len() == 1).then_some(())).await;
    let written = || std::fs::metadata(s.out.join("Set/n1.bin")).unwrap().modified().unwrap();
    let before = written();
    // The history counts in whole seconds.
    tokio::time::sleep(Duration::from_millis(2100)).await;
    let now = s.links.want_files(&gid, &[Want { index: 2, place: None, own: true }]).await.unwrap().gid;
    states(&s, &now, &[(1, "complete"), (2, "complete")]).await;
    assert!(written() > before, "it was written again");
    // Some rounds more, for what comes late or twice.
    tokio::time::sleep(Duration::from_secs(5)).await;
    assert_eq!(finished(&s), [1, 2].map(|index| FileId { gid: now.clone(), index }.to_string()));
    s.end().await;
}
