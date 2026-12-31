//! DL-46: a download whose site is busy or out of reach for the moment waits and is tried again by itself. The waits follow
//! JDownloader (https://github.com/mycodedoesnotcompile2/jdownloader_mirror, XFileSharingProBasic), which asks a site that
//! answered 503 again after a quarter of an hour, however often.

use super::engine::{done, replacement_status, typed_header};
use super::mirrors::{Mirror, Mirrors, address_failed, declared, exact, folder_and_name, site_name};
use super::replacement::{Next, SIZE};
use super::magnet_retry::is_unnamed;
use super::{Handed, Links, Source, Store, Work, key_of, keys, now};
use crate::modules::byparr::{self, detect_retryable_http_status, http_status};
use crate::resolver::text::signed_in;
use crate::resolver::web::unresolved_name;
use crate::testing::OVERRIDES;
use serde_json::{Map, Value, json};
use std::sync::Arc;
use std::time::Duration;
use url::Url;

/// Minutes before the next try; a try that brought more of the file starts them over.
const WAITS: [u64; 4] = [2, 5, 10, 15];
/// A site that says it is busy is asked without end; one that gives no answer at all about a day long.
pub(super) const OUT_OF_REACH: u32 = 100;

pub(super) fn wait(times: u32) -> u64 {
    60 * WAITS[(times as usize).min(WAITS.len() - 1)]
}

/// The words for a failure that passes, and whether the site itself answered so. None for one that stays.
pub(super) fn passing(d: &Value, site: &str) -> Option<(String, bool)> {
    let message = d["errorMessage"].as_str().unwrap_or("");
    if let Some(status) = http_status(message) {
        return match status {
            429 | 503 => Some((format!("{site} is busy ({status})"), true)),
            408 | 500 | 502 | 504 | 520..=530 => Some((format!("{site} has a fault at the moment ({status})"), true)),
            _ => None,
        };
    }
    // The engine has one code for all that goes wrong on the way; these stay as they are.
    let small = message.to_ascii_lowercase();
    // A name without an address comes with the code of a file that could not be written.
    if small.contains("name resolve error") {
        return Some((format!("The connection to {site} failed"), false));
    }
    let stays = ["proxy requires", "proxy auth", "redirect", "invalid http", "not satisfiable"].iter().any(|w| small.contains(w));
    match d["errorCode"].as_str() {
        Some("2") => Some((format!("{site} did not answer in time"), false)),
        Some("6") if !stays => Some((format!("The connection to {site} failed"), false)),
        _ => None,
    }
}

/// The same with what the source's own site means by it, and the wait it wants, in seconds (HOST-17).
fn passing_at(d: &Value, source: &Source) -> Option<(String, bool, Option<u64>)> {
    if let Some((why, seconds)) = keys::passing(d["errorMessage"].as_str().unwrap_or(""), source, aria2_core::util::pathweft_crypt::limit_left()) {
        return Some((why.into(), true, Some(seconds)));
    }
    passing(d, &site_name(source)).map(|(why, answered)| (why, answered, None))
}

/// The words of a row that goes on by itself in a moment.
const RENEWING: &str = "Getting a fresh link";
pub(super) const STARTING: &str = "Starting again";
pub(super) const ANOTHER: &str = "Going on with another address";

/// What becomes of a failed download, asked by the part that does it and by every list that shows it.
#[derive(Debug, PartialEq)]
pub(super) enum Way {
    /// An address for one request did not go on where the file stopped: once more from the beginning.
    FromZero,
    /// It passes: the reason, and whether the site itself answered so.
    Later(String, bool),
    NextMirror,
    /// Its address ran out: a fresh one.
    Refresh,
    /// Everything was tried.
    Over,
    /// Nothing can be done about this failure by itself.
    Stays,
}

pub(super) fn way(h: &Handed, d: &Value) -> Way {
    if h.settled() || folder_and_name(d).is_none() {
        return Way::Over;
    }
    let had = done(d);
    let status = replacement_status(d["errorMessage"].as_str().unwrap_or(""));
    let one_use = h.retry_after_416(status, had);
    if one_use == Some(true) {
        return Way::FromZero;
    }
    if one_use.is_none() {
        if let Some((why, answered, _)) = passing_at(d, &h.source).filter(|(_, answered, _)| *answered || h.silence_left(had)) {
            return Way::Later(why, answered);
        }
    }
    let expired = matches!(status, Some(401 | 403 | 404 | 410)) && !matches!(h.source, Source::Direct { .. });
    let fresh = expired && one_use.is_none() && h.may_refresh(had);
    // DL-36: with nothing more to come from this address it is the next one's turn.
    if h.mirrors.several() && !fresh && (one_use.is_some() || address_failed(d)) {
        return Way::NextMirror;
    }
    match fresh {
        true => Way::Refresh,
        _ if one_use.is_some() || !h.may_refresh(had) => Way::Over,
        _ => Way::Stays,
    }
}

/// The addresses of a row of the engine, each once.
pub(super) fn addresses(d: &Value) -> Vec<&str> {
    let mut all: Vec<&str> = Vec::new();
    for u in crate::rpc_client::first_file(d)["uris"].as_array().into_iter().flatten().filter_map(|u| u["uri"].as_str()) {
        if !all.contains(&u) {
            all.push(u);
        }
    }
    all
}

/// Whether a row the engine had from the start is one that can wait here: one file with addresses that may be written down.
fn can_wait(d: &Value) -> bool {
    let from = addresses(d);
    d.get("infoHash").is_none() && crate::rpc_client::is_single_file(d) && !from.is_empty() && !from.iter().any(|a| signed_in(a))
}

#[cfg(test)]
mod summary_tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn addresses_and_can_wait_work_from_pathweft_files_summary() {
        let row = json!({
            "gid": "1",
            "pathweftFiles": {
                "count": 1,
                "selectedCount": 1,
                "first": { "index": "1", "path": "D:/Out/a.bin", "length": "10", "completedLength": "0", "uris": [{ "uri": "https://a.test/f.bin", "status": "used" }] }
            }
        });
        assert_eq!(addresses(&row), vec!["https://a.test/f.bin"]);
        assert!(can_wait(&row));
    }
}

fn direct(url: &str, referer: Option<String>) -> Source {
    Source::Direct { url: url.into(), referer, cookie: None }
}

/// The size the site declared for this try. What the engine says of a playlist is worked out from its bit rate and is no file's size.
fn site_said(d: &Value) -> u64 {
    let playlist = |a: &&str| Url::parse(a).is_ok_and(|u| u.path().to_ascii_lowercase().ends_with(".m3u8"));
    if addresses(d).iter().any(playlist) { 0 } else { declared(d) }
}

/// The size of a plain link's next try: as its options have it, or else as its row told it.
pub(super) fn size_again(d: &Value, options: &Map<String, Value>) -> u64 {
    exact(options.get(SIZE)).map_or_else(|| site_said(d), |size| size.0)
}

impl Links {
    /// #612: the size the site declared for a try that failed is this file's from now on, in the options of every next try and in the list. With
    /// several addresses the one it was found with stays, as it tells a page from the file, and so does that of an encrypted file, which
    /// comes with its key. Every next try gets its options through here.
    pub(super) fn believe(&self, gid: &str, d: &Value, options: &mut Map<String, Value>) {
        let total = site_said(d);
        if d["status"] != "error" || total == 0 || d.get("infoHash").is_some() {
            return;
        }
        let mut list = self.store();
        let s = &mut *list;
        let owner = s.owner(gid);
        let stays = |mirrors: &Mirrors, source: &Source| mirrors.several() || keys::of(source).is_some();
        if let Some(h) = s.downloads.get_mut(&owner) {
            if stays(&h.mirrors, &h.source) {
                return;
            }
            (h.size, h.size_precision, h.empty) = (total, None, false);
        } else if let Some(j) = s.jobs.iter_mut().find(|j| j.gid == gid) {
            // It ended before it was handed over.
            if matches!(&j.work, Work::File { source } if stays(&j.mirrors, source)) {
                return;
            }
            (j.size, j.size_precision) = (total, None);
        } else if addresses(d).len() > 1 {
            return;
        }
        options.insert(SIZE.into(), json!(total.to_string()));
    }
}

impl Handed {
    fn silence_left(&self, had: u64) -> bool {
        had > self.had || self.silent < OUT_OF_REACH
    }

    /// Counts this try and says when the next one is: after `pause` seconds when the site's own rule names them.
    fn waits(&mut self, had: u64, why: String, answered: bool, pause: Option<u64>) -> Next {
        if had > self.had {
            (self.busy, self.silent) = (0, 0);
        }
        let pause = OVERRIDES.busy_wait.filter(|_| answered).or(pause).unwrap_or_else(|| wait(self.busy));
        self.busy += 1;
        self.silent = if answered { 0 } else { self.silent + 1 };
        if self.mirrors.several() {
            self.mirrors.later(why, pause, now());
            return Next::Mirror(self.mirrors.next(now()).unwrap_or(0));
        }
        self.note = why;
        Next::Later(pause)
    }
}

impl Links {
    /// The words for a failed row that goes on by itself; None for one that failed for good. Lists show the first as waiting.
    pub(super) fn coming_back(&self, s: &Store, d: &Value) -> Option<String> {
        let gid = d["gid"].as_str().unwrap_or("");
        if s.moving.contains_key(gid) {
            return Some(STARTING.into());
        }
        let Some(h) = s.downloads.get(gid) else {
            let stays = self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).contains(gid);
            return (!stays && !self.magnets.held(gid) && can_wait(d)).then(|| passing(d, &site_name(&direct(addresses(d)[0], None)))).flatten().map(|(why, _)| self.magnets.words(gid, why));
        };
        if h.renewing {
            return Some(RENEWING.into());
        }
        if let Some(why) = self.fetched_again(h, d) {
            return Some(why.into());
        }
        match way(h, d) {
            Way::FromZero | Way::Refresh => Some(RENEWING.into()),
            Way::Later(why, _) => Some(why),
            Way::NextMirror => h.mirrors.another_open().then(|| ANOTHER.into()),
            Way::Over | Way::Stays => None,
        }
    }

    /// Whether the engine has to be asked about these failed rows: not for those whose end is known.
    pub(super) fn may_come_back(&self, failed: &[String]) -> bool {
        let s = self.store();
        let stays = self.stays_failed.lock().unwrap_or_else(|e| e.into_inner());
        failed.iter().any(|g| !stays.contains(g) && !s.replaced.contains(g) && !s.moving.contains_key(g) && !s.downloads.get(g).is_some_and(Handed::settled))
    }

    /// Whether one of these complete rows may hold a page in place of its file: it has another address and was not looked at yet, or it may
    /// be handed over before the engine has answered (#470).
    pub(super) fn may_be_a_page(&self, complete: &[String]) -> bool {
        let s = self.store();
        complete.iter().any(|g| s.adding().any(|a| a == g) || s.downloads.get(g).is_some_and(|h| h.mirrors.several() && !h.settled()))
    }

    /// Those of the failed and complete rows that go on by themselves, with what they wait for.
    pub(super) fn returning(&self, s: &Store, failed: &[String], complete: &[String], stopped: &[Value]) -> Map<String, Value> {
        let rows = stopped.iter().filter_map(|d| {
            let gid = d["gid"].as_str().filter(|g| !s.replaced.contains(*g))?;
            let why = match d["status"].as_str() {
                Some("error") if failed.iter().any(|f| f == gid) => self.coming_back(s, d)?,
                Some("complete") if complete.iter().any(|c| c == gid) => s.page_instead(gid, d)?,
                _ => return None,
            };
            Some((gid.to_string(), json!(why)))
        });
        rows.chain(s.moving.keys().map(|g| (g.clone(), json!(STARTING)))).collect()
    }

    pub(super) fn stays(&self, gid: &str) {
        self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).insert(gid.to_string());
    }

    /// Puts it back among the waiting ones. True when that has to be tried again in the next round.
    pub(super) async fn again_later(self: &Arc<Self>, d: &Value) -> bool {
        match self.kept_options(d["gid"].as_str().unwrap_or(""), d).await {
            Ok(options) => !self.wait_again(d, options).await,
            Err(_) => true,
        }
    }

    /// Nothing is awaited before the row is in the list of the waiting ones. False when it could not be written down.
    pub(super) async fn wait_again(self: &Arc<Self>, d: &Value, options: Map<String, Value>) -> bool {
        let (gid, had) = (d["gid"].as_str().unwrap_or(""), done(d));
        let Some((source, account_user)) = self.store().downloads.get(gid).map(|h| (h.source.clone(), h.account_user.clone())) else { return false };
        let (Some((why, answered, pause)), Some((dir, name))) = (passing_at(d, &source), folder_and_name(d)) else { return false };
        if let Some(seconds) = pause.filter(|_| http_status(d["errorMessage"].as_str().unwrap_or("")) == Some(509)) {
            self.limit_met(&source, &account_user, seconds);
        }
        match self.back_to_waiting(gid, had, &dir, &name, options, |h| h.waits(had, why, answered, pause)).await {
            Ok(id) => {
                if let Some(url) = addresses(d).first().and_then(|u| Url::parse(u).ok()).filter(|_| !answered && !self.settings().proxy.enabled) {
                    self.look_up(id, source, url);
                }
                true
            }
            Err(e) => {
                tracing::warn!("{e}");
                false
            }
        }
    }

    /// DL-32: Pathweft looks a name without an address up in Control D's log and stops the tries when it is blocked. The other
    /// downloads don't wait for it.
    fn look_up(self: &Arc<Self>, id: String, source: Source, url: Url) {
        let links = Arc::clone(self);
        let Some(after) = self.store().waits_for(&id, &source) else { return };
        tokio::spawn(async move {
            let Ok(_turn) = links.lookups.acquire().await else { return };
            if links.store().waits_for(&id, &source) != Some(after) {
                return;
            }
            let Ok(Some(name)) = tokio::time::timeout(Duration::from_secs(5), unresolved_name(&url)).await else { return };
            let noted = links.store().note_unresolved(&id, &source, after, &name);
            if noted {
                let _ = links.save();
            }
        });
    }

    /// The same for a plain link the engine had from the start. True when it has to be looked at again: Byparr tries it first, or
    /// something could not be read or written.
    pub(super) async fn plain_again_later(self: &Arc<Self>, d: &Value) -> bool {
        let gid = d["gid"].as_str().unwrap_or("");
        if self.stays_failed.lock().unwrap_or_else(|e| e.into_inner()).contains(gid) {
            return false;
        }
        if !can_wait(d) || passing(d, "").is_none() || folder_and_name(d).is_none() {
            self.stays(gid);
            return false;
        }
        if is_unnamed(d) {
            self.magnet_again(gid).await;
            return false;
        }
        let byparrs = detect_retryable_http_status(d["errorMessage"].as_str().unwrap_or("")).is_some();
        if byparrs && self.settings().byparr.enabled && !byparr::is_done_with(gid) {
            return true;
        }
        let Ok(options) = self.kept_options(gid, d).await else { return true };
        // Its password is not kept anywhere, so it could only be refused.
        if ["http-user", "ftp-user"].iter().any(|k| options.get(*k).and_then(Value::as_str).is_some_and(|u| !u.is_empty())) {
            self.stays(gid);
            return false;
        }
        let named = done(d) > 0 || options.contains_key("out");
        let referer = typed_header(&options.clone().into_iter().collect(), "referer");
        let from: Vec<Source> = addresses(d).into_iter().map(|u| direct(u, referer.clone())).collect();
        let mut mirrors = Mirrors::default();
        mirrors.add(Mirror::new(from[0].clone(), None), from[1..].iter().map(|s| Mirror::new(s.clone(), None)).collect());
        let h = Handed {
            source: from[0].clone(),
            note: String::new(),
            refreshed: false,
            had: 0,
            restart_416_used: false,
            single_use: false,
            mirrors,
            key: if named { crate::rpc_client::first_file(d)["path"].as_str().map(key_of).unwrap_or_default() } else { String::new() },
            size: size_again(d, &options),
            size_precision: None,
            damage: Default::default(),
            account_user: String::new(),
            empty: false,
            busy: 0,
            silent: 0,
            renewing: false,
            at: now(),
            password: None,
        };
        // A mirror may have made it a row of this list while its options were read.
        self.store().downloads.entry(gid.to_string()).or_insert(h);
        if self.wait_again(d, options).await {
            return false;
        }
        let mut s = self.store();
        if s.downloads.get(gid).is_some_and(|h| !h.mirrors.several()) {
            s.downloads.remove(gid);
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::super::replacement::job_for;
    use super::super::{Job, Step};
    use super::*;
    use std::path::Path;

    fn failed(code: &str, message: &str) -> Value {
        json!({ "gid": "1", "status": "error", "errorCode": code, "errorMessage": message })
    }

    #[test]
    fn only_what_passes_is_tried_again() {
        let words = |code: &str, message: &str| passing(&failed(code, message), "Site");
        assert_eq!(words("29", "Recoverable error: Server returned error: 503"), Some(("Site is busy (503)".into(), true)));
        assert_eq!(words("8", "Recoverable error: Server returned error: 500"), Some(("Site has a fault at the moment (500)".into(), true)));
        assert_eq!(words("2", "Recoverable error: Connection timeout"), Some(("Site did not answer in time".into(), false)));
        assert_eq!(words("6", "Recoverable error: Temporary network failure: connection reset"), Some(("The connection to Site failed".into(), false)));
        for (code, message) in [("3", "Recoverable error: Server returned error: 404"), ("6", "Recoverable error: Server returned error: 403"), ("9", "Fatal error: Insufficient disk space"), ("6", "Too many redirects"), ("8", "HTTP error: 416")] {
            assert_eq!(words(code, message), None, "{message}");
        }
    }

    #[test]
    fn the_waits_grow_to_a_quarter_of_an_hour() {
        assert_eq!([0, 1, 2, 3, 4, 500].map(wait), [120, 300, 600, 900, 900, 900]);
    }

    fn handed(busy: u32) -> Handed {
        serde_json::from_value(json!({ "source": { "kind": "direct", "url": "https://a.example/f.zip" }, "note": "a.example is busy (503)", "busy": busy, "key": "k" })).unwrap()
    }

    #[test]
    fn it_waits_with_its_reason_over_a_restart_and_the_user_starts_it_at_once() {
        let job = job_for("job-1".into(), handed(3), 7, Path::new("out"), "f.zip", Map::new(), Next::Later(900));
        let mut job: Job = serde_json::from_value(serde_json::to_value(&job).unwrap()).unwrap();
        assert!(job.step == Step::Waiting && job.after > now() + 890 && job.note == "a.example is busy (503)" && !job.unnamed);
        assert_eq!((job.busy, job.had, job.again), (3, 7, true));
        job.anew();
        assert_eq!((job.busy, job.after), (0, 0));
        // What the user starts again begins with the short wait.
        assert_eq!(job_for("job-2".into(), handed(3), 0, Path::new("out"), "f.zip", Map::new(), Next::Restart).busy, 0);
    }

    #[test]
    fn a_file_whose_name_is_not_known_yet_gets_the_sites_name() {
        let mut h = handed(1);
        h.key.clear();
        assert!(job_for("job-1".into(), h.clone(), 0, Path::new("out"), "get.php", Map::new(), Next::Later(120)).unnamed);
        assert!(!job_for("job-1".into(), h, 5, Path::new("out"), "f.zip", Map::new(), Next::Later(120)).unnamed);
    }

    #[test]
    fn an_older_list_has_no_count() {
        let s: Store = serde_json::from_value(json!({ "downloads": { "1": { "source": { "kind": "direct", "url": "https://a.example/f" } } } })).unwrap();
        assert_eq!(s.downloads["1"].busy, 0);
    }

    fn row(code: &str, message: &str, done: &str) -> Value {
        json!({ "gid": "1", "status": "error", "errorCode": code, "errorMessage": message, "completedLength": done, "files": [{ "path": "D:/Out/f.zip", "uris": [{ "uri": "https://a.example/f.zip" }] }] })
    }

    const BUSY: (&str, &str) = ("29", "Recoverable error: Server returned error: 503");
    const SILENT: (&str, &str) = ("2", "Recoverable error: Connection timeout");

    #[test]
    fn a_busy_site_uses_up_no_silence() {
        let mut h = handed(0);
        for n in 0..150 {
            assert_eq!(way(&h, &row(BUSY.0, BUSY.1, "0")), Way::Later("a.example is busy (503)".into(), true), "{n}");
            assert!(matches!(h.waits(0, "busy".into(), true, None), Next::Later(_)));
        }
        assert_eq!((h.busy, h.silent), (150, 0));
        let silent = row(SILENT.0, SILENT.1, "0");
        for _ in 0..OUT_OF_REACH {
            assert_eq!(way(&h, &silent), Way::Later("a.example did not answer in time".into(), false));
            h.waits(0, "silent".into(), false, None);
        }
        assert_eq!(way(&h, &silent), Way::Stays);
        // More of the file, and it starts over.
        assert_eq!(way(&h, &row(SILENT.0, SILENT.1, "9")), Way::Later("a.example did not answer in time".into(), false));
        assert!(matches!(h.waits(9, "silent".into(), false, None), Next::Later(120)));
        assert_eq!((h.busy, h.silent), (1, 1));
    }

    #[test]
    fn each_failure_has_one_way() {
        let gone = row("3", "Recoverable error: Server returned error: 404", "0");
        assert_eq!(way(&handed(0), &gone), Way::Stays);
        let mut h: Handed = serde_json::from_value(json!({ "source": { "kind": "host", "host": "example", "page": "https://a.example/file" } })).unwrap();
        assert_eq!(way(&h, &gone), Way::Refresh);
        h.refreshed = true;
        assert_eq!(way(&h, &gone), Way::Over);
        h.single_use = true;
        let refused = row("8", "HTTP error: 416", "0");
        assert_eq!(way(&h, &refused), Way::FromZero);
        h.restart_416_used = true;
        assert_eq!(way(&h, &refused), Way::Over);
        let mut h = handed(0);
        h.mirrors.add(Mirror::new(h.source.clone(), None), vec![Mirror::new(direct("https://b.example/f.zip", None), None)]);
        assert_eq!(way(&h, &gone), Way::NextMirror);
        // The next one, when the one in use is busy.
        assert!(matches!(h.waits(0, "busy".into(), true, None), Next::Mirror(1)));
    }

    #[test]
    fn host_with_silent_payload_ends_after_out_of_reach_handovers() {
        let dir = std::env::temp_dir().join(format!("pathweft-retry-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let _ = rustls::crypto::ring::default_provider().install_default();
        let rpc = crate::rpc_client::RpcClient::new(1, "s").unwrap();
        let clients = Arc::new(std::sync::RwLock::new(crate::resolver::web::Clients::new(Default::default()).unwrap()));
        let settings = Arc::new(std::sync::RwLock::new(crate::settings::Settings::default()));
        let links = Links::new(rpc, clients, settings, Default::default(), &dir, Default::default()).unwrap();
        let mut h: Handed = serde_json::from_value(json!({
            "source": { "kind": "host", "host": "example", "page": "https://a.example/file" }
        })).unwrap();
        let silent = row(SILENT.0, SILENT.1, "0");
        let nameless = row("17", "IO error: Name resolve error: DNS resolution failed for a.example: No such host is known. (os error 11001)", "0");
        assert_eq!(way(&h, &nameless), Way::Later("The connection to a.example failed".into(), false));
        assert_eq!(way(&h, &row("17", "IO error: Access is denied. (os error 5)", "0")), Way::Stays);
        for n in 0..OUT_OF_REACH {
            assert_eq!(way(&h, &silent), Way::Later("a.example did not answer in time".into(), false), "try {n}");
            let next = h.waits(0, "silent".into(), false, None);
            let job = job_for(format!("job-{n}"), h, 0, Path::new("out"), "f.zip", Map::new(), next);
            let gid = format!("gid-{n}");
            links.handed(&job, &gid, false, false);
            h = links.store().downloads.remove(&gid).unwrap();
            assert_eq!(h.silent, n + 1);
        }
        assert_eq!(way(&h, &silent), Way::Stays);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn an_address_with_a_sign_in_is_not_written_down() {
        assert!(can_wait(&row(BUSY.0, BUSY.1, "0")));
        for address in ["https://me:secret@a.example/f.zip", "ftp://me@a.example/f.zip"] {
            let mut d = row(BUSY.0, BUSY.1, "0");
            d["files"][0]["uris"][0]["uri"] = json!(address);
            assert!(!can_wait(&d), "{address}");
        }
    }
}
