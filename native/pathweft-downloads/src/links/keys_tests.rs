//! HOST-17 from a link to the finished file: the real engine and the real list, and a Mega of this process that has made-up files only.

use super::super::{Plan, Step, now};
use super::*;
use crate::mega::tests::{AES_KEY, KIB, MASTER, base64, content, file_key, folder_node, sealed, sealed_key, sealed_name};
use crate::resolver::web::{Clients, Web};
use crate::resolver::{Request, Session, Sessions, TorBoxScope};
use crate::rpc_client::RpcClient;
use aria2_core::filesystem::control_file::ControlFile;
use crate::settings::Settings;
use serde_json::{Map, json};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU16, AtomicU64, Ordering::SeqCst};
use std::sync::{Mutex, RwLock};
use std::time::Duration;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::sync::watch;

#[path = "parts_tests.rs"]
mod parts;
#[path = "private_tests.rs"]
mod private;
#[path = "torbox_transfer_tests.rs"]
mod torbox_transfer;

const FOLDER: &str = "FFFFffff";
/// So much of a file comes before a slow site waits.
const PART: usize = 512 * KIB;

struct Kept {
    name: &'static str,
    plain: Vec<u8>,
    /// What the file server has.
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
    /// Gives no ranges: the whole file each time.
    whole: AtomicBool,
    /// Sends the first byte of a file wrong.
    damaged: AtomicBool,
    /// So many more files are in the folder, all with the content of one.bin.
    many: AtomicU64,
    /// The questions to the API.
    questions: AtomicU64,
    /// Requests for a file that are not for its content: HEAD, or one byte.
    probes: AtomicU64,
    /// Where the requests for files began.
    sent: Mutex<Vec<usize>>,
}

impl Site {
    async fn start() -> Arc<Self> {
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        // The same cipher, so its name opens, and another check value.
        let mismatch = Kept { key: file_key([9; 8]), ..Kept::new("other.bin", 200 * KIB) };
        let short = Kept { coded: Vec::new(), ..Kept::new("short.bin", 200 * KIB) };
        let files = [("EEEEeeee", Kept::new("empty.txt", 0)), ("SSSSssss", short), ("AAAAbbbb", Kept::new("film.bin", 700 * KIB + 5)), ("BBBBbbbb", mismatch), ("CCCCdddd", Kept::new("film.bin", 100 * KIB)), ("file0001", Kept::new("one.bin", 300 * KIB)), ("file0002", Kept::new("two.bin", 3 * 1024 * KIB + 1))];
        let site = Arc::new(Self { port: listener.local_addr().unwrap().port(), files: files.into(), given: AtomicU64::new(0), oldest: AtomicU64::new(0), limit: Mutex::default(), refuses: AtomicU16::new(0), names: AtomicU64::new(0), slow: AtomicBool::new(false), whole: AtomicBool::new(false), damaged: AtomicBool::new(false), many: AtomicU64::new(0), questions: AtomicU64::new(0), probes: AtomicU64::new(0), sent: Mutex::default() });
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
                json!({ "h": id, "p": parent, "t": 0, "s": f.plain.len(), "a": sealed_name(f.name, &AES_KEY), "k": format!("top00000:{}", sealed_key(&f.key)) })
            };
            let mut nodes = vec![folder_node("top00000", "gone0000", "Shared"), folder_node("sub00000", "top00000", "Sub"), node("file0001", "top00000"), node("file0002", "sub00000")];
            let one = node("file0001", "top00000");
            nodes.extend((0..self.many.load(SeqCst)).map(|n| {
                let mut more = one.clone();
                (more["h"], more["a"]) = (json!(format!("m{n:07}")), json!(sealed_name(&format!("{n}.bin"), &AES_KEY)));
                more
            }));
            return json!([{ "f": nodes }]);
        }
        // A file of a folder is asked for in its folder only.
        let id = if address.ends_with(&format!("&n={FOLDER}")) { &asked["n"] } else { &asked["p"] };
        let id = id.as_str().map(|id| if id.starts_with('m') { "file0001" } else { id });
        let Some((id, f)) = id.and_then(|id| self.files.get_key_value(id)) else { return json!([-9]) };
        let mut answer = json!({ "s": f.plain.len(), "at": sealed_name(f.name, &AES_KEY) });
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
            self.questions.fetch_add(1, SeqCst);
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
        // One byte would be the engine's question whether the server gives ranges.
        if method == "GET" && range != Some((0, 1)) {
            self.sent.lock().unwrap().push(range.map_or(0, |r| r.0));
        } else {
            self.probes.fetch_add(1, SeqCst);
        }
        let range = range.filter(|(from, to)| from < to && !self.whole.load(SeqCst));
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
        let _ = stream.write_all(format!("HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\nContent-Length: {}\r\n{}Connection: close\r\n\r\n", to - from, if self.whole.load(SeqCst) { "" } else { "Accept-Ranges: bytes\r\n" }).as_bytes()).await;
        if method != "GET" {
            return;
        }
        for (n, part) in file[from..to].chunks(PART).enumerate() {
            while n > 0 && self.slow.load(SeqCst) {
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
            let mut part = part.to_vec();
            if n == 0 && from == 0 && self.damaged.load(SeqCst) {
                part[0] ^= 1;
            }
            if stream.write_all(&part).await.is_err() {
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
        Self::start_with(dir, site, connections, Default::default()).await
    }

    async fn start_with(dir: &Scratch, site: &Site, connections: u32, engine: std::collections::BTreeMap<String, String>) -> Self {
        Self::start_with_speed(dir, site, connections, engine, 0).await
    }

    async fn start_with_speed(dir: &Scratch, site: &Site, connections: u32, mut engine: std::collections::BTreeMap<String, String>, concurrent_below_kbps: u64) -> Self {
        let _ = rustls::crypto::ring::default_provider().install_default();
        let at_once = engine.remove("max-concurrent-downloads").map(|n| n.parse().unwrap());
        let mut settings = Settings { dir: dir.out().to_string_lossy().into_owned(), connections_per_server: connections, concurrent_below_kbps, engine, ..Default::default() };
        settings.max_concurrent = at_once.unwrap_or(settings.max_concurrent);
        // It is free until the engine takes it. Two tests that were given the same one would share an engine.
        static GIVEN: Mutex<std::collections::BTreeSet<u16>> = Mutex::new(std::collections::BTreeSet::new());
        let port = std::iter::repeat_with(|| crate::pick_free_loopback_port().unwrap()).find(|port| GIVEN.lock().unwrap().insert(*port)).unwrap();
        // The log file is one for the whole process, which other tests need.
        let argv = settings.build_aria2_argv(port, "s", &dir.0, None, &Default::default(), true).into_iter().filter(|a| !a.starts_with("--log"));
        let cli = aria2::app::cli::CliArgs::try_parse_from(argv).unwrap();
        let (permits, engine) = crate::start_engine(cli, concurrent_below_kbps != 0, &dir.0).unwrap();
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
        let request = Request { text: text.into(), files: Vec::new(), password, ..Default::default() };
        let id = sessions.start(Arc::new(web), public, request, &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
        let session = sessions.get(&id).unwrap();
        until("the links are read", async || session.done().then_some(())).await;
        session
    }

    async fn add(&self, session: &Session, count: usize) -> Vec<String> {
        let ids: Vec<usize> = (0..count).collect();
        let plan = Plan { dir: Some(self.out.clone()), start: "now".into(), ..Default::default() };
        let added = self.links.add(session.take(&ids), plan).await;
        assert!(added.errors.is_empty(), "{:?}", added.errors);
        added.jobs
    }

    /// The first link is not added, for this reason.
    async fn refuses(&self, session: &Session, why: &str) {
        let plan = Plan { dir: Some(self.out.clone()), start: "now".into(), ..Default::default() };
        let added = self.links.add(session.take(&[0]), plan).await;
        assert!(added.jobs.is_empty() && added.gids.is_empty() && added.errors.len() == 1 && added.errors[0].1.contains(why), "{:?}", added.errors);
        assert!(self.links.store().jobs.is_empty());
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

    /// What the engine keeps, answers and logs holds none of the keys, and neither does the list.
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
        assert!(!shown.contains(&base64(&MASTER)) && !keys.iter().any(|k| shown.contains(k)), "{shown}");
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
    assert_eq!(row("two.bin")["url"], json!(format!("https://mega.nz/folder/{FOLDER}/file/file0002")));
    assert!(!shown.to_string().contains(&base64(&MASTER)) && site.files.values().all(|f| !shown.to_string().contains(&base64(&f.key))));
    s.add(&session, 3).await;
    let rows = s.ended("complete", 3).await;
    // Its size came with its address, so the file is asked for at once.
    assert_eq!(site.probes.load(SeqCst), 0);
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
        let row = session.status()["packages"][0]["links"][0].clone();
        assert_eq!((&row["nofile"], &row["host"], &row["retry_at"]), (&json!(true), &json!("Mega"), &Value::Null));
        let detail = row["detail"].as_str().unwrap().to_string();
        assert!(detail.starts_with(why) && detail.contains("needs its password"), "{detail}");
        // It is no file, so it is not added, whoever asks for it.
        s.refuses(&session, why).await;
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
    let stopped = s.rpc.tell_stopped_all().await.unwrap();
    let summary: Vec<_> = stopped
        .iter()
        .map(|d| {
            let name = d["files"][0]["path"]
                .as_str()
                .and_then(|p| std::path::Path::new(p).file_name())
                .and_then(|n| n.to_str())
                .unwrap_or("");
            (
                d["gid"].as_str().unwrap_or(""),
                name,
                d["status"].as_str().unwrap_or(""),
                d["errorCode"].as_str().unwrap_or(""),
            )
        })
        .collect();
    assert!(
        stopped.iter().all(|d| d["status"] != "complete"),
        "#857 unexpected complete row in stopped list: {summary:?}"
    );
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
    s.links.store().limits.clear();
    // The server of the file names a time with its limit, or none.
    for (status, named, seconds, why) in [(509, 0, 1800, "Mega's transfer limit is reached"), (503, 0, 300, "Mega is busy (503)"), (509, 9000, 9000, "Mega's transfer limit is reached")] {
        site.refuses.store(status, SeqCst);
        site.names.store(named, SeqCst);
        s.add(&session, 1).await;
        let job = waits(seconds, why).await;
        assert!(s.links.remove(&job));
        // Another row for the file would wait for the same time.
        s.links.store().limits.clear();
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
    // Each has its key in its address; what was typed goes along with none.
    let found: Vec<_> = session.take(&[0, 1, 2, 3]).into_iter().filter_map(|(_, f)| f).collect();
    assert!(found.len() >= 3 && found.iter().all(|f| f.password.is_none() && f.url.contains('#')));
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
    assert_eq!(passing(&said(500), &mega, 9000), Some(("Mega has a fault at the moment (500)", 600)));
    assert!(passing(&said(404), &mega, 0).is_none() && [500, 503, 509].iter().all(|n| passing(&said(*n), &other, 0).is_none()));
}

#[test]
fn a_sites_limit_of_connections_holds() {
    let map = |n: Option<&str>| n.map(|n| Map::from_iter(["max-connection-per-server", "split"].map(|k| (k.to_string(), json!(n))))).unwrap_or_default();
    // The page's number, the download's own, the site's limit.
    for (page, own, most, n) in [(16, None, 10, "10"), (4, None, 10, "4"), (4, Some("16"), 10, "10"), (16, Some("3"), 10, "3"), (16, Some("3"), 1, "1"), (16, Some("1"), 10, "1")] {
        let mut o = map(Some(&page.to_string()));
        at_most(&mut o, &map(own), Some(most));
        assert_eq!((&o["max-connection-per-server"], &o["split"]), (&json!(n), &json!(n)), "{page} {own:?} {most}");
        assert_eq!(o.get("use-head"), (n == "1").then_some(&json!("false")));
    }
    let mut o = map(Some("16"));
    at_most(&mut o, &map(Some("3")), None);
    assert_eq!(o, map(Some("16")));
}

#[tokio::test]
async fn a_limit_while_the_link_is_looked_at_keeps_its_time() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    // DL-38: another file of the same name is there already.
    let session = s.resolve(&file_link("CCCCdddd", &site.files["CCCCdddd"].key)).await;
    s.add(&session, 1).await;
    s.ended("complete", 1).await;
    *site.limit.lock().unwrap() = Some((7200, "-17"));
    let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
    let row = session.status()["packages"][0]["links"][0].clone();
    let at = row["retry_at"].as_u64().unwrap();
    assert!(at > now() + 7100 && at <= now() + 7200 && row["nofile"] == false && row["host"] == "Mega", "{row}");
    let asked = site.questions.load(SeqCst);
    let job = s.add(&session, 1).await.remove(0);
    tokio::time::sleep(Duration::from_secs(1)).await;
    let kept = s.links.store().jobs.iter().find(|j| j.id == job).map(|j| (j.step == Step::Waiting, j.after, j.note.clone()));
    let (waits, after, note) = kept.unwrap();
    assert!(waits && after == at && note.contains("transfer limit"), "{after} {note}");
    assert_eq!(site.questions.load(SeqCst), asked, "it asked before its time");
    // Resume does not bypass the transfer limit (#716).
    *site.limit.lock().unwrap() = None;
    s.links.resume(&job).await.unwrap();
    tokio::time::sleep(Duration::from_secs(1)).await;
    assert_eq!(site.questions.load(SeqCst), asked, "Resume asked before limit ended");
    s.end().await;
    // Neither does a restart.
    let s = Service::start(&dir, &site, 4).await;
    s.links.resume(&job).await.unwrap();
    tokio::time::sleep(Duration::from_secs(1)).await;
    assert_eq!(site.questions.load(SeqCst), asked, "restart + Resume asked before limit ended");
    // Once the limit ends, it completes once.
    crate::links::LATER.set(7300);
    s.ended("complete", 1).await;
    assert_eq!(site.questions.load(SeqCst), asked + 1);
    let has = |name: &str, id: &str| std::fs::read(s.out.join(name)).unwrap() == site.files[id].plain;
    assert!(has("film.bin", "CCCCdddd") && has("film (2).bin", "AAAAbbbb"), "two sizes are two files");
    crate::links::LATER.set(0);
    s.end().await;
}

/// DL-38 (#598): a typed name is another file's, and the size is only known once the busy wait is over; then one whose name was free when it was added.
#[tokio::test]
async fn a_typed_name_is_looked_at_again_when_it_starts() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let typed = |name: &str, start: &str| Plan { dir: Some(s.out.clone()), options: Map::from_iter([("out".to_string(), json!(name))]), start: start.into(), ..Default::default() };
    let session = s.resolve(&file_link("CCCCdddd", &site.files["CCCCdddd"].key)).await;
    s.links.add(session.take(&[0]), typed("mine.bin", "now")).await;
    s.ended("complete", 1).await;
    *site.limit.lock().unwrap() = Some((7200, "-3"));
    let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
    let job = s.links.add(session.take(&[0]), typed("mine.bin", "now")).await.jobs.remove(0);
    *site.limit.lock().unwrap() = None;
    s.links.resume(&job).await.unwrap();
    let completed = s.ended("complete", 2).await;
    let has = |name: &str, id: &str| {
        let path = s.out.join(name);
        let bytes = std::fs::read(&path).unwrap_or_else(|e| {
            let entries: Vec<_> = std::fs::read_dir(&s.out)
                .ok()
                .into_iter()
                .flatten()
                .flatten()
                .map(|entry| entry.file_name().to_string_lossy().into_owned())
                .collect();
            let result_paths: Vec<_> = completed
                .iter()
                .map(|d| (d["gid"].as_str().unwrap_or(""), d["status"].as_str().unwrap_or(""), d["files"][0]["path"].as_str().unwrap_or("")))
                .collect();
            panic!("#831 phase=initial_typed_name failed to read {path:?} (fixture={id}): {e}; out_dir={entries:?}; completed={result_paths:?}");
        });
        assert_eq!(bytes, site.files[id].plain, "#831 phase=initial_typed_name content mismatch for {path:?} (fixture={id})");
        true
    };
    assert!(has("mine.bin", "CCCCdddd") && has("mine (2).bin", "AAAAbbbb"), "two sizes are two files");

    // Whole, and begun for another size.
    for (n, begun) in [(3, false), (4, true)] {
        let name = format!("late{n}.bin");
        let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
        let job = s.links.add(session.take(&[0]), typed(&name, "paused")).await.jobs.remove(0);
        std::fs::write(s.out.join(&name), b"another").unwrap();
        let control = ControlFile::control_path_for(&s.out.join(&name));
        if begun {
            let mut c = ControlFile::open_or_create(&control, 20, 1).await.unwrap();
            c.record_completed_prefix(7);
            c.save().await.unwrap();
        }
        s.links.resume(&job).await.unwrap();
        s.ended("complete", n).await;
        assert!(std::fs::read(s.out.join(&name)).unwrap() == b"another" && control.exists() == begun, "{begun}");
        assert!(has(&format!("late{n} (2).bin"), "AAAAbbbb"), "{begun}");
    }
    s.end().await;
}

/// DL-38 (#598, #606): the size a plain link was found with is all that tells its file from another one, as the site tells the engine none before
/// it sends the file.
#[tokio::test]
async fn a_plain_link_keeps_the_size_it_was_found_with() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    std::fs::create_dir_all(&s.out).unwrap();
    // The new file, whether the other one was only begun, and whether that one comes after the link was added.
    for (n, (file, begun, late)) in [(&b"abcdefgh"[..], true, false), (b"abcdefgh", true, true), (b"abcdefgh", false, true), (b"", false, false), (b"", false, true)].into_iter().enumerate() {
        let name = format!("plain{n}.bin");
        let other = async || {
            std::fs::write(s.out.join(&name), b"abc").unwrap();
            if begun {
                let mut c = ControlFile::open_or_create(&ControlFile::control_path_for(&s.out.join(&name)), 20, 1).await.unwrap();
                c.record_completed_prefix(3);
                c.save().await.unwrap();
            }
        };
        if !late {
            other().await;
        }
        let mut found = crate::resolver::Found::default();
        (found.kind, found.url, found.name) = (crate::resolver::Kind::Direct, crate::resume_tests::site_with(file, false).await.0, Some(name.clone()));
        (found.size, found.state) = (Some(file.len() as u64), crate::resolver::State::Online);
        let plan = Plan { dir: Some(s.out.clone()), start: if late { "paused" } else { "now" }.into(), ..Default::default() };
        let gid = s.links.add(vec![(0, Some(found))], plan).await.gids.remove(0);
        if late {
            other().await;
            s.rpc.call("aria2.unpause", vec![json!(gid)]).await.unwrap();
        }
        s.ended("complete", n + 1).await;
        let control = ControlFile::control_path_for(&s.out.join(&name));
        assert!(std::fs::read(s.out.join(&name)).unwrap() == b"abc" && control.exists() == begun, "{n}");
        let own = |path: &std::path::Path| path.file_name().unwrap().to_string_lossy().starts_with(&format!("plain{n}")) && *path != s.out.join(&name) && *path != control;
        let new: Vec<_> = std::fs::read_dir(&s.out).unwrap().map(|e| e.unwrap().path()).filter(|p| own(p)).collect();
        assert!(new.len() == 1 && std::fs::read(&new[0]).unwrap() == file, "{n}: {new:?}");
    }
    s.end().await;
}

/// DL-38 (#598): a paused plain link has asked nothing yet, and another download learns the same name meanwhile.
#[tokio::test]
async fn a_paused_plain_link_is_no_mirror_of_another_size() {
    for (size, one_file) in [(900 * KIB, false), (8, false), (0, false), (700 * KIB + 5, true)] {
        let (dir, site) = (Scratch::new(), Site::start().await);
        let s = Service::start(&dir, &site, 4).await;
        let mega = &site.files["AAAAbbbb"].plain;
        let file: &'static [u8] = Box::leak(if one_file { mega.clone() } else { vec![7; size] }.into_boxed_slice());
        let mut found = crate::resolver::Found::default();
        (found.kind, found.url, found.name) = (crate::resolver::Kind::Direct, crate::resume_tests::site_with(file, false).await.0, Some("film.bin".into()));
        (found.size, found.state) = (Some(size as u64), crate::resolver::State::Online);
        let paused = Plan { dir: Some(s.out.clone()), start: "paused".into(), ..Default::default() };
        let gid = s.links.add(vec![(0, Some(found))], paused).await.gids.remove(0);
        *site.limit.lock().unwrap() = Some((7200, "-3"));
        let session = s.resolve(&file_link("AAAAbbbb", &site.files["AAAAbbbb"].key)).await;
        let job = s.add(&session, 1).await.remove(0);
        *site.limit.lock().unwrap() = None;
        s.links.resume(&job).await.unwrap();
        if one_file {
            until("it is a mirror", async || s.links.store().jobs.is_empty().then_some(())).await;
            assert!(s.links.store().downloads[&gid].mirrors.several());
        } else {
            s.ended("complete", 1).await;
            assert!(!s.out.join("film.bin").exists() && std::fs::read(s.out.join("film (2).bin")).unwrap() == *mega, "{size}");
        }
        s.rpc.call("aria2.unpause", vec![json!(gid)]).await.unwrap();
        s.ended("complete", if one_file { 1 } else { 2 }).await;
        assert!(std::fs::read(s.out.join("film.bin")).unwrap() == file && s.out.join("film (2).bin").exists() != one_file, "{size}");
        s.end().await;
    }
}

/// A folder, and a link with two keys of which only Mega's answer shows the right one: no file until then, and the user looks again.
#[tokio::test]
async fn a_limit_before_the_files_are_known_is_no_file_yet() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let key = site.files["AAAAbbbb"].key;
    let mut wrong = key;
    wrong[0] ^= 1;
    for (text, typed, names) in [(folder_link(), None, vec!["one.bin", "two.bin"]), (file_link("AAAAbbbb", &wrong), Some(base64(&key)), vec!["film.bin"])] {
        *site.limit.lock().unwrap() = Some((7200, "-17"));
        let session = s.resolve_with(&text, typed.clone()).await;
        let row = session.status()["packages"][0]["links"][0].clone();
        assert!(row["nofile"] == true && row["host"] == "Mega" && row["retry_at"].as_u64().unwrap() > now() + 7100, "{row}");
        s.refuses(&session, "transfer limit").await;
        // Nobody asks by itself.
        let asked = site.questions.load(SeqCst);
        tokio::time::sleep(Duration::from_millis(500)).await;
        assert_eq!(site.questions.load(SeqCst), asked);
        *site.limit.lock().unwrap() = None;
        let session = s.resolve_with(&text, typed).await;
        let mut found: Vec<String> = session.take(&[0, 1]).into_iter().filter_map(|(_, f)| f?.name).collect();
        found.sort();
        assert_eq!(found, names);
        let done = s.rpc.tell_stopped_all().await.unwrap().len();
        s.add(&session, 1).await;
        s.ended("complete", done + 1).await;
    }
    assert!(std::fs::read(s.out.join("film.bin")).unwrap() == site.files["AAAAbbbb"].plain);
    s.end().await;
}

#[tokio::test]
async fn a_limit_while_the_address_is_renewed_keeps_what_there_is() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    site.slow.store(true, SeqCst);
    let s = Service::start(&dir, &site, 1).await;
    let session = s.resolve(&format!("{}/file/file0002", folder_link())).await;
    s.add(&session, 1).await;
    let (gid, _) = s.has_more(0).await;
    s.rpc.call("aria2.pause", vec![json!(gid)]).await.unwrap();
    until("it is paused", async || s.rpc.tell_status(&gid).await.ok().filter(|d| d["status"] == "paused" && d["stopping"] != "true")).await;
    site.oldest.store(site.given.load(SeqCst), SeqCst);
    *site.limit.lock().unwrap() = Some((7200, "-17"));
    s.rpc.call("aria2.unpause", vec![json!(gid)]).await.unwrap();
    let job = until("it waits for the limit", async || {
        let list = s.links.store();
        let job = list.jobs.iter().find(|j| j.step == Step::Waiting && j.after > now() + 7000)?;
        assert!(job.note.contains("transfer limit") && job.had > 0, "{}", job.note);
        Some(job.id.clone())
    })
    .await;
    *site.limit.lock().unwrap() = None;
    site.slow.store(false, SeqCst);
    let before = site.sent.lock().unwrap().len();
    // Pause and Resume do not end the wait, and Mega is not asked (#707).
    let asked = site.questions.load(SeqCst);
    s.links.pause(Some(&job), true).unwrap();
    s.links.resume(&job).await.unwrap();
    until("it waits again", async || s.links.store().jobs.iter().any(|j| j.id == job && j.after > now() + 7000 && j.note.contains("transfer limit")).then_some(())).await;
    assert_eq!((site.questions.load(SeqCst), site.sent.lock().unwrap().len()), (asked, before));
    // Afterwards it goes on where it was, with a new address.
    {
        let mut list = s.links.store();
        list.limits.clear();
        list.jobs[0].after = 0;
    }
    s.links.wake_all();
    s.ended("complete", 1).await;
    assert!(std::fs::read(s.out.join("two.bin")).unwrap() == site.files["file0002"].plain);
    let sent = site.sent.lock().unwrap()[before..].to_vec();
    assert!(!sent.is_empty() && sent.iter().all(|from| *from > 0), "it began anew: {sent:?}");
    s.end().await;
}

#[tokio::test]
async fn a_damaged_file_is_fetched_again_under_a_new_name() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let file = &site.files["AAAAbbbb"];
    site.damaged.store(true, SeqCst);
    let session = s.resolve(&file_link("AAAAbbbb", &file.key)).await;
    s.add(&session, 1).await;
    let row = s.ended("error", 1).await.remove(0);
    assert_eq!(row["errorCode"], "32", "{row}");
    site.damaged.store(false, SeqCst);
    s.links.resume(row["gid"].as_str().unwrap()).await.unwrap();
    s.ended("complete", 1).await;
    assert!(std::fs::read(s.out.join("film (2).bin")).unwrap() == file.plain);
    // What came first is left to the user.
    assert!(std::fs::read(s.out.join("film.bin")).unwrap() != file.plain);
    s.end().await;
}

/// MEGA-R8, with the same wrong value each time.
#[tokio::test]
async fn a_damaged_file_is_deleted_or_fetched_again_as_chosen() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let file = &site.files["AAAAbbbb"];
    let choose = |what: &str| s.links.settings.write().unwrap().mega.damaged = what.into();
    site.damaged.store(true, SeqCst);
    // Once more, and no third time for the same value; then it is deleted.
    choose("again_delete");
    let session = s.resolve(&file_link("AAAAbbbb", &file.key)).await;
    s.add(&session, 1).await;
    until("it is given up", async || s.links.store().downloads.values().any(|h| h.settled() && h.note.contains("deleted")).then_some(())).await;
    assert_eq!(site.given.load(SeqCst), 2);
    assert!(!s.out.join("film.bin").exists() && !s.out.join("film (2).bin").exists());
    // The user starts it again: it is counted anew and has its own name, and the good one stays.
    let row = s.ended("error", 1).await.remove(0);
    s.links.resume(row["gid"].as_str().unwrap()).await.unwrap();
    until("it was fetched again", async || (site.given.load(SeqCst) >= 4).then_some(())).await;
    until("it is given up again", async || s.links.store().downloads.values().any(|h| h.settled() && h.note.contains("deleted")).then_some(())).await;
    choose("again_keep");
    let row = s.ended("error", 1).await.remove(0);
    let had = site.given.load(SeqCst);
    s.links.resume(row["gid"].as_str().unwrap()).await.unwrap();
    until("it is asked for once more", async || (site.given.load(SeqCst) >= had + 2).then_some(())).await;
    site.damaged.store(false, SeqCst);
    until("it ends", async || s.links.store().downloads.values().any(Handed::settled).then_some(())).await;
    // Whichever came last is there under its own name.
    assert!(s.out.join("film.bin").exists() && !s.out.join("film (2).bin").exists());
    s.end().await;
}

/// #715: removing a settled damaged download and adding the same link anew gives it its own first retry.
#[tokio::test]
async fn a_removed_and_readded_damaged_download_gets_its_own_retry() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    let file = &site.files["AAAAbbbb"];
    s.links.settings.write().unwrap().mega.damaged = "again_delete".into();
    site.damaged.store(true, SeqCst);
    let session = s.resolve(&file_link("AAAAbbbb", &file.key)).await;
    s.add(&session, 1).await;
    until("first download settles after one retry", async || s.links.store().downloads.values().any(|h| h.settled() && h.note.contains("deleted")).then_some(())).await;
    assert_eq!(site.given.load(SeqCst), 2);
    let row = s.ended("error", 1).await.remove(0);
    s.rpc.remove_download_result(row["gid"].as_str().unwrap()).await.unwrap();
    // Add the same link anew: it must get its own first retry (2 more fetches -> 4 total).
    let session = s.resolve(&file_link("AAAAbbbb", &file.key)).await;
    s.add(&session, 1).await;
    for _ in 0..500 {
        if site.given.load(SeqCst) >= 4 {
            break;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    if site.given.load(SeqCst) < 4 {
        let (jobs, downloads) = {
            let st = s.links.store();
            (
                st.jobs.len(),
                st.downloads.iter().map(|(g, h)| (g.clone(), h.settled(), h.note.clone())).collect::<Vec<_>>(),
            )
        };
        let stopped = s.rpc.tell_stopped_all().await;
        panic!(
            "re-added download did not retry: given={} jobs={} downloads={:?} stopped={:?}",
            site.given.load(SeqCst),
            jobs,
            downloads,
            stopped
        );
    }
    s.end().await;
}

#[tokio::test]
async fn an_empty_file_is_whole_and_an_empty_answer_is_not() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    let s = Service::start(&dir, &site, 4).await;
    // DL-38: 0 is a size, so a file that is not empty is another one (#606).
    std::fs::create_dir_all(&s.out).unwrap();
    std::fs::write(s.out.join("empty.txt"), b"mine").unwrap();
    let session = s.resolve(&file_link("EEEEeeee", &site.files["EEEEeeee"].key)).await;
    s.add(&session, 1).await;
    s.ended("complete", 1).await;
    assert_eq!((std::fs::read(s.out.join("empty.txt")).unwrap(), std::fs::read(s.out.join("empty (2).txt")).unwrap()), (b"mine".to_vec(), Vec::new()));
    let session = s.resolve(&file_link("SSSSssss", &site.files["SSSSssss"].key)).await;
    s.add(&session, 1).await;
    until("it is no success", async || {
        let waits = s.links.store().jobs.iter().any(|j| j.name == "short.bin" && j.step == Step::Waiting && j.after > now());
        let failed = s.rpc.tell_stopped_all().await.ok()?.iter().any(|d| d["status"] == "error");
        (waits || failed).then_some(())
    })
    .await;
    assert_eq!(s.rpc.tell_stopped_all().await.unwrap().iter().filter(|d| d["status"] == "complete").count(), 1);
    s.end().await;
}

#[tokio::test]
async fn a_server_without_ranges_sends_the_whole_file() {
    let (dir, site) = (Scratch::new(), Site::start().await);
    site.whole.store(true, SeqCst);
    let s = Service::start(&dir, &site, 4).await;
    let session = s.resolve(&format!("{}/file/file0002", folder_link())).await;
    s.add(&session, 1).await;
    s.ended("complete", 1).await;
    assert!(std::fs::read(s.out.join("two.bin")).unwrap() == site.files["file0002"].plain);
    s.end().await;
}
