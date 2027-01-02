//! What the Downloads page and other programs both ask for although neither runs all the time (docs/DOWNLOADS-PARITY.md, Contract 7): the
//! speeds of the last five minutes, the notes about unpacking, and what goes on once a name that was allowed can be reached (DL-32, PROG-25).

use super::{Links, Source, Step, Store, Work, now};
use super::torrent_files::FileId;
use crate::mega::link::{self, MegaLink};
use crate::testing::OVERRIDES;
use aria2_protocol::bittorrent::magnet::{PRIVATE_MARK, is_marked_private};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet, VecDeque};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tokio::sync::watch;
use url::Url;

const SPEEDS_KEPT: u64 = 300;
const SAMPLE: Duration = Duration::from_secs(2);
/// Pathweft tells its notes every 15 seconds; later than this it does not run.
const NOTES_HOLD: u64 = 60;
/// How long a name that was allowed is waited for: other PCs and programs keep the old answer for a while.
const PATIENCE: u64 = 300;
pub(super) const LOOK_EVERY: Duration = Duration::from_secs(5);

/// Seconds since 1970, down and up in bytes a second.
type Sample = (u64, u64, u64);

#[derive(Default)]
pub(super) struct Shared {
    speeds: Mutex<HashMap<String, VecDeque<Sample>>>,
    notes: Mutex<(u64, BTreeMap<String, String>)>,
}

/// A download that goes on by itself once this name has an address.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
struct Allowed {
    id: String,
    name: String,
    at: u64,
}

/// Downloads that stand on a name without an address.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub(super) struct Names {
    /// Paused by Pathweft because the name is blocked, not by a person.
    stopped: BTreeSet<String>,
    allowed: Vec<Allowed>,
    /// Started by a person or a program although the name is blocked: not stopped again.
    #[serde(skip)]
    pub(super) by_hand: BTreeSet<String>,
}

impl Names {
    pub(super) fn is_empty(&self) -> bool {
        self.stopped.is_empty() && self.allowed.is_empty()
    }

    /// A person or a program pauses or resumes it (None: all): it no longer goes on by itself.
    pub(super) fn left_to_the_user(&mut self, id: Option<&str>) {
        match id {
            Some(id) => self.forget(id),
            None => (self.stopped, self.allowed) = Default::default(),
        }
    }

    pub(super) fn left_to_the_user_except(&mut self, held: &std::collections::BTreeMap<String, String>) {
        self.stopped.retain(|id| held.contains_key(id));
        self.allowed.retain(|a| held.contains_key(&a.id));
    }

    fn forget(&mut self, id: &str) {
        self.stopped.remove(id);
        self.allowed.retain(|a| a.id != id);
    }
}

/// What a download is looked up with once more.
pub struct Again {
    pub text: String,
    pub password: Option<String>,
    pub file: Option<PathBuf>,
    pub dir: PathBuf,
    /// The one file of a torrent that is meant.
    pub index: Option<usize>,
}

fn covers(rule: &str, name: &str) -> bool {
    let (rule, name) = (rule.to_ascii_lowercase(), name.to_ascii_lowercase());
    name == rule || name.strip_suffix(&rule).is_some_and(|before| before.ends_with('.'))
}

/// One moment for all. One that does not run has a speed of 0 until nothing else of it is left.
fn record(all: &mut HashMap<String, VecDeque<Sample>>, at: u64, running: &[(String, u64, u64)]) {
    for (id, down, up) in running {
        all.entry(id.clone()).or_default().push_back((at, *down, *up));
    }
    let on: HashSet<&str> = running.iter().map(|(id, ..)| id.as_str()).collect();
    all.retain(|id, s| {
        let runs = on.contains(id.as_str());
        if !runs {
            s.push_back((at, 0, 0));
        }
        while s.front().is_some_and(|x| x.0 + SPEEDS_KEPT < at) {
            s.pop_front();
        }
        runs || s.iter().any(|x| x.1 > 0 || x.2 > 0)
    });
}

/// Without a proxy, which looks names up itself.
async fn has_address(name: &str) -> bool {
    if let Some(file) = &OVERRIDES.names {
        return std::fs::read_to_string(file).is_ok_and(|t| t.lines().any(|l| l.trim() == name));
    }
    let Ok(url) = Url::parse(&format!("https://{name}/")) else { return false };
    matches!(tokio::time::timeout(Duration::from_secs(5), crate::resolver::web::unresolved_name(&url)).await, Ok(None))
}

/// The link with what opens it, or why there is none.
fn link_of(source: &Source) -> Result<String, String> {
    match source {
        Source::Host { page, .. } => match link::parse(page) {
            Some(MegaLink::Refused(_)) => Err("The key of the folder it came from is not kept; give the folder's link again".into()),
            _ => Ok(page.clone()),
        },
        Source::Direct { url, .. } => Ok(url.clone()),
        Source::TorBox { .. } => Err("It came out of the TorBox account; give its first link again".into()),
    }
}

impl Links {
    pub(super) async fn speed_loop(self: Arc<Self>, mut shutdown: watch::Receiver<bool>) {
        loop {
            tokio::select! {
                stop = shutdown.changed() => if stop.is_err() || *shutdown.borrow() { return },
                _ = tokio::time::sleep(SAMPLE) => {}
            }
            // An answer that is missing is a gap.
            let Ok(active) = self.rpc.call_checked("aria2.tellActive", vec![json!(["gid", "downloadSpeed", "uploadSpeed"])]).await else { continue };
            let number = |d: &Value, name: &str| d[name].as_str().and_then(|s| s.parse().ok()).unwrap_or(0);
            let mut running: Vec<(String, u64, u64)> = active.as_array().into_iter().flatten().filter_map(|d| Some((d["gid"].as_str()?.to_string(), number(d, "downloadSpeed"), number(d, "uploadSpeed")))).collect();
            let at = now();
            running.extend(self.store().jobs.iter().filter(|j| j.step == Step::Fetching && !j.paused).map(|j| (j.id.clone(), j.remote_speed(at), 0)));
            record(&mut self.shared.speeds.lock().unwrap_or_else(|e| e.into_inner()), at, &running);
        }
    }

    /// DET-2: `[seconds since 1970, down, up]` of the last five minutes; nothing while the service did not run.
    pub fn speeds(&self, id: &str) -> Value {
        json!(self.shared.speeds.lock().unwrap_or_else(|e| e.into_inner()).get(id).cloned().unwrap_or_default())
    }

    /// What Pathweft's window says about unpacking, all of it each time.
    pub fn set_unpack_notes(&self, notes: BTreeMap<String, String>) {
        *self.shared.notes.lock().unwrap_or_else(|e| e.into_inner()) = (now(), notes);
    }

    /// Null when Pathweft does not run: then nobody knows.
    pub(super) fn unpack_notes(&self) -> Option<BTreeMap<String, String>> {
        let n = self.shared.notes.lock().unwrap_or_else(|e| e.into_inner());
        (n.0 + NOTES_HOLD >= now()).then(|| n.1.clone())
    }

    /// Changes `names` and writes it down, or leaves it as it was.
    pub(super) fn change_names<T>(&self, change: impl FnOnce(&mut Store) -> T) -> Result<T, String> {
        let mut s = self.store();
        let before = (s.names.clone(), s.jobs.clone());
        let told = change(&mut s);
        if before.0 == s.names {
            return Ok(told);
        }
        if let Err(e) = self.write(&mut s) {
            tracing::warn!("{e}");
            (s.names, s.jobs) = before;
            return Err("The list of downloads could not be saved, so nothing was changed".into());
        }
        Ok(told)
    }

    /// DL-32: the job asks a site whose name is blocked; it waits for a rule and not for the next try. False when a person paused or started it.
    pub fn stop_for_name(&self, id: &str) -> Result<usize, String> {
        let stopped = self.change_names(|s| {
            let by_hand = s.names.by_hand.contains(id);
            let j = s.jobs.iter_mut().find(|j| !by_hand && j.id == id && j.step != Step::Failed && !j.paused && !j.unresolved.is_empty())?;
            j.paused = true;
            s.names.stopped.insert(id.into());
            Some(())
        })?;
        if stopped.is_some() {
            self.cancel_in_flight(id);
        }
        Ok(usize::from(stopped.is_some()))
    }

    /// PROG-25: a rule lets `domain` through now. These downloads, each with the name it stood on, go on as soon as it has an address. One that a
    /// person has paused is left alone. Tells which.
    pub fn name_allowed(&self, domain: &str, downloads: &BTreeMap<String, String>) -> Result<Vec<String>, String> {
        let at = now();
        let told = self.change_names(|s| {
            let mut going = Vec::new();
            for (id, name) in downloads.iter().filter(|(_, name)| covers(domain, name)) {
                let theirs = s.jobs.iter().any(|j| j.id == *id && j.paused && j.step != Step::Failed) && !s.names.stopped.contains(id);
                if theirs || id.starts_with("job-") && !s.jobs.iter().any(|j| j.id == *id) {
                    continue;
                }
                s.names.allowed.retain(|a| a.id != *id);
                s.names.allowed.push(Allowed { id: id.clone(), name: name.clone(), at });
                going.push(id.clone());
            }
            going
        })?;
        self.wake_all();
        Ok(told)
    }

    /// A person starts it: nothing else does.
    pub fn started_by_hand(&self, id: &str) {
        let _ = self.change_names(|s| s.names.left_to_the_user(Some(id)));
    }

    /// Whether it still stands as it did when its name was allowed.
    async fn still_stopped(&self, id: &str) -> Option<bool> {
        if id.starts_with("job-") {
            return Some(self.store().jobs.iter().any(|j| j.id == id && (j.paused || j.step == Step::Failed || j.step == Step::Waiting && j.after > now())));
        }
        self.rpc.tell_status(id).await.ok().map(|d| d["status"] == "error")
    }

    pub(super) async fn follow_names(&self) {
        let due = {
            let mut guard = self.store();
            let s = &mut *guard;
            s.names.by_hand.retain(|id| s.jobs.iter().any(|j| j.id == *id));
            if s.names.is_empty() {
                return;
            }
            // What is no longer in the list, or runs again, needs no note.
            let paused: BTreeSet<String> = s.jobs.iter().filter(|j| j.paused).map(|j| j.id.clone()).collect();
            s.names.stopped.retain(|id| paused.contains(id));
            s.names.allowed.clone()
        };
        let direct = !self.settings().proxy.enabled;
        let mut looked: HashMap<String, bool> = HashMap::new();
        for a in due {
            // After its time it stays as it is, for the user to resume.
            let over = a.at + PATIENCE < now();
            if !over && direct {
                let there = match looked.get(&a.name) {
                    Some(there) => *there,
                    None => has_address(&a.name).await,
                };
                looked.insert(a.name.clone(), there);
                if !there {
                    continue;
                }
            }
            let over = over || match self.still_stopped(&a.id).await {
                Some(still) => !still,
                None => continue, // the engine did not answer
            };
            if !over && let Err(e) = self.resume_row(&a.id, false).await {
                tracing::info!("After {} was allowed: {}", a.name, aria2_core::session::session_entry::text_for_log(&e));
                continue;
            }
            let _ = self.change_names(|s| {
                s.names.allowed.retain(|x| *x != a);
                s.names.by_hand.remove(&a.id);
            });
        }
    }

    /// For the list: what stands on a blocked name, and what goes on by itself.
    pub(super) fn names_told(s: &Store) -> (Value, Value) {
        (json!(s.names.stopped), json!(s.names.allowed.iter().map(|a| &a.id).collect::<Vec<_>>()))
    }

    /// REM-6, Contract 8: what the service itself holds of a download, with what opens it, and the folder it is in.
    pub async fn again(&self, id: &str) -> Result<Again, String> {
        let Some(f) = FileId::parse(id) else { return self.again_whole(id).await };
        let gid = self.store().moved.get(&f.gid).map_or_else(|| f.gid.clone(), |(to, _)| to.clone());
        let mut again = self.again_whole(&gid).await?;
        let files = self.torrent_files(&gid).await.unwrap_or_default();
        if let Some(dir) = files.iter().find(|t| t.index == f.index).and_then(|t| t.place.parent()) {
            again.dir = dir.into();
        }
        again.index = Some(f.index);
        Ok(again)
    }

    async fn again_whole(&self, id: &str) -> Result<Again, String> {
        let held = {
            let s = self.store();
            let id = s.moved.get(id).map_or(id, |(to, _)| to);
            if let Some(j) = s.jobs.iter().find(|j| j.id == id) {
                let (text, file) = match &j.work {
                    Work::File { source } => (link_of(source)?, None),
                    Work::Magnet { link } => (link.clone(), None),
                    Work::Link { link, .. } => (link.clone(), None),
                    Work::Torrent { path } => (String::new(), Some(path.clone())),
                };
                return Ok(Again { text, password: j.password.clone(), file, dir: j.dir.clone(), index: None });
            }
            s.downloads.get(id).map(|h| (link_of(&h.source), h.password.clone()))
        };
        let d = self.rpc.tell_status(id).await.map_err(|_| "It is no longer in the list; look at the list again".to_string())?;
        let dir = PathBuf::from(d["dir"].as_str().unwrap_or("").replace('/', "\\"));
        if let Some((link, password)) = held {
            return Ok(Again { text: link?, password, file: None, dir, index: None });
        }
        // An address of a private torrent that is no magnet is its tracker's, with the user's key (#863).
        let address = || d["files"][0]["uris"][0]["uri"].as_str().filter(|uri| d["pathweftPrivate"] != "true" || is_magnet(uri)).map(|uri| address_of(&d, uri));
        let text = magnet_of(&d).or_else(address).ok_or("No link is available for this download")?;
        Ok(Again { text, password: None, file: None, dir, index: None })
    }
}

/// A torrent by its hash, name and own trackers, also when its files are not listed yet (#863).
pub(super) fn magnet_of(d: &Value) -> Option<String> {
    let hash = d["infoHash"].as_str().filter(|h| !h.is_empty())?;
    let mut query = url::form_urlencoded::Serializer::new(String::new());
    if let Some(name) = d["bittorrent"]["info"]["name"].as_str().filter(|name| !name.is_empty()) {
        query.append_pair("dn", name);
    }
    for tracker in d["pathweftTrackers"].as_array().into_iter().flatten().flat_map(|tier| tier.as_array().into_iter().flatten()).filter_map(Value::as_str) {
        query.append_pair("tr", tracker);
    }
    if d["pathweftPrivate"] == "true" {
        query.extend_pairs(PRIVATE_MARK.split_once('='));
    }
    let more = query.finish();
    Some(format!("magnet:?xt=urn:btih:{hash}{}{more}", if more.is_empty() { "" } else { "&" }))
}

fn is_magnet(uri: &str) -> bool {
    uri.get(..8).is_some_and(|start| start.eq_ignore_ascii_case("magnet:?"))
}

/// An address of this download. The magnet it was added with may lack the mark of a private torrent (#854).
pub(super) fn address_of(d: &Value, uri: &str) -> String {
    if is_magnet(uri) && d["pathweftPrivate"] == "true" && !is_marked_private(uri) { format!("{uri}&{PRIVATE_MARK}") } else { uri.to_string() }
}

/// `{ id: name }` as sent.
pub fn texts(v: &Value) -> BTreeMap<String, String> {
    v.as_object().unwrap_or(&Map::new()).iter().filter_map(|(k, v)| Some((k.clone(), v.as_str()?.to_string()))).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::links::replacement::tests::{mock_rpc, test_links};

    #[test]
    fn five_minutes_are_kept_and_what_stands_still_is_forgotten() {
        let mut all = HashMap::new();
        for at in (1000..1400).step_by(2) {
            record(&mut all, at, &[("a".into(), 5, 1)]);
        }
        assert_eq!((all["a"].front().unwrap().0, all["a"].back().unwrap()), (1098, &(1398, 5, 1)));
        // Paused: the line falls to 0 and stays there until the five minutes are over.
        record(&mut all, 1400, &[]);
        assert_eq!(all["a"].back(), Some(&(1400, 0, 0)));
        record(&mut all, 1399 + SPEEDS_KEPT, &[]);
        assert!(all.is_empty());
        // One that runs without a byte is there too.
        record(&mut all, 2000, &[("b".into(), 0, 0)]);
        assert_eq!(all["b"].len(), 1);
    }

    #[test]
    fn a_rule_covers_its_name_and_those_below() {
        assert!(covers("a.example", "a.example") && covers("a.example", "CDN.a.example"));
        assert!(!covers("a.example", "ba.example") && !covers("cdn.a.example", "a.example"));
    }

    #[test]
    fn a_torrent_is_looked_up_by_its_hash_and_trackers() {
        let d = json!({ "infoHash": "ab12", "bittorrent": { "info": { "name": "My set" } }, "pathweftTrackers": [["https://t.example/announce"], ["udp://u.example:1"]] });
        assert_eq!(magnet_of(&d).as_deref(), Some("magnet:?xt=urn:btih:ab12&dn=My+set&tr=https%3A%2F%2Ft.example%2Fannounce&tr=udp%3A%2F%2Fu.example%3A1"));
        assert_eq!(magnet_of(&json!({ "infoHash": "ab12", "pathweftPrivate": "true" })).as_deref(), Some("magnet:?xt=urn:btih:ab12&x.private=1"));
        assert!(magnet_of(&json!({ "infoHash": "" })).is_none());
    }

    fn job(id: &str, paused: bool) -> Value {
        json!({ "id": id, "work": { "kind": "file", "source": { "kind": "host", "host": "h", "page": "https://a.example/1" } }, "name": "a", "dir": "D:\\Out", "paused": paused, "unresolved": "cdn.a.example" })
    }

    #[tokio::test]
    async fn what_a_person_paused_does_not_go_on_with_the_name() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        *l.store() = serde_json::from_value(json!({ "jobs": [job("job-1", false), job("job-2", false), job("job-3", true)] })).unwrap();
        assert_eq!((l.stop_for_name("job-1"), l.stop_for_name("job-2"), l.stop_for_name("job-3")), (Ok(1), Ok(1), Ok(0)));
        l.pause(Some("job-2"), true).unwrap();
        let all = ["job-1", "job-2", "job-3", "job-4"].map(|id| (id.to_string(), "cdn.a.example".to_string())).into();
        assert_eq!(l.name_allowed("other.example", &all), Ok(vec![]));
        assert_eq!(l.name_allowed("a.example", &all), Ok(vec!["job-1".to_string()]));
        // Written down for the service that starts next.
        let kept: Store = serde_json::from_slice(&std::fs::read(l.data_dir().join("links.json")).unwrap()).unwrap();
        assert_eq!(kept.names, l.store().names);
        assert_eq!(l.still_stopped("job-1").await, Some(true));
        // Its time is over: it stays paused, and a person decides.
        l.store().names.allowed[0].at = now() - PATIENCE - 1;
        l.follow_names().await;
        assert!(l.store().names.allowed.is_empty() && l.store().jobs[0].paused);
        // Resumed by hand it is no longer Pathweft's pause.
        l.pause(Some("job-1"), false).unwrap();
        assert!(l.store().names.is_empty());
        // And although it stands on that name again, it is not stopped again.
        l.store().jobs[0].unresolved = "cdn.a.example".into();
        assert_eq!(l.stop_for_name("job-1"), Ok(0));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn notes_about_unpacking_end_with_the_window() {
        let (l, dir) = test_links(mock_rpc(|_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": [] })).await);
        assert_eq!(l.unpack_notes(), None);
        l.set_unpack_notes(BTreeMap::from([("a".to_string(), "Unpacked".to_string())]));
        assert_eq!(l.unpack_notes().unwrap()["a"], "Unpacked");
        l.shared.notes.lock().unwrap().0 -= NOTES_HOLD + 1;
        assert_eq!(l.unpack_notes(), None);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[tokio::test]
    async fn what_opens_a_link_is_looked_up_with_it() {
        let status = json!({ "status": "complete", "dir": "D:/Out", "files": [{ "uris": [{ "uri": "https://cdn.example/signed?x=1" }] }] });
        let (l, dir) = test_links(mock_rpc(move |_, _| json!({ "jsonrpc": "2.0", "id": "pathweft", "result": status })).await);
        *l.store() = serde_json::from_value(json!({ "downloads": { "a": { "source": { "kind": "host", "host": "h", "page": "https://a.example/1?key=2" } } }, "jobs": [job("job-1", false)] })).unwrap();
        let again = l.again("a").await.unwrap();
        assert_eq!((again.text.as_str(), again.dir), ("https://a.example/1?key=2", PathBuf::from("D:\\Out")));
        assert_eq!(l.again("job-1").await.unwrap().text, "https://a.example/1");
        assert_eq!(l.again("b").await.unwrap().text, "https://cdn.example/signed?x=1");
        let _ = std::fs::remove_dir_all(&dir);
    }
}
