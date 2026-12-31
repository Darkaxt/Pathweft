use super::*;
use crate::links::programs::{Go, Order, Routes, Take};
use crate::links::replacement::tests::{mock_rpc, test_links};
use crate::resolver::web::{Req, Resp, Web};
use crate::resolver::{Found, Kind};

const HASH: &str = "0123456789abcdef0123456789abcdef01234567";
const MAGNET: &str = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";

/// An account that has one torrent ready, with this name and these files.
pub(in crate::links) struct Account {
    pub hash: String,
    pub name: &'static str,
    pub files: Vec<&'static str>,
}

#[async_trait::async_trait]
impl Web for Account {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        assert!(!req.url.contains("createtorrent"), "it is there already");
        let data = if req.url.contains("torrents/mylist") {
            let files: Vec<Value> = self.files.iter().enumerate().map(|(n, path)| json!({ "id": n, "name": path, "short_name": path.rsplit('/').next(), "size": 4 })).collect();
            json!([{ "id": 7, "hash": self.hash, "name": self.name, "size": 12, "download_present": true, "download_finished": true, "files": files }])
        } else {
            json!([])
        };
        Ok(Resp { status: 200, body: json!({ "success": true, "data": data }).to_string().into_bytes(), ..Default::default() })
    }
    fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
    fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
    fn cookie_header(&self, _url: &str) -> Option<String> { None }
    fn user_agent(&self, _url: &str) -> String { String::new() }
}

/// What the engine was given: the link, empty for a torrent file, and the options.
type Given = Arc<Mutex<Vec<(String, Value)>>>;

async fn links(hash: &str, name: &'static str, files: &[&'static str]) -> (Arc<Links>, PathBuf, Given) {
    let (l, dir, given) = packed_engine(false).await;
    l.set_test_torbox_account(TorBox::new(Arc::new(Account { hash: hash.into(), name, files: files.to_vec() }), "key".into()), "both");
    (l, dir, given)
}

/// The fresh handoff also checks that the program adopts the held engine row.
async fn packed_engine(show_held_magnet: bool) -> (Arc<Links>, PathBuf, Given) {
    let given = Given::default();
    let kept = Arc::clone(&given);
    let released = Mutex::new(false);
    let (l, dir) = test_links(mock_rpc(move |method, params| {
        let row = || kept.lock().unwrap().last().map(|(_, options)| json!({
            "gid": "g9", "status": if *released.lock().unwrap() { "waiting" } else { "paused" },
            "dir": options["dir"], "pathweftMark": options["pathweft-mark"],
        }));
        let result = match method {
            "aria2.addUri" | "aria2.addTorrent" | "pathweft.addUri" | "pathweft.addTorrent" => {
                let options = params.as_array().unwrap().iter().find(|p| p.is_object()).cloned().unwrap_or_default();
                let link = params.as_array().unwrap().iter().find_map(|p| p[0].as_str()).unwrap_or("").to_string();
                kept.lock().unwrap().push((link, options));
                if method.starts_with("aria2") { json!("g9") } else { json!({ "gid": "g9", "joined": false }) }
            }
            "aria2.getGlobalOption" => json!({}),
            "aria2.tellWaiting" if show_held_magnet && params[1] == 0 => json!(row().into_iter().collect::<Vec<_>>()),
            "aria2.tellStatus" if show_held_magnet && params[1] == "g9" => row().expect("status of the added magnet"),
            "aria2.unpauseChosen" if show_held_magnet && params[1] == "g9" => {
                // The magnet has not fetched the metadata yet, so the engine lets it run.
                *released.lock().unwrap() = true;
                json!({ "gid": "g9", "left": false })
            }
            "aria2.saveSession" => json!("OK"),
            _ => json!([]),
        };
        json!({ "jsonrpc": "2.0", "id": "pathweft", "result": result })
    }).await);
    (l, dir, given)
}

fn magnet(so: &str) -> Found {
    let mut f = Found::default();
    (f.kind, f.url, f.torbox) = (Kind::Magnet, format!("{MAGNET}{so}"), true);
    f
}

/// `box` with a.txt and b.txt, and its hash.
fn torrent() -> (Found, String) {
    let bytes = b"d8:announce15:http://t.test/a4:infod5:filesld6:lengthi10e4:pathl5:a.txteed6:lengthi20e4:pathl5:b.txteee4:name3:box12:piece lengthi16384e6:pieces20:01234567890123456789ee".to_vec();
    let hash = hex::encode(aria2_protocol::bittorrent::torrent::parser::TorrentMeta::parse(&bytes).unwrap().network_info_hash());
    let mut f = Found::default();
    (f.files, f.url, f.torbox) = (crate::resolver::opened::files_inside(&bytes), "https://example.test/box.torrent".into(), true);
    f.kind = Kind::Torrent(bytes);
    (f, hash)
}

async fn submit(l: &Arc<Links>, program: &str, folder: &Path, f: Found, files: &[usize], choose: bool, upload: bool) -> String {
    let o = Order { program: program.into(), name: program.into(), key: "k".into(), fingerprint: "f".into(), folder: folder.into() };
    let plan = Plan { dir: Some(folder.into()), start: "now".into(), choose, ..Default::default() };
    let v = Arc::clone(l).submission_add(o, vec![Take { source: "s".into(), found: f, files: files.into() }], plan, Routes { torbox: true, upload }, Go::Add(None, None)).await.unwrap();
    v["submission"]["id"].as_str().unwrap_or_else(|| panic!("{v}")).into()
}

async fn own(l: &Arc<Links>, folder: &Path, f: Found, files: &[usize], options: Value) {
    let plan = Plan { dir: Some(folder.into()), torbox: true, start: "now".into(), files: HashMap::from([(0, files.to_vec())]), options: options.as_object().unwrap().clone(), ..Default::default() };
    let added = l.add(vec![(0, Some(f))], plan).await;
    assert!(added.errors.is_empty() && added.jobs.len() == 1, "{added:?}");
}

async fn rounds(l: &Arc<Links>) {
    l.send_to_torbox().await;
    l.ask_torbox().await;
}

/// The files that are fetched from TorBox.
fn from_torbox(l: &Links) -> Vec<String> {
    l.store().jobs.iter().filter(|j| matches!(j.work, Work::File { source: Source::TorBox { .. } })).map(|j| j.name.clone()).collect()
}

fn dir_of(options: &Value) -> PathBuf {
    options["dir"].as_str().unwrap().replace('/', "\\").into()
}

#[tokio::test]
async fn a_programs_choice_goes_to_the_engine_and_not_to_the_archive() {
    for (so, files, choose, link, waits) in [("", vec![], true, "", "true"), ("", vec![3], false, "&so=2", "false"), ("&so=0,2", vec![], false, "&so=0,2", "false"), ("", vec![], false, "", "false")] {
        let (l, dir, given) = links(HASH, "Set", &["Set.zip"]).await;
        let folder = dir.join("one");
        submit(&l, "p1", &folder, magnet(so), &files, choose, true).await;
        rounds(&l).await;
        let given = given.lock().unwrap().clone();
        let [(url, options)] = given.as_slice() else { panic!("{given:?}") };
        assert_eq!((url.as_str(), &options["pause-metadata"], dir_of(options)), (format!("{MAGNET}{link}").as_str(), &json!(waits), folder));
        assert_eq!(from_torbox(&l), Vec::<String>::new());
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn a_torrent_file_counts_only_with_its_own_files() {
    let (f, hash) = torrent();
    // The torrent is called like the archive, or TorBox lacks one of its files.
    for (name, files) in [("box", vec!["box.zip"]), ("box.zip", vec!["box.zip"]), ("box", vec!["box/a.txt"])] {
        for (chosen, choose) in [(vec![], true), (vec![2], false)] {
            let (l, dir, given) = links(&hash, name, &files).await;
            submit(&l, "p1", &dir, f.clone(), &chosen, choose, true).await;
            rounds(&l).await;
            let given = given.lock().unwrap().clone();
            let [(_, options)] = given.as_slice() else { panic!("{name}: {given:?}") };
            assert_eq!((options["pathweft-choose"] == "true", options["select-file"].as_str()), (choose, Some(if choose { "1,2" } else { "2" })));
            assert_eq!(from_torbox(&l), Vec::<String>::new());
            let _ = std::fs::remove_dir_all(&dir);
        }
    }
    let (l, dir, given) = links(&hash, "box", &["box/a.txt", "box/b.txt"]).await;
    submit(&l, "p1", &dir, f, &[2], false, true).await;
    rounds(&l).await;
    assert_eq!((from_torbox(&l), given.lock().unwrap().len()), (vec!["b.txt".to_string()], 0));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn the_owner_gets_his_chosen_files_here_and_a_whole_torrent_as_the_archive() {
    let (f, hash) = torrent();
    let none = json!({});
    let cases = [
        (magnet("&so=1"), vec![], none.clone(), true),
        (magnet(""), vec![], json!({ "pause-metadata": "true" }), true),
        (magnet(""), vec![], none.clone(), false),
        (f.clone(), vec![2], none.clone(), true),
        (f, vec![], none, false),
    ];
    for (n, (f, files, options, here)) in cases.into_iter().enumerate() {
        let is_file = f.kind != Kind::Magnet;
        let (l, dir, given) = links(if is_file { &hash } else { HASH }, "box", &["box.zip"]).await;
        let folder = dir.join("mine");
        own(&l, &folder, f, &files, options).await;
        rounds(&l).await;
        let given = given.lock().unwrap().clone();
        if here {
            let [(url, options)] = given.as_slice() else { panic!("{n}: {given:?}") };
            assert_eq!((dir_of(options), options["select-file"].as_str()), (folder, is_file.then_some("2")), "{n}");
            assert!(is_file || url.ends_with("&so=1") || options["pause-metadata"] == "true", "{n}: {given:?}");
            assert!(l.store().jobs.is_empty(), "{n}");
        } else {
            assert_eq!((from_torbox(&l), given.len()), (vec!["box.zip".to_string()], 0), "{n}");
        }
        let _ = std::fs::remove_dir_all(&dir);
    }
}

#[tokio::test]
async fn without_the_right_to_run_here_it_ends_with_the_reason() {
    let (l, dir, given) = links(HASH, "Set", &["Set.zip"]).await;
    let id = submit(&l, "p1", &dir, magnet(""), &[], true, false).await;
    rounds(&l).await;
    let v = l.program_status(&id).await.unwrap();
    let file = &v["submission"]["files"][0];
    assert!(file["state"] == "failed" && file["error"].as_str().is_some_and(|e| e.contains("packed archive") && e.contains("may not start")), "{v}");
    assert_eq!((from_torbox(&l).len(), given.lock().unwrap().len()), (0, 0));
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn each_who_waits_for_the_same_torrent_goes_its_own_way() {
    let (l, dir, given) = links(HASH, "Set", &["Set.zip"]).await;
    submit(&l, "p1", &dir.join("one"), magnet(""), &[], true, true).await;
    submit(&l, "p2", &dir.join("two"), magnet("&so=1"), &[], false, true).await;
    let third = submit(&l, "p3", &dir.join("three"), magnet("&so=2"), &[], false, true).await;
    own(&l, &dir.join("mine"), magnet(""), &[], json!({})).await;
    l.send_to_torbox().await;
    assert_eq!(l.store().jobs.len(), 1, "they wait together");
    l.program_change(&third, "pause", &[]).await.unwrap();
    l.ask_torbox().await;
    let folders = |given: &Given| given.lock().unwrap().iter().map(|(_, o)| dir_of(o)).collect::<Vec<_>>();
    assert_eq!(folders(&given), [dir.join("one"), dir.join("two")]);
    assert_eq!(from_torbox(&l), ["Set.zip"]);
    // The paused one takes the same way once it goes on.
    l.program_change(&third, "resume", &[]).await.unwrap();
    rounds(&l).await;
    assert_eq!(folders(&given).last(), Some(&dir.join("three")));
    assert_eq!(from_torbox(&l), ["Set.zip"]);
    let _ = std::fs::remove_dir_all(&dir);
}

#[tokio::test]
async fn a_torrent_of_one_zip_stays_with_torbox() {
    for (name, file) in [("Set.zip", "Set.zip"), ("set.ZIP", "Set.zip"), ("A: b.zip", "A- b.zip"), ("Set", "Set.mkv")] {
        let (l, dir, given) = links(HASH, name, &[file]).await;
        submit(&l, "p1", &dir, magnet(""), &[], false, true).await;
        rounds(&l).await;
        assert_eq!((from_torbox(&l), given.lock().unwrap().len()), (vec![file.to_string()], 0));
        let _ = std::fs::remove_dir_all(&dir);
    }
}

/// An account that does not have the torrent yet: `createtorrent` adds it, and the next `mylist` returns it ready as one pack.
struct FreshAccount {
    hash: String,
    created: std::sync::atomic::AtomicUsize,
}

#[async_trait::async_trait]
impl Web for FreshAccount {
    async fn send(&self, req: Req) -> Result<Resp, String> {
        let data = if req.url.contains("torrents/createtorrent") {
            self.created.fetch_add(1, std::sync::atomic::Ordering::SeqCst);
            json!({ "torrent_id": 7, "hash": self.hash })
        } else if req.url.contains("torrents/mylist") && self.created.load(std::sync::atomic::Ordering::SeqCst) > 0 {
            json!([{ "id": 7, "hash": self.hash, "name": "Set", "size": 12, "download_present": true, "download_finished": true,
                "files": [{ "id": 0, "name": "Set.zip", "short_name": "Set.zip", "size": 4 }] }])
        } else {
            json!([])
        };
        Ok(Resp { status: 200, body: json!({ "success": true, "data": data }).to_string().into_bytes(), ..Default::default() })
    }
    fn cookie(&self, _url: &str, _name: &str) -> Option<String> { None }
    fn set_cookie(&self, _url: &str, _name: &str, _value: &str) {}
    fn cookie_header(&self, _url: &str) -> Option<String> { None }
    fn user_agent(&self, _url: &str) -> String { String::new() }
}

#[tokio::test]
async fn a_fresh_torbox_pack_after_create_takes_the_same_way() {
    let (l, dir, given) = packed_engine(true).await;
    let account = Arc::new(FreshAccount { hash: HASH.into(), created: std::sync::atomic::AtomicUsize::new(0) });
    l.set_test_torbox_account(TorBox::new(Arc::clone(&account) as Arc<dyn Web>, "key".into()), "both");
    let folder = dir.join("fresh");
    let id = submit(&l, "p1", &folder, magnet(""), &[], true, true).await;
    l.send_to_torbox().await;
    assert_eq!(account.created.load(std::sync::atomic::Ordering::SeqCst), 1);
    let before = l.program_status(&id).await.unwrap();
    assert_eq!((&before["submission"]["files"][0]["state"], &before["submission"]["files"][0]["torbox"]), (&json!("waiting"), &json!(true)));
    l.ask_torbox().await;
    let given = given.lock().unwrap().clone();
    let [(url, options)] = given.as_slice() else { panic!("{given:?}") };
    assert_eq!((url.as_str(), &options["pause"], &options["pause-metadata"], dir_of(options)), (MAGNET, &json!("true"), &json!("true"), folder));
    assert_eq!(from_torbox(&l), Vec::<String>::new());
    assert!(l.store().jobs.is_empty(), "the engine took over the TorBox job");
    let after = l.program_status(&id).await.unwrap();
    let file = &after["submission"]["files"][0];
    assert_eq!((&file["torbox"], &file["download"]), (&json!(false), &json!("g9")), "{after}");
    let _ = std::fs::remove_dir_all(&dir);
}
