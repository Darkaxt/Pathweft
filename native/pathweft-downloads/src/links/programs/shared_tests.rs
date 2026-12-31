//! Several submissions in one torrent (docs/DOWNLOADS-TORRENTS.md, TORR-01, 02, 08, 13, 14), with an engine that joins as the real one does.

use super::*;
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::links::torrent_files::evidence::claim_of;
use aria2_protocol::bittorrent::magnet::files_in_link;
use std::collections::{BTreeMap, BTreeSet};

#[path = "meanwhile_tests.rs"]
mod meanwhile;

const FILES: usize = 40;
const SIZE: u64 = 4;

/// A torrent "Set" of files `1.bin` to `40.bin`.
fn bytes() -> Vec<u8> {
    let files: String = (1..=FILES).map(|n| { let name = format!("{n}.bin"); format!("d6:lengthi{SIZE}e4:pathl{}:{name}ee", name.len()) }).collect();
    let mut b = format!("d8:announce0:4:infod5:filesl{files}e4:name3:Set12:piece lengthi16384e6:pieces20:").into_bytes();
    b.extend_from_slice(&[7; 20]);
    b.extend_from_slice(b"ee");
    b
}

fn hash() -> String {
    aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&bytes()).unwrap().info_hash.as_hex()
}

/// The one torrent in the engine.
#[derive(Default)]
struct Engine {
    there: bool,
    dir: String,
    mark: String,
    known: bool,
    choose: bool,
    status: String,
    select: BTreeSet<usize>,
    done: BTreeSet<usize>,
    /// Their bytes came, and could not be written to their places.
    undelivered: BTreeSet<usize>,
    /// A write to its drive does not end.
    stuck: bool,
    /// What lies at the places is of somebody else so far.
    unclaimed: bool,
    /// What lies there was put there by somebody else since: only the engine's own look at the disk tells.
    foreign: BTreeSet<usize>,
    /// It does not answer whose the files are.
    silent: bool,
    /// It does not answer what has ended.
    listless: bool,
    /// It takes no change of the choice.
    refuses: bool,
    /// The files that got another name because of one that was there: their paths, and the places that were asked for.
    renamed: BTreeMap<usize, (String, String)>,
    /// The same, but these get their names only when it is asked whose the files are: the row that was read before has the old places.
    settles: BTreeMap<usize, (String, String)>,
    /// Further rows that have ended.
    ended: Vec<Value>,
    options: BTreeMap<String, String>,
    adds: usize,
    /// The next add arrives and its answer is lost, or it does not even arrive.
    lost: bool,
    deaf: bool,
    said: Vec<String>,
}

impl Engine {
    fn places(&self) -> BTreeMap<usize, String> {
        self.options.get("pathweft-file-places").into_iter().flat_map(|l| l.lines()).filter_map(|l| l.split_once('=')).map(|(n, p)| (n.parse().unwrap(), p.to_string())).collect()
    }

    fn paused(&self) -> BTreeSet<usize> {
        numbers(self.options.get("pathweft-file-pause").map_or("", String::as_str))
    }

    fn file(&self, n: usize) -> Value {
        let path = self.places().get(&n).cloned().unwrap_or_else(|| format!("{}/Set/{n}.bin", self.dir));
        let done = if self.done.contains(&n) { SIZE } else { 0 };
        let (path, asked) = self.renamed.get(&n).cloned().unwrap_or((path, String::new()));
        let mut file = json!({ "index": n.to_string(), "name": format!("{n}.bin"), "path": path, "length": SIZE.to_string(), "completedLength": done.to_string(), "delivered": self.done.contains(&n) && !self.undelivered.contains(&n), "selected": self.select.contains(&n).to_string(), "paused": self.paused().contains(&n), "priority": if n == 3 { "high" } else { "normal" }, "claimed": !self.unclaimed });
        if !asked.is_empty() {
            file["askedPath"] = json!(asked);
        }
        file
    }

    fn row(&self, full: bool) -> Value {
        let mut d = json!({ "gid": "t", "status": self.status, "dir": self.dir, "infoHash": hash(), "totalLength": if self.known { "160" } else { "0" }, "completedLength": "0" });
        let place = |n: usize| PathBuf::from(self.file(n)["path"].as_str().unwrap().replace('/', "\\"));
        let own = (1..=FILES).filter(|n| !self.unclaimed && !self.foreign.contains(n));
        d["pathweftClaimed"] = own.filter_map(|n| claim_of(n, &place(n))).collect();
        if !self.mark.is_empty() {
            d["pathweftMark"] = json!(self.mark);
        }
        if self.known {
            d["bittorrent"] = json!({ "mode": "multi", "info": { "name": "Set" } });
            d["pathweftFiles"] = json!({ "count": FILES, "selectedCount": self.select.len(), "first": self.file(1), "settled": !self.stuck });
            if self.choose {
                d["pathweftChoose"] = json!("true");
            } else {
                d["pathweftFiles"]["selected"] = json!(self.select.iter().map(|n| self.file(*n)).collect::<Vec<_>>());
            }
            if full {
                d["files"] = json!((1..=FILES).map(|n| self.file(n)).collect::<Vec<_>>());
            }
        }
        d
    }

    /// Gives what the engine says of it: the numbers only where the files are known.
    fn add(&mut self, o: &Value, link: Option<&str>) -> Value {
        let text = |name: &str| o[name].as_str().unwrap_or("").to_string();
        let named = link.and_then(files_in_link).filter(|_| text("select-file").is_empty());
        let choose = named.is_none() && (text("pathweft-choose") == "true" || link.is_some() && text("pause-metadata") == "true");
        let mut files = named.map_or_else(|| numbers(&text("select-file")), |n| n.into_iter().collect());
        if files.is_empty() {
            files = (1..=FILES).collect();
        }
        self.known |= link.is_none();
        self.adds += 1;
        if !self.there {
            (self.there, self.dir, self.mark, self.select, self.choose) = (true, text("dir").replace('\\', "/"), text("pathweft-mark"), files, choose);
            self.status = if text("pause") == "true" { "paused" } else { "active" }.into();
            return json!({ "gid": "t", "joined": false });
        }
        if choose {
            return json!({ "gid": "t", "joined": true });
        }
        let (present, added): (Vec<usize>, Vec<usize>) = files.iter().partition(|n| !self.choose && self.select.contains(n));
        let mut places = self.places();
        for line in text("pathweft-file-places").lines() {
            let (n, place) = line.split_once('=').unwrap();
            let n: usize = n.parse().unwrap();
            if self.choose || !self.select.contains(&n) {
                places.insert(n, place.into());
            }
        }
        self.options.insert("pathweft-file-places".into(), places.iter().map(|(n, p)| format!("{n}={p}")).collect::<Vec<_>>().join("\n"));
        if std::mem::take(&mut self.choose) {
            (self.select, self.status) = (files, "active".into());
        } else {
            self.select.extend(files);
        }
        if self.known { json!({ "gid": "t", "joined": true, "added": added, "present": present }) } else { json!({ "gid": "t", "joined": true }) }
    }

    fn answer(&mut self, method: &str, params: &Value) -> Value {
        let ok = |v: Value| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": v });
        let running = self.there && self.status == "active";
        self.said.push(method.into());
        match method {
            "pathweft.addTorrent" | "pathweft.addUri" | "aria2.addTorrent" | "aria2.addUri" if std::mem::take(&mut self.deaf) => json!({}),
            "pathweft.addTorrent" | "pathweft.addUri" | "aria2.addTorrent" | "aria2.addUri" => {
                let told = if method.ends_with(".addUri") { self.add(&params[2], params[1][0].as_str()) } else { self.add(&params[3], None) };
                // The calls of aria2 tell only the id; a program's files go in with those.
                let told = if method.starts_with("aria2.") { told["gid"].clone() } else { told };
                if std::mem::take(&mut self.lost) { json!({}) } else { ok(told) }
            }
            "aria2.tellActive" => ok(if running { json!([self.row(false)]) } else { json!([]) }),
            "aria2.tellWaiting" if params[1] == 0 && self.there && self.status == "paused" => ok(json!([self.row(false)])),
            "aria2.tellStopped" if self.listless => json!({}),
            "aria2.tellStopped" if params[1] == 0 => ok((self.there && self.status == "complete").then(|| self.row(false)).into_iter().chain(self.ended.iter().cloned()).collect()),
            "aria2.tellWaiting" | "aria2.tellStopped" => ok(json!([])),
            "aria2.tellStatus" if self.silent && params[2].to_string().contains("pathweftClaimed") => json!({}),
            "aria2.tellStatus" if self.there && params[1] == "t" => {
                if params[2].to_string().contains("pathweftClaimed") {
                    self.renamed.append(&mut self.settles);
                }
                ok(self.row(true))
            }
            "aria2.tellStatus" => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "GID is not found" } }),
            "aria2.getFiles" => ok(self.row(true)["files"].clone()),
            "aria2.getOption" => {
                let mut o = json!(self.options);
                o["select-file"] = json!(self.select.iter().map(usize::to_string).collect::<Vec<_>>().join(","));
                o["pause-metadata"] = json!(self.choose.to_string());
                ok(o)
            }
            "aria2.changeOption" if self.refuses => json!({ "jsonrpc": "2.0", "id": "pathweft", "error": { "code": 1, "message": "No" } }),
            "aria2.changeOption" => {
                for (name, value) in params[2].as_object().unwrap() {
                    let value = value.as_str().unwrap_or("").to_string();
                    match name.as_str() {
                        "select-file" => self.select = numbers(&value),
                        "pause-metadata" => self.choose = value == "true",
                        _ => drop(self.options.insert(name.clone(), value)),
                    }
                }
                ok(json!("OK"))
            }
            "aria2.pause" => {
                self.status = "paused".into();
                ok(json!("t"))
            }
            "aria2.unpause" => {
                self.status = "active".into();
                ok(json!("t"))
            }
            "aria2.unpauseChosen" => {
                // Without the description it goes on to fetch that.
                let left = self.choose && self.known;
                if !left {
                    self.status = "active".into();
                }
                ok(json!({ "gid": "t", "left": left }))
            }
            "aria2.remove" | "aria2.removeDownloadResult" => {
                self.there = false;
                ok(json!("OK"))
            }
            _ => ok(json!("OK")),
        }
    }
}

fn numbers(list: &str) -> BTreeSet<usize> {
    list.split(',').filter(|p| !p.is_empty()).flat_map(|p| { let (a, b) = p.split_once('-').unwrap_or((p, p)); a.parse().unwrap()..=b.parse::<usize>().unwrap() }).collect()
}

type Shared = Arc<Mutex<Engine>>;

async fn links() -> (Arc<Links>, PathBuf, Shared, crate::rpc_client::RpcClient) {
    let e = Shared::default();
    let of = Arc::clone(&e);
    let rpc = mock_rpc(move |method, params| of.lock().unwrap().answer(method, params)).await;
    let (l, dir) = test_links(rpc.clone());
    (l, dir, e, rpc)
}

/// The same folder after a restart.
fn again(rpc: &crate::rpc_client::RpcClient, dir: &Path) -> Arc<Links> {
    let clients = Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap()));
    Links::new(rpc.clone(), clients, Arc::new(std::sync::RwLock::new(crate::settings::Settings::default())), Default::default(), dir, Default::default()).unwrap()
}

fn torrent() -> Found {
    let mut f = Found::default();
    (f.kind, f.url, f.name, f.files) = (Kind::Torrent(bytes()), "https://a.example/set.torrent".into(), Some("Set".into()), crate::resolver::opened::files_inside(&bytes()));
    f
}

fn magnet(more: &str) -> Found {
    let mut f = Found::default();
    (f.kind, f.url) = (Kind::Magnet, format!("magnet:?xt=urn:btih:{}{more}", hash()));
    f
}

async fn submit(l: &Arc<Links>, program: &str, folder: &Path, found: Found, files: &[usize], change: impl FnOnce(&mut Plan)) -> Value {
    let o = Order { program: program.into(), name: program.into(), key: "k".into(), fingerprint: "f".into(), folder: folder.into() };
    let mut plan = Plan { dir: Some(folder.into()), start: "now".into(), ..Default::default() };
    change(&mut plan);
    let take = Take { source: "s".into(), found, files: files.into() };
    let v = Arc::clone(l).submission_add(o, vec![take], plan, Routes { upload: true, torbox: false }, Go::Add(None, None)).await.unwrap();
    assert!(v["refused"].is_null(), "{v}");
    v
}

fn id(v: &Value) -> String {
    v["submission"]["id"].as_str().unwrap().into()
}

/// The numbers in the torrent with their states.
fn told(v: &Value) -> Vec<(u64, String)> {
    v["submission"]["files"].as_array().unwrap().iter().map(|f| (f["file"].as_u64().unwrap_or(0), f["state"].as_str().unwrap().to_string())).collect()
}

async fn states(l: &Links, id: &str) -> Vec<(u64, String)> {
    told(&l.program_status(id).await.unwrap())
}

fn all(files: &[(u64, &str)]) -> Vec<(u64, String)> {
    files.iter().map(|(n, s)| (*n, s.to_string())).collect()
}

fn select(e: &Shared) -> Vec<usize> {
    e.lock().unwrap().select.iter().copied().collect()
}

#[tokio::test]
async fn two_programs_in_the_same_second_get_one_download_with_both_choices() {
    let (l, dir, e, _) = links().await;
    let (one, two) = (dir.join("one"), dir.join("two"));
    let (a, b) = tokio::join!(submit(&l, "p1", &one, magnet(""), &[1, 2], |_| ()), submit(&l, "p2", &two, magnet(""), &[3], |_| ()));
    let (a, b) = (id(&a), id(&b));
    assert_eq!(states(&l, &b).await, all(&[(0, "waiting")]));
    e.lock().unwrap().known = true;
    l.follow_programs().await;
    l.follow_programs().await;
    assert_eq!(select(&e), [1, 2, 3]);
    assert_eq!((states(&l, &a).await, states(&l, &b).await), (all(&[(1, "downloading"), (2, "downloading")]), all(&[(3, "downloading")])));
    // Each in its own folder.
    let v = l.program_status(&b).await.unwrap();
    assert_eq!(v["submission"]["files"][0]["path"].as_str(), two.join("Set").join("3.bin").to_str());
    assert_eq!(v["submission"]["files"][0]["download"], "t");
    assert_eq!(e.lock().unwrap().adds, 2);
    // The number inside the torrent, for what is changed of one file, and its priority there.
    let v = (&v["submission"]["files"][0]["priority"], &l.program_downloads(&b, &[]).await.unwrap()["downloads"][0]["file"]) == (&json!("high"), &json!(3));
    assert!(v);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_cancel_takes_only_what_nobody_else_wants() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    let b = id(&submit(&l, "p2", &dir, torrent(), &[2, 3, 4], |_| ()).await);
    assert_eq!(select(&e), [1, 2, 3, 4]);
    let v = l.program_change(&a, "cancel", &[]).await.unwrap();
    assert_eq!((&v["errors"], told(&v)), (&json!([]), all(&[(1, "cancelled"), (2, "cancelled")])));
    assert_eq!((select(&e), states(&l, &b).await), (vec![2, 3, 4], all(&[(2, "downloading"), (3, "downloading"), (4, "downloading")])));
    // The owner chose the third himself.
    l.choose_as_owner("t", &BTreeSet::from([3])).unwrap();
    let of = |v: &Value| v["downloads"].as_array().unwrap().iter().map(|d| (d["id"].as_str().unwrap().to_string(), d["apart"] == true)).collect::<Vec<_>>();
    assert_eq!(of(&l.program_downloads(&b, &[]).await.unwrap()), [("t".to_string(), true), ("t".into(), false), ("t".into(), true)]);
    let v = l.program_change(&b, "cancel", &[]).await.unwrap();
    assert_eq!((&v["errors"], &v["submission"]["state"], select(&e)), (&json!([]), &json!("cancelled"), vec![3]));
    assert!(e.lock().unwrap().there);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_file_goes_on_until_both_have_paused_it() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    let b = id(&submit(&l, "p2", &dir, torrent(), &[2], |_| ()).await);
    let paused = || e.lock().unwrap().paused().into_iter().collect::<Vec<_>>();
    let v = l.program_change(&a, "pause", &[]).await.unwrap();
    assert_eq!((&v["errors"], told(&v), paused()), (&json!([]), all(&[(1, "paused"), (2, "paused")]), vec![1]));
    assert_eq!(states(&l, &b).await, all(&[(2, "downloading")]));
    // The next look keeps it.
    l.follow_programs().await;
    assert_eq!(states(&l, &a).await, all(&[(1, "paused"), (2, "paused")]));
    l.program_change(&b, "pause", &[]).await.unwrap();
    assert_eq!((paused(), states(&l, &b).await), (vec![1, 2], all(&[(2, "paused")])));
    // One of a program's files by itself, which nobody else has a say in.
    let v = l.program_change(&a, "resume", &[2]).await.unwrap();
    assert_eq!((&v["errors"], told(&v), paused()), (&json!([]), all(&[(1, "paused"), (2, "downloading")]), vec![1]));
    assert_eq!(states(&l, &b).await, all(&[(2, "paused")]));
    // A third that asks for a paused file gets it going.
    let c = id(&submit(&l, "p3", &dir, torrent(), &[1], |_| ()).await);
    assert_eq!((paused(), states(&l, &c).await, states(&l, &a).await), (vec![], all(&[(1, "downloading")]), all(&[(1, "paused"), (2, "downloading")])));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_file_is_complete_for_each_when_it_lies_in_its_folder() {
    let (l, dir, e, _) = links().await;
    let (one, two) = (dir.join("one"), dir.join("two"));
    let a = id(&submit(&l, "p1", &one, torrent(), &[1, 2], |_| ()).await);
    let b = id(&submit(&l, "p2", &two, torrent(), &[1], |_| ()).await);
    std::fs::create_dir_all(one.join("Set")).unwrap();
    std::fs::write(one.join("Set/1.bin"), [1; SIZE as usize]).unwrap();
    e.lock().unwrap().done.insert(1);
    // The torrent is not done, and the second folder has nothing yet.
    assert_eq!((states(&l, &a).await, states(&l, &b).await), (all(&[(1, "complete"), (2, "downloading")]), all(&[(1, "waiting")])));
    // Another file of that name and size is not its own.
    std::fs::create_dir_all(two.join("Set")).unwrap();
    std::fs::write(two.join("Set/1.bin"), [9; SIZE as usize]).unwrap();
    assert_eq!(states(&l, &b).await, all(&[(1, "waiting")]));
    l.read_all_files().await;
    l.make_copies().await;
    let v = l.program_status(&b).await.unwrap();
    let at = two.join("Set").join("1 (2).bin");
    assert_eq!((told(&v), v["submission"]["files"][0]["path"].as_str()), (all(&[(1, "complete")]), at.to_str()));
    assert_eq!((std::fs::read(at).unwrap(), std::fs::read(two.join("Set/1.bin")).unwrap()), (vec![1; SIZE as usize], vec![9; SIZE as usize]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_file_that_could_not_be_written_is_not_complete() {
    let (l, dir, e, _) = links().await;
    let (one, two) = (dir.join("one"), dir.join("two"));
    let a = id(&submit(&l, "p1", &one, torrent(), &[1, 2], |_| ()).await);
    let b = id(&submit(&l, "p2", &two, torrent(), &[1], |_| ()).await);
    {
        let mut e = e.lock().unwrap();
        e.done.extend([1, 2]);
        e.undelivered.insert(1);
        e.status = "complete".into();
    }
    // What lies at its place is of an earlier time.
    for folder in [&one, &two] {
        std::fs::create_dir_all(folder.join("Set")).unwrap();
        std::fs::write(folder.join("Set/1.bin"), [9; SIZE as usize]).unwrap();
    }
    let v = l.program_status(&a).await.unwrap();
    assert_eq!((told(&v), v["submission"]["files"][0]["error"] != ""), (all(&[(1, "failed"), (2, "complete")]), true));
    assert_eq!(states(&l, &b).await, all(&[(1, "failed")]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn who_lets_a_shared_file_go_gets_no_copy_of_it() {
    let (l, dir, e, _) = links().await;
    let folders = ["one", "two", "three"].map(|n| dir.join(n));
    let a = id(&submit(&l, "p1", &folders[0], torrent(), &[1], |_| ()).await);
    let b = id(&submit(&l, "p2", &folders[1], torrent(), &[1], |_| ()).await);
    let c = id(&submit(&l, "p3", &folders[2], torrent(), &[1], |_| ()).await);
    let d = id(&submit(&l, "p4", &folders[2], torrent(), &[1], |_| ()).await);
    for one in [&b, &c] {
        let v = l.program_change(one, "cancel", &[]).await.unwrap();
        assert_eq!((&v["errors"], told(&v)), (&json!([]), all(&[(1, "cancelled")])));
    }
    std::fs::create_dir_all(folders[0].join("Set")).unwrap();
    std::fs::write(folders[0].join("Set/1.bin"), [1; SIZE as usize]).unwrap();
    e.lock().unwrap().done.insert(1);
    l.read_all_files().await;
    l.make_copies().await;
    // The third place is still wanted by somebody else.
    assert_eq!(folders.each_ref().map(|f| f.join("Set/1.bin").exists()), [true, false, true]);
    assert_eq!((states(&l, &a).await, states(&l, &d).await), (all(&[(1, "complete")]), all(&[(1, "complete")])));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_program_does_not_pause_what_the_owner_chose() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[1, 2], |_| ()).await);
    l.choose_as_owner("t", &BTreeSet::from([1])).unwrap();
    let v = l.program_change(&a, "pause", &[]).await.unwrap();
    assert_eq!((&v["errors"], told(&v)), (&json!([]), all(&[(1, "paused"), (2, "paused")])));
    assert_eq!(e.lock().unwrap().paused().into_iter().collect::<Vec<_>>(), [2]);
    // It runs for him, and the program has still paused its part.
    l.follow_programs().await;
    assert_eq!(states(&l, &a).await, all(&[(1, "paused"), (2, "paused")]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn what_the_last_one_lets_go_does_not_come_back_with_a_later_choice() {
    let (l, dir, e, rpc) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[], |p| p.choose = true).await);
    let b = id(&submit(&l, "p2", &dir, torrent(), &[5], |_| ()).await);
    l.follow_programs().await;
    let v = l.program_change(&b, "cancel", &[]).await.unwrap();
    assert_eq!((&v["errors"], told(&v)), (&json!([]), all(&[(5, "cancelled")])));
    let l = again(&rpc, &dir);
    l.follow_programs().await;
    assert_eq!(l.program_status(&a).await.unwrap()["submission"]["state"], "choose_files");
    // A Resume starts nothing that nobody wants.
    let _ = l.program_change(&a, "resume", &[]).await;
    let stands = { let e = e.lock().unwrap(); (e.there, e.status.clone()) };
    assert_eq!(stands, (true, "paused".to_string()));
    let v = l.program_take(&a, &[("s".into(), vec![6])]).await.unwrap();
    assert_eq!((&v["errors"], told(&v), select(&e)), (&json!([]), all(&[(6, "downloading")]), vec![6]));
    let _ = std::fs::remove_dir_all(&dir);
}

/// #947: the drive went away. The file is off the list, stays on the disk, and the program is told; with others in the torrent, and as the last
/// one before a choice.
#[tokio::test]
async fn a_program_is_told_when_the_drive_does_not_let_a_file_be_deleted() {
    let one = async |choose: bool| {
        let (l, dir, e, _) = links().await;
        submit(&l, "p1", &dir, torrent(), if choose { &[] } else { &[1] }, |p| p.choose = choose).await;
        let b = id(&submit(&l, "p2", &dir, torrent(), &[5], |_| ()).await);
        l.follow_programs().await;
        let file = dir.join("Set/5.bin");
        std::fs::create_dir_all(file.parent().unwrap()).unwrap();
        std::fs::write(&file, [1; SIZE as usize]).unwrap();
        e.lock().unwrap().stuck = true;
        let going = tokio::spawn({ let (l, b) = (Arc::clone(&l), b.clone()); async move { l.program_change(&b, "delete", &[]).await } });
        tokio::time::sleep(Duration::from_secs(1)).await;
        assert!(!going.is_finished(), "it did not wait for the write");
        // Nobody else waits for that drive.
        drop(tokio::time::timeout(Duration::from_secs(5), l.torrents.turn.lock()).await.expect("it keeps the torrents' turn"));
        let v = tokio::time::timeout(Duration::from_secs(60), going).await.expect("it waits for ever").unwrap().unwrap();
        let error = v["errors"][0]["message"].as_str().unwrap_or("").to_string();
        assert!(error.contains("5.bin") && error.contains("not deleted"), "{v}");
        assert_eq!(told(&v), all(&[(5, "cancelled")]), "{v}");
        assert!(file.exists());
        let _ = std::fs::remove_dir_all(&dir);
    };
    tokio::join!(one(false), one(true));
}

#[tokio::test]
async fn a_lost_answer_adds_no_second_item() {
    let (l, dir, e, rpc) = links().await;
    submit(&l, "p1", &dir, torrent(), &[1], |_| ()).await;
    e.lock().unwrap().lost = true;
    let b = submit(&l, "p2", &dir, torrent(), &[2, 3], |_| ()).await;
    assert_eq!(told(&b), all(&[(2, "downloading"), (3, "downloading")]));
    let same = submit(&l, "p2", &dir, torrent(), &[2, 3], |_| ()).await;
    assert_eq!((&same["repeated"], id(&same), e.lock().unwrap().adds), (&json!(true), id(&b), 2));
    // One that never arrived does not take the files of the others for its own, also after a restart.
    e.lock().unwrap().deaf = true;
    let c = submit(&l, "p3", &dir, torrent(), &[3, 4], |_| ()).await;
    assert_eq!(told(&c), all(&[(3, "uncertain"), (4, "uncertain")]));
    let l = again(&rpc, &dir);
    l.follow_programs().await;
    assert_eq!((states(&l, &id(&c)).await, select(&e)), (all(&[(3, "failed"), (4, "failed")]), vec![1, 2, 3]));
    assert_eq!(states(&l, &id(&b)).await, all(&[(2, "downloading"), (3, "downloading")]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_book_of_an_earlier_version_is_read_right() {
    let (l, dir, e, rpc) = links().await;
    drop(l);
    {
        let mut e = e.lock().unwrap();
        e.add(&json!({ "dir": "D:/Out", "select-file": "3", "pathweft-mark": "sub-x:0" }), None);
    }
    let book = json!({ "submissions": [{ "id": "sub-x", "program": "p1", "name": "p1", "key": "k", "fingerprint": "f", "folder": "D:/Out", "created": 1,
        "items": [{ "url": "https://a.example/set.torrent", "name": "3.bin", "size": 4, "done": 0, "id": "t", "path": "", "state": "open", "error": "", "file": 3 }],
        "parts": [{ "source": "s", "hand": "done" }] }] });
    std::fs::write(dir.join("programs.json"), book.to_string()).unwrap();
    let l = again(&rpc, &dir);
    let v = l.program_status("sub-x").await.unwrap();
    let f = &v["submission"]["files"][0];
    assert_eq!((told(&v), &f["download"], &f["torbox"], &f["torrent_path"]), (all(&[(3, "downloading")]), &json!("t"), &json!(false), &json!("3.bin")));
    // Its file is its own now, beside one of somebody else.
    submit(&l, "p2", &dir, torrent(), &[4], |_| ()).await;
    l.program_change("sub-x", "cancel", &[1]).await.unwrap();
    assert_eq!(select(&e), [4]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn many_files_of_one_torrent_are_one_look() {
    let (l, dir, e, _) = links().await;
    let files: Vec<usize> = (1..=34).collect();
    let a = submit(&l, "p1", &dir, torrent(), &files, |_| ()).await;
    assert_eq!(told(&a).len(), 34);
    e.lock().unwrap().said.clear();
    l.follow_programs().await;
    let mut said = e.lock().unwrap().said.clone();
    said.sort();
    assert_eq!(said, ["aria2.tellActive", "aria2.tellStopped", "aria2.tellWaiting"]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn one_that_waits_to_choose_is_not_started_by_the_others() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[], |p| p.choose = true).await);
    let b = id(&submit(&l, "p2", &dir, torrent(), &[5], |_| ()).await);
    l.follow_programs().await;
    assert_eq!((select(&e), states(&l, &b).await), (vec![5], all(&[(5, "downloading")])));
    assert_eq!(l.program_status(&a).await.unwrap()["submission"]["state"], "choose_files");
    // Its choice adds, and leaves the file of the other alone.
    let v = l.program_take(&a, &[("s".into(), vec![6, 7])]).await.unwrap();
    assert_eq!((&v["errors"], told(&v), select(&e)), (&json!([]), all(&[(6, "downloading"), (7, "downloading")]), vec![5, 6, 7]));
    let v = l.program_take(&a, &[("s".into(), vec![5, 7])]).await.unwrap();
    assert_eq!((&v["errors"], select(&e)), (&json!([]), vec![5, 7]));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn way_and_path_stay_known_when_the_engine_has_forgotten_it() {
    let (l, dir, e, rpc) = links().await;
    let a = id(&submit(&l, "p1", &dir, torrent(), &[2], |_| ()).await);
    std::fs::create_dir_all(dir.join("Set")).unwrap();
    std::fs::write(dir.join("Set/2.bin"), [1; SIZE as usize]).unwrap();
    {
        let mut e = e.lock().unwrap();
        e.done.insert(2);
        e.status = "complete".into();
    }
    let facts = async |l: &Links| {
        let v = l.program_status(&a).await.unwrap();
        let f = v["submission"]["files"][0].clone();
        (f["state"].clone(), f["torbox"].clone(), f["torrent_path"].clone())
    };
    let right = (json!("complete"), json!(false), json!("2.bin"));
    assert_eq!(facts(&l).await, right);
    e.lock().unwrap().there = false;
    assert_eq!(facts(&again(&rpc, &dir)).await, right);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_magnet_that_names_its_files_waits_for_nobody() {
    let (l, dir, e, _) = links().await;
    let a = id(&submit(&l, "p1", &dir, magnet("&so=0,2"), &[], |p| p.choose = true).await);
    e.lock().unwrap().known = true;
    l.follow_programs().await;
    assert_eq!((select(&e), states(&l, &a).await), (vec![1, 3], all(&[(1, "downloading"), (3, "downloading")])));
    // It joins with just its files, and says which of them there is none of.
    let b = id(&submit(&l, "p2", &dir, magnet("&so=3,98"), &[], |_| ()).await);
    l.follow_programs().await;
    assert_eq!((select(&e), states(&l, &b).await), (vec![1, 3, 4], all(&[(4, "downloading"), (99, "failed")])));
    // A choice beside the link wins.
    submit(&l, "p3", &dir, magnet("&so=3"), &[8], |_| ()).await;
    l.follow_programs().await;
    assert_eq!(select(&e), [1, 3, 4, 8]);
    let _ = std::fs::remove_dir_all(&dir);
}
