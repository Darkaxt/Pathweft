//! HOST-17 from a link to the finished file: the real engine and the real list, and a Mega of this process that has made-up files only.

use super::super::{Plan, Step, now};
use super::*;
use crate::mega::tests::{AES_KEY, KIB, MASTER, base64, content, file_key, folder_node, sealed, sealed_key, sealed_name};
use crate::resolver::web::{Clients, Web};
use crate::resolver::{Request, Session, Sessions, TorBoxScope};
use crate::rpc_client::RpcClient;
use crate::settings::Settings;
use serde_json::{Map, json};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU16, AtomicU64, Ordering::SeqCst};
use std::sync::{Mutex, RwLock};
use std::time::Duration;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::sync::watch;

const FOLDER: &str = "FFFFffff";
/// So much of a file comes before a slow site waits.
const PART: usize = 512 * KIB;

struct Kept {
    name: &'static str,
    plain: Vec<u8>,
    coded: Vec<u8>,
    key: [u8; 32],
}

impl Kept {
    fn new(name: &'static str, size: usize) -> Self {
        let plain = content(size);
        let (coded, key) = sealed(&plain);
        Self { name, plain, coded, key }
    }
}

/// Mega's API and its file server.
struct Site {
    port: u16,
    files: HashMap<&'static str, Kept>,
    /// How many addresses were given, and the first of them that still works.
    given: AtomicU64,
    oldest: AtomicU64,
    /// What the API answers instead, with the seconds of X-MEGA-Time-Left.
    limit: Mutex<Option<(u64, &'static str)>>,
    /// What the file server answers instead; 0 for the file.
    refuses: AtomicU16,
    /// The seconds of X-MEGA-Time-Left it refuses with; 0 is none.
    names: AtomicU64,
    slow: AtomicBool,
    /// Where the requests for files began.
    sent: Mutex<Vec<usize>>,
}

impl Site {
    async fn start() -> Arc<Self> {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        // The same cipher, so its name opens, and another check value.
        let mismatch = Kept { key: file_key([9; 8]), ..Kept::new("other.bin", 200 * KIB) };
        let files = [("AAAAbbbb", Kept::new("film.bin", 700 * KIB + 5)), ("BBBBbbbb", mismatch), ("file0001", Kept::new("one.bin", 300 * KIB)), ("file0002", Kept::new("two.bin", 3 * 1024 * KIB + 1))];
        let site = Arc::new(Self { port: listener.local_addr().unwrap().port(), files: files.into(), given: AtomicU64::new(0), oldest: AtomicU64::new(0), limit: Mutex::default(), refuses: AtomicU16::new(0), names: AtomicU64::new(0), slow: AtomicBool::new(false), sent: Mutex::default() });
        let serving = Arc::clone(&site);
        tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                let site = Arc::clone(&serving);
                tokio::spawn(async move { site.answer(stream).await });
            }
        });
        site
    }

    fn api(&self, address: &str, body: &[u8]) -> Value {
        let asked = &serde_json::from_slice::<Value>(body).unwrap()[0];
        if asked["a"] == "f" {
            let node = |id: &str, parent: &str| {
                let f = &self.files[id];
                json!({ "h": id, "p": parent, "t": 0, "s": f.coded.len(), "a": sealed_name(f.name, &AES_KEY), "k": format!("top00000:{}", sealed_key(&f.key)) })
            };
            return json!([{ "f": [folder_node("top00000", "gone0000", "Shared"), folder_node("sub00000", "top00000", "Sub"), node("file0001", "top00000"), node("file0002", "sub00000")] }]);
        }
        // A file of a folder is asked for in its folder only.
        let id = if address.ends_with(&format!("&n={FOLDER}")) { &asked["n"] } else { &asked["p"] };
        let Some((id, f)) = id.as_str().and_then(|id| self.files.get_key_value(id)) else { return json!([-9]) };
        let mut answer = json!({ "s": f.coded.len(), "at": sealed_name(f.name, &AES_KEY) });
        if asked["g"] == 1 {
            answer["g"] = json!(format!("http://127.0.0.1:{}/dl/{}/{id}", self.port, self.given.fetch_add(1, SeqCst)));
        }
        json!([answer])
    }

    async fn answer(&self, mut stream: tokio::net::TcpStream) {
        let (mut request, mut part) = (Vec::new(), vec![0u8; 16 * KIB]);
        let (head, body) = loop {
            match stream.read(&mut part).await {
                Ok(n) if n > 0 => request.extend_from_slice(&part[..n]),
                _ => return,
            }
            let Some(end) = request.windows(4).position(|w| w == b"\r\n\r\n") else { continue };
            let head = String::from_utf8_lossy(&request[..end]).into_owned();
            let length = head.to_ascii_lowercase().split_once("content-length:").and_then(|(_, r)| r.lines().next()?.trim().parse().ok()).unwrap_or(0);
            if request.len() >= end + 4 + length {
                break (head, request[end + 4..].to_vec());
            }
        };
        let mut words = head.split(' ');
        let (method, address) = (words.next().unwrap_or("").to_string(), words.next().unwrap_or("").to_string());
        if address.starts_with("/cs?") {
            let limit = *self.limit.lock().unwrap();
            let (more, text) = match limit {
                Some((seconds, text)) => (format!("X-MEGA-Time-Left: {seconds}\r\n"), text.to_string()),
                None => (String::new(), self.api(&address, &body).to_string()),
            };
            let _ = stream.write_all(format!("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n{more}Content-Length: {}\r\nConnection: close\r\n\r\n{text}", text.len()).as_bytes()).await;
            return;
        }
        let mut path = address.split('/').skip(2);
        let number: u64 = path.next().unwrap().parse().unwrap();
        let file = &self.files[path.next().unwrap()].coded;
        let small = head.to_ascii_lowercase();
        let range = small.split_once("range: bytes=").and_then(|(_, r)| r.lines().next()?.trim().split_once('-'));
        let range = range.map(|(a, b)| (a.parse::<usize>().unwrap(), b.parse::<usize>().map_or(file.len(), |b| (b + 1).min(file.len()))));
        // One byte is the engine's question whether the server gives ranges.
        if method == "GET" && range != Some((0, 1)) {
            self.sent.lock().unwrap().push(range.map_or(0, |r| r.0));
        }
        let refused = if number < self.oldest.load(SeqCst) { 403 } else { self.refuses.load(SeqCst) };
        if refused != 0 {
            let named = match self.names.load(SeqCst) {
                0 => String::new(),
                seconds => format!("X-MEGA-Time-Left: {seconds}\r\n"),
            };
            let _ = stream.write_all(format!("HTTP/1.1 {refused} No\r\n{named}Content-Length: 0\r\nConnection: close\r\n\r\n").as_bytes()).await;
            return;
        }
        let (status, (from, to)) = match range {
            Some((from, to)) => (format!("206 Partial Content\r\nContent-Range: bytes {from}-{}/{}", to - 1, file.len()), (from, to)),
            None => ("200 OK".into(), (0, file.len())),
        };
        let _ = stream.write_all(format!("HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n", to - from).as_bytes()).await;
        if method != "GET" {
            return;
        }
        for (n, part) in file[from..to].chunks(PART).enumerate() {
            while n > 0 && self.slow.load(SeqCst) {
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
            if stream.write_all(part).await.is_err() {
                return;
            }
        }
    }
}

/// What the service logs, at the level of its log file.
#[derive(Clone, Default)]
struct Said(Arc<Mutex<String>>);

impl tracing::field::Visit for Said {
    fn record_debug(&mut self, field: &tracing::field::Field, value: &dyn std::fmt::Debug) {
        let text = format!("{}={value:?}\n", field.name());
        self.0.lock().unwrap().push_str(&text);
    }
}

impl tracing::Subscriber for Said {
    fn enabled(&self, metadata: &tracing::Metadata<'_>) -> bool {
        *metadata.level() <= tracing::Level::INFO
    }
    fn new_span(&self, span: &tracing::span::Attributes<'_>) -> tracing::span::Id {
        span.record(&mut self.clone());
        tracing::span::Id::from_u64(1)
    }
    fn record(&self, _: &tracing::span::Id, values: &tracing::span::Record<'_>) {
        values.record(&mut self.clone());
    }
    fn record_follows_from(&self, _: &tracing::span::Id, _: &tracing::span::Id) {}
    fn event(&self, event: &tracing::Event<'_>) {
        event.record(&mut self.clone());
    }
    fn enter(&self, _: &tracing::span::Id) {}
    fn exit(&self, _: &tracing::span::Id) {}
}

struct Scratch(PathBuf);

impl Scratch {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("pathweft-keys-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(dir.join("logs")).unwrap();
        Self(dir)
    }

    fn out(&self) -> PathBuf {
        self.0.join("out")
    }
}

impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

async fn until<T>(what: &str, mut look: impl AsyncFnMut() -> Option<T>) -> T {
    for _ in 0..500 {
        if let Some(found) = look().await {
            return found;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("it never came to this: {what}");
}

/// The engine with the list beside it, as the service starts them.
struct Service {
    rpc: RpcClient,
    links: Arc<Links>,
    stop: watch::Sender<bool>,
    engine: tokio::task::JoinHandle<i32>,
    rounds: tokio::task::JoinHandle<()>,
    out: PathBuf,
}

impl Service {
    async fn start(dir: &Scratch, site: &Site, connections: u32) -> Self {
        let _ = rustls::crypto::ring::default_provider().install_default();
        let settings = Settings { dir: dir.out().to_string_lossy().into_owned(), connections_per_server: connections, ..Default::default() };
        let port = crate::pick_free_loopback_port().unwrap();
        // The log file is one for the whole process, which other tests need.
        let argv = settings.build_aria2_argv(port, "s", &dir.0, None, &Default::default(), true).into_iter().filter(|a| !a.starts_with("--log"));
        let cli = aria2::app::cli::CliArgs::try_parse_from(argv).unwrap();
        let (permits, engine) = crate::start_engine(cli, false, &dir.0).unwrap();
        let rpc = RpcClient::new(port, "s").unwrap();
        assert!(crate::wait_for_rpc_ready(&rpc, &engine).await);
        let routes = HashMap::from([("g.api.mega.co.nz".to_string(), format!("http://127.0.0.1:{}", site.port))]);
        let links = Links::new(rpc.clone(), Arc::new(RwLock::new(Clients::new(routes).unwrap())), Arc::new(RwLock::new(settings)), permits, &dir.0, Default::default()).unwrap();
        let (stop, stopped) = watch::channel(false);
        let rounds = tokio::spawn(Arc::clone(&links).run(stopped));
        Self { rpc, links, stop, engine, rounds, out: dir.out() }
    }

    async fn end(self) {
        let _ = self.rpc.shutdown().await;
        tokio::time::timeout(Duration::from_secs(20), self.engine).await.expect("the engine does not stop").unwrap();
        self.stop.send(true).unwrap();
        self.rounds.await.unwrap();
    }

    async fn resolve(&self, text: &str) -> Arc<Session> {
        self.resolve_with(text, None).await
    }

    async fn resolve_with(&self, text: &str, password: Option<String>) -> Arc<Session> {
        let sessions = Sessions::default();
        let web = self.links.web();
        let public: Arc<dyn Web> = Arc::new(web.public());
        let request = Request { text: text.into(), files: Vec::new(), password, package: None, from_page: false, sites: Vec::new() };
        let id = sessions.start(Arc::new(web), public, request, async { TorBoxScope::default() }, |_| async { HashSet::new() }).unwrap();
        let session = sessions.get(&id).unwrap();
        until("the links are read", async || session.done().then_some(())).await;
        session
    }

    async fn add(&self, session: &Session, count: usize) -> Vec<String> {
        let ids: Vec<usize> = (0..count).collect();
        let plan = Plan { dir: Some(self.out.clone()), subfolders: false, torbox: false, plain: false, options: Map::new(), files: HashMap::new(), start: "now".into() };
        let added = self.links.add(session.take(&ids), plan).await;
        assert!(added.errors.is_empty(), "{:?}", added.errors);
        added.jobs
    }

    async fn ended(&self, state: &str, count: usize) -> Vec<Value> {
        until(state, async || {
            let rows = self.rpc.tell_stopped_all().await.ok()?;
            let rows: Vec<Value> = rows.into_iter().filter(|d| d["status"] == state).collect();
            (rows.len() >= count).then_some(rows)
        })
        .await
    }

    /// The bytes of the running download, once there are more than `than`.
    async fn has_more(&self, than: u64) -> (String, u64) {
        until("more of the file", async || {
            let row = self.rpc.tell_active().await.ok()?.into_iter().next()?;
            let done: u64 = row["completedLength"].as_str()?.parse().ok()?;
            (done > than).then(|| (row["gid"].as_str().unwrap().to_string(), done))
        })
        .await
    }

    /// What the engine keeps, answers and logs holds none of the keys; the list shows no file's own key.
    async fn tells_no_key(&self, site: &Site, said: &Said, rows: &[Value]) {
        self.rpc.save_session().await.unwrap();
        let mut texts = vec![std::fs::read_to_string(self.links.data_dir().join("session.txt")).unwrap_or_default(), said.0.lock().unwrap().clone(), json!(rows).to_string()];
        for row in rows {
            texts.push(json!(self.rpc.get_option(row["gid"].as_str().unwrap()).await.unwrap()).to_string());
        }
        let keys: Vec<String> = site.files.values().map(|f| base64(&f.key)).collect();
        for text in &texts {
            assert!(!text.contains(&base64(&MASTER)) && !keys.iter().any(|k| text.contains(k)), "{text}");
        }
        let shown = self.links.view(Vec::new(), Vec::new()).await.unwrap().to_string();
        assert!(["file0001", "file0002"].iter().all(|id| !shown.contains(&base64(&site.files[id].key))));
    }
}

fn file_link(id: &str, key: &[u8; 32]) -> String {
    format!("https://mega.nz/file/{id}#{}", base64(key))
}

fn folder_link() -> String {
    format!("https://mega.nz/folder/{FOLDER}#{}", base64(&MASTER))
}

#[tokio::test]
async fn a_file_and_a_folder_arrive_decrypted() {
    let said = Said::default();
    let _heard = tracing::subscriber::set_default(said.clone());
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let session = s.resolve(&format!("{}\n{}", file_link("AAAAbbbb", &site.files["AAAAbbbb"].key), folder_link())).await;
    let shown = session.status();
    let rows: Vec<&Value> = shown["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).collect();
    let row = |name: &str| *rows.iter().find(|r| r["name"] == name).unwrap_or_else(|| panic!("{name} is missing"));
    assert_eq!(rows.len(), 3);
    assert_eq!((&row("film.bin")["size"], &row("film.bin")["host"]), (&json!(700 * KIB + 5), &json!("Mega")));
    assert_eq!((&row("one.bin")["folder"], &row("two.bin")["folder"]), (&json!(""), &json!("Sub")));
    assert_eq!(row("two.bin")["url"], json!(format!("{}/file/file0002", folder_link())));
    assert!(!shown.to_string().contains(&base64(&site.files["file0002"].key)));
    s.add(&session, 3).await;
    let rows = s.ended("complete", 3).await;
    for (path, id) in [("film.bin", "AAAAbbbb"), ("one.bin", "file0001"), ("Sub/two.bin", "file0002")] {
        assert!(std::fs::read(s.out.join(path)).unwrap() == site.files[id].plain, "{path}");
    }
    s.tells_no_key(&site, &said, &rows).await;
    s.end().await;
}

#[tokio::test]
async fn a_file_of_a_folder_goes_on_over_a_pause_a_restart_and_an_expired_address() {
    let said = Said::default();
    let _heard = tracing::subscriber::set_default(said.clone());
    let (dir, site) = (Scratch::new(), Site::start().await);
    site.slow.store(true, SeqCst);
    // One connection, so that what there is of the file is its beginning.
    let (plain, file) = (&site.files["file0002"].plain, dir.out().join("two.bin"));
    let s = Service::start(&dir, &site, 1).await;
    let session = s.resolve(&format!("{}/file/file0002", folder_link())).await;
    s.add(&session, 1).await;
    let (gid, _) = s.has_more(0).await;
    s.rpc.call("aria2.pause", vec![json!(gid)]).await.unwrap();
    let row = until("it is paused", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["status"] == "paused" && d["stopping"] != "true")).await;
    let had: usize = row["completedLength"].as_str().unwrap().parse().unwrap();
    assert!(had > 0 && had < plain.len());
    // What is there of it is the plain file already.
    assert!(std::fs::read(&file).unwrap()[..had] == plain[..had]);
    s.tells_no_key(&site, &said, &[row]).await;
    assert!(std::fs::read_to_string(dir.0.join("session.txt")).unwrap().contains("pathweft-encrypted=true"));
    assert!(std::fs::read_to_string(dir.0.join("links.json")).unwrap().contains(&base64(&site.files["file0002"].key)));
    s.rpc.call("aria2.unpause", vec![json!(gid)]).await.unwrap();
    s.has_more(had as u64).await;
    s.end().await;

    // A new process knows no key, and the address has run out meanwhile.
    pathweft_crypt::forget(GroupId::from_hex_string(&gid).unwrap().value());
    site.oldest.store(site.given.load(SeqCst), SeqCst);
    site.slow.store(false, SeqCst);
    let before = site.sent.lock().unwrap().len();
    let s = Service::start(&dir, &site, 1).await;
    let rows = s.ended("complete", 1).await;
    assert!(std::fs::read(&file).unwrap() == *plain);
    assert!(site.sent.lock().unwrap()[before..].iter().all(|from| *from > 0), "it began anew");
    assert!(site.given.load(SeqCst) > site.oldest.load(SeqCst));
    s.tells_no_key(&site, &said, &rows).await;
    s.end().await;
}

#[tokio::test]
async fn what_cannot_be_decrypted_says_why_and_is_not_complete() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let mut wrong = site.files["AAAAbbbb"].key;
    wrong[0] ^= 1;
    for (link, why) in [(file_link("AAAAbbbb", &wrong), "The key in the link is wrong"), ("https://mega.nz/file/AAAAbbbb".into(), "The Mega link has no key")] {
        let session = s.resolve(&link).await;
        // The Add box shows its password field for these words.
        let detail = session.status()["packages"][0]["links"][0]["detail"].as_str().unwrap().to_string();
        assert!(detail.starts_with(why) && detail.contains("needs its password"), "{detail}");
        // Added all the same it fails before anything is downloaded.
        let job = s.add(&session, 1).await.remove(0);
        let note = until("it fails", async || s.links.store().jobs.iter().find(|j| j.id == job && j.step == Step::Failed).map(|j| j.note.clone())).await;
        assert!(note.contains(why), "{note}");
        assert!(s.links.remove(&job));
    }
    // An address with the mark, for an id that has no key.
    let options = Map::from_iter([("dir".to_string(), json!(s.out)), ("out".to_string(), json!("none.bin")), (MARK.to_string(), json!("true"))]);
    s.rpc.add_uri(&[format!("http://127.0.0.1:{}/dl/0/AAAAbbbb", site.port)], &options).await.unwrap();
    let rows = s.ended("error", 1).await;
    assert!(rows[0]["errorMessage"].as_str().unwrap().contains("its key is missing"), "{rows:?}");
    assert!(!s.out.join("none.bin").exists() && site.sent.lock().unwrap().is_empty());
    // The file is not the one its key belongs to.
    let session = s.resolve(&file_link("BBBBbbbb", &site.files["BBBBbbbb"].key)).await;
    s.add(&session, 1).await;
    let rows = s.ended("error", 2).await;
    let row = rows.iter().find(|d| d["errorCode"] == "32").unwrap_or_else(|| panic!("{rows:?}"));
    assert!(row["errorMessage"].as_str().unwrap().contains("does not match"), "{row}");
    assert!(s.rpc.tell_stopped_all().await.unwrap().iter().all(|d| d["status"] != "complete"));
    s.end().await;
}

#[tokio::test]
async fn a_transfer_limit_waits_by_itself() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
    let waits = async |seconds: u64, why: &str| {
        until(why, async || {
            let list = s.links.store();
            let job = list.jobs.iter().find(|j| j.step == Step::Waiting && j.note.contains(why) && j.after > now())?;
            let left = job.after - now();
            assert!(left <= seconds && left + 20 > seconds, "{left} s");
            Some(job.id.clone())
        })
        .await
    };
    *site.limit.lock().unwrap() = Some((7200, "-17"));
    s.add(&session, 1).await;
    let job = waits(7200, "The transfer limit is reached").await;
    assert!(s.links.remove(&job) && site.sent.lock().unwrap().is_empty());
    *site.limit.lock().unwrap() = None;
    // The server of the file names a time with its limit, or none.
    for (status, named, seconds, why) in [(509, 0, 1800, "Mega's transfer limit is reached"), (503, 0, 300, "Mega is busy (503)"), (509, 9000, 9000, "Mega's transfer limit is reached")] {
        site.refuses.store(status, SeqCst);
        site.names.store(named, SeqCst);
        s.add(&session, 1).await;
        let job = waits(seconds, why).await;
        assert!(s.links.remove(&job));
    }
    s.end().await;
}

#[tokio::test]
async fn a_typed_key_opens_what_has_none_or_a_wrong_one() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let (plain, key) = (&site.files["AAAAbbbb"].plain, site.files["AAAAbbbb"].key);
    let mut wrong = key;
    wrong[0] ^= 1;
    // Typed for all of them, it does not replace the key a link has.
    let text = format!("https://mega.nz/file/AAAAbbbb {} {}", file_link("AAAAbbbb", &wrong), folder_link());
    let session = s.resolve_with(&text, Some(base64(&key))).await;
    let status = session.status();
    let details: Vec<_> = status["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).map(|l| l["detail"].as_str().unwrap_or("").to_string()).collect();
    assert!(details.iter().all(|d| !d.contains("password") && !d.contains("wrong")), "{status}");
    let session = s.resolve_with("https://mega.nz/file/AAAAbbbb", Some(base64(&key))).await;
    s.add(&session, 1).await;
    let rows = s.ended("complete", 1).await;
    let name = rows[0]["files"][0]["path"].as_str().unwrap().to_string();
    assert!(std::fs::read(name).unwrap() == *plain);
    s.end().await;
}

#[test]
fn a_damaged_key_does_not_cost_the_list() {
    let page = format!("{}/file/file0001", folder_link());
    let key = FileKey::from_bytes(&file_key([1; 8])).unwrap();
    let source = Source::Host { host: "mega".into(), page: page.clone(), key: Some(key.clone()) };
    let saved = serde_json::to_value(&source).unwrap();
    assert_eq!(saved, json!({ "kind": "host", "host": "mega", "page": page, "key": key.encode() }));
    assert_eq!(serde_json::from_value::<Source>(saved).unwrap(), source);
    assert_eq!(of(&source), Some(key.clone()));
    for damaged in [json!("short"), json!(5), Value::Null] {
        let back: Source = serde_json::from_value(json!({ "kind": "host", "host": "mega", "page": page, "key": damaged })).unwrap();
        assert_eq!(of(&back), None);
    }
    // Lists from before, and other sites, have none; a file's own link has it.
    let older: Source = serde_json::from_value(json!({ "kind": "host", "host": "mega", "page": file_link("AAAAbbbb", &file_key([1; 8])) })).unwrap();
    assert_eq!(of(&older), Some(key));
    let other: Source = serde_json::from_value(json!({ "kind": "host", "host": "example", "page": "https://a.example/f" })).unwrap();
    assert!(of(&other).is_none() && !serde_json::to_string(&other).unwrap().contains("key"));
    assert!(!format!("{source:?}").contains(&base64(&file_key([1; 8]))));
}

#[test]
fn only_mega_has_these_waits() {
    let mega = Source::Host { host: "mega".into(), page: folder_link(), key: None };
    let other = Source::Host { host: "example".into(), page: "https://a.example/f".into(), key: None };
    let said = |status: u16| format!("Recoverable error: Server returned error: {status}");
    assert_eq!(passing(&said(509), &mega, 0), Some(("Mega's transfer limit is reached", 1800)));
    assert_eq!(passing(&said(509), &mega, 9000), Some(("Mega's transfer limit is reached", 9000)));
    assert_eq!(passing(&said(503), &mega, 9000), Some(("Mega is busy (503)", 300)));
    assert!(passing(&said(500), &mega, 0).is_none() && passing(&said(509), &other, 0).is_none());
}
