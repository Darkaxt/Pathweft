//! #766: a torrent file whose files are to be chosen, while the engine has it and no submission knows its id yet.

use super::*;

/// The download of an uploaded torrent.
pub(super) const T: &str = "00000000000000aa";

async fn upload(l: &Arc<Links>, dir: &Path, choose: bool) -> String {
    let mut f = Found::default();
    f.kind = Kind::Torrent(b"t".to_vec());
    f.files = [1, 2, 3].map(|n| LinkFile { index: n, path: format!("sub/{n}.bin"), size: 4 }).into();
    let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.into() };
    let plan = Plan { dir: Some(dir.into()), start: "now".into(), choose, ..Default::default() };
    let take = vec![Take { source: "s".into(), found: f, files: if choose { Vec::new() } else { vec![1, 3] } }];
    let v = l.clone().submission_add(o, take, plan, Routes { upload: true, ..Default::default() }, Go::Add(None, None)).await.unwrap();
    v["submission"]["id"].as_str().unwrap().to_string()
}

/// TorBox cannot be reached, so its job goes to the engine.
fn torbox_job(l: &Links, dir: &Path) -> crate::links::Job {
    submit(&mut l.programs.book(), "job-1", false);
    let path = dir.join("kept.torrent");
    std::fs::write(&path, b"t").unwrap();
    let asked = crate::links::Asked { mark: "sub-job-1:0".into(), upload: true, choose: true, torrent_select: None };
    let job = crate::links::Job { work: crate::links::Work::Torrent { path }, asked: Some(asked), ..crate::links::hand_over_tests::job(&[]) };
    l.store().jobs = vec![job.clone()];
    job
}

#[tokio::test]
async fn an_uploaded_torrent_waits_before_its_submission_knows_its_id() {
    for torbox in [false, true] {
        let (l, dir, e) = engine(&[]).await;
        e.lock().unwrap().unsaved = true;
        let mut job = None;
        let id = if torbox {
            let j = torbox_job(&l, &dir);
            l.start_here(&j, j.asked.as_ref().unwrap()).await;
            job = Some(j);
            "sub-job-1".to_string()
        } else {
            upload(&l, &dir, true).await
        };
        assert!(l.programs.book().submissions[0].items.iter().all(|i| i.id != T), "it is not taken over yet");
        // Force start by number does nothing here; by speed it leaves this one, as Resume of several and of all do.
        assert_eq!(l.force_start(T, false).await, Ok((false, false)));
        l.permits.enable();
        assert_eq!(l.force_start(T, false).await, Ok((false, true)));
        assert_eq!(l.resume_many(&[T.to_string()]).await.unwrap()["left"], json!([T]));
        assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
        assert_eq!(status(&e, T), "paused");

        e.lock().unwrap().unsaved = false;
        match &job {
            Some(j) => l.start_here(j, j.asked.as_ref().unwrap()).await,
            None => l.finish_lists().await,
        }
        assert_eq!((rows(&l, 0), status(&e, T)), (vec![(0, State::Open)], "paused"));
        let v = l.program_take(&id, &[("s".into(), vec![2])]).await.unwrap();
        assert_eq!((&v["errors"], rows(&l, 0)), (&json!([]), vec![(2, State::Open)]));
        assert_eq!((status(&e, T), e.lock().unwrap().rows[T].list.clone()), ("active", "2".to_string()));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn an_uploaded_torrent_whose_files_were_chosen_starts() {
    let (l, dir, e) = engine(&[]).await;
    upload(&l, &dir, false).await;
    assert_eq!((status(&e, T), rows(&l, 0)), ("active", vec![(1, State::Open), (3, State::Open)]));
    let _ = std::fs::remove_dir_all(&dir);
}
