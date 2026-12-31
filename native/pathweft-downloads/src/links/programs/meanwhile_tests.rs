//! What the owner asks for while a program lets go (#983), names that are asked for or given (#980), and finishes that no event told (#985).

use super::*;
use crate::links::torrent_copies::Look;
use crate::links::torrent_files::chosen;

fn write(folder: &Path, files: &[usize]) {
    std::fs::create_dir_all(folder.join("Set")).unwrap();
    for n in files {
        std::fs::write(folder.join(format!("Set/{n}.bin")), [*n as u8; SIZE as usize]).unwrap();
    }
}

fn there(folder: &Path, n: usize) -> bool {
    folder.join(format!("Set/{n}.bin")).exists()
}

/// As the owner adds the torrent file with these files chosen.
async fn owner_adds(l: &Links, folder: &Path, files: &[usize]) {
    let plan = Plan { dir: Some(folder.into()), start: "now".into(), files: HashMap::from([(0, files.to_vec())]), ..Default::default() };
    let added = l.add(vec![(0, Some(torrent()))], plan).await;
    assert!(added.errors.is_empty(), "{added:?}");
}

fn deletes(l: &Arc<Links>, id: &str) -> tokio::task::JoinHandle<Result<Value, String>> {
    let (l, id) = (Arc::clone(l), id.to_string());
    tokio::spawn(async move { l.program_change(&id, "delete", &[]).await })
}

async fn answer(going: tokio::task::JoinHandle<Result<Value, String>>) -> Value {
    tokio::time::timeout(Duration::from_secs(20), going).await.expect("it waits for ever").unwrap().unwrap()
}

/// File 1 went with its bytes, and file 2 is told as kept.
fn only_the_first_went(v: &Value, dir: &Path) {
    let of = |n: usize| v["submission"]["files"][n]["error"].as_str().unwrap_or("").to_string();
    assert_eq!((&v["errors"], told(v)), (&json!([]), all(&[(1, "cancelled"), (2, "cancelled")])), "{v}");
    assert_eq!((of(0).as_str(), of(1).as_str()), ("Its files were deleted", ""), "{v}");
    assert!(!there(dir, 1) && there(dir, 2));
}

#[tokio::test]
async fn what_the_owner_adds_while_a_program_waits_for_a_place_stays() {
    let (l, dir, e, _) = links().await;
    owner_adds(&l, &dir, &[3]).await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    write(&dir, &[1, 2]);
    { let mut e = e.lock().unwrap(); (e.stuck, e.unclaimed) = (true, true); }
    let going = deletes(&l, &a);
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(!going.is_finished() && select(&e) == [1, 2, 3]);
    owner_adds(&l, &dir, &[2]).await;
    { let mut e = e.lock().unwrap(); (e.stuck, e.unclaimed) = (false, false); }
    only_the_first_went(&answer(going).await, &dir);
    assert_eq!(select(&e), [2, 3]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn what_the_owner_adds_again_before_it_is_deleted_is_told_as_kept() {
    let (l, dir, e, _) = links().await;
    owner_adds(&l, &dir, &[3]).await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    write(&dir, &[1, 2]);
    e.lock().unwrap().stuck = true;
    let going = deletes(&l, &a);
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(!going.is_finished() && select(&e) == [3]);
    owner_adds(&l, &dir, &[2]).await;
    e.lock().unwrap().stuck = false;
    only_the_first_went(&answer(going).await, &dir);
    assert_eq!(select(&e), [2, 3]);
    let _ = std::fs::remove_dir_all(&dir);
}

/// The program has the last files, and another one still waits to choose from the torrent.
#[tokio::test]
async fn a_torrent_does_not_go_back_to_the_choice_with_a_file_that_the_owner_took_meanwhile() {
    let (l, dir, e, _) = links().await;
    submit(&l, "p0", &dir, torrent(), &[], |p| p.choose = true).await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    l.follow_programs().await;
    write(&dir, &[1, 2]);
    let turn = l.torrents.turn.lock().await;
    let going = deletes(&l, &a);
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(!going.is_finished());
    // His add has the turn here, and writes this down in it.
    l.keep_torrent("t", &hash(), |t| t.own.extend([2])).unwrap();
    drop(turn);
    only_the_first_went(&answer(going).await, &dir);
    assert_eq!((select(&e), e.lock().unwrap().choose), (vec![2], false));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_link_list_of_the_owner_that_joins_during_the_wait_stops_the_cancel() {
    let (l, dir, e, _) = links().await;
    owner_adds(&l, &dir, &[3]).await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    write(&dir, &[1, 2]);
    { let mut e = e.lock().unwrap(); (e.stuck, e.unclaimed) = (true, true); }
    let going = deletes(&l, &a);
    tokio::time::sleep(Duration::from_millis(500)).await;
    assert!(!going.is_finished());
    {
        let mut e = e.lock().unwrap();
        let mut d = e.row(false);
        (d["gid"], d["status"], d["followedBy"]) = (json!("l"), json!("complete"), json!(["t"]));
        d["pathweftFiles"]["selected"] = json!([e.file(2)]);
        e.ended.push(d);
        (e.stuck, e.unclaimed) = (false, false);
    }
    let v = answer(going).await;
    assert!(v["errors"].as_array().unwrap().len() == 2 && v["errors"][0]["message"].as_str().unwrap().contains("just joining"), "{v}");
    assert!(select(&e) == [1, 2, 3] && there(&dir, 1) && there(&dir, 2));
    let _ = std::fs::remove_dir_all(&dir);
}

/// #995: nothing comes between the owner's choice and the note that the files are his.
#[tokio::test]
async fn what_the_owner_chooses_in_details_is_his_as_soon_as_it_is_chosen() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    write(&dir, &[1, 2]);
    let his = || l.store().torrent("t").map(|t| t.own.clone()).unwrap_or_default();
    e.lock().unwrap().refuses = true;
    assert!(l.choose_files("t", &[2], false).await.is_err());
    assert!(his().is_empty() && !std::fs::read_to_string(dir.join("links.json")).unwrap_or_default().contains("\"own\""), "a choice that failed leaves nothing");
    e.lock().unwrap().refuses = false;
    // The cancel waits for the same turn, right behind the choice.
    let turn = l.torrents.turn.lock().await;
    let choice = tokio::spawn({ let l = Arc::clone(&l); async move { l.choose_files("t", &[2], false).await } });
    tokio::time::sleep(Duration::from_millis(300)).await;
    let going = deletes(&l, &a);
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(!choice.is_finished() && !going.is_finished() && his().is_empty());
    drop(turn);
    choice.await.unwrap().unwrap();
    answer(going).await;
    assert_eq!((select(&e), his()), (vec![2], BTreeSet::from([2])));
    assert!(there(&dir, 2));
    let _ = std::fs::remove_dir_all(&dir);
}

/// #996: another file came to the place of the first one since the engine wrote it.
#[tokio::test]
async fn only_what_the_engine_proves_to_be_its_own_is_deleted() {
    for (by_program, last) in [(false, false), (false, true), (true, false), (true, true)] {
        let (l, dir, e, _) = links().await;
        if !last {
            owner_adds(&l, &dir, &[3]).await;
        }
        let a = if by_program { id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await) } else { owner_adds(&l, &dir, &[1, 2]).await; String::new() };
        write(&dir, &[1, 2]);
        e.lock().unwrap().foreign.insert(1);
        let told = if by_program {
            l.program_change(&a, "delete", &[]).await.unwrap().to_string()
        } else {
            l.file_change(&["t#1".into(), "t#2".into()], "remove", true, "").await.unwrap().to_string()
        };
        assert!(told.contains("not proven to be this download's own file") && told.contains("1.bin"), "{by_program} {last}: {told}");
        assert!(there(&dir, 1) && !there(&dir, 2), "{by_program} {last}");
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// #1003: the window, a program (through the app) and an agent remove a whole torrent with this one request.
#[tokio::test]
async fn a_whole_torrent_deletes_its_own_files_and_names_the_others() {
    let gone = |v: &Value, which: &str| -> Vec<String> {
        let name = |p: &Value| Path::new(p.as_str().unwrap()).file_name().unwrap().to_string_lossy().into_owned();
        v[which].as_array().unwrap().iter().map(|k| name(if which == "kept" { &k["path"] } else { k })).collect()
    };
    for (files, foreign) in [(&[1, 2, 3][..], 2), (&[1][..], 1)] {
        let (l, dir, e, _) = links().await;
        owner_adds(&l, &dir, files).await;
        write(&dir, files);
        { let mut e = e.lock().unwrap(); e.done.extend(files); e.foreign.insert(foreign); }
        let told = l.file_change(&["t".into()], "remove", true, "").await.unwrap();
        assert_eq!((&told["changed"], &told["errors"]), (&json!(["t"]), &json!({})), "{told}");
        assert_eq!(gone(&told, "kept"), [format!("{foreign}.bin")]);
        assert!(told["kept"][0]["reason"].as_str().unwrap().contains("not proven"), "{told}");
        let own: Vec<usize> = files.iter().copied().filter(|n| *n != foreign).collect();
        let each: Vec<(usize, bool, bool)> = told["files"].as_array().unwrap().iter().map(|f| (f["number"].as_u64().unwrap() as usize, f["deleted"] == true, f["reason"].is_string())).collect();
        assert_eq!(each, files.iter().map(|n| (*n, *n != foreign, *n == foreign)).collect::<Vec<_>>(), "{told}");
        assert_eq!(gone(&told, "deleted"), own.iter().map(|n| format!("{n}.bin")).collect::<Vec<_>>());
        assert!(files.iter().all(|n| there(&dir, *n) == (*n == foreign)) && !e.lock().unwrap().there);
        let _ = std::fs::remove_dir_all(&dir);
    }
    // What was taken off the list before stays, and without files the download goes all the same.
    let (l, dir, e, _) = links().await;
    owner_adds(&l, &dir, &[1, 2]).await;
    write(&dir, &[1, 2]);
    e.lock().unwrap().done.extend([1, 2]);
    l.clear_files("t", &[1]).await.unwrap();
    let told = l.file_change(&["t".into()], "remove", true, "").await.unwrap();
    assert!(there(&dir, 1) && !there(&dir, 2) && !e.lock().unwrap().there && gone(&told, "deleted") == ["2.bin"], "{told}");
    assert!(l.file_change(&["t".into()], "pause", false, "").await.unwrap()["errors"]["t"].is_string());
    let _ = std::fs::remove_dir_all(&dir);
}

/// #1011: a submission is cancelled with its files, as the app does it: one of them stays, and stays complete also in what is saved.
#[tokio::test]
async fn a_submission_keeps_the_file_that_stayed_and_lets_the_deleted_one_go() {
    let (l, dir, e, rpc) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    write(&dir, &[1, 2]);
    { let mut e = e.lock().unwrap(); e.done.extend([1, 2]); e.foreign.insert(1); }
    assert_eq!(states(&l, &a).await, all(&[(1, "complete"), (2, "complete")]));
    let answer = l.file_change(&["t".into()], "remove", true, "").await.unwrap();
    let of = |off: bool| -> Vec<usize> { answer["files"].as_array().unwrap().iter().filter(|f| f["deleted"] == off).map(|f| f["number"].as_u64().unwrap() as usize).collect() };
    assert_eq!((of(true), of(false)), (vec![2], vec![1]), "{answer}");
    l.program_deleted(&a, &of(true), true).await.unwrap();
    l.program_deleted(&a, &of(false), false).await.unwrap();
    for l in [Arc::clone(&l), again(&rpc, &dir)] {
        let v = l.program_status(&a).await.unwrap();
        assert_eq!(told(&v), all(&[(1, "complete"), (2, "cancelled")]), "{v}");
        let files = &v["submission"]["files"];
        assert!(files[0]["error"].as_str().unwrap_or("").is_empty() && files[1]["error"] == "Its files were deleted", "{v}");
    }
    assert!(there(&dir, 1) && !there(&dir, 2));
    let _ = std::fs::remove_dir_all(&dir);
}

/// #1008: a job that waits, an add whose answer is not there yet and a list that cannot be read keep what the engine goes on with, in
/// whatever folder they are. With none of them it goes.
#[tokio::test]
async fn what_the_engine_goes_on_with_stays_for_a_job_an_add_and_a_list_that_is_not_read() {
    use aria2_core::filesystem::control_file::ControlFile;
    for case in ["nobody", "magnet", "file", "added", "unread"] {
        let (l, dir, e, _) = links().await;
        owner_adds(&l, &dir, &[1, 2]).await;
        write(&dir, &[1]);
        let place = dir.join("Set.aria2");
        let mut control = ControlFile::open_or_create_with_piece_length(&place, FILES as u64 * SIZE, 16384).await.unwrap();
        control.mark_torrent_checkpoint();
        control.set_torrent_info_hash(hex::decode(hash()).unwrap().try_into().unwrap());
        control.save().await.unwrap();
        let before = std::fs::read(&place).unwrap();
        match case {
            "magnet" | "file" => {
                l.enable_test_torbox("both", &[]);
                let mut f = torrent();
                f.torbox = true;
                if case == "magnet" {
                    (f.kind, f.url) = (Kind::Magnet, format!("magnet:?xt=urn:btih:{}", hash()));
                }
                let plan = Plan { dir: Some(dir.join("elsewhere")), torbox: true, start: "paused".into(), ..Default::default() };
                let added = l.add(vec![(0, Some(f))], plan).await;
                let waits = l.store().jobs.iter().map(|j| j.hash.clone()).collect::<Vec<_>>();
                assert!(added.errors.is_empty() && waits == [""], "{added:?} {waits:?}");
            }
            // As an add leaves it that was asked for once the other one was away, while the engine has not answered.
            "added" => drop(l.keep_torrent("", &hash(), |t| t.whole = true).unwrap()),
            "unread" => e.lock().unwrap().listless = true,
            _ => {}
        }
        let told = l.file_change(&["t".into()], "remove", true, "").await.unwrap();
        assert_eq!((&told["changed"], &told["errors"]), (&json!(["t"]), &json!({})), "{case}: {told}");
        let kept = told["kept"].as_array().unwrap().iter().find(|k| k["path"].as_str().is_some_and(|p| Path::new(p) == place));
        if case == "nobody" {
            assert!(!place.exists() && kept.is_none(), "{told}");
        } else {
            assert!(std::fs::read(&place).unwrap() == before, "{case}: {told}");
            assert!(kept.is_some_and(|k| k["reason"].as_str().unwrap().contains("another download")), "{case}: {told}");
        }
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// #996: the engine settles at another name after the row was read, and an unrelated file stays at the old place.
#[tokio::test]
async fn a_file_that_gets_its_name_after_the_list_was_read_is_deleted_there() {
    // With others left, as the last one, and with the whole torrent: then the engine has forgotten the row before the file goes.
    for (chosen, asked) in [(&[2, 3][..], "t#2"), (&[2][..], "t#2"), (&[2, 3][..], "t")] {
        let (l, dir, e, _) = links().await;
        owner_adds(&l, &dir, chosen).await;
        write(&dir, chosen);
        let (old, new) = (dir.join("Set").join("2.bin"), dir.join("Set").join("2.1.bin"));
        std::fs::write(&old, "of somebody else").unwrap();
        std::fs::write(&new, [2; SIZE as usize]).unwrap();
        let text = |p: &Path| p.to_string_lossy().replace('\\', "/");
        e.lock().unwrap().settles.insert(2, (text(&new), text(&old)));
        let told = l.file_change(&[asked.into()], "remove", true, "").await.unwrap();
        assert_eq!((&told["changed"], &told["errors"]), (&json!([asked]), &json!({})), "{told}");
        assert!(std::fs::read(&old).unwrap() == b"of somebody else" && !new.exists(), "{chosen:?} {told}");
        assert!(!told.to_string().contains(r"\\2.bin"), "{told}");
        assert_eq!(there(&dir, 3), asked == "t#2" && chosen.contains(&3));
        assert_eq!(e.lock().unwrap().there, asked == "t#2" && chosen.contains(&3));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn without_an_answer_whose_they_are_nothing_is_deleted() {
    let (l, dir, e, _) = links().await;
    owner_adds(&l, &dir, &[1, 2, 3]).await;
    write(&dir, &[1, 2]);
    e.lock().unwrap().silent = true;
    let told = l.file_change(&["t#1".into(), "t#2".into()], "remove", true, "").await.unwrap().to_string();
    assert!(told.contains("the engine did not say"), "{told}");
    assert!(there(&dir, 1) && there(&dir, 2) && select(&e) == [3]);
    let _ = std::fs::remove_dir_all(&dir);
}

fn at(v: &Value) -> PathBuf {
    v["submission"]["files"][0]["path"].as_str().unwrap().into()
}

#[tokio::test]
async fn a_name_with_a_number_that_was_asked_for_is_a_place_of_its_own() {
    let (l, dir, e, _) = links().await;
    let one = dir.join("one");
    let numbered = one.join("Set").join("1.1.bin");
    owner_adds(&l, &dir, &[3]).await;
    l.want_files("t", &[Want { index: 1, place: Some(numbered.clone()), own: true }]).await.unwrap();
    let a = id(&submit(&l, "p1", &one, torrent(), &[1], |_| ()).await);
    std::fs::create_dir_all(one.join("Set")).unwrap();
    std::fs::write(&numbered, [1; SIZE as usize]).unwrap();
    e.lock().unwrap().done.insert(1);
    assert_eq!(states(&l, &a).await, all(&[(1, "waiting")]), "it has nothing at its own place yet");
    l.follow_finished().await;
    l.make_copies().await;
    let v = l.program_status(&a).await.unwrap();
    assert_eq!((told(&v), at(&v)), (all(&[(1, "complete")]), one.join("Set").join("1.bin")));
    assert!(there(&one, 1) && numbered.exists());
    let _ = std::fs::remove_dir_all(&dir);
}

/// The engine found another file at the place, and says so.
#[tokio::test]
async fn a_file_that_got_a_number_is_the_one_that_was_asked_for() {
    for later in ["the row", "the history", "a retry"] {
        let (l, dir, e, _) = links().await;
        let one = dir.join("one");
        owner_adds(&l, &dir, &[3]).await;
        let a = id(&submit(&l, "p1", &one, torrent(), &[1], |_| ()).await);
        write(&one, &[1]);
        let real = one.join("Set").join("1.1.bin");
        let text = |p: &Path| p.to_string_lossy().replace('\\', "/");
        e.lock().unwrap().renamed.insert(1, (text(&real), text(&one.join("Set/1.bin"))));
        l.follow_programs().await;
        // Asked for once more by the owner it is still no second place.
        l.want_files("t", &[Want { index: 1, place: Some(one.join("Set").join("1.bin")), own: true }]).await.unwrap();
        assert!(l.store().torrents.iter().all(|t| t.copies.is_empty()), "{later}");
        std::fs::write(&real, [1; SIZE as usize]).unwrap();
        e.lock().unwrap().done.insert(1);
        match later {
            "the history" => {
                l.follow_finished().await;
                e.lock().unwrap().there = false;
            }
            "a retry" => {
                // It is asked for under the name that it has.
                let row = e.lock().unwrap().row(true);
                l.programs.follow_names("t", &chosen(&row));
                e.lock().unwrap().renamed.insert(1, (text(&real), String::new()));
            }
            _ => {}
        }
        let v = l.program_status(&a).await.unwrap();
        assert_eq!((told(&v), at(&v)), (all(&[(1, "complete")]), real), "{later}");
        let _ = std::fs::remove_dir_all(&dir);
    }
}

fn ids(l: &Links) -> Vec<String> {
    l.finished(0)["finished"].as_array().unwrap().iter().map(|f| f["id"].as_str().unwrap().to_string()).collect()
}

#[tokio::test]
async fn a_finish_that_no_event_told_is_noted_once_and_told_to_the_programs() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    // One with a copy of the second file.
    let two = dir.join("two");
    let b = id(&submit(&l, "p2", &two, torrent(), &[2], |_| ()).await);
    write(&dir, &[1, 2]);
    e.lock().unwrap().done.extend([1, 2]);
    for _ in 0..3 {
        l.follow_finished().await;
        l.follow_programs().await;
    }
    assert_eq!(ids(&l), ["t#1", "t#2"]);
    l.make_copies().await;
    assert_eq!((states(&l, &a).await, states(&l, &b).await), (all(&[(1, "complete"), (2, "complete")]), all(&[(2, "complete")])));
    // The event comes after all, and once more as the torrent starts under another id.
    let mut row = e.lock().unwrap().row(false);
    l.files_complete(&row, Look::File(1));
    row["gid"] = json!("u");
    l.files_complete(&row, Look::File(1));
    l.files_complete(&row, Look::Round);
    assert_eq!(ids(&l), ["u#1", "u#2"], "the programs find them by the id they have now");
    // #997: let go and chosen again it goes elsewhere, under the same id. The round finds that too.
    let place = |n: usize| l.finished.file(&format!("u#{n}")).unwrap().unwrap().0;
    let old = place(1);
    let other = dir.join("b/Set/1.bin");
    write(&dir.join("b"), &[1]);
    row["pathweftFiles"]["selected"][0]["path"] = json!(other.to_string_lossy());
    for look in [Look::Round, Look::File(1), Look::Round] {
        l.files_complete(&row, look);
        assert_eq!((ids(&l), PathBuf::from(place(1))), (vec!["u#2".into(), "u#1".into()], other.clone()));
    }
    row["pathweftFiles"]["selected"][0]["path"] = json!(old);
    l.files_complete(&row, Look::File(1));
    // Fetched anew it has finished again.
    let file = std::fs::File::options().write(true).open(dir.join("Set/1.bin")).unwrap();
    file.set_modified(std::time::SystemTime::now() + Duration::from_secs(60)).unwrap();
    row["gid"] = json!("v");
    l.files_complete(&row, Look::File(1));
    assert_eq!(ids(&l), ["u#2", "u#1", "v#1"]);
    let _ = std::fs::remove_dir_all(&dir);
}
