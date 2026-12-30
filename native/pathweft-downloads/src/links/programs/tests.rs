use super::*;

fn order(program: &str, key: &str, fingerprint: &str) -> Order {
    Order { program: program.into(), name: "Example".into(), key: key.into(), fingerprint: fingerprint.into(), folder: r"D:\Out".into() }
}

fn links(n: usize) -> Vec<Found> {
    (0..n).map(|i| {
        let mut f = Found::default();
        (f.url, f.name, f.size) = (format!("https://files.example/{i}.bin"), Some(format!("{i}.bin")), Some(4));
        f
    }).collect()
}

fn seen(state: &'static str, path: &str) -> Seen {
    Seen { live: Live { state, ..Default::default() }, path: path.into(), size: 4, ..Default::default() }
}

#[tokio::test]
async fn a_file_is_not_missing_while_its_move_is_open() {
    use super::super::replacement::tests::{mock_rpc, test_links};
    let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
    let sub = l.programs.with_file("a");
    l.store().moving.insert("a".into(), super::super::Moving { to: "b".into(), since: 1, row: None });
    let missing = || l.programs.book().submissions[0].items[0].missing.is_some();
    assert_eq!(l.program_status(&sub).await.unwrap()["submission"]["state"], "waiting");
    assert!(!missing());
    l.store().moving.clear();
    l.program_status(&sub).await.unwrap();
    assert!(missing());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_submission_gets_its_ids_only_between_two_changes() {
    use super::super::replacement::tests::{mock_rpc, test_links};
    let (l, dir) = test_links(mock_rpc(|_, _| json!({})).await);
    let id = l.programs.book().begin(order("p1", "k", "f"), &links(1));
    let held = l.store();
    let other = Arc::clone(&l);
    let going = std::thread::spawn(move || other.program_added(&id, &[(0, "job-1".into())], &[]));
    std::thread::sleep(Duration::from_millis(100));
    assert!(l.programs.book().adding.is_some(), "a change under way does not know this file yet");
    drop(held);
    going.join().unwrap();
    assert_eq!(l.programs.file_id(), "job-1");
    let _ = std::fs::remove_dir_all(&dir);
}

fn ids(list: &[&str]) -> HashSet<String> {
    list.iter().map(|s| s.to_string()).collect()
}

#[test]
fn a_key_stands_for_one_submission() {
    let mut b = Book::default();
    let id = b.begin(order("p1", "k", "f"), &links(1));
    b.added(&id, &[(0, "g1".into())], &[]);
    assert_eq!(b.known(&order("p1", "k", "f")).unwrap().unwrap().id, id);
    assert!(b.known(&order("p1", "k", "other")).is_err());
    assert!(b.known(&order("p1", "k2", "f")).unwrap().is_none());
    // Another program's key of the same words is its own; the same program without its key finds it by its name.
    assert!(b.known(&order("p2", "k", "f")).unwrap().is_none());
    assert_eq!(b.known(&order("", "k", "f")).unwrap().unwrap().id, id);
}

#[test]
fn a_file_that_is_gone_is_known_by_its_path_and_choices() {
    assert!(same_request("full:ab:12", "full:ab:12") && same_request("full:ab:12", "full:ab:?"));
    assert!(!same_request("full:ab:12", "full:ab:34") && !same_request("full:ac:12", "full:ab:?") && !same_request("full:ab:12", "?"));
}

#[test]
fn a_crash_while_adding_leaves_it_uncertain() {
    let dir = std::env::temp_dir().join(format!("pathweft-programs-{}", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::create_dir_all(&dir).unwrap();
    let p = Programs::open(&dir).unwrap();
    let id = p.book().begin(order("p1", "k", "f"), &links(2));
    let first = p_first(&p);
    assert_eq!(p.book().view(&first, &HashMap::new())["state"], "waiting");
    p.save().unwrap();
    let again = Programs::open(&dir).unwrap();
    let first = p_first(&again);
    assert_eq!((first.id.as_str(), again.book().view(&first, &HashMap::new())["state"].as_str()), (id.as_str(), Some("uncertain")));
    assert!(again.open_ids(None, true).is_empty());
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn a_waiting_file_says_when_it_is_tried_again() {
    let mut b = Book::default();
    let id = b.begin(order("p1", "k", "f"), &links(2));
    b.added(&id, &[(0, "job-1".into()), (1, "job-2".into())], &[]);
    let live = |state| Live { state, note: "Wait".into(), retry_at: 1_800_000_000, ..Default::default() };
    let v = b.view(&b.submissions[0], &HashMap::from([("job-1".into(), live("waiting")), ("job-2".into(), live("needs_owner"))]));
    assert_eq!((v["state"].as_str(), v["files"][0]["retry_at"].as_u64(), v["files"][1]["retry_at"].is_null()), (Some("needs_owner"), Some(1_800_000_000), true));
}

fn p_first(p: &Programs) -> Submission {
    p.book().submissions[0].clone()
}

#[test]
fn a_renewed_link_is_followed_also_while_adding() {
    let mut b = Book::default();
    let id = b.begin(order("p1", "k", "f"), &links(3));
    b.follow("job-1", "g1");
    b.follow("g1", "g2");
    b.added(&id, &[(0, "job-1".into()), (1, "g9".into())], &[(2, "No URI".into(), false)]);
    let states: Vec<_> = b.submissions[0].items.iter().map(|i| (i.id.clone(), i.state)).collect();
    assert_eq!(states, [("g2".into(), State::Open), ("g9".into(), State::Open), (String::new(), State::Failed)]);
    b.look(&ids(&["g2", "g9"]), &HashMap::from([("g2".into(), seen("failed", "")), ("g9".into(), seen("downloading", ""))]), Instant::now());
    assert_eq!(b.submissions[0].items[0].state, State::Failed);
    b.follow("g2", "g3");
    assert_eq!((b.submissions[0].items[0].id.as_str(), b.submissions[0].items[0].state), ("g3", State::Open));
}

#[test]
fn both_submissions_follow_a_shared_download_that_moves_during_add() {
    let mut b = Book::default();
    let first = b.begin(order("p1", "k", "f"), &links(1));
    b.added(&first, &[(0, "job-1".into())], &[]);
    let second = b.begin(order("p2", "k", "f"), &links(1));
    b.follow("job-1", "g1");
    b.added(&second, &[(0, "job-1".into())], &[]);
    b.look(&ids(&["g1"]), &HashMap::from([("g1".into(), seen("complete", "file.bin"))]), Instant::now());
    for s in &b.submissions {
        assert_eq!((s.items[0].id.as_str(), s.items[0].state), ("g1", State::Complete));
    }
}

#[test]
fn one_that_left_the_lists_is_whole_or_was_removed() {
    let file = std::env::temp_dir().join(format!("pathweft-programs-{}.bin", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::write(&file, b"1234").unwrap();
    let mut b = Book::default();
    let id = b.begin(order("p1", "k", "f"), &links(2));
    b.added(&id, &[(0, "g1".into()), (1, "g2".into())], &[]);
    let all = ids(&["g1", "g2"]);
    let both = HashMap::from([("g1".into(), seen("downloading", &file.to_string_lossy())), ("g2".into(), seen("downloading", r"D:\nowhere\2.bin"))]);
    let states = |b: &Book| (b.submissions[0].items[0].state, b.submissions[0].items[1].state);
    let start = Instant::now();
    let after = |ms: u64| start + Duration::from_millis(ms);
    b.look(&all, &both, start);
    // Any number of looks can fall between two lists while one is paused.
    for ms in [10, 12, 14, 4000] {
        b.look(&all, &HashMap::new(), after(ms));
        assert_eq!(states(&b), (State::Open, State::Open));
    }
    // It was there after all: the time starts again.
    b.look(&all, &both, after(4500));
    b.look(&all, &HashMap::new(), after(9000));
    b.look(&all, &HashMap::new(), after(13_900));
    assert_eq!(states(&b), (State::Open, State::Open));
    b.look(&all, &HashMap::new(), after(14_000));
    assert_eq!(states(&b), (State::Complete, State::Cancelled));
    assert_eq!(b.view(&b.submissions[0], &HashMap::new())["state"], "cancelled");
    let _ = std::fs::remove_file(&file);
}

#[test]
fn a_move_between_look_and_answer_cannot_be_seen_half() {
    let mut b = Book::default();
    let id = b.begin(order("p1", "k", "f"), &links(1));
    b.added(&id, &[(0, "g1".into())], &[]);
    let live = Live { state: "waiting", note: "Site is busy (503)".into(), retry_at: 1_800_000_000, ..Default::default() };
    let (lives, _) = b.look(&ids(&["g1"]), &HashMap::from([("g1".into(), Seen { live, size: 4, ..Default::default() })]), Instant::now());
    // Building the view under the same lock keeps the note and deadline; a move right after cannot split them.
    let atomic = b.told(&id, &lives);
    b.follow("g1", "job-1");
    assert_eq!(atomic["submission"]["files"][0]["note"].as_str(), Some("Site is busy (503)"));
    assert_eq!(atomic["submission"]["files"][0]["retry_at"].as_u64(), Some(1_800_000_000));
    // By contrast, reading after the move with the old lives would lose both.
    let split = b.told(&id, &lives);
    assert!(split["submission"]["files"][0]["note"].is_null());
    assert!(split["submission"]["files"][0]["retry_at"].is_null());
}

#[test]
fn old_submissions_make_room_but_running_ones_stay() {
    let mut b = Book::default();
    for n in 0..KEPT + 3 {
        let id = b.begin(order("p1", &n.to_string(), "f"), &links(1));
        b.added(&id, &[(0, format!("g{n}"))], &[]);
        if n > 0 {
            b.submissions.last_mut().unwrap().items[0].state = State::Complete;
        }
    }
    assert_eq!((b.submissions.len(), b.submissions[0].key.as_str(), b.submissions[1].key.as_str()), (KEPT, "0", "4"));
}
