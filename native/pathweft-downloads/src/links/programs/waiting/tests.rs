use super::super::super::replacement::tests::{mock_rpc, test_links};
use super::super::lists::Part;
use super::*;

use super::super::full::has_number;

mod lists;
mod settled;
mod uploaded;

/// A torrent in the engine.
#[derive(Clone, Default)]
struct Torrent {
    status: &'static str,
    /// The engine itself holds it for a choice.
    flag: bool,
    known: bool,
    /// Its files have nothing in them.
    empty: bool,
    files: usize,
    list: String,
    /// The files that are paused by themselves.
    stopped: String,
    /// When it was added here; else that of "sub-<gid>".
    mark: Option<String>,
}

#[derive(Default)]
struct Engine {
    rows: BTreeMap<String, Torrent>,
    said: Vec<String>,
    /// It does not take the mark of one that waits.
    refuses: bool,
    /// It does not give the files of a torrent.
    unread: bool,
    /// Once all are started, it does not tell what waits.
    silent: bool,
    /// Its session cannot be written.
    unsaved: bool,
    saves: usize,
    /// Once all are started, it does not tell what has stopped.
    unlisted: bool,
    /// The description of a torrent comes right after the last look at its row, the one that asks for a few keys, or after the running
    /// ones were read.
    late: bool,
}

type Shared = Arc<Mutex<Engine>>;

fn paused(files: usize, flag: bool) -> Torrent {
    Torrent { status: "paused", flag, known: true, files, ..Default::default() }
}

fn files(t: &Torrent) -> Value {
    (1..=t.files).map(|n| json!({ "index": n.to_string(), "path": format!("D:/Out/Set/sub/{n}.bin"), "length": if t.empty { "0" } else { "4" }, "completedLength": "0", "selected": "true" })).collect()
}

fn chosen(t: &Torrent, f: &Value) -> bool {
    t.list.is_empty() || has_number(&t.list, f["index"].as_str().unwrap().parse().unwrap())
}

/// All downloads are of one torrent.
fn row(gid: &str, t: &Torrent) -> Value {
    let mut d = json!({ "gid": gid, "status": t.status, "dir": "D:/Out", "pathweftMark": t.mark.clone().unwrap_or(format!("sub-{gid}:0")), "totalLength": if t.known && !t.empty { (t.files * 4).to_string() } else { "0".into() },
        "infoHash": "00112233445566778899aabbccddeeff00112233",
        "pathweftFiles": { "count": t.files, "selectedCount": t.files, "first": { "index": "1", "path": "D:/Out/Set/sub/1.bin", "length": "4", "completedLength": "0" } } });
    // As the engine has it: both only with the description.
    if t.known {
        d["bittorrent"] = json!({ "announceList": [], "mode": "multi", "info": { "name": "Set" } });
    }
    if t.flag && t.known && t.status == "paused" {
        d["pathweftChoose"] = json!("true");
    } else if t.known {
        let mut all = files(t);
        let all = all.as_array_mut().unwrap();
        all.retain(|f| chosen(t, f));
        for f in all.iter_mut() {
            f["paused"] = json!(!t.stopped.is_empty() && has_number(&t.stopped, f["index"].as_str().unwrap().parse().unwrap()));
        }
        d["pathweftFiles"]["selected"] = json!(all);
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
            "aria2.tellActive" => {
                let now = list(&e, &["active"]);
                if e.late {
                    e.rows.values_mut().filter(|t| t.status == "active" && t.flag && !t.known).for_each(|t| (t.status, t.known) = ("paused", true));
                }
                return ok(now);
            }
            "aria2.addUri" | "pathweft.addUri" => {
                let o = &params[2];
                let mark = o["pathweft-mark"].as_str().map(String::from);
                e.rows.insert("t".into(), Torrent { mark, known: false, ..paused(3, o["pause-metadata"] == "true") });
                return ok(if method == "aria2.addUri" { json!("t") } else { json!({ "gid": "t", "joined": false }) });
            }
            "aria2.addTorrent" | "pathweft.addTorrent" => {
                let o = &params[3];
                let mark = o["pathweft-mark"].as_str().map(String::from);
                e.rows.insert(uploaded::T.into(), Torrent { mark, ..paused(3, o["pathweft-choose"] == "true") });
                return ok(if method == "aria2.addTorrent" { json!(uploaded::T) } else { json!({ "gid": uploaded::T, "joined": false }) });
            }
            "aria2.addMetalink" => return ok(lists::add(&mut e, &params[2])),
            "aria2.getGlobalOption" => return ok(json!({})),
            "aria2.saveSession" if e.unsaved => return no("The disk is full"),
            "aria2.tellWaiting" if e.silent && e.said.iter().any(|s| s == "all") => return no("Not now"),
            "aria2.tellWaiting" => return ok(if params[1] == 0 { list(&e, &["waiting", "paused"]) } else { json!([]) }),
            "aria2.tellStopped" if e.unlisted && e.said.iter().any(|s| s == "all") => return no("Not now"),
            "aria2.tellStopped" => return ok(json!([])),
            "aria2.unpauseAll" => {
                e.said.push("all".into());
                e.rows.values_mut().filter(|t| t.status == "paused" && !(t.flag && t.known)).for_each(|t| t.status = "active");
                return ok(json!("OK"));
            }
            "aria2.saveSession" => {
                e.saves += 1;
                return ok(json!("OK"));
            }
            "aria2.removeDownloadResult" => return ok(json!("OK")),
            _ => {}
        }
        let (refuses, late) = (e.refuses, e.late && params[2].is_array());
        if e.unread && method == "aria2.getFiles" {
            return no("Not now");
        }
        let Some(t) = e.rows.get_mut(&gid) else { return no("GID is not found") };
        match method {
            "aria2.tellStatus" => {
                let mut d = row(&gid, t);
                d["files"] = files(t);
                t.known |= late;
                ok(d)
            }
            "aria2.getFiles" => {
                let all = files(t);
                e.said.push(format!("files {gid}"));
                ok(all)
            }
            "aria2.getOption" => ok(json!({ "select-file": t.list, "pause-metadata": t.flag.to_string() })),
            "aria2.changeOption" => {
                let o = &params[2];
                if let Some(wait) = o["pause-metadata"].as_str() {
                    if refuses && wait == "true" {
                        return no("Not now");
                    }
                    t.flag = wait == "true";
                }
                if let Some(stopped) = o["pathweft-file-pause"].as_str() {
                    t.stopped = stopped.into();
                    // With nothing left to fetch the engine pauses the whole.
                    if !stopped.is_empty() && files(t).as_array().unwrap().iter().filter(|f| chosen(t, f)).all(|f| has_number(stopped, f["index"].as_str().unwrap().parse().unwrap())) {
                        t.status = "paused";
                    }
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
            "aria2.unpauseChosen" => {
                let left = t.status == "paused" && t.flag && t.known;
                if t.status == "paused" && !left {
                    t.status = "active";
                }
                ok(json!({ "gid": gid, "left": left }))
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

/// #780: nothing in any file is not "no description".
#[tokio::test]
async fn a_torrent_of_empty_files_offers_them_and_a_magnet_without_its_description_does_not() {
    // One that the engine holds for the choice, one that it only knows as paused, and one that is not described yet.
    let empty = |flag| Torrent { empty: true, ..paused(3, flag) };
    let (l, dir, e) = engine(&[("held", empty(true)), ("old", empty(false)), ("new", Torrent { known: false, ..paused(3, true) })]).await;
    ["held", "old", "new"].iter().for_each(|g| submit(&mut l.programs.book(), g, true));
    l.finish_lists().await;
    for gid in ["held", "old"] {
        let v = l.program_status(&format!("sub-{gid}")).await.unwrap()["submission"].clone();
        assert_eq!((v["state"].as_str(), v["files"].as_array().map(Vec::len)), (Some("choose_files"), Some(3)), "{gid}");
        assert_eq!((&v["files"][1]["name"], &v["files"][1]["size"]), (&json!("sub/2.bin"), &Value::Null));
    }
    let v = l.program_status("sub-new").await.unwrap()["submission"].clone();
    assert_eq!(v["files"].as_array().map(Vec::len), Some(1));
    let early = l.program_take("sub-new", &[("s".into(), vec![2])]).await.unwrap();
    assert_eq!(early["refused"], "not_ready");
    // The magnet goes on to its description; the others are left alone.
    let v = l.resume_many(&["held", "old", "new"].map(String::from)).await.unwrap();
    assert_eq!((&v["left"], ["held", "old", "new"].map(|g| status(&e, g))), (&json!(["held", "old"]), ["paused", "paused", "active"]));
    assert_eq!(l.program_take("sub-held", &[("s".into(), vec![2])]).await.unwrap()["errors"], json!([]));
    assert_eq!((rows(&l, 0), status(&e, "held"), e.lock().unwrap().rows["held"].list.clone()), (vec![(2, State::Open)], "active", "2".to_string()));
    // Everything at once: the one that is only paused is held for the choice first.
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
    assert_eq!(status(&e, "old"), "paused");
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
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(2))));
    assert_eq!(["a", "b", "c", "d"].map(|g| status(&e, g)), ["paused", "paused", "active", "active"]);
    // One row by itself is the owner's own start.
    l.resume("a").await.unwrap();
    assert_eq!(status(&e, "a"), "active");
    let _ = std::fs::remove_dir_all(&dir);
}

/// #781: what could not be read is not "none".
#[tokio::test]
async fn resume_all_does_not_make_up_how_many_still_wait() {
    let (l, dir, e) = engine(&[("a", paused(3, true)), ("c", paused(3, false))]).await;
    e.lock().unwrap().silent = true;
    assert_eq!(l.resume_all().await, Ok((Vec::new(), None)));
    assert_eq!((status(&e, "a"), status(&e, "c")), ("paused", "active"));
    assert_eq!(e.lock().unwrap().said, ["all"], "started once");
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
    assert_eq!(l.resume_all().await, Ok((Vec::new(), Some(1))));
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
    // A choice that a cut left open names the rows of its own submission by their places; the others don't wait for it (#779).
    submit_whole(&mut b, "open", 4);
    let choice = b.choice("open", &row("open", &paused(4, true)), &[2], Some("sub-open"));
    b.choices.push(choice);
    let file = dir.join("programs.json");
    write_json_atomic(&file, &b).unwrap();
    let before = std::fs::metadata(&file).unwrap().len();
    let p = Programs::open(&dir).unwrap();
    let b = p.book();
    assert_eq!((b.submissions[0].items.len(), b.submissions[0].items[0].file, b.submissions[1].items.len()), (1, 0, 2));
    assert!(b.submissions[0].holds_place(&b.submissions[0].items[0]));
    assert_eq!((b.submissions[2].items.len(), b.choices.len()), (4, 1));
    let after = std::fs::metadata(&file).unwrap().len();
    assert!(before > 500_000 && after < 10_000, "{before} {after}");
    drop(b);
    let _ = std::fs::remove_dir_all(&dir);
}

/// #779: the choice names the files of "a" by their places; those of "b" become one row once it is carried out, and that is written down.
#[tokio::test]
async fn a_submission_with_an_open_choice_is_shortened_after_it() {
    let (l, dir, e) = engine(&[("a", paused(3, true)), ("b", paused(3, true))]).await;
    {
        let mut b = l.programs.book();
        submit_two(&mut b);
        let s = &mut b.submissions[0];
        let both = s.items.clone();
        s.items = both.iter().flat_map(|i| (1..=3).map(|n| Item { file: n, name: format!("sub/{n}.bin"), size: 4, ..i.clone() })).collect();
        let mut d = row("a", &paused(3, true));
        d["files"] = files(&paused(3, true));
        let choice = b.choice("a", &d, &[2], Some("sub-two")).and_start(true);
        b.choices.push(choice);
        assert!(!b.shorten());
    }
    l.programs.save().unwrap();
    l.finish_lists().await;
    let now = vec![(2, State::Open), (0, State::Open)];
    assert_eq!((rows(&l, 0), saved(&l).submissions[0].items.len(), saved(&l).choices.len()), (now, 2, 0));
    assert_eq!((status(&e, "a"), status(&e, "b")), ("active", "paused"));
    // The second file of "b" is still the fifth.
    assert_eq!(l.programs.book().submissions[0].number(1), 4);
    assert_eq!(told(&l.program_status("sub-two").await.unwrap())[2], (5, "s-b".to_string(), 2));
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
    // A choice that was written down and may not have reached the engine (#776).
    submit(&mut b, "x-choosing", false);
    let choice = b.choice("x-choosing", &row("x-choosing", &paused(3, true)), &[1], Some("sub-x-choosing"));
    b.choices.push(choice);
    // Not these: one that was chosen, cancelled ones, and jobs.
    submit(&mut b, "x-chosen", false);
    b.submissions[5].parts[0].choose = false;
    submit(&mut b, "x-cancelled", true);
    b.submissions[6].items[0].state = State::Cancelled;
    submit(&mut b, "job-x", true);
    let file = dir.join("programs.json");
    write_json_atomic(&file, &b).unwrap();
    let told = waiting_for_choice(&dir).unwrap();
    assert_eq!(told, ["a-whole", "b-magnet", "c-failed", "d-paused-by-its-program", "x-choosing"]);
    // The failed one is open again once the service has its list.
    assert_eq!(Programs::open(&dir).unwrap().book().submissions[2].items[0].state, State::Open);
    // There and not readable: an error, with which the engine is not started.
    std::fs::remove_file(&file).unwrap();
    std::fs::create_dir(&file).unwrap();
    assert!(waiting_for_choice(&dir).is_err());
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn several_that_are_resumed_together_leave_what_waits_for_a_choice() {
    // One that waits, one that the engine only knows as paused, and one that is only paused.
    let (l, dir, e) = engine(&[("a", paused(3, true)), ("b", paused(3, false)), ("c", paused(3, false))]).await;
    {
        let mut b = l.programs.book();
        submit(&mut b, "job-1", false);
        let one = Item { file: 1, alone: true, ..b.submissions[0].items[0].clone() };
        b.submissions[0].items = vec![one.clone(), Item { id: "job-2".into(), file: 2, ..one }];
        submit(&mut b, "b", false);
    }
    l.store().jobs = ["job-1", "job-2", "job-3"].map(|id| crate::links::Job { id: id.into(), paused: true, ..crate::links::hand_over_tests::job(&[]) }).into();
    let halted = || l.store().jobs.iter().map(|j| j.paused).collect::<Vec<_>>();
    let ids = |all: &[&str]| all.iter().map(|id| id.to_string()).collect::<Vec<_>>();
    // Both files of one torrent: they stay, and that is one torrent.
    let v = l.resume_many(&ids(&["job-1", "job-2"])).await.unwrap();
    assert_eq!((v, halted()), (json!({ "errors": [], "waiting": 1, "left": ["job-1", "job-2"], "ids": {} }), vec![true, true, true]));
    let v = l.resume_many(&ids(&["job-2", "job-3", "a", "b", "c", "gone"])).await.unwrap();
    assert_eq!((&v["waiting"], &v["left"], halted()), (&json!(3), &json!(["job-2", "a", "b"]), vec![true, true, false]));
    assert_eq!((v["errors"].as_array().map(Vec::len), &v["errors"][0]["id"]), (Some(1), &json!("gone")), "{v}");
    assert_eq!(["a", "b", "c"].map(|g| status(&e, g)), ["paused", "paused", "active"]);
    // The list says which rows belong together.
    let v = l.view(vec![], vec![]).await.unwrap();
    assert_eq!([0, 1, 2].map(|n| v["jobs"][n]["chooses"].clone()), [json!("sub-job-1:0"), json!("sub-job-1:0"), Value::Null]);
    // A TorBox candidate is still held even when named by itself; local torrents have a separate whole action.
    assert_eq!(l.resume("job-1").await, Err(Links::PROGRAM_CHOICE_REQUIRED.into()));
    assert_eq!(halted(), [true, true, false]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn two_torbox_choices_survive_reload_and_take_only_one_member() {
    let (l, dir, e) = engine(&[]).await;
    {
        let mut b = l.programs.book();
        for (first, second) in [("job-1", "job-2"), ("job-3", "job-4")] {
            submit(&mut b, first, false);
            let s = b.submissions.last_mut().unwrap();
            // Deliberately paused: taking a file commits it but does not start a transfer.
            s.parts[0].paused = true;
            let one = Item { name: "sub/a.bin".into(), size: 4, file: 1, alone: true, torbox: Some(true), ..s.items[0].clone() };
            s.items = vec![one.clone(), Item { id: second.into(), name: "sub/b.bin".into(), file: 2, ..one }];
        }
    }
    let ids: Vec<_> = ["job-1", "job-2", "job-3", "job-4"].map(str::to_string).into();
    l.store().jobs = ids.iter().enumerate().map(|(n, id)| crate::links::Job {
        id: id.clone(), paused: true, step: crate::links::Step::Waiting,
        note: "TorBox says this file is infected. Resume downloads it anyway".into(),
        work: crate::links::Work::File { source: crate::links::Source::TorBox { section: crate::torbox::Section::Torrents, id: (9 + n / 2) as u64, file: (1 + n % 2) as u64 } },
        ..crate::links::hand_over_tests::job(&[])
    }).collect();
    l.programs.save().unwrap();
    l.save().unwrap();
    let before = l.program_status("sub-job-3").await.unwrap();
    let created = before["submission"]["created"].clone();
    let l = Links::new(l.rpc.clone(), Arc::clone(&l.clients), Arc::clone(&l.settings), Default::default(), &dir, Default::default()).unwrap();
    let before_single = l.view(vec![], vec![]).await.unwrap();
    assert_eq!(l.resume("job-1").await, Err(Links::PROGRAM_CHOICE_REQUIRED.into()));
    assert_eq!(l.pause(Some("job-1"), false), Err(Links::PROGRAM_CHOICE_REQUIRED.into()));
    assert_eq!(l.view(vec![], vec![]).await.unwrap()["jobs"], before_single["jobs"]);
    assert!(e.lock().unwrap().said.is_empty());
    let v = l.resume_many(&ids).await.unwrap();
    assert_eq!(v, json!({ "errors": [], "waiting": 2, "left": ids, "ids": {} }));
    let all = l.resume_all_with_choices().await.unwrap();
    assert_eq!(all, (vec![], Some(2), 2));
    assert!(l.store().jobs.iter().all(|j| j.paused));
    for id in ["sub-job-1", "sub-job-3"] {
        let v = l.program_status(id).await.unwrap();
        let s = &v["submission"];
        assert_eq!(s["state"], "choose_files");
        let files = s["files"].as_array().unwrap();
        assert_eq!(files.len(), 2);
        for (n, f) in files.iter().enumerate() {
            assert_eq!(f["file"].as_u64(), Some(n as u64 + 1));
            assert_eq!(f["state"], "choose_files");
            assert_eq!(f["choice_actor"], "requesting_program");
            let note = f["note"].as_str().unwrap();
            assert!(note.contains("requesting program") && note.contains("TorBox says this file is infected") && !note.contains("Resume downloads"));
        }
        if id == "sub-job-3" { assert_eq!(s["created"], created); }
    }
    let v = l.program_take("sub-job-1", &[("s".into(), vec![2])]).await.unwrap();
    assert_eq!(v["errors"], json!([]));
    assert_eq!(v["submission"]["state"], "paused");
    assert_eq!(rows(&l, 0), [(1, State::Cancelled), (2, State::Open)]);
    assert_eq!(rows(&l, 1), [(1, State::Open), (2, State::Open)]);
    let v = l.view(vec![], vec![]).await.unwrap();
    let jobs = v["jobs"].as_array().unwrap();
    assert_eq!(jobs.iter().map(|j| (j["id"].as_str().unwrap(), j["chooses"].as_str(), j["state"].as_str().unwrap())).collect::<Vec<_>>(),
        [("job-2", None, "paused"), ("job-3", Some("sub-job-3:0"), "paused"), ("job-4", Some("sub-job-3:0"), "paused")]);
    assert!(l.start_candidate("job-2", "sub-job-1:0").await.is_err(), "committed after review was prepared");
    assert!(l.start_candidate("job-3", "sub-job-1:0").await.is_err(), "a different request's review is stale");
    assert!(l.start_candidate("torbox:10", "sub-job-3:0").await.is_err(), "group is never eligible");
    l.start_candidate("job-3", "sub-job-3:0").await.unwrap();
    assert!(l.start_candidate("job-3", "sub-job-3:0").await.is_err(), "the same review cannot start a running file");
    assert_eq!(l.store().jobs.iter().map(|j| (j.id.as_str(), j.paused)).collect::<Vec<_>>(), [("job-2", true), ("job-3", false), ("job-4", true)]);
    assert!(l.programs.book().submissions[1].parts[0].choose, "owner start did not send a program choice");
    assert_eq!(l.programs.torbox_waits(), HashMap::from([("job-4".into(), "sub-job-3:0".into())]));
    let l = Links::new(l.rpc.clone(), Arc::clone(&l.clients), Arc::clone(&l.settings), Default::default(), &dir, Default::default()).unwrap();
    assert!(l.programs.book().submissions[1].items.iter().any(|i| i.id == "job-3" && i.shared));
    assert_eq!(l.programs.torbox_waits(), HashMap::from([("job-4".into(), "sub-job-3:0".into())]));
    let taken = l.program_take("sub-job-3", &[("s".into(), vec![2])]).await.unwrap();
    assert_eq!(taken["errors"], json!([]));
    assert_eq!(taken["submission"]["state"], "paused");
    let kept: Vec<_> = taken["submission"]["files"].as_array().unwrap().iter()
        .filter(|f| f["state"] != "cancelled").map(|f| f["file"].as_u64().unwrap()).collect();
    assert_eq!(kept, [2]);
    assert_eq!(l.store().jobs.iter().map(|j| (j.id.as_str(), j.paused)).collect::<Vec<_>>(), [("job-2", true), ("job-3", false), ("job-4", true)]);
    assert!(l.programs.torbox_waits().is_empty());
    assert_eq!(e.lock().unwrap().said, ["all"], "only the explicit member is released; no engine start");
    let _ = std::fs::remove_dir_all(&dir);
}

/// #766: the description of a magnet comes after its row was read and before it is resumed. Only the user's own start of that row starts it.
#[tokio::test]
async fn a_description_that_comes_during_a_resume_leaves_the_torrent_waiting() {
    const T: &str = "000000000000000a";
    for way in ["several", "force", "program"] {
        let (l, dir, e) = engine(&[(T, Torrent { known: false, ..paused(3, true) })]).await;
        submit(&mut l.programs.book(), T, true);
        l.permits.enable();
        e.lock().unwrap().late = true;
        match way {
            "several" => {
                let v = l.resume_many(&[T.to_string()]).await.unwrap();
                assert_eq!(v, json!({ "errors": [], "waiting": 1, "left": [T], "ids": {} }));
            }
            "force" => assert_eq!(l.force_start(T, false).await, Ok((false, true))),
            _ => {
                let v = l.program_change(&format!("sub-{T}"), "resume", &[]).await.unwrap();
                assert_eq!(v["errors"], json!([{ "number": 1, "message": CHOOSE_FIRST }]));
            }
        }
        assert_eq!((status(&e, T), e.lock().unwrap().rows[T].flag), ("paused", true), "{way}");
        assert_eq!(l.force_start(T, true).await, Ok((true, false)));
        assert_eq!(status(&e, T), "active");
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// #767: Resume all comes while a job of TorBox becomes the files that are still to be chosen.
#[tokio::test]
async fn resume_all_meets_a_job_that_becomes_its_files_with_them() {
    let (l, dir, _) = engine(&[]).await;
    submit(&mut l.programs.book(), "job-1", false);
    let mut store = l.store();
    let all = Arc::clone(&l);
    let resumed = std::thread::spawn(move || all.pause(None, false));
    // Time to read what waits too early.
    std::thread::sleep(Duration::from_millis(200));
    store.jobs = vec![crate::links::Job { id: "job-a".into(), paused: true, ..crate::links::hand_over_tests::job(&[]) }];
    {
        let mut b = l.programs.book();
        let i = &mut b.submissions[0].items[0];
        (i.id, i.file, i.alone) = ("job-a".into(), 1, true);
    }
    drop(store);
    assert_eq!(resumed.join().unwrap(), Ok(0));
    assert!(l.store().jobs[0].paused);
    let _ = std::fs::remove_dir_all(&dir);
}

/// One submission "sub-two" of the torrents "a" and "b", whose links are "s-a" and "s-b".
fn submit_two(b: &mut Book) {
    submit(b, "a", false);
    submit(b, "b", false);
    let mut second = b.submissions.pop().unwrap();
    second.items[0].part = 1;
    let s = &mut b.submissions[0];
    s.id = "sub-two".into();
    s.items.append(&mut second.items);
    s.parts.append(&mut second.parts);
    (s.parts[0].source, s.parts[1].source) = ("s-a".into(), "s-b".into());
}

/// Each file of an answer: its number, its link and its number inside that.
fn told(v: &Value) -> Vec<(u64, String, u64)> {
    let of = |f: &Value| (f["number"].as_u64().unwrap(), f["source"].as_str().unwrap().to_string(), f["file"].as_u64().unwrap_or(0));
    v["submission"]["files"].as_array().unwrap().iter().map(of).collect()
}

fn named(list: &[(u64, &str, u64)]) -> Vec<(u64, String, u64)> {
    list.iter().map(|(n, s, f)| (*n, s.to_string(), *f)).collect()
}

fn restart(l: &Links) {
    let p = Programs::open(l.programs.file.parent().unwrap()).unwrap();
    let kept = std::mem::take(&mut *p.book());
    *l.programs.book() = kept;
}

#[tokio::test]
async fn a_number_that_was_given_out_never_means_another_file() {
    let (l, dir, e) = engine(&[("a", paused(3, true)), ("b", paused(3, true))]).await;
    submit_two(&mut l.programs.book());
    let before = named(&[(3, "s-a", 1), (4, "s-a", 2), (5, "s-a", 3), (6, "s-b", 1), (7, "s-b", 2), (8, "s-b", 3)]);
    assert_eq!(told(&l.program_status("sub-two").await.unwrap()), before);
    let v = l.program_take("sub-two", &[("s-b".into(), vec![2, 3])]).await.unwrap();
    assert_eq!((&v["errors"], told(&v)), (&json!([]), named(&[(3, "s-a", 1), (4, "s-a", 2), (5, "s-a", 3), (7, "s-b", 2), (8, "s-b", 3)])));
    for _ in 0..2 {
        // The second of a, by its number from the first answer; also after a restart.
        let v = l.program_change("sub-two", "cancel", &[4]).await.unwrap();
        assert_eq!(v["errors"], json!([{ "number": 4, "message": CHOOSE_FIRST }]));
        // What was not chosen, and what the links were called before their files were known.
        for (n, why) in [(6, "File 6 was not chosen."), (1, "The submission has no file of the number 1."), (2, "The submission has no file of the number 2.")] {
            let v = l.program_change("sub-two", "cancel", &[n, 7]).await.unwrap();
            assert_eq!((&v["refused"], &v["message"]), (&json!("unknown_submission"), &json!(why)));
        }
        assert_eq!((status(&e, "b"), e.lock().unwrap().rows["b"].list.clone()), ("active", "2,3".to_string()));
        restart(&l);
    }
    let v = l.program_take("sub-two", &[("s-a".into(), vec![3])]).await.unwrap();
    assert_eq!(told(&v), named(&[(5, "s-a", 3), (7, "s-b", 2), (8, "s-b", 3)]));
    // One more file later has the number it was shown with.
    let v = l.program_take("sub-two", &[("s-b".into(), vec![1, 3])]).await.unwrap();
    assert_eq!(told(&v), named(&[(5, "s-a", 3), (6, "s-b", 1), (7, "s-b", 2), (8, "s-b", 3)]));
    assert!(!e.lock().unwrap().said.iter().any(|m| m.starts_with("remove")));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn the_numbers_of_a_list_of_1_1_296_stay_or_are_not_used_again() {
    // Two torrents, whose files stood one after the other, and two magnets, whose further files came at the end.
    for magnets in [false, true] {
        let (l, dir, e) = engine(&[("a", paused(3, false)), ("b", paused(3, false))]).await;
        {
            let mut b = l.programs.book();
            submit_two(&mut b);
            let s = &mut b.submissions[0];
            let row = |part: usize, file: usize| Item { file, name: format!("sub/{file}.bin"), size: 4, ..s.items[part].clone() };
            let order = if magnets { [(0, 1), (1, 1), (0, 2), (0, 3), (1, 2), (1, 3)] } else { [(0, 1), (0, 2), (0, 3), (1, 1), (1, 2), (1, 3)] };
            s.items = order.map(|(part, file)| row(part, file)).into();
        }
        l.programs.save().unwrap();
        restart(&l);
        assert_eq!(l.programs.book().submissions[0].items.len(), 2);
        let from = if magnets { 7 } else { 1 };
        let v = l.program_status("sub-two").await.unwrap();
        assert_eq!(told(&v).iter().map(|f| f.0).collect::<Vec<_>>(), (from..from + 6).collect::<Vec<_>>());
        assert_eq!(told(&v)[1], (from + 1, "s-a".to_string(), 2));
        l.program_take("sub-two", &[("s-b".into(), vec![2, 3])]).await.unwrap();
        let v = l.program_change("sub-two", "cancel", &[2]).await.unwrap();
        if magnets { assert_eq!(v["refused"], "unknown_submission") } else { assert_eq!(v["errors"], json!([{ "number": 2, "message": CHOOSE_FIRST }])) }
        assert_eq!((status(&e, "b"), e.lock().unwrap().rows["b"].list.clone()), ("active", "2,3".to_string()));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn the_chosen_file_of_one_torrent_keeps_its_number() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    let v = l.program_take("sub-t", &[("s".into(), vec![3])]).await.unwrap();
    assert_eq!(told(&v), named(&[(3, "s", 3)]));
    assert_eq!(l.program_downloads("sub-t", &[3]).await.unwrap()["downloads"][0]["id"], "t");
    assert_eq!(l.program_downloads("sub-t", &[1]).await.unwrap()["message"], "File 1 was not chosen.");
    // One wrong number beside a good one: nothing is changed.
    assert_eq!(l.program_change("sub-t", "pause", &[1, 3]).await.unwrap()["message"], "File 1 was not chosen.");
    assert_eq!(status(&e, "t"), "active");
    assert_eq!(l.program_change("sub-t", "pause", &[3]).await.unwrap()["errors"], json!([]));
    assert_eq!(status(&e, "t"), "paused");
    let _ = std::fs::remove_dir_all(&dir);

    // Chosen in Details, before anybody asked for the submission.
    let (l, dir, _) = engine(&[("a", paused(3, true)), ("b", paused(3, true))]).await;
    submit_two(&mut l.programs.book());
    l.choose_files("b", &[2], false).await.unwrap();
    // The row of b was the last one, so its files go on from there; those of a come above them.
    assert_eq!(told(&l.program_status("sub-two").await.unwrap()), named(&[(3, "s-b", 2), (5, "s-a", 1), (6, "s-a", 2), (7, "s-a", 3)]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_number_means_nothing_while_the_files_could_not_be_read() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    e.lock().unwrap().unread = true;
    for action in ["pause", "resume", "cancel"] {
        for n in [1, 2] {
            let v = l.program_change("sub-t", action, &[n]).await.unwrap();
            assert_eq!((&v["refused"], &v["message"]), (&json!("not_ready"), &json!(UNREAD)), "{action} {n}");
        }
    }
    // Options and "Remove and delete files" ask this first.
    assert_eq!(l.program_downloads("sub-t", &[1]).await.unwrap()["message"], UNREAD);
    assert!(e.lock().unwrap().said.is_empty() && !l.programs.book().submissions[0].parts[0].paused);
    assert_eq!(rows(&l, 0), [(0, State::Open)]);
    // Without a number it is the torrent.
    assert_eq!(l.program_downloads("sub-t", &[]).await.unwrap()["downloads"][0]["whole"], true);
    assert_eq!(l.program_change("sub-t", "cancel", &[]).await.unwrap()["errors"], json!([]));
    assert_eq!(e.lock().unwrap().said, ["remove t"]);
    let _ = std::fs::remove_dir_all(&dir);
}

/// #769: the row of a magnet has number 1 until its files are known; then that is its first file.
#[tokio::test]
async fn a_number_means_nothing_before_the_files_of_a_magnet_are_known() {
    let mut f = Found::default();
    (f.kind, f.url) = (Kind::Magnet, "magnet:?xt=urn:btih:00112233445566778899aabbccddeeff00112233".into());
    for (known, late, unread) in [(false, false, false), (false, true, false), (true, false, true), (true, false, false)] {
        let (l, dir, e) = engine(&[]).await;
        let o = Order { program: "p1".into(), name: "Example".into(), key: "k".into(), fingerprint: "f".into(), folder: dir.clone() };
        let plan = Plan { dir: Some(dir.clone()), start: "now".into(), choose: true, ..Default::default() };
        let take = vec![Take { source: "s".into(), found: f.clone(), files: Vec::new() }];
        let v = l.clone().submission_add(o, take, plan, Routes { upload: true, ..Default::default() }, Go::Add(None, None)).await.unwrap();
        let id = v["submission"]["id"].as_str().unwrap().to_string();
        assert_eq!((status(&e, "t"), l.programs.book().submissions[0].parts[0].names), ("active", true), "it fetches its description");
        {
            let mut e = e.lock().unwrap();
            (e.late, e.unread) = (late, unread);
            if known {
                let t = e.rows.get_mut("t").unwrap();
                (t.status, t.known) = ("paused", true);
            }
        }
        let v = l.program_change(&id, "cancel", &[1]).await.unwrap();
        if known && !unread {
            assert_eq!(v["errors"], json!([{ "number": 1, "message": CHOOSE_FIRST }]));
            let v = l.program_downloads(&id, &[1]).await.unwrap();
            assert_eq!((&v["downloads"][0]["whole"], &v["downloads"][0]["with"]), (&json!(false), &json!([2, 3])));
        } else {
            assert_eq!(v["refused"], "not_ready", "{late} {unread}");
            e.lock().unwrap().late = false;
            if !known && !late {
                assert_eq!(l.program_downloads(&id, &[1]).await.unwrap()["refused"], "not_ready");
            }
        }
        assert!(e.lock().unwrap().rows.contains_key("t"), "nothing was removed");
        assert_eq!(rows(&l, 0), [(0, State::Open)]);
        // Without a number it is the torrent.
        assert_eq!(l.program_change(&id, "cancel", &[]).await.unwrap()["errors"], json!([]));
        assert!(!e.lock().unwrap().rows.contains_key("t"));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// A folder in the place of the list: it cannot be written. And back.
fn block(l: &Links, closed: bool) {
    if closed {
        let _ = std::fs::remove_file(&l.programs.file);
        std::fs::create_dir_all(l.programs.file.join("x")).unwrap();
    } else {
        std::fs::remove_dir_all(&l.programs.file).unwrap();
        l.programs.save().unwrap();
    }
}

/// #770: one asks for the state and waits for the files of "b"; another asks meanwhile and gets those of "a" only.
#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn no_number_is_seen_before_it_is_written_down() {
    let bare = named(&[(1, "s-a", 0), (2, "s-b", 0)]);
    let first = named(&[(2, "s-b", 0), (3, "s-a", 1), (4, "s-a", 2), (5, "s-a", 3)]);
    let all = named(&[(3, "s-a", 1), (4, "s-a", 2), (5, "s-a", 3), (6, "s-b", 1), (7, "s-b", 2), (8, "s-b", 3)]);
    for closed in [true, false] {
        let (go, wait) = std::sync::mpsc::channel::<()>();
        let (wait, inside) = (Mutex::new(Some(wait)), Arc::new(tokio::sync::Notify::new()));
        let there = Arc::clone(&inside);
        let (l, dir) = test_links(mock_rpc(move |method, params| {
            let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
            let t = paused(3, true);
            // Two torrents.
            let of = |gid: &str| { let mut d = row(gid, &t); d["infoHash"] = json!(gid); d };
            match method {
                "aria2.tellWaiting" => ok(if params[1] == 0 { json!([of("a"), of("b")]) } else { json!([]) }),
                "aria2.tellActive" | "aria2.tellStopped" => ok(json!([])),
                "aria2.getFiles" if params[1] == "b" => {
                    let waits = wait.lock().unwrap().take();
                    let Some(waits) = waits else { return json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "Not now" } }) };
                    there.notify_one();
                    let _ = waits.recv_timeout(Duration::from_secs(20));
                    ok(files(&t))
                }
                "aria2.getFiles" => ok(files(&t)),
                _ => ok(json!("OK")),
            }
        }).await);
        submit_two(&mut l.programs.book());
        l.programs.save().unwrap();
        if closed {
            block(&l, true);
        }
        let other = Arc::clone(&l);
        let slow = tokio::spawn(async move { other.program_status("sub-two").await });
        inside.notified().await;
        assert_eq!(told(&l.program_status("sub-two").await.unwrap()), if closed { bare.clone() } else { first.clone() });
        if !closed {
            let kept = saved(&l);
            assert_eq!((kept.submissions[0].parts[0].from, kept.submissions[0].parts[0].count), (3, 3), "what was seen is written down");
        }
        go.send(()).unwrap();
        assert_eq!(told(&slow.await.unwrap().unwrap()), if closed { bare.clone() } else { all.clone() });
        if closed {
            {
                let b = l.programs.book();
                assert!(b.shown.0.is_empty() && b.submissions[0].parts.iter().all(|p| (p.from, p.count) == (0, 0)));
            }
            block(&l, false);
            assert_eq!(told(&l.program_status("sub-two").await.unwrap()), first);
        }
        // After a restart, with the files of "b" not to be had, the third is still the first file of "a".
        restart(&l);
        assert!(told(&l.program_status("sub-two").await.unwrap()).contains(&(3, "s-a".to_string(), 1)));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// #770: the engine has the choice, but the list cannot be written: nothing of it is seen, and the next round goes on.
#[tokio::test]
async fn a_choice_that_cannot_be_written_down_stays_open() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    let mut d = row("t", &paused(3, true));
    d["files"] = files(&paused(3, true));
    {
        let mut b = l.programs.book();
        let choice = b.choice("t", &d, &[2], Some("sub-t")).and_start(true);
        b.choices.push(choice);
    }
    block(&l, true);
    l.finish_lists().await;
    assert_eq!((e.lock().unwrap().rows["t"].list.clone(), rows(&l, 0), l.programs.book().choices.len()), ("2".to_string(), vec![(0, State::Open)], 1));
    block(&l, false);
    l.finish_lists().await;
    assert_eq!((status(&e, "t"), rows(&l, 0), saved(&l).choices.len()), ("active", vec![(2, State::Open)], 0));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_stop_between_a_choice_and_the_engine_starts_nothing_whole() {
    let (l, dir, e) = engine(&[("t", paused(3, true))]).await;
    submit(&mut l.programs.book(), "t", false);
    {
        let mut b = l.programs.book();
        let choice = b.choice("t", &{ let mut d = row("t", &paused(3, true)); d["files"] = files(&paused(3, true)); d }, &[2], Some("sub-t")).and_start(true);
        b.choices.push(choice);
    }
    l.programs.save().unwrap();
    // The engine is told to hold it, and has none of the choice.
    assert_eq!(waiting_for_choice(l.programs.file.parent().unwrap()), Ok(vec!["t".to_string()]));
    restart(&l);
    l.finish_lists().await;
    assert_eq!((status(&e, "t"), e.lock().unwrap().rows["t"].list.clone(), rows(&l, 0)), ("active", "2".to_string(), vec![(2, State::Open)]));
    assert_eq!(waiting_for_choice(l.programs.file.parent().unwrap()), Ok(Vec::new()));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_choice_of_the_same_files_ends_the_waiting_of_one_that_stays_paused() {
    let (l, dir, e) = engine(&[("t", Torrent { list: "1,2,3".into(), ..paused(3, true) }), ("own", Torrent { list: "1,2,3".into(), ..paused(3, true) })]).await;
    submit(&mut l.programs.book(), "t", false);
    l.programs.book().submissions[0].parts[0].paused = true;
    // With a submission, and without one.
    for gid in ["t", "own"] {
        l.choose_files(gid, &[1, 2, 3], false).await.unwrap();
        assert_eq!((status(&e, gid), e.lock().unwrap().rows[gid].flag), ("paused", false), "{gid}");
    }
    let _ = std::fs::remove_dir_all(&dir);
}

/// #778: a new proxy pauses what runs for a moment. A torrent whose files came meanwhile is held for the choice, and stays so.
#[tokio::test]
async fn a_new_proxy_starts_no_torrent_whose_files_came_meanwhile() {
    for (held, end) in [(true, "paused"), (false, "active")] {
        let state = Arc::new(Mutex::new(("active", Vec::new())));
        let of = Arc::clone(&state);
        let rpc = mock_rpc(move |method, _| {
            let mut s = of.lock().unwrap();
            let row = |status: &str| json!({ "gid": "t", "status": status, "pathweftChoose": (held && status == "paused").then_some("true") });
            let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
            match method {
                "aria2.tellActive" => ok(if s.0 == "active" { json!([row("active")]) } else { json!([]) }),
                "aria2.tellWaiting" => ok(json!([])),
                "aria2.tellStatus" => ok(row(s.0)),
                // The answer to the pause is lost: it may have been refused.
                "aria2.pause" => {
                    s.0 = "paused";
                    s.1.push(method.to_string());
                    json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": -32603, "message": "lost" } })
                }
                "aria2.unpauseChosen" => {
                    s.1.push(method.to_string());
                    if !held {
                        s.0 = "active";
                    }
                    ok(json!({ "gid": "t", "left": held }))
                }
                _ => ok(json!("OK")),
            }
        }).await;
        let dir = std::env::temp_dir().join(format!("pathweft-waiting-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let mut proxy = crate::proxy_sync::ProxySync::new(&dir, &BTreeMap::new());
        let new = BTreeMap::from([("all-proxy".to_string(), "http://127.0.0.1:9".to_string())]);
        proxy.follow(&rpc, &new).await.unwrap();
        assert_eq!(*state.lock().unwrap(), (end, vec!["aria2.pause".to_string(), "aria2.unpauseChosen".to_string()]));
        assert!(!dir.join("proxy-held.txt").exists());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
