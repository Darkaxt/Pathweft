//! One file by several addresses (docs/DOWNLOADS-MIRRORS.md): which one is asked next, and links that turn out to be the same file.

use super::engine::{NotGiven, done};
use super::{Handed, Job, Links, Source, Step, Store, Work, key_of, keys, now, path_key, unique};
use super::replacement::SIZE;
use super::retry::{ANOTHER, addresses};
use crate::mega::link::shown as without_key;
use crate::resolver::text::{same_size, signed_in};
use crate::resolver::{Found, Kind, host_by_id};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};
use std::borrow::Cow;
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use url::Url;

/// What a site wants before it gives the file (DL-36); an address that wants less goes first.
pub(super) const WAIT: u8 = 1;
pub(super) const CAPTCHA: u8 = 2;
/// Its wait was sat out and it wants another.
const AGAIN: u8 = 3;

/// Before an address whose name had none is asked once more, in seconds.
const NAME_LOOK: u64 = 15;

/// Options that belong to one address: they do not go to another site, and are there again when it is its turn once more.
const ITS_OWN: [&str; 10] = ["header", super::in_memory::KEPT, "user-agent", "referer", "max-connection-per-server", "split", "use-head", "http-user", "ftp-user", "always-resume"];

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub(super) struct Mirror {
    source: Source,
    #[serde(default)]
    rank: u8,
    /// The wait it starts with, in seconds.
    #[serde(default)]
    wait: u64,
    /// Not before this time (seconds since 1970).
    #[serde(default)]
    after: u64,
    /// It gave no file this round.
    #[serde(default)]
    ended: bool,
    #[serde(default)]
    said: String,
    #[serde(default, serialize_with = "super::in_memory::written")]
    own: Map<String, Value>,
    /// Its own tries in a row that found it busy, and those without any answer (DL-46).
    #[serde(default)]
    busy: u32,
    #[serde(default)]
    silent: u32,
    #[serde(default)]
    no_link: u32,
    /// Its name that has no address, for as long as it waits because of it (DL-32).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    unresolved: String,
    #[serde(skip)]
    password: Option<String>,
}

impl Mirror {
    /// Its site tells the size of a file exactly, also that of an empty one.
    pub(super) fn tells_size(&self) -> bool {
        keys::of(&self.source).is_some()
    }

    pub fn new(source: Source, password: Option<String>) -> Self {
        Self { source, rank: 0, wait: 0, after: 0, ended: false, said: String::new(), own: Map::new(), busy: 0, silent: 0, no_link: 0, unresolved: String::new(), password }
    }

    /// What a job brings to the download it turned out to belong to.
    pub fn from_job(j: &Job) -> Vec<Self> {
        match &j.work {
            Work::File { source } if !j.mirrors.several() => vec![Self::new(source.clone(), j.password.clone())],
            _ => j.mirrors.list.clone(),
        }
    }

    pub fn of(f: &Found) -> Option<Self> {
        let source = match &f.kind {
            Kind::Direct => Source::Direct { url: f.url.clone(), referer: f.referer.clone(), cookie: f.cookie.clone() },
            Kind::Host(host) => Source::Host { host: host.to_string(), page: f.url.clone(), key: f.key.clone() },
            _ => return None,
        };
        Some(Self::new(source, f.password.clone()))
    }
}

/// The addresses of one file in the order they were given, and the one in use. Empty for a download with one address.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
pub(super) struct Mirrors {
    #[serde(default)]
    list: Vec<Mirror>,
    #[serde(default)]
    at: usize,
}

impl Mirrors {
    pub fn several(&self) -> bool {
        self.list.len() > 1
    }

    /// Takes in more addresses beside the one in use; gives the first that was not known.
    pub fn add(&mut self, current: Mirror, more: Vec<Mirror>) -> Option<usize> {
        if self.list.is_empty() {
            self.list.push(current);
        }
        let mut first = None;
        for m in more {
            if self.list.iter().any(|k| same_address(&k.source, &m.source)) {
                continue;
            }
            first = first.or(Some(self.list.len()));
            self.list.push(m);
        }
        if !self.several() {
            *self = Self::default();
        }
        first
    }

    /// The one to ask now: what wants nothing, then the shortest wait, then a CAPTCHA; the one in use stays when equal.
    pub fn next(&self, now: u64) -> Option<usize> {
        let open = self.list.iter().enumerate().filter(|(_, m)| !m.ended);
        open.min_by_key(|(i, m)| (m.rank, m.wait + m.after.saturating_sub(now), *i != self.at, *i)).map(|(i, _)| i)
    }

    /// The one in use wants something first; whether another goes before it. One that was chosen knowing that is not left again.
    fn wants(&mut self, rank: u8, wait: u64, now: u64) -> Option<usize> {
        let at = self.at;
        let m = self.list.get_mut(at).filter(|m| m.rank < rank)?;
        (m.rank, m.wait) = (rank, wait);
        self.next(now).filter(|to| *to != at)
    }

    /// The one in use gave no file.
    pub fn ended(&mut self, said: String) {
        if let Some(m) = self.list.get_mut(self.at) {
            (m.ended, m.said) = (true, said);
        }
    }

    /// The one in use names a time.
    pub fn later(&mut self, said: String, seconds: u64, now: u64) {
        if let Some(m) = self.list.get_mut(self.at) {
            m.rank = if m.rank >= WAIT { AGAIN } else { WAIT };
            (m.wait, m.after, m.said) = (0, now + seconds, said);
            m.unresolved.clear();
        }
    }

    /// Whether one of them is a page of a supported site.
    pub fn at_a_site(&self) -> bool {
        self.list.iter().any(|m| matches!(m.source, Source::Host { .. }))
    }

    /// All may be asked again.
    pub fn restart(&mut self) {
        for m in &mut self.list {
            (m.rank, m.wait, m.after, m.ended) = (0, 0, 0, false);
            m.said.clear();
        }
        self.forget_tries();
        self.forget_names();
    }

    pub fn forget_tries(&mut self) {
        self.list.iter_mut().for_each(|m| (m.busy, m.silent, m.no_link) = (0, 0, 0));
    }

    /// Only the user's own start does that: a start of the service keeps the names that had no address (#477).
    pub fn forget_names(&mut self) {
        self.list.iter_mut().for_each(|m| m.unresolved.clear());
    }

    /// The one in use gave a link: its name has an address.
    pub fn gave_a_link(&mut self) {
        if let Some(m) = self.list.get_mut(self.at) {
            m.unresolved.clear();
        }
    }

    /// When the one with this address is asked again, while it waits.
    fn waits_for(&self, source: &Source) -> Option<u64> {
        self.list.iter().find(|m| m.source == *source && !m.ended && m.after > 0).map(|m| m.after)
    }

    fn note_unresolved(&mut self, source: &Source, after: u64, name: &str) -> bool {
        let found = self.list.iter_mut().find(|m| m.source == *source && !m.ended && m.after == after);
        found.map(|m| m.unresolved = name.into()).is_some()
    }

    /// Whether an address beside the one in use may still be asked.
    pub fn another_open(&self) -> bool {
        self.list.iter().enumerate().any(|(i, m)| i != self.at && !m.ended)
    }

    /// What each said.
    pub fn words(&self) -> String {
        let mut all: Vec<&str> = Vec::new();
        for m in &self.list {
            if !m.said.is_empty() && !all.contains(&m.said.as_str()) {
                all.push(&m.said);
            }
        }
        all.join("; ")
    }

    /// Each address for Details (DL-45), as far as it is known here; none is asked for it.
    fn shown(&self, now: u64, at: &Now) -> Vec<Value> {
        if !self.several() {
            return Vec::new();
        }
        let row = |(i, m): (usize, &Mirror)| {
            let left = m.after.saturating_sub(now);
            let said = if i == self.at && !m.ended && !at.said.is_empty() { at.said } else { &m.said };
            let (state, seconds) = match m.rank {
                _ if m.ended => ("failed", 0),
                _ if i == self.at => (at.state, at.seconds),
                _ if left > 0 => ("wait", left),
                WAIT => ("wait", m.wait),
                CAPTCHA => ("captcha", 0),
                _ => ("open", 0),
            };
            json!({ "site": site_name(&m.source), "link": page(&m.source), "state": state, "seconds": seconds, "said": said })
        };
        self.list.iter().enumerate().map(row).collect()
    }

    /// "Mirror 2 of 3", empty for a download with one address.
    pub fn place(&self) -> String {
        if self.several() { format!("Mirror {} of {}", self.at + 1, self.list.len()) } else { String::new() }
    }
}

fn same_address(a: &Source, b: &Source) -> bool {
    match (a, b) {
        (Source::Direct { url: a, .. }, Source::Direct { url: b, .. }) => a == b,
        (Source::Host { host: a, page: p, .. }, Source::Host { host: b, page: q, .. }) => a == b && p == q,
        _ => a == b,
    }
}

/// The site's name as the rows show it.
pub(super) fn site_name(source: &Source) -> String {
    let (host, address) = match source {
        Source::Host { host, page, .. } => (host_by_id(host), page),
        Source::Direct { url, .. } => (None, url),
        Source::TorBox { .. } => return "TorBox".into(),
    };
    let Ok(url) = Url::parse(address) else { return "The site".into() };
    match host {
        Some(h) => h.name_at(&url).to_string(),
        None => url.host_str().unwrap_or("The site").to_string(),
    }
}

/// The address the user gave, without a key in it; the direct link behind it changes.
fn page(source: &Source) -> Cow<'_, str> {
    match source {
        Source::Host { page, .. } => without_key(page),
        Source::Direct { url, .. } => without_key(url),
        Source::TorBox { .. } => "".into(),
    }
}

/// What the address in use is doing (DL-45): used, next, wait or captcha.
struct Now<'a> {
    state: &'static str,
    seconds: u64,
    said: &'a str,
}

/// Where a row's file comes from (DL-44).
fn shown(source: &Source, mirrors: &Mirrors, at: &Now) -> Value {
    json!({ "torbox": matches!(source, Source::TorBox { .. }), "site": site_name(source), "link": page(source), "mirrors": mirrors.shown(now(), at) })
}

impl Handed {
    pub(super) fn from(&self) -> Value {
        shown(&self.source, &self.mirrors, &Now { state: "used", seconds: 0, said: "" })
    }
}

/// The engine's codes for an address that does not work, as against a full disk or a file that cannot be written: not found, slow,
/// network, no resume, name, protocol, redirects, sign-in, service.
pub(super) fn address_failed(d: &Value) -> bool {
    matches!(d["errorCode"].as_str().and_then(|c| c.parse::<u32>().ok()), Some(2..=6 | 8 | 19 | 21..=24 | 29))
}

/// Folder and name of a download in the engine's list.
pub(super) fn folder_and_name(d: &Value) -> Option<(PathBuf, String)> {
    let path = PathBuf::from(crate::rpc_client::first_file(d)["path"].as_str().filter(|p| !p.is_empty())?);
    Some((path.parent()?.to_path_buf(), path.file_name()?.to_str()?.to_string()))
}

impl Store {
    /// Before each write, so that no way into the list can be forgotten: nothing that was in the engine, or waits beside something that was,
    /// has such a header on the disk (#497, #500). Only a job the engine never had keeps what was typed for it.
    pub(super) fn split_headers(&mut self) {
        let split = |o: &mut Map<String, Value>| *o = super::in_memory::split(std::mem::take(o));
        for j in self.jobs.iter_mut().filter(|j| j.again) {
            split(&mut j.options);
            j.mirrors.list.iter_mut().for_each(|m| split(&mut m.own));
        }
        self.downloads.values_mut().flat_map(|h| &mut h.mirrors.list).for_each(|m| split(&mut m.own));
    }
}

impl Job {
    pub(super) fn from(&self, asking: bool) -> Value {
        let left = self.after.saturating_sub(now());
        let state = if asking { "captcha" } else if left > 0 { "wait" } else { "next" };
        match &self.work {
            Work::File { source } => shown(source, &self.mirrors, &Now { state, seconds: left, said: &self.note }),
            // DL-47: TorBox fetches these.
            Work::Link { link, .. } | Work::Magnet { link } => json!({ "torbox": true, "site": "TorBox", "link": without_key(link) }),
            Work::Torrent { .. } => json!({ "torbox": true, "site": "TorBox" }),
        }
    }

    /// Asks this address next. What belongs to the last one stays with it.
    pub(super) fn go_to(&mut self, to: usize) {
        let mut own = Map::new();
        for k in ITS_OWN {
            own.extend(self.options.remove(k).map(|v| (k.to_string(), v)));
        }
        if let Some(m) = self.mirrors.list.get_mut(self.mirrors.at) {
            (m.own, m.busy, m.silent, m.no_link) = (own, self.busy, self.silent, self.no_link);
        }
        if self.mirrors.at != to {
            self.restart_416_used = false;
        }
        self.mirrors.at = to;
        let Some(m) = self.mirrors.list.get_mut(to) else { return };
        self.options.extend(m.own.clone());
        if self.again {
            // DL-37: a site that does not go on where the last one stopped sends the file from its beginning.
            self.options.insert("always-resume".into(), json!("false"));
        }
        self.work = Work::File { source: m.source.clone() };
        self.password = m.password.clone();
        (self.busy, self.silent, self.no_link) = (m.busy, m.silent, m.no_link);
        self.step = Step::Waiting;
        // Its name had no address when it was asked last: time for the look whether a rule blocks it, which then pauses it (#477).
        if !m.unresolved.is_empty() {
            m.after = m.after.max(now() + NAME_LOOK);
        }
        (self.after, self.note, self.unresolved) = if m.after > now() { (m.after, m.said.clone(), m.unresolved.clone()) } else { Default::default() };
        (self.tries, self.turned) = (0, true);
    }

    /// The address in use gave no link: the next one's turn, or the end of the round.
    pub(super) fn next_mirror(&mut self, why: NotGiven) {
        match why.retry {
            Some(s) => self.mirrors.later(why.message, s.max(5), now()),
            None => self.mirrors.ended(why.message),
        }
        let name = why.unresolved.unwrap_or_default();
        if let Some(m) = self.mirrors.list.get_mut(self.mirrors.at) {
            m.unresolved.clone_from(&name);
        }
        match self.mirrors.next(now()) {
            Some(to) => self.go_to(to),
            None => {
                self.fail(self.mirrors.words());
                // Any of them may be the one that a rule keeps from being reached.
                self.unresolved = std::iter::once(&name).chain(self.mirrors.list.iter().map(|m| &m.unresolved)).find(|n| !n.is_empty()).cloned().unwrap_or_default();
            }
        }
    }

    /// It wants a wait or a CAPTCHA first; whether another address goes before it.
    pub(super) fn put_back(&mut self, rank: u8, wait: u64) -> bool {
        match self.mirrors.wants(rank, wait, now()) {
            Some(to) => {
                self.go_to(to);
                true
            }
            None => false,
        }
    }
}

impl Handed {
    /// A link the engine had from the start.
    pub(super) fn plain(source: Source, key: String, size: Size) -> Self {
        Self { source, note: String::new(), refreshed: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, renewing: false, mirrors: Mirrors::default(), key, size: size.0, size_precision: size.1, damage: Default::default(), account_user: String::new(), empty: false, at: now(), password: None }
    }

    fn known_size(&self) -> Option<Size> {
        told((self.size, self.size_precision), &self.source).or(self.empty.then_some((0, None)))
    }

    /// A page in place of the file: far less than the site's own word for its size. Only told of a download that has another address.
    pub(super) fn not_the_file(&self, got: u64) -> bool {
        self.mirrors.several() && self.size > 0 && got < self.size / 2
    }
}

/// A size, and how it was written when it came from a label.
type Size = (u64, Option<crate::resolver::text::SizePrecision>);

/// The download a file belongs to.
enum Same {
    Job(usize),
    Download(String),
    Done(String),
}

impl Store {
    /// What a complete row waits for when a page came in place of its file; None for one that is done.
    pub(super) fn page_instead(&self, gid: &str, d: &Value) -> Option<String> {
        self.downloads.get(gid).filter(|h| !h.settled() && h.not_the_file(done(d))).map(|_| ANOTHER.to_string())
    }

    /// The id a job or download has by now.
    fn known_as<'a>(&'a self, id: &'a str) -> &'a str {
        if self.jobs.iter().any(|j| j.id == id) { id } else { self.moved.get(id).map_or(id, |(to, _)| to.as_str()) }
    }

    /// When this address of the job is asked again, while it waits; also while the job is at another one.
    pub(super) fn waits_for(&self, id: &str, source: &Source) -> Option<u64> {
        let id = self.known_as(id);
        let Some(j) = self.jobs.iter().find(|j| j.id == id) else {
            return self.downloads.get(id)?.mirrors.waits_for(source);
        };
        if j.mirrors.several() {
            return j.mirrors.waits_for(source);
        }
        (j.step == Step::Waiting && matches!(&j.work, Work::File { source: s } if s == source)).then_some(j.after)
    }

    /// The name goes to the address it belongs to, and to the job while it waits for that one.
    pub(super) fn note_unresolved(&mut self, id: &str, source: &Source, after: u64, name: &str) -> bool {
        if self.waits_for(id, source) != Some(after) {
            return false;
        }
        let id = self.known_as(id).to_string();
        let Some(j) = self.jobs.iter_mut().find(|j| j.id == id) else {
            return self.downloads.get_mut(&id).is_some_and(|h| h.mirrors.note_unresolved(source, after, name));
        };
        j.mirrors.note_unresolved(source, after, name);
        if j.step == Step::Waiting && j.after == after && matches!(&j.work, Work::File { source: s } if s == source) {
            j.unresolved = name.into();
        }
        true
    }

    /// The download that has this file, among the waiting ones, those handed over and the engine's own (DL-38).
    /// A size is None when nobody told it: that of an empty file is one.
    fn same(&self, all: &[Value], key: &str, size: Option<Size>, not: &str) -> Option<Same> {
        let matches_size = |known: Option<Size>| known.zip(size).map_or(!not.is_empty(), |(known, size)| same_size(known, size));
        let size_of_job = |j: &Job| match &j.work { Work::File { source } => j.known_size(source), _ => None };
        let plain = |j: &Job| matches!(j.work, Work::File { source: Source::Host { .. } | Source::Direct { .. } }) && !j.unnamed;
        if let Some(i) = self.jobs.iter().position(|j| j.id != not && plain(j) && path_key(&j.dir, &j.name) == key && matches_size(size_of_job(j))) {
            return Some(Same::Job(i));
        }
        // One the engine's list does not have is gone, unless it was handed over after the list was read (never one already settled).
        let new = self.downloads.iter().find(|(gid, h)| {
            !h.settled() && h.key == key && matches_size(h.known_size()) && now().saturating_sub(h.at) < 30 && !matches!(h.source, Source::TorBox { .. }) && !all.iter().any(|d| d["gid"] == gid.as_str())
        });
        if let Some((gid, _)) = new {
            return Some(Same::Download(gid.clone()));
        }
        all.iter().find_map(|d| {
            let gid = d["gid"].as_str()?;
            let path = crate::rpc_client::first_file(d)["path"].as_str()?;
            let handed = self.downloads.get(&self.owner(gid));
            if self.replaced.contains(gid) || handed.is_some_and(|h| d["status"] == "complete" && h.not_the_file(declared(d))) {
                return None;
            }
            let there = match handed {
                Some(h) if !h.key.is_empty() => h.key == key,
                _ => key_of(path) == key,
            };
            let single_file = d["pathweftFiles"]["count"].as_u64() == Some(1)
                || d["files"].as_array().is_some_and(|f| f.len() == 1);
            let web = d.get("infoHash").is_none() && single_file && !handed.is_some_and(|h| matches!(h.source, Source::TorBox { .. }));
            // One with a sign-in in its address keeps to itself: the address would be written down.
            let own = handed.is_none() && addresses(d).iter().any(|a| signed_in(a));
            if !there || !web || own || !matches_size(self.size_of_row(d)) {
                return None;
            }
            match d["status"].as_str()? {
                "complete" => Path::new(path).exists().then(|| Same::Done(gid.into())),
                "removed" => None,
                _ => (handed.is_some() || crate::rpc_client::first_file(d)["uris"][0]["uri"].is_string()).then(|| Same::Download(gid.into())),
            }
        })
    }
}

/// The size of a file when somebody told it: the site of one with a key does so with its name or its address, also when it is 0.
pub(super) fn told(size: Size, source: &Source) -> Option<Size> {
    (size.0 > 0 || keys::of(source).is_some()).then_some(size)
}

/// The exact size a file was found with, as a download's options and the engine's list have it. There 0 is a size too.
pub(super) fn exact(text: Option<&Value>) -> Option<Size> {
    text?.as_str()?.parse().ok().map(|size| (size, None))
}

impl Job {
    /// The size of the file: what was told with this address, or else what the file was found with.
    pub(super) fn known_size(&self, source: &Source) -> Option<Size> {
        told((self.size, self.size_precision), source).or_else(|| exact(self.options.get(SIZE)))
    }
}

pub(super) fn declared(d: &Value) -> u64 {
    d["totalLength"].as_str().and_then(|n| n.parse().ok()).unwrap_or(0)
}

impl Store {
    /// The size of a file in the engine's list. What has come so far is one only when all has come.
    fn size_of_row(&self, d: &Value) -> Option<Size> {
        match declared(d) {
            total if d["status"] == "complete" => Some((total.max(done(d)), None)),
            // A paused one may not have asked its site yet: it is then as large as it was found.
            0 => exact(d.get("pathweftSize")).or_else(|| self.downloads.get(&self.owner(d["gid"].as_str()?))?.known_size()),
            total => Some((total, None)),
        }
    }

    /// A name for a new file of this size, not among those `taken`: the engine goes on with what lies under a name, so no other file may, in
    /// its list or in the folder (#598). One of the same size or begun earlier and in no list may be this one, and of an unknown size nothing can be said.
    pub(super) fn own_name(&self, all: &[Value], taken: &mut HashSet<String>, dir: &Path, name: &str, size: Option<Size>) -> String {
        let Some(size) = size else { return unique(taken, dir, name) };
        let other = |known: Size| !same_size(known, size);
        let mut others: HashSet<String> = all
            .iter()
            .filter(|d| !matches!(d["status"].as_str(), Some("complete" | "removed")) && !d["gid"].as_str().is_some_and(|gid| self.replaced.contains(gid)))
            .filter(|d| self.size_of_row(d).is_some_and(other))
            .filter_map(|d| folder_and_name(d).map(|(dir, name)| path_key(&dir, &name)))
            .collect();
        // Handed over after the list was read (never one already settled).
        let new = |gid: &str, h: &Handed| !h.settled() && now().saturating_sub(h.at) < 30 && !all.iter().any(|d| d["gid"] == gid);
        others.extend(self.downloads.iter().filter(|(gid, h)| new(gid, h) && h.known_size().is_some_and(other)).map(|(_, h)| h.key.clone()));
        loop {
            let one = unique(taken, dir, name);
            let file = dir.join(&one);
            let whole = std::fs::metadata(&file).is_ok_and(|m| m.is_file() && other((m.len(), None))) && !dir.join(format!("{one}.aria2")).exists();
            if !whole && !others.contains(&path_key(dir, &one)) {
                return one;
            }
        }
    }

    /// Gives these addresses to the download that has the file already: the one it now goes on with when it had given up, its row in the
    /// engine when that had failed, and whether it was a plain link so far.
    fn give(&mut self, found: Same, all: &[Value], key: &str, size: Size, new: Vec<Mirror>) -> (Option<usize>, Option<Value>, bool) {
        let (mut first, mut failed, mut plain) = (None, None, false);
        match found {
            Same::Done(_) => {}
            Same::Job(i) => {
                let j = &mut self.jobs[i];
                if let Work::File { source } = &j.work {
                    first = j.mirrors.add(Mirror::new(source.clone(), j.password.clone()), new);
                }
                if size.0 > 0 && (j.size == 0 || j.size_precision.is_some() && size.1.is_none()) {
                    (j.size, j.size_precision) = size;
                }
                match first {
                    _ if j.step != Step::Failed => {}
                    Some(to) => j.go_to(to),
                    None => j.anew(),
                }
            }
            Same::Download(gid) => {
                let d = all.iter().find(|d| d["gid"] == gid.as_str());
                // One that is being added again keeps what comes to it under its old id until that is closed (#496).
                let gid = self.owner(&gid);
                failed = d.filter(|d| d["status"] == "error" && d["gid"] == gid.as_str()).cloned();
                plain = !self.downloads.contains_key(&gid);
                if let Some(url) = d.and_then(|d| crate::rpc_client::first_file(d)["uris"][0]["uri"].as_str()).filter(|_| plain) {
                    let source = Source::Direct { url: url.into(), referer: None, cookie: None };
                    self.downloads.insert(gid.clone(), Handed::plain(source, key.into(), size));
                }
                if let Some(h) = self.downloads.get_mut(&gid) {
                    if size.0 > 0 && (h.size == 0 || h.size_precision.is_some() && size.1.is_none()) { (h.size, h.size_precision) = size; }
                    first = h.mirrors.add(Mirror::new(h.source.clone(), h.password.clone()), new);
                    if first.is_some() {
                        // Another address: what was given up may go on.
                        (h.refreshed, h.had) = (false, 0);
                        h.note = h.mirrors.place();
                    } else if plain {
                        self.downloads.remove(&gid);
                    }
                }
            }
        }
        (first, failed, plain)
    }
}

impl Links {
    /// DL-38: gives these addresses to the download that has this file already, and that download's id. `learned` is the job whose
    /// site named the file just now, with that name: its row goes, or it takes the name when no other has it.
    pub(super) async fn join(&self, all: &[Value], key: &str, size: Option<Size>, new: Vec<Mirror>, learned: Option<(&mut Job, &str)>) -> Option<String> {
        let mut first = None;
        let mut failed = None;
        let mut plain = false;
        let told = size.unwrap_or((0, None));
        let from = learned.as_ref().map(|(j, _)| j.id.clone());
        let id = {
            let mut s = self.store();
            if from.as_deref().is_some_and(|id| !s.can_hand_over(id)) {
                return from; // paused or removed meanwhile
            }
            let found = s.same(all, key, size, from.as_deref().unwrap_or("")).filter(|f| from.is_some() || !matches!(f, Same::Done(_)));
            let Some(found) = found else {
                if let Some((job, name)) = learned {
                    let mut taken = s.jobs.iter().filter(|j| j.id != job.id).map(|j| path_key(&j.dir, &j.name)).collect();
                    job.name = s.own_name(all, &mut taken, &job.dir, name, size);
                    job.unnamed = false;
                    if let Some(j) = s.jobs.iter_mut().find(|j| j.id == job.id) {
                        (j.name, j.unnamed) = (job.name.clone(), false);
                    }
                }
                return None;
            };
            let id = match &found {
                Same::Done(gid) | Same::Download(gid) => s.owner(gid),
                Same::Job(i) => s.jobs[*i].id.clone(),
            };
            if let Some(from) = from {
                let (ours, theirs) = (self.programs.knows(&from), self.programs.knows(&id));
                // The addresses go over and the row goes in one step (#491): two rows of one file would both load it.
                let change = |s: &mut Store| {
                    (first, failed, plain) = s.give(found, all, key, told, new);
                    s.jobs.retain(|j| j.id != from);
                    Ok(())
                };
                if self.change_id(&mut s, &from, &id, change).is_err() {
                    if let Some(j) = s.jobs.iter_mut().find(|j| j.id == from) {
                        j.not_added();
                        (j.after, j.note) = (now() + 30, "The service could not write its files".into());
                    }
                    return Some(from);
                }
                if ours != theirs {
                    self.programs.share(&id);
                }
                tracing::info!("A download has the file of another in the list and becomes its mirror");
            } else {
                (first, failed, plain) = s.give(found, all, key, told, new);
            }
            id
        };
        if plain && first.is_some() {
            // The page it came from goes with its address.
            let referer = self.rpc.get_option(&id).await.ok().and_then(|o| super::engine::typed_header(&o, "referer"));
            if let Some(Mirror { source: Source::Direct { referer: r, .. }, .. }) = self.store().downloads.get_mut(&id).and_then(|h| h.mirrors.list.first_mut()) {
                *r = referer;
            }
        }
        self.share_owned();
        let _ = self.save();
        self.wake_all();
        let Some(d) = failed else { return Some(id) };
        // One that had failed goes on with the new address, or once more with the one it has.
        let handed = self.store().downloads.contains_key(&id);
        match (first, folder_and_name(&d)) {
            (Some(to), Some((dir, name))) if handed => {
                let Some(_reservation) = self.reserve_replacement(&id) else { return Some(id.clone()) };
                // Without its options it stays for the next round, which finds an address to go on with.
                let Ok(options) = self.kept_options(&id, &d).await else { return Some(id.clone()) };
                Some(self.back_to_waiting(&id, super::engine::done(&d), &dir, &name, options, |_| super::replacement::Next::Mirror(to)).await.unwrap_or_else(|e| {
                    tracing::warn!("{e}");
                    id.clone()
                }))
            }
            _ => Some(self.try_again(&id).await.unwrap_or(id)),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn direct(n: u32) -> Mirror {
        Mirror::new(Source::Direct { url: format!("https://s{n}.example/f.zip"), referer: None, cookie: None }, None)
    }

    fn three() -> Mirrors {
        let mut m = Mirrors::default();
        assert_eq!(m.add(direct(0), vec![direct(1), direct(0), direct(2)]), Some(1));
        m
    }

    fn job(mirrors: Mirrors) -> Job {
        let mut j: Job = serde_json::from_value(json!({ "id": "job-1", "work": { "kind": "file", "source": { "kind": "direct", "url": "https://s0.example/f.zip" } }, "name": "f.zip", "dir": "D:\\Out" })).unwrap();
        j.mirrors = mirrors;
        j
    }

    fn at(j: &Job) -> usize {
        j.mirrors.at
    }

    #[test]
    fn one_address_is_no_mirror_and_none_is_taken_twice() {
        let mut m = Mirrors::default();
        assert!(m.add(direct(0), vec![direct(0)]).is_none() && !m.several() && m == Mirrors::default() && m.place().is_empty());
        assert_eq!((three().list.len(), three().place().as_str()), (3, "Mirror 1 of 3"));
    }

    #[test]
    fn a_gone_one_is_passed_over_and_all_gone_names_each() {
        let mut j = job(three());
        j.next_mirror("A: gone".to_string().into());
        assert!(at(&j) == 1 && j.step == Step::Waiting && j.turned);
        j.next_mirror("B: refused".to_string().into());
        j.next_mirror("C: gone".to_string().into());
        assert!(j.step == Step::Failed && j.note == "A: gone; B: refused; C: gone");
        // A restart of the service between two does not try one twice; Resume starts with the first.
        let mut j: Job = serde_json::from_str(&serde_json::to_string(&j).unwrap()).unwrap();
        assert_eq!(j.mirrors.next(now()), None);
        j.anew();
        assert!(at(&j) == 0 && j.step == Step::Waiting && j.note.is_empty() && j.mirrors.next(now()) == Some(0));
    }

    #[test]
    fn automatic_return_to_first_mirror_keeps_the_exhausted_alternative() {
        let mut mirrors = Mirrors::default();
        mirrors.add(direct(0), vec![direct(1)]);
        let mut first = job(mirrors);
        first.next_mirror(NotGiven { message: "A: wait".into(), retry: Some(300), ..Default::default() });
        assert_eq!(at(&first), 1);
        first.mirrors.ended("B: gone".into());
        let Work::File { source } = first.work else { unreachable!() };
        let handed = Handed { source, note: String::new(), refreshed: false, had: 0, restart_416_used: false, single_use: false, busy: 0, silent: 0, renewing: false, mirrors: first.mirrors, key: String::new(), size: 0, size_precision: None, damage: Default::default(), account_user: String::new(), empty: false, at: 0, password: None };
        let handed: Handed = serde_json::from_slice(&serde_json::to_vec(&handed).unwrap()).unwrap();
        let to = handed.mirrors.next(now()).unwrap();
        let mut resumed = Job::replacement("job-2".into(), handed, 0, Path::new("out"), "f.zip", Map::new(), Some(to));
        assert_eq!(at(&resumed), 0);
        assert!(resumed.after > now());
        resumed.next_mirror("A: gone".to_string().into());
        assert_eq!(resumed.step, Step::Failed);
        assert_eq!(resumed.note, "A: gone; B: gone");
    }

    #[test]
    fn nothing_goes_before_a_wait_and_a_wait_before_a_captcha() {
        let mut j = job(three());
        assert!(j.put_back(CAPTCHA, 0) && at(&j) == 1);
        assert!(j.put_back(WAIT, 60) && at(&j) == 2);
        assert!(j.put_back(WAIT, 90) && at(&j) == 1, "the shorter wait");
        assert!(!j.put_back(WAIT, 95), "it was chosen for its wait");
        j.next_mirror("B: gone".to_string().into());
        assert_eq!(at(&j), 2);
        j.next_mirror("C: gone".to_string().into());
        assert!(at(&j) == 0 && !j.put_back(CAPTCHA, 0));
    }

    #[test]
    fn a_site_that_names_a_time_is_asked_then_and_after_that_last() {
        let mut j = job(three());
        j.next_mirror(NotGiven { message: "A: one at a time".into(), retry: Some(300), ..Default::default() });
        assert!(at(&j) == 1 && j.after == 0);
        assert!(j.put_back(CAPTCHA, 0) && at(&j) == 2);
        assert!(j.put_back(CAPTCHA, 0) && at(&j) == 0);
        assert!(j.after >= now() + 290 && j.note == "A: one at a time");
        j.next_mirror(NotGiven { message: "A: one at a time".into(), retry: Some(300), ..Default::default() });
        assert!(at(&j) == 1 && j.after == 0, "its wait brought nothing");
    }

    #[test]
    fn each_address_counts_its_own_silence() {
        let mut j = job(three());
        (j.busy, j.silent) = (90, 90);
        j.go_to(1);
        assert_eq!((j.busy, j.silent), (0, 0));
        j.silent = 3;
        j.go_to(0);
        assert_eq!((j.busy, j.silent), (90, 90));
        assert!(j.mirrors.another_open());
        j.anew();
        j.go_to(1);
        assert_eq!((j.busy, j.silent), (0, 0));
    }

    #[test]
    fn details_are_told_what_each_address_did() {
        let mut j = job(three());
        let states = |j: &Job| j.from(false)["mirrors"].as_array().unwrap().iter().map(|m| m["state"].as_str().unwrap().to_string()).collect::<Vec<_>>();
        assert_eq!(states(&j), ["next", "open", "open"]);
        assert!(j.put_back(CAPTCHA, 0) && j.put_back(WAIT, 60));
        assert_eq!(states(&j), ["captcha", "wait", "next"]);
        assert_eq!(j.from(false)["mirrors"][1]["seconds"], 60);
        j.next_mirror(NotGiven { message: "C: one at a time".into(), retry: Some(300), ..Default::default() });
        let third = &j.from(false)["mirrors"][2];
        assert!(third["state"] == "wait" && third["seconds"].as_u64().is_some_and(|s| s > 290) && third["said"] == "C: one at a time");
        j.next_mirror("B: gone".to_string().into());
        assert!(j.from(false)["mirrors"][1]["state"] == "failed" && j.from(false)["mirrors"][1]["said"] == "B: gone");
        // The one in use tells its own wait and question.
        (j.after, j.note) = (now() + 200_000, "A: come back later".into());
        let at = j.mirrors.at;
        let row = |asking: bool| j.from(asking)["mirrors"][at].clone();
        assert!(row(false)["state"] == "wait" && row(false)["seconds"].as_u64().is_some_and(|s| s > 199_000) && row(false)["said"] == "A: come back later");
        assert_eq!(row(true)["state"], "captcha");
        let one = job(Mirrors::default()).from(false);
        assert!(one["mirrors"].as_array().is_some_and(Vec::is_empty) && one["site"].as_str().is_some_and(|s| !s.is_empty()) && one["link"].as_str().is_some_and(|s| s.starts_with("https://")));
    }

    /// #500: the first site asks for a wait, the second gives up, and the first one then delivers.
    #[tokio::test]
    async fn a_typed_cookie_leaves_the_saved_list_with_the_hand_over() {
        let (links, dir) = super::super::replacement::tests::test_links(super::super::replacement::tests::mock_rpc(|_, _| json!({})).await);
        let mut j = job(three());
        j.again = false;
        j.options = Map::from_iter([("header".to_string(), json!("X-Mine: 1\nCookie: a=secret"))]);
        let saved = || std::fs::read_to_string(dir.join("links.json")).unwrap();
        links.store().jobs.push(j.clone());
        links.save().unwrap();
        assert!(saved().contains("secret"), "typed, and the engine never had it");
        j.go_to(1);
        j.go_to(0);
        links.store().jobs[0] = j.clone();
        assert!(links.handed(&j, "00000000000000aa", false, false));
        assert!(!saved().contains("secret") && saved().contains("X-Mine"));
        let own = links.store().downloads["00000000000000aa"].mirrors.list[0].own.clone();
        assert_eq!(super::super::in_memory::whole(own)["header"], json!(["X-Mine: 1", "Cookie: a=secret"]));
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn typed_headers_stay_with_their_address() {
        let mut j = job(three());
        j.options = Map::from_iter([("header".to_string(), json!("Cookie: a=1")), ("max-download-limit".to_string(), json!("5"))]);
        j.go_to(1);
        assert!(!j.options.contains_key("header") && j.options["max-download-limit"] == "5" && !j.options.contains_key("always-resume"));
        j.again = true;
        j.go_to(0);
        assert_eq!((j.options["header"].as_str(), j.options["always-resume"].as_str()), (Some("Cookie: a=1"), Some("false")));
    }

    #[test]
    fn the_same_file_is_found_wherever_it_is() {
        let key = path_key(Path::new("D:\\Out"), "f.zip");
        let row = |gid: &str, status: &str, total: &str| json!({ "gid": gid, "status": status, "totalLength": total, "files": [{ "path": "D:/Out/F.zip", "uris": [{ "uri": "https://a.example/f.zip" }] }] });
        let mut s = Store::default();
        assert!(s.same(&[], &key, Some((5, None)), "").is_none() && s.same(&[row("g", "removed", "5")], &key, Some((5, None)), "").is_none());
        assert!(matches!(s.same(&[row("g", "active", "5")], &key, None, "job-learning"), Some(Same::Download(g)) if g == "g"));
        assert!(s.same(&[row("g", "active", "5")], &key, None, "").is_none());
        assert!(s.same(&[row("g", "active", "1048576")], &key, Some((2097152, None)), "job-learning").is_none());
        assert!(s.same(&[row("g", "active", "1612345678")], &key, Some((1_610_612_736, Some(crate::resolver::text::SizePrecision { power: 3, decimals: 1 }))), "job-learning").is_some());
        assert!(s.same(&[row("g", "active", "5")], &key, Some((6, None)), "").is_none(), "two sizes are two files");
        assert!(s.same(&[row("g", "active", "5")], &key, Some((0, None)), "job-learning").is_none(), "an empty file is not one of unknown size");
        assert!(s.same(&[row("g", "complete", "5")], &key, Some((5, None)), "").is_none(), "its file is gone");
        // #603: what has come so far is no size.
        let mut open = row("g", "active", "0");
        open["completedLength"] = json!("5");
        assert!(s.same(std::slice::from_ref(&open), &key, Some((5, None)), "").is_none());
        s.downloads.insert("g".into(), Handed::plain(Source::Direct { url: "https://a.example/f.zip".into(), referer: None, cookie: None }, key.clone(), (2_097_152, None)));
        assert!(s.same(std::slice::from_ref(&open), &key, Some((5, None)), "").is_none() && s.same(&[open], &key, Some((2_097_152, None)), "").is_some());
        s.downloads.clear();
        // #598: one that has not asked its site yet has the size it was found with, also 0.
        for found in [8, 0] {
            let mut waits = row("g", "paused", "0");
            waits["pathweftSize"] = json!(found.to_string());
            assert!(s.same(std::slice::from_ref(&waits), &key, Some((10, None)), "job-learning").is_none() && s.same(&[waits], &key, Some((found, None)), "job-learning").is_some(), "{found}");
            // The same for one that is tried again, and for one the list read before does not have yet.
            s.jobs.push(job(Mirrors::default()));
            s.jobs[0].options.insert(SIZE.into(), json!(found.to_string()));
            assert!(s.same(&[], &key, Some((10, None)), "job-learning").is_none() && s.same(&[], &key, Some((found, None)), "job-learning").is_some(), "{found}");
            let Work::File { source } = s.jobs[0].work.clone() else { unreachable!() };
            s.downloads.insert("new".into(), s.jobs[0].as_download(&source, &s.jobs[0]));
            s.jobs.clear();
            assert!(s.same(&[], &key, Some((10, None)), "job-learning").is_none() && s.same(&[], &key, Some((found, None)), "job-learning").is_some(), "{found}");
            s.downloads.clear();
        }
        let mut own = row("g", "active", "5");
        own["files"][0]["uris"][0]["uri"] = json!("https://name:secret@a.example/f.zip");
        assert!(s.same(&[own], &key, Some((5, None)), "").is_none(), "its address must not be written down");
        s.jobs.push(job(Mirrors::default()));
        assert!(s.same(&[], &key, Some((5, None)), "").is_none());
        assert!(matches!(s.same(&[], &key, Some((5, None)), "job-learning"), Some(Same::Job(0))));
        s.jobs[0].size = 5;
        assert!(matches!(s.same(&[], &key, Some((5, None)), ""), Some(Same::Job(0))) && s.same(&[], &key, Some((5, None)), "job-1").is_none());
        s.jobs[0].unnamed = true;
        assert!(s.same(&[], &key, Some((5, None)), "").is_none());
    }

    /// #598: the engine goes on with a shorter file of the name it is given.
    #[test]
    fn a_new_file_does_not_go_on_with_another() {
        let dir = std::env::temp_dir().join(format!("pathweft-names-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        for (name, size) in [("f.zip", 5), ("begun.zip", 5), ("begun.zip.aria2", 1)] {
            std::fs::write(dir.join(name), vec![0; size]).unwrap();
        }
        let s = Store::default();
        let row = |status: &str, name: &str, total: &str, done: &str| json!({ "gid": "g", "status": status, "totalLength": total, "completedLength": done, "files": [{ "path": dir.join(name) }] });
        let name = |all: &[Value], name: &str, size: Option<u64>| s.own_name(all, &mut HashSet::new(), &dir, name, size.map(|s| (s, None)));
        assert_eq!(name(&[], "f.zip", Some(9)), "f (2).zip");
        assert_eq!((name(&[], "f.zip", Some(5)), name(&[], "f.zip", None), name(&[], "begun.zip", Some(9))), ("f.zip".into(), "f.zip".into(), "begun.zip".into()));
        // One that waits or runs in the engine, by its declared size.
        assert_eq!(name(&[row("paused", "g.zip", "7", "2")], "g.zip", Some(9)), "g (2).zip");
        assert_eq!((name(&[row("paused", "g.zip", "9", "2")], "g.zip", Some(9)), name(&[row("removed", "g.zip", "7", "2")], "g.zip", Some(9))), ("g.zip".into(), "g.zip".into()));
        assert_eq!(s.own_name(&[row("paused", "f (2).zip", "7", "2")], &mut HashSet::from([path_key(&dir, "f (3).zip")]), &dir, "f.zip", Some((9, None))), "f (4).zip");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn only_faults_of_the_address_move_on() {
        let failed = |code: &str| address_failed(&json!({ "errorCode": code }));
        assert!(failed("3") && failed("22") && failed("8") && failed("19") && !failed("9") && !failed("15") && !failed("28") && !failed("0"));
        assert!(!address_failed(&json!({})));
    }
}
