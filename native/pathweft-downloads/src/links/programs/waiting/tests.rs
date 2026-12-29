use super::super::super::replacement::tests::{mock_rpc, test_links};
use super::super::lists::Part;
use super::*;

/// A torrent in the engine.
#[derive(Clone, Default)]
struct Torrent {
    status: &'static str,
    /// The engine itself holds it for a choice.
    flag: bool,
    known: bool,
    files: usize,
    list: String,
}

#[derive(Default)]
struct Engine {
    rows: BTreeMap<String, Torrent>,
    said: Vec<String>,
    /// It does not take the mark of one that waits.
    refuses: bool,
}

type Shared = Arc<Mutex<Engine>>;

fn paused(files: usize, flag: bool) -> Torrent {
    Torrent { status: "paused", flag, known: true, files, list: String::new() }
}

fn files(t: &Torrent) -> Value {
    (1..=t.files).map(|n| json!({ "index": n.to_string(), "path": format!("D:/Out/Set/sub/{n}.bin"), "length": "4", "completedLength": "0", "selected": "true" })).collect()
}

/// All downloads are of one torrent.
fn row(gid: &str, t: &Torrent) -> Value {
    let mut d = json!({ "gid": gid, "status": t.status, "dir": "D:/Out", "pathweftMark": format!("sub-{gid}:0"), "totalLength": if t.known { (t.files * 4).to_string() } else { "0".into() },
        "infoHash": "00112233445566778899aabbccddeeff00112233", "bittorrent": { "info": { "name": "Set" } },
        "pathweftFiles": { "count": t.files, "selectedCount": t.files, "first": { "index": "1", "path": "D:/Out/Set/sub/1.bin", "length": "4", "completedLength": "0" } } });
    if t.flag && t.known && t.status == "paused" {
        d["pathweftChoose"] = json!("true");
    }
    d
}

async fn engine(rows: &[(&str, Torrent)]) -> (Arc<Links>, PathBuf, Shared) {
    let shared: Shared = Arc::new(Mutex::new(Engine { rows: rows.iter().map(|(g, t)| (g.to_string(), t.clone())).collect(), ..Default::default() }));
    let e = Arc::clone(&shared);
    let (l, dir) = test_links(mock_rpc(move |method, params| {
        let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
        let no = |m: &str| json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": m } });
        let mut e = e.lock().unwrap();
        let list = |e: &Engine, of: &[&str]| e.rows.iter().filter(|(_, t)| of.contains(&t.status)).map(|(g, t)| row(g, t)).collect::<Value>();
        let gid = params[1].as_str().unwrap_or("").to_string();
        match method {
            "aria2.tellActive" => return ok(list(&e, &["active"])),
            "aria2.tellWaiting" => return ok(if params[1] == 0 { list(&e, &["waiting", "paused"]) } else { json!([]) }),
            "aria2.tellStopped" => return ok(json!([])),
            "aria2.unpauseAll" => {
                e.said.push("all".into());
                e.rows.values_mut().filter(|t| t.status == "paused" && !(t.flag && t.known)).for_each(|t| t.status = "active");
                return ok(json!("OK"));
            }
            "aria2.saveSession" | "aria2.removeDownloadResult" => return ok(json!("OK")),
            _ => {}
        }
        let refuses = e.refuses;
        let Some(t) = e.rows.get_mut(&gid) else { return no("GID is not found") };
        match method {
            "aria2.tellStatus" => {
                let mut d = row(&gid, t);
                d["files"] = files(t);
                ok(d)
            }
            "aria2.getFiles" => {
                let all = files(t);
                e.said.push(format!("files {gid}"));
                ok(all)
            }
            "aria2.getOption" => ok(json!({ "select-file": t.list })),
            "aria2.changeOption" => {
                let o = &params[2];
                if let Some(wait) = o["pause-metadata"].as_str() {
                    if refuses && wait == "true" {
                        return no("Not now");
                    }
                    t.flag = wait == "true";
                }
                if let Some(list) = o["select-file"].as_str() {
                    t.list = list.into();
                    e.said.push(format!("select {gid} {list}"));
                }
                ok(json!("OK"))
            }
            "aria2.unpause" => {
                (t.status, t.flag) = ("active", false);
                ok(json!(gid))
            }
            "aria2.pause" => {
                t.status = "paused";
                ok(json!(gid))
            }
            "aria2.remove" => {
                e.rows.remove(&gid);
                e.said.push(format!("remove {gid}"));
                ok(json!(gid))
            }
            _ => ok(json!("OK")),
        }
    }).await);
    (l, dir, shared)
}

/// The submission "sub-<gid>" of one magnet that waits for a choice. `names`: that its description is there was not seen yet.
fn submit(b: &mut Book, gid: &str, names: bool) {
    let mut f = Found::default();
    (f.kind, f.url) = (Kind::Magnet, format!("magnet:?xt=urn:btih:00112233445566778899aabbccddeeff00112233&tr={}", "x".repeat(500)));
    let o = Order { program: "p1".into(), name: "Example".into(), key: gid.into(), fingerprint: "f".into(), folder: "D:/Out".into() };
    let item = Item { id: gid.into(), state: State::Open, error: String::new(), ..Item::of(&f) };
    b.begin_with(o, vec![item], vec![Part { source: "s".into(), names, choose: true, ..Default::default() }]);
    b.adding = None;
    b.submissions.last_mut().unwrap().id = format!("sub-{gid}");
}

/// As 1.1.296 had it: a row for each file.
fn submit_whole(b: &mut Book, gid: &str, files: usize) {
    submit(b, gid, false);
    let s = b.submissions.last_mut().unwrap();
    let one = s.items[0].clone();
    s.items = (1..=files).map(|n| Item { file: n, name: format!("sub/{n}.bin"), size: 4, ..one.clone() }).collect();
}

fn rows(l: &Links, at: usize) -> Vec<(usize, State)> {
    l.programs.book().submissions[at].items.iter().map(|i| (i.file, i.state)).collect()
}

fn saved(l: &Links) -> Book {
    serde_json::from_slice(&std::fs::read(&l.programs.file).unwrap()).unwrap()
}

fn status(e: &Shared, gid: &str) -> &'static str {
    e.lock().unwrap().rows[gid].status
}

#[tokio::test]
async fn a_waiting_torrent_shows_its_files_and_keeps_no_copy() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", true);
    let early = l.program_take("sub-t", &[("s".into(), vec![2])]).await.unwrap();
    assert_eq!(early["refused"], "not_ready");
    l.finish_lists().await;
    assert!(e.lock().unwrap().said.is_empty(), "nobody asked for its files");
    let v = l.program_status("sub-t").await.unwrap()["submission"].clone();
    l.program_status("sub-t").await.unwrap();
    assert_eq!(e.lock().unwrap().said, ["files t"]);
    assert_eq!((v["state"].as_str(), v["files"].as_array().map(Vec::len)), (Some("choose_files"), Some(3)));
    let f = &v["files"][1];
    assert_eq!((&f["number"], &f["source"], &f["file"], &f["name"], &f["size"], &f["state"]), (&json!(2), &json!("s"), &json!(2), &json!("sub/2.bin"), &json!(4), &json!("choose_files")));
    assert_eq!(f["path"], r"D:\Out\Set\sub\2.bin");
    assert_eq!((rows(&l, 0), saved(&l).submissions[0].items.len()), (vec![(0, State::Open)], 1));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn many_submissions_of_a_large_torrent_stay_small() {
    let gids: Vec<String> = (0..35).map(|n| format!("t{n:02}")).collect();
    let all: Vec<(&str, Torrent)> = gids.iter().map(|g| (g.as_str(), paused(14_375, true))).collect();
    let (l, dir, e) = engine(&all).await;
    gids.iter().for_each(|g| submit(&mut l.programs.book(), g, true));
    l.finish_lists().await;
    for g in &gids[..3] {
        let v = l.program_status(&format!("sub-{g}")).await.unwrap();
        assert_eq!(v["submission"]["files"].as_array().map(Vec::len), Some(14_375));
    }
    // One torrent is read once.
    assert_eq!(e.lock().unwrap().said, ["files t00"]);
    let since = Instant::now();
    l.programs.save().unwrap();
    assert!(since.elapsed() < Duration::from_secs(1), "{:?}", since.elapsed());
    let size = std::fs::metadata(&l.programs.file).unwrap().len();
    assert!(size < 1_000_000, "{size}");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn only_the_chosen_files_become_rows_and_another_choice_works() {
    let (l, dir, e) = engine(&[("t", paused(300, true))]).await;
    submit(&mut l.programs.book(), "t", true);
    l.finish_lists().await;
    let take = async |n: &[usize]| l.program_take("sub-t", &[("s".into(), n.to_vec())]).await.unwrap();
    assert_eq!(take(&[301]).await["refused"], "not_in_list");
    let v = take(&[286]).await;
    assert_eq!((&v["errors"], rows(&l, 0)), (&json!([]), vec![(286, State::Open)]));
    assert_eq!((status(&e, "t"), e.lock().unwrap().rows["t"].list.as_str()), ("active", "286"));
    let f = &v["submission"]["files"];
    assert_eq!((f.as_array().map(Vec::len), &f[0]["file"], &f[0]["name"], &f[0]["state"]), (Some(1), &json!(286), &json!("sub/286.bin"), &json!("downloading")));
    assert!(saved(&l).choices.is_empty() && saved(&l).submissions[0].items.len() == 1);
    // Another one afterwards.
    assert_eq!(take(&[5, 7]).await["errors"], json!([]));
    assert_eq!((e.lock().unwrap().rows["t"].list.clone(), rows(&l, 0)), ("5,7".to_string(), vec![(286, State::Cancelled), (5, State::Open), (7, State::Open)]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_choice_in_details_reaches_every_submission_that_waits() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    {
        let mut b = l.programs.book();
        submit(&mut b, "t", false);
        submit(&mut b, "t", false);
        b.submissions[1].id = "sub-other".into();
    }
    l.choose_files("t", &[2, 3], false).await.unwrap();
    let both = vec![(2, State::Open), (3, State::Open)];
    assert_eq!((rows(&l, 0), rows(&l, 1), status(&e, "t")), (both.clone(), both, "active"));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resume_all_leaves_what_waits_for_a_choice() {
    // One that waits, one of 1.1.296 that the engine only knows as paused, one that is only paused, and one without its description.
    let new = Torrent { known: false, ..paused(3, true) };
    let all = [("a", paused(3, true)), ("b", paused(3, false)), ("c", paused(3, false)), ("d", new)];
    let (l, dir, e) = engine(&all).await;
    {
        let mut b = l.programs.book();
        submit(&mut b, "a", false);
        submit(&mut b, "b", true);
        submit(&mut b, "d", true);
    }
    e.lock().unwrap().refuses = true;
    assert!(l.resume_all().await.unwrap_err().contains("Not now"));
    assert!(status(&e, "c") == "paused" && e.lock().unwrap().said.is_empty(), "nothing starts when one cannot be held back");
    e.lock().unwrap().refuses = false;
    assert_eq!(l.resume_all().await, Ok((Vec::new(), 2)));
    assert_eq!(["a", "b", "c", "d"].map(|g| status(&e, g)), ["paused", "paused", "active", "active"]);
    // One row by itself is the owner's own start.
    l.resume("a").await.unwrap();
    assert_eq!(status(&e, "a"), "active");
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn resume_all_leaves_the_files_of_torbox_that_wait_for_a_choice() {
    let (l, dir, _) = engine(&[]).await;
    {
        let mut b = l.programs.book();
        submit(&mut b, "job-1", false);
        (b.submissions[0].items[0].file, b.submissions[0].items[0].alone) = (1, true);
    }
    let other = crate::links::Job { id: "job-2".into(), paused: true, ..crate::links::hand_over_tests::job(&[]) };
    l.store().jobs = vec![crate::links::Job { paused: true, ..crate::links::hand_over_tests::job(&[]) }, other];
    assert_eq!(l.resume_all().await, Ok((Vec::new(), 1)));
    assert_eq!(l.store().jobs.iter().map(|j| j.paused).collect::<Vec<_>>(), [true, false]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn a_list_of_an_earlier_version_is_shortened() {
    let dir = std::env::temp_dir().join(format!("pathweft-waiting-{}", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::create_dir_all(&dir).unwrap();
    let mut b = Book::default();
    submit_whole(&mut b, "t", 5_000);
    submit_whole(&mut b, "chosen", 2);
    b.submissions[1].parts[0].choose = false;
    let file = dir.join("programs.json");
    write_json_atomic(&file, &b).unwrap();
    let before = std::fs::metadata(&file).unwrap().len();
    let p = Programs::open(&dir).unwrap();
    let b = p.book();
    assert_eq!((b.submissions[0].items.len(), b.submissions[0].items[0].file, b.submissions[1].items.len()), (1, 0, 2));
    assert!(b.submissions[0].holds_place(&b.submissions[0].items[0]));
    let after = std::fs::metadata(&file).unwrap().len();
    assert!(before > 500_000 && after < 10_000, "{before} {after}");
    drop(b);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_waiting_submission_is_paused_and_cancelled_as_a_whole() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    for action in ["pause", "resume", "cancel"] {
        // Also the first file, whose number is that of the row.
        let v = l.program_change("sub-t", action, &[1, 3]).await.unwrap();
        assert_eq!(v["errors"], json!([{ "number": 1, "message": CHOOSE_FIRST }, { "number": 3, "message": CHOOSE_FIRST }]), "{action}");
    }
    assert_eq!(l.program_change("sub-t", "cancel", &[4]).await.unwrap()["refused"], "unknown_submission");
    let one = l.program_downloads("sub-t", &[2]).await.unwrap()["downloads"][0].clone();
    assert_eq!((&one["number"], &one["id"], &one["whole"], &one["with"]), (&json!(2), &json!("t"), &json!(false), &json!([1, 3])));
    let all = l.program_downloads("sub-t", &[1, 2, 3]).await.unwrap();
    assert!(all["downloads"].as_array().unwrap().iter().filter(|d| d["whole"] == true && d["with"] == json!([])).count() == 3);

    assert_eq!(l.program_change("sub-t", "pause", &[]).await.unwrap()["errors"], json!([]));
    assert!(l.programs.book().submissions[0].parts[0].paused);
    assert_eq!(l.program_change("sub-t", "resume", &[]).await.unwrap()["errors"][0]["message"], CHOOSE_FIRST);
    // Paused on purpose it stays paused after the choice, and then it is only paused.
    l.program_take("sub-t", &[("s".into(), vec![2])]).await.unwrap();
    assert_eq!((rows(&l, 0), status(&e, "t"), e.lock().unwrap().rows["t"].flag), (vec![(2, State::Open)], "paused", false));

    e.lock().unwrap().rows.insert("u".into(), paused(3, true));
    submit(&mut l.programs.book(), "u", false);
    let v = l.program_change("sub-u", "cancel", &[]).await.unwrap();
    assert_eq!((&v["errors"], &v["submission"]["state"]), (&json!([]), &json!("cancelled")));
    assert!(e.lock().unwrap().said.contains(&"remove u".to_string()) && rows(&l, 1) == [(0, State::Cancelled)]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn one_that_is_started_by_hand_gets_all_of_its_files() {
    let (l, dir, _) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    l.finish_lists().await;
    assert_eq!(rows(&l, 0), [(0, State::Open)]);
    l.resume("t").await.unwrap();
    l.follow_programs().await;
    l.follow_programs().await;
    assert_eq!(rows(&l, 0), [(1, State::Open), (2, State::Open), (3, State::Open)]);
    assert!(!l.programs.book().submissions[0].parts[0].choose);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_second_download_of_a_running_torrent_says_what_it_waits_for() {
    let (l, dir, _) = engine(&[("a", Torrent { status: "active", ..paused(3, false) }), ("b", Torrent { status: "waiting", ..paused(3, false) })]).await;
    submit_whole(&mut l.programs.book(), "b", 3);
    l.programs.book().submissions[0].parts[0].choose = false;
    let v = l.program_status("sub-b").await.unwrap();
    assert_eq!((&v["submission"]["files"][0]["state"], &v["submission"]["files"][0]["note"]), (&json!("waiting"), &json!(BEHIND)));
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn the_engine_is_told_which_torrents_still_wait_before_it_starts() {
    let dir = std::env::temp_dir().join(format!("pathweft-waiting-{}", hex::encode(rand::random::<[u8; 6]>())));
    std::fs::create_dir_all(&dir).unwrap();
    assert_eq!(waiting_for_choice(&dir), Ok(Vec::new()));
    // The states of a list of 1.1.296: with all rows, with one, without a description, and failed because the same torrent ran.
    let mut b = Book::default();
    submit_whole(&mut b, "a-whole", 4);
    submit(&mut b, "b-magnet", true);
    submit(&mut b, "c-failed", true);
    let i = &mut b.submissions[2].items[0];
    (i.state, i.error) = (State::Failed, "InfoHash 0011 is already registered".into());
    submit(&mut b, "d-paused-by-its-program", true);
    b.submissions[3].parts[0].paused = true;
    // Not these: a choice on its way, one that was chosen, cancelled ones, and jobs.
    submit(&mut b, "x-choosing", false);
    let choice = b.choice("x-choosing", &row("x-choosing", &paused(3, true)), &[1], Some("sub-x-choosing"));
    b.choices.push(choice);
    submit(&mut b, "x-chosen", false);
    b.submissions[5].parts[0].choose = false;
    submit(&mut b, "x-cancelled", true);
    b.submissions[6].items[0].state = State::Cancelled;
    submit(&mut b, "job-x", true);
    let file = dir.join("programs.json");
    write_json_atomic(&file, &b).unwrap();
    let told = waiting_for_choice(&dir).unwrap();
    assert_eq!(told, ["a-whole", "b-magnet", "c-failed", "d-paused-by-its-program"]);
    // The failed one is open again once the service has its list.
    assert_eq!(Programs::open(&dir).unwrap().book().submissions[2].items[0].state, State::Open);
    // There and not readable: an error, with which the engine is not started.
    std::fs::remove_file(&file).unwrap();
    std::fs::create_dir(&file).unwrap();
    assert!(waiting_for_choice(&dir).is_err());
    let _ = std::fs::remove_dir_all(&dir);
}
