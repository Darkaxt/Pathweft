//! #794: a link list whose files are to be chosen: a plain file, and two that are in one torrent. #792: a start of everything that comes half way.

use super::*;

const LIST: &[u8] = br#"<metalink xmlns="urn:ietf:params:xml:ns:metalink">
<file name="plain.bin"><size>1</size><url>http://h.example/1</url></file>
<file name="a.bin"><size>2</size><metaurl mediatype="torrent" name="a.bin">http://h.example/t.torrent</metaurl></file>
<file name="b.bin"><size>3</size><metaurl mediatype="torrent" name="b.bin">http://h.example/t.torrent</metaurl></file>
</metalink>"#;

const P: &str = "00000000000000b1";
const X: &str = "00000000000000b2";

/// The engine takes the list: P is the plain file and X the torrent, which it has no description of yet.
pub(super) fn add(e: &mut Engine, o: &Value) -> Value {
    let mark = o["pathweft-mark"].as_str().unwrap();
    for (gid, files, numbers) in [(P, 1, "1"), (X, 2, "2,3")] {
        e.rows.insert(gid.into(), Torrent { mark: Some(format!("{mark}/{numbers}")), ..paused(files, o["pathweft-choose"] == "true") });
    }
    json!([P, "h", X])
}

/// Submitted to choose from, beside a download "c" that is only paused.
async fn list(start: &str) -> (Arc<Links>, PathBuf, Shared, String) {
    let (l, dir, e) = engine(&[("c", paused(1, false))]).await;
    let mut f = Found::default();
    f.kind = Kind::Metalink(LIST.to_vec());
    f.files = [("plain.bin", 1), ("a.bin", 2), ("b.bin", 3)].iter().enumerate().map(|(n, (path, size))| LinkFile { index: n + 1, path: (*path).into(), size: *size }).collect::<Vec<_>>().into();
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.clone() };
    let plan = Plan { dir: Some(dir.clone()), start: start.into(), choose: true, ..Default::default() };
    let take = vec![Take { source: "s".into(), found: f, files: Vec::new() }];
    let v = l.clone().submission_add(o, take, plan, Routes { upload: true, ..Default::default() }, Go::Add(None, None)).await.unwrap();
    let id = v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).to_string();
    (l, dir, e, id)
}

fn all(e: &Shared) -> [&'static str; 3] {
    [P, X, "c"].map(|g| status(e, g))
}

async fn states(l: &Links, id: &str) -> Vec<String> {
    let v = l.program_status(id).await.unwrap();
    v["submission"]["files"].as_array().unwrap().iter().map(|f| f["state"].as_str().unwrap().to_string()).collect()
}

#[tokio::test]
async fn a_link_list_waits_until_its_files_are_chosen() {
    let (l, dir, e, id) = list("now").await;
    let two = [P, X].map(String::from);
    assert_eq!((all(&e), states(&l, &id).await), (["paused"; 3], vec!["choose_files".to_string(); 3]));
    let v = l.resume_many(&two).await.unwrap();
    assert_eq!((&v["left"], &v["waiting"], &v["errors"]), (&json!(two), &json!(1), &json!([])));
    l.permits.enable();
    assert_eq!((l.force_start(P, false).await, l.force_start(X, false).await), (Ok((false, true)), Ok((false, true))));
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))), "one list, however many files");
    l.finish_lists().await;
    assert_eq!(all(&e), ["paused", "paused", "active"]);
    assert_eq!(l.program_change(&id, "resume", &[1]).await.unwrap()["errors"][0]["message"], CHOOSE_FIRST);

    let v = l.program_take(&id, &[("s".into(), vec![1])]).await.unwrap();
    assert_eq!(v["errors"], json!([]));
    assert_eq!(states(&l, &id).await, ["downloading", "cancelled", "cancelled"]);
    assert!(status(&e, P) == "active" && !e.lock().unwrap().rows.contains_key(X));
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(0))));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn one_row_of_a_waiting_list_starts_by_hand_and_the_others_wait_on() {
    let (l, dir, e, id) = list("now").await;
    l.resume(X).await.unwrap();
    assert_eq!(all(&e), ["paused", "active", "paused"]);
    // Paused later it is only that, for its program too.
    l.engine_does("aria2.pause", X).await.unwrap();
    assert_eq!(states(&l, &id).await, ["choose_files", "paused", "paused"]);
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
    assert_eq!(all(&e), ["paused", "active", "active"]);
    let v = l.program_take(&id, &[("s".into(), vec![1, 2, 3])]).await.unwrap();
    assert_eq!((&v["errors"], all(&e)), (&json!([]), ["active"; 3]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_choice_in_details_is_that_of_one_row() {
    let (l, dir, e, id) = list("now").await;
    l.choose_files(P, &[1], false).await.unwrap();
    assert_eq!((all(&e), states(&l, &id).await), (["active", "paused", "paused"], ["downloading", "choose_files", "choose_files"].map(String::from).to_vec()));
    // Another choice does not start what was paused since.
    l.engine_does("aria2.pause", P).await.unwrap();
    l.choose_files(P, &[1], false).await.unwrap();
    assert_eq!(status(&e, P), "paused");
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
    assert_eq!(all(&e), ["active", "paused", "active"]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_list_added_paused_stays_so_after_the_choice() {
    let (l, dir, e, id) = list("paused").await;
    assert_eq!(l.program_take(&id, &[("s".into(), vec![1])]).await.unwrap()["errors"], json!([]));
    assert_eq!((status(&e, P), states(&l, &id).await[0].as_str()), ("paused", "paused"));
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(0))));
    assert_eq!(status(&e, P), "active");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_waiting_list_of_an_earlier_version_is_held_once() {
    let (l, dir, e, _) = list("now").await;
    // As 1.1.297 left it: the engine knows both as paused only.
    e.lock().unwrap().rows.values_mut().for_each(|t| t.flag = false);
    l.programs.book().submissions[0].parts[0].held = false;
    e.lock().unwrap().refuses = true;
    assert!(l.resume_all().await.unwrap_err().contains("Nothing was started"));
    assert_eq!(all(&e), ["paused"; 3]);
    e.lock().unwrap().refuses = false;
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
    assert_eq!((all(&e), saved(&l).submissions[0].parts[0].held), (["paused", "paused", "active"], true));
    // Started by hand and paused, it is not held again.
    l.resume(P).await.unwrap();
    l.engine_does("aria2.pause", P).await.unwrap();
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
    assert_eq!(all(&e), ["active", "paused", "active"]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resume_all_says_what_it_started_when_the_failed_ones_cannot_be_read() {
    let (l, dir, e) = engine(&[("a", paused(3, true)), ("c", paused(3, false))]).await;
    e.lock().unwrap().unlisted = true;
    let (errors, waiting) = l.resume_all().await.unwrap();
    assert!(errors.len() == 1 && errors[0].starts_with("The paused downloads were started, but"), "{errors:?}");
    assert_eq!((waiting, status(&e, "a"), status(&e, "c")), (Some(1), "paused", "active"));
    let e = e.lock().unwrap();
    assert_eq!((e.said.as_slice(), e.saves), (&["all".to_string()][..], 1), "started once, and written down");
    drop(e);
    let _ = std::fs::remove_dir_all(&dir);
}
