//! #787: the first choice in a list that an earlier version left, with a row for each file, once it is carried out after an update.

use super::*;

/// Two links of three files each. `magnets`: the first file of each came first, and the others when they were known.
fn earlier(l: &Links, magnets: bool) {
    let mut b = l.programs.book();
    submit_two(&mut b);
    let s = &mut b.submissions[0];
    let row = |part: usize, file: usize| Item { file, name: format!("sub/{file}.bin"), size: 4, ..s.items[part].clone() };
    let order = if magnets { [(0, 1), (1, 1), (0, 2), (0, 3), (1, 2), (1, 3)] } else { [(0, 1), (0, 2), (0, 3), (1, 1), (1, 2), (1, 3)] };
    s.items = order.map(|(part, file)| row(part, file)).into();
}

fn by_file(l: &Links) -> Vec<(usize, State)> {
    let mut all = rows(l, 0);
    all.sort_by_key(|(file, _)| *file);
    all
}

/// The choice was written down, and a cut came.
fn choose(l: &Links, id: &str, gid: &str, count: usize, chosen: &[usize]) {
    let mut d = row(gid, &paused(count, true));
    d["files"] = files(&paused(count, true));
    let mut b = l.programs.book();
    let choice = b.choice(gid, &d, chosen, Some(id)).and_start(true);
    b.choices.push(choice);
}

async fn update(l: &Links) {
    l.programs.save().unwrap();
    restart(l);
    l.finish_lists().await;
    restart(l);
    assert!(l.programs.book().choices.is_empty());
}

#[tokio::test]
async fn files_that_were_never_chosen_leave_the_list_and_keep_their_numbers() {
    for magnets in [false, true] {
        let (l, dir, e) = engine(&[("a", paused(3, true)), ("b", paused(3, true))]).await;
        earlier(&l, magnets);
        choose(&l, "sub-two", "a", 3, &[2]);
        update(&l).await;
        assert_eq!((by_file(&l), status(&e, "a")), (vec![(0, State::Open), (2, State::Open)], "active"));
        // The numbers of a's files, and where those of b begin, which waits.
        let ([one, two, three], b): ([u64; 3], u64) = if magnets { ([1, 3, 4], 7) } else { ([1, 2, 3], 4) };
        let rest: [(u64, &str, u64); 3] = [(b, "s-b", 1), (b + 1, "s-b", 2), (b + 2, "s-b", 3)];
        assert_eq!(told(&l.program_status("sub-two").await.unwrap()), named(&[&[(two, "s-a", 2)][..], &rest[..]].concat()));
        for n in [one, three] {
            let v = l.program_change("sub-two", "cancel", &[n as usize]).await.unwrap();
            assert_eq!(v["message"], format!("File {n} was not chosen."));
        }
        // Chosen later they are what they were called at first; the one that was chosen before stays as history.
        let v = l.program_take("sub-two", &[("s-a".into(), vec![1, 3])]).await.unwrap();
        let all = named(&[&[(one, "s-a", 1), (two, "s-a", 2), (three, "s-a", 3)][..], &rest[..]].concat());
        assert_eq!((&v["errors"], told(&v)), (&json!([]), all.clone()));
        assert_eq!(by_file(&l), [(0, State::Open), (1, State::Open), (2, State::Cancelled), (3, State::Open)]);
        restart(&l);
        assert_eq!(told(&l.program_status("sub-two").await.unwrap()), all);
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// The second choice names its rows by places that the first one changes.
#[tokio::test]
async fn two_open_choices_of_one_submission_mean_their_own_files() {
    for magnets in [false, true] {
        let (l, dir, e) = engine(&[("a", paused(3, true)), ("b", paused(3, true))]).await;
        earlier(&l, magnets);
        choose(&l, "sub-two", "a", 3, &[2]);
        choose(&l, "sub-two", "b", 3, &[1, 3]);
        update(&l).await;
        let list = if magnets { [(2, "s-b", 1), (3, "s-a", 2), (6, "s-b", 3)] } else { [(2, "s-a", 2), (4, "s-b", 1), (6, "s-b", 3)] };
        assert_eq!(told(&l.program_status("sub-two").await.unwrap()), named(&list));
        assert!(l.programs.book().submissions[0].items.iter().all(|i| i.state == State::Open));
        assert_eq!(["a", "b"].map(|g| e.lock().unwrap().rows[g].list.clone()), ["2", "1,3"]);
        assert_eq!(l.program_change("sub-two", "cancel", &[5]).await.unwrap()["message"], "File 5 was not chosen.");
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn what_happened_to_a_file_stays_in_the_list() {
    let (l, dir, _) = engine(&[("t", paused(6, true))]).await;
    {
        let mut b = l.programs.book();
        submit_whole(&mut b, "t", 6);
        let i = &mut b.submissions[0].items;
        i[0].state = State::Complete;
        (i[1].state, i[1].error) = (State::Failed, "The disk is full".into());
        i[2].state = State::Cancelled;
    }
    choose(&l, "sub-t", "t", 6, &[4]);
    update(&l).await;
    assert_eq!(rows(&l, 0), [(1, State::Complete), (2, State::Cancelled), (3, State::Cancelled), (4, State::Open)]);
    let v = l.program_take("sub-t", &[("s".into(), vec![4, 6])]).await.unwrap();
    assert_eq!(told(&v), named(&[(1, "s", 1), (2, "s", 2), (3, "s", 3), (4, "s", 4), (6, "s", 6)]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_large_list_is_small_after_its_first_choice() {
    let (l, dir, _) = engine(&[("t", paused(5_000, true))]).await;
    submit_whole(&mut l.programs.book(), "t", 5_000);
    choose(&l, "sub-t", "t", 5_000, &[7]);
    update(&l).await;
    assert_eq!(told(&l.program_status("sub-t").await.unwrap()), named(&[(7, "s", 7)]));
    let size = std::fs::metadata(&l.programs.file).unwrap().len();
    assert!(size < 10_000, "{size}");
    let _ = std::fs::remove_dir_all(&dir);
}
