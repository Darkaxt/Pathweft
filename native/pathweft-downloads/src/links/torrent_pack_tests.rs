//! A large torrent that TorBox has only as one packed archive (#1016), through the service, the engine and a peer on this PC.

use super::*;
use crate::links::TorrentSelect;
use crate::links::programs::{Go, Order, Routes, Take};
use crate::links::torbox::packed::tests::Account;

#[tokio::test]
async fn one_of_15000_files_is_chosen_by_its_number_and_comes_alone() {
    const MANY: usize = 15_000;
    const SMALL: usize = 100;
    const CHOSEN: usize = 8_000;
    let (dir, swarm) = (Scratch::new(), set_of(MANY, SMALL, ALL).await);
    let s = start(&dir).await;
    let account = Account { hash: swarm.hash.clone(), name: "Set", files: vec!["Set.zip"] };
    s.links.set_test_torbox_account(crate::torbox::TorBox::new(Arc::new(account), "key".into()), "both");
    let mut found = crate::resolver::Found::default();
    (found.kind, found.url, found.torbox) = (crate::resolver::Kind::Magnet, swarm.magnet.clone(), true);
    let order = Order { program: "p".into(), name: "p".into(), key: "k".into(), fingerprint: "f".into(), folder: s.out.clone() };
    let plan = Plan { dir: Some(s.out.clone()), start: "now".into(), choose: true, ..Default::default() };
    let take = Take { source: "s".into(), found, files: Vec::new() };
    let v = Arc::clone(&s.links).submission_add(order, vec![take], plan, Routes { upload: true, torbox: true }, Go::Add(None, None)).await.unwrap();
    let id = v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).to_string();

    let files = until("all files are listed", async || {
        let v = s.links.program_status(&id).await.ok()?["submission"].take();
        (v["state"] == "choose_files" && v["files"].as_array()?.len() == MANY).then(|| v["files"].as_array().unwrap().clone())
    })
    .await;
    for (n, f) in (1..).zip(&files) {
        let name = format!("n{n}.bin");
        assert_eq!((&f["file"], &f["name"], &f["torrent_path"], &f["size"], &f["state"]), (&json!(n), &json!(name), &json!(name), &json!(SMALL), &json!("choose_files")), "{f}");
        assert!(f["number"].as_u64().is_some() && f["torbox"] != true, "{f}");
    }
    assert!(!s.out.join("Set").exists() && swarm.seed.asked.load(SeqCst) == 0, "it waits");

    let v = s.links.program_take(&id, &[("s".into(), vec![CHOSEN])]).await.unwrap();
    assert_eq!(v["errors"], json!([]));
    until("the chosen file is complete", async || {
        let v = s.links.program_status(&id).await.ok()?;
        v["submission"]["files"].as_array()?.iter().any(|f| f["file"] == CHOSEN && f["state"] == "complete").then_some(())
    })
    .await;
    assert!(std::fs::read(s.out.join(format!("Set/n{CHOSEN}.bin"))).unwrap() == bytes_of(&swarm, CHOSEN, SMALL));
    let there: Vec<_> = std::fs::read_dir(s.out.join("Set")).unwrap().map(|e| e.unwrap().file_name().into_string().unwrap()).filter(|n| n.ends_with(".bin")).collect();
    assert_eq!(there, [format!("n{CHOSEN}.bin")]);
    s.end().await;
}

#[tokio::test]
async fn large_magnet_selects_one_exact_path_without_a_second_request() {
    const MANY: usize = 15_000;
    for (through_pack, expected_size) in [(false, BLOCK as u64), (true, BLOCK as u64), (false, BLOCK as u64 + 1)] {
        let files = (0..MANY).map(|n| {
            let path = match n { 0 => "other/same.bin".into(), 1 => "wanted/same.bin".into(), 2 => ".notes".into(), _ => format!("n{n}.bin") };
            let names: String = path.split('/').map(|s| format!("{}:{s}", s.len())).collect();
            // Align the target so peer requests for this member do not fetch neighboring files.
            let size = if n < 2 { BLOCK } else { 1 };
            format!("d6:lengthi{size}e4:pathl{names}ee")
        }).collect::<String>();
        let swarm = swarm_with(&format!("5:filesl{files}e4:name3:Set"), "", BLOCK * 2 + MANY - 2, BLOCK, Duration::from_millis(1), ALL).await;
        let dir = Scratch::new();
        let s = start(&dir).await;
        if through_pack {
            let account = Account { hash: swarm.hash.clone(), name: "Set", files: vec!["Set.zip"] };
            s.links.set_test_torbox_account(crate::torbox::TorBox::new(Arc::new(account), "key".into()), "both");
        }
        let mut found = crate::resolver::Found::default();
        (found.kind, found.url) = (crate::resolver::Kind::Magnet, swarm.magnet.clone());
        let order = Order { program: "p".into(), name: "p".into(), key: "k".into(), fingerprint: "f".into(), folder: s.out.clone() };
        let plan = Plan { dir: Some(s.out.clone()), start: "now".into(), torrent_select: Some(TorrentSelect { path: "wanted/same.bin".into(), size: Some(expected_size) }), ..Default::default() };
        let v = Arc::clone(&s.links).submission_add(order, vec![Take { source: "s".into(), found, files: Vec::new() }], plan, Routes { upload: true, torbox: through_pack }, Go::Add(None, None)).await.unwrap();
        let id = v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).to_string();
        let expected = if expected_size == BLOCK as u64 { "complete" } else { "failed" };
        let v = until(expected, async || {
            let v = s.links.program_status(&id).await.ok()?["submission"].clone();
            (v["state"] == expected).then_some(v)
        }).await;
        assert_eq!(v["files"].as_array().unwrap().len(), 1, "{v}");
        assert!(!s.out.join("Set/other/same.bin").exists() && !s.out.join("Set/.notes").exists() && !s.out.join("Set.zip").exists());
        if expected == "complete" {
            assert_eq!(v["files"][0]["torrent_path"], "wanted/same.bin");
            assert_eq!(std::fs::read(s.out.join("Set/wanted/same.bin")).unwrap(), bytes_of(&swarm, 2, BLOCK));
        } else {
            assert!(v["files"][0]["error"].as_str().unwrap_or_default().contains("byte size"), "{v}");
            assert_eq!(swarm.seed.asked.load(SeqCst), 0);
        }
        s.end().await;
    }
}
