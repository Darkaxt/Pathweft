//! Files of a torrent on a disk that is slow, gone or in the way, through the service.

use super::*;
use std::os::windows::fs::OpenOptionsExt;
use std::os::windows::io::AsRawHandle;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn DeviceIoControl(file: *mut std::ffi::c_void, code: u32, input: *const u8, input_size: u32, output: *mut u8, output_size: u32, returned: *mut u32, overlapped: *mut [u64; 4]) -> i32;
}

/// Whoever opens this file waits until it is dropped (a batch oplock).
fn hold(place: &Path) -> std::fs::File {
    const OVERLAPPED: u32 = 0x4000_0000;
    const REQUEST_BATCH_OPLOCK: u32 = 0x0009_0008;
    const PENDING: i32 = 997;
    let file = std::fs::OpenOptions::new().read(true).write(true).create(true).truncate(false).custom_flags(OVERLAPPED).open(place).unwrap();
    // Windows writes to it when the wait begins, which may be at any time.
    let state = Box::leak(Box::new([0u64; 4]));
    // SAFETY: the handle is open, and `state` stays for the whole process.
    let done = unsafe { DeviceIoControl(file.as_raw_handle(), REQUEST_BATCH_OPLOCK, std::ptr::null(), 0, std::ptr::null_mut(), 0, std::ptr::null_mut(), state) };
    let error = std::io::Error::last_os_error();
    assert!(done == 0 && error.raw_os_error() == Some(PENDING), "no oplock: {error}");
    file
}

/// #947: both files lie in one piece, and its write waits at the first one when the second is let go.
#[tokio::test]
async fn a_file_let_go_during_a_real_write_does_not_come_back() {
    let (dir, swarm) = (Scratch::new(), set_of(2, 5000, 0).await);
    let s = start(&dir).await;
    let gid = give(&s, &swarm, &[1, 2], "").await.gid;
    until("the peer is asked", async || (swarm.seed.asked.load(SeqCst) > 0).then_some(())).await;
    let (first, second) = (s.out.join("Set/n1.bin"), s.out.join("Set/n2.bin"));
    std::fs::create_dir_all(first.parent().unwrap()).unwrap();
    let held = Arc::new(Mutex::new(Some(hold(&first))));
    // A test that goes wrong must not wait for ever.
    let late = Arc::clone(&held);
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_secs(25));
        late.lock().unwrap().take();
    });
    swarm.seed.allow.send_replace(ALL);
    until("the piece is sent", async || (!swarm.seed.sent.lock().unwrap().is_empty()).then_some(())).await;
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
    assert!(std::fs::read(&first).unwrap() == bytes_of(&swarm, 1, 5000));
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
    // The torrent stays in the list over the restart.
    s.links.pause_files(&gid, &[1], true).await.unwrap();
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
    let v = s.links.program_change(&id, "delete", &[]).await.unwrap();
    assert_eq!(v["errors"], json!([]), "{v}");
    assert!(!real.exists() && std::fs::read(&place).unwrap() == others);
    s.links.pause_files(&gid, &[1], false).await.unwrap();
    states(&s, &gid, &[(1, "complete")]).await;
    assert!(std::fs::read(s.out.join("Set/n1.bin")).unwrap() == bytes_of(&swarm, 1, LENGTH));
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

#[test]
fn a_numbered_name_stands_for_the_asked_one() {
    use crate::links::torrent_files::stands_for;
    let is = |real: &str, asked: &str| stands_for(Path::new(real), Path::new(asked));
    assert!(is("D:/A/n.BIN", "d:\\a\\n.bin") && is("D:/A/n.1.bin", "D:/A/n.bin") && is("D:/A/n.12", "D:/A/n") && is("D:/A.b/n.3", "D:/A.b/n"));
    assert!(!is("D:/B/n.1.bin", "D:/A/n.bin") && !is("D:/A/n.x.bin", "D:/A/n.bin") && !is("D:/A/n..bin", "D:/A/n.bin") && !is("D:/A/nn.1.bin", "D:/A/n.bin"));
}
