//! A large torrent that TorBox has only as one packed archive (#1016), through the service, the engine and a peer on this PC.

use super::*;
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
