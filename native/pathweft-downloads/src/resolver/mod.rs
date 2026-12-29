//! The link grabber (DL-13): pasted text, pages, shares and container files become a list of files with names, sizes and
//! whether they are there. After JDownloader's jd/controlling/linkcrawler/LinkCrawler.java (https://jdownloader.org).

pub mod containers;
pub mod ext;
pub mod hosts;
pub mod opened;
mod session;
pub mod source;
pub mod text;
pub mod web;

use self::hosts::{Host, Refusal};
pub use self::session::{KEPT, Session, Sessions};
use self::web::{Req, Web, is_page, is_private_host};
use aria2_protocol::bittorrent::magnet::MagnetLink;
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use std::collections::{HashMap, HashSet, VecDeque};
use std::sync::Arc;
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use tokio::sync::watch;
use tokio::task::JoinSet;
use url::Url;

pub const MAX_LINKS: usize = 500;

const MAX_PAGES: usize = 60;
const MAX_DEPTH: u8 = 5;
const AT_ONCE: usize = 8;
/// A server that is asked for more at a time may stop answering at all.
const AT_ONCE_PER_HOST: usize = 3;
/// A longer folder listing is believed as it is instead of asking for every file.
const CHECKED_IN_LISTING: usize = 30;
const MAX_TIME: Duration = Duration::from_secs(180);

pub fn host_by_id(id: &str) -> Option<Arc<dyn Host>> {
    ext::registry().host_by_id(id)
}

pub fn host_for(url: &Url) -> Option<Arc<dyn Host>> {
    ext::registry().host_for(url)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum State {
    Online,
    Offline,
    #[default]
    Unknown,
}

#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub enum Kind {
    /// The engine downloads the address as it is.
    #[default]
    Direct,
    /// A page of this host (Host::id): its direct link is asked for right before the download.
    Host(&'static str),
    /// A host only TorBox can download from.
    TorBoxOnly,
    Magnet,
    /// The bytes of a .torrent or .metalink file.
    Torrent(Vec<u8>),
    Metalink(Vec<u8>),
}

/// One file inside a torrent or metalink (1-based index matching aria2 `select-file`, DL-24).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LinkFile {
    pub index: usize,
    pub path: String,
    pub size: u64,
}

#[derive(Debug, Clone, Default)]
pub struct Found {
    pub kind: Kind,
    pub url: String,
    pub name: Option<String>,
    pub size: Option<u64>,
    pub size_precision: Option<text::SizePrecision>,
    pub state: State,
    pub package: Option<String>,
    pub folder: Vec<String>,
    /// Why the state is what it is, or a remark.
    pub detail: Option<String>,
    /// The page it was found on, sent as Referer.
    pub referer: Option<String>,
    pub cookie: Option<String>,
    pub password: Option<String>,
    /// HostFile.key
    pub key: Option<crate::mega::crypt::FileKey>,
    /// TorBox can take it; `cached` when TorBox has it already.
    pub torbox: bool,
    pub cached: bool,
    /// The same file (name and size) as an earlier one.
    pub mirror: bool,
    /// The address was looked at and no file was found behind it.
    pub no_file: bool,
    /// Not what the link leads to: taken only when it is chosen (MEGA-R6).
    pub unchosen: bool,
    /// Its host wants to be asked again only then (seconds since 1970).
    pub again_at: Option<u64>,
    /// A transfer limit met while listing, to be kept as a durable hold on add (seconds since 1970).
    pub limit_until: Option<u64>,
    /// Files inside a torrent or metalink (DL-24).
    pub files: Vec<LinkFile>,
    order: Vec<u32>,
}

impl Found {
    /// The name of a file that is there, for comparing (DL-35); a name that was only read off an address does not count.
    pub fn file_name(&self) -> Option<String> {
        let one = self.state == State::Online && matches!(self.kind, Kind::Direct | Kind::Host(_) | Kind::TorBoxOnly) && !text::signed_in(&self.url);
        self.name.as_deref().filter(|_| one).map(|n| text::safe_name(n).to_lowercase())
    }
}

/// Something still to be looked at.
#[derive(Debug, Clone, Default)]
struct Item {
    url: String,
    order: Vec<u32>,
    /// Given by the user: a page is searched for links.
    explicit: bool,
    /// A folder of a share or of a web server's listing under this address.
    listing: Option<String>,
    /// From a public page: private addresses are not opened.
    public: bool,
    package: Option<String>,
    folder: Vec<String>,
    referer: Option<String>,
    /// A file by where it was found (a folder listing), whatever its ending.
    name_known: bool,
    depth: u8,
}

impl Item {
    /// Counted as a page: it leads to more links. A pasted link counts as a link, whatever it turns out to be.
    fn opens(&self) -> bool {
        self.listing.is_some() || text::is_container(&self.url)
    }
    fn child(&self, url: impl Into<String>, index: usize) -> Item {
        let mut order = self.order.clone();
        order.push(index as u32);
        Item { url: url.into(), order, explicit: false, listing: None, name_known: false, depth: self.depth + 1, ..self.clone() }
    }
    fn found(&self) -> Found {
        Found { url: self.url.clone(), package: self.package.clone(), folder: self.folder.clone(), referer: self.referer.clone(), order: self.order.clone(), ..Default::default() }
    }
    fn unknown(&self, detail: impl Into<String>) -> Outcome {
        Outcome::one(Found { name: text::name_of(&self.url), detail: Some(detail.into()), no_file: true, ..self.found() })
    }
    /// A host's address without its file: still the host's, so that it is not downloaded as a page. The address keeps what was typed for it when
    /// the host has it there.
    fn of_host(&self, host: &dyn Host, url: &Url, password: Option<&str>, detail: impl Into<String>) -> Found {
        let (kept, given) = (host.keyed_page(url, password), password);
        let password = password.filter(|_| kept.is_none()).map(str::to_string);
        Found { kind: Kind::Host(host.id()), name: text::name_of(&self.url), detail: Some(detail.into()), no_file: host.needs_list(url, given), password, url: kept.unwrap_or_else(|| self.url.clone()), ..self.found() }
    }
    /// One the check did not come to.
    fn not_checked(&self, password: Option<&str>) -> Found {
        match Url::parse(&self.url).ok().and_then(|url| Some((host_for(&url)?, url))) {
            Some((host, url)) => {
                let why = host.refused(&url, password).map(|why| why.to_string());
                let f = self.of_host(host.as_ref(), &url, password, "Not checked");
                Found { no_file: f.no_file || why.is_some(), detail: why.or(f.detail), ..f }
            }
            None => Found { name: text::name_of(&self.url), detail: Some("Not checked".into()), ..self.found() },
        }
    }
}

#[derive(Default)]
struct Outcome {
    found: Vec<Found>,
    next: Vec<Item>,
    notes: Vec<String>,
}

impl Outcome {
    fn one(found: Found) -> Self {
        Self { found: vec![found], ..Default::default() }
    }
}

/// What a resolve starts from.
#[derive(Debug, Clone, Default)]
pub struct Request {
    pub text: String,
    /// Names and contents of container, torrent or metalink files.
    pub files: Vec<(String, Vec<u8>)>,
    pub password: Option<String>,
    pub package: Option<String>,
    /// Links a web page sent (Click'n'Load): nothing private is opened.
    pub from_page: bool,
    /// Configured site sign-ins so 401 checks can say "Sign-in saved" (DL-21).
    pub sites: Vec<crate::settings::SiteSignIn>,
    /// The engine's options: by them it leaves out files of a metalink and numbers the rest (PROG-15).
    pub engine: HashMap<String, String>,
    /// What the links' sources are made with (PROG-14).
    pub secret: Vec<u8>,
    /// "Look again": nothing comes from memory (MEGA-R7).
    pub fresh: bool,
}

/// What TorBox can take right now (DL-14).
#[derive(Debug, Clone, Default)]
pub struct TorBoxScope {
    pub domains: Vec<String>,
    /// Video and music sites (DL-33): their pages go to TorBox when Pathweft finds no file itself.
    pub streams: Vec<String>,
    pub torrents: bool,
}

impl TorBoxScope {
    fn has(&self, url: &Url) -> bool {
        Self::among(&self.domains, url)
    }

    fn has_stream(&self, url: &Url) -> bool {
        Self::among(&self.streams, url)
    }

    fn among(domains: &[String], url: &Url) -> bool {
        let domains: Vec<&str> = domains.iter().map(String::as_str).collect();
        hosts::on(url, &domains) && url.path().len() > 1
    }
}

struct Crawl {
    web: Arc<dyn Web>,
    public: Arc<dyn Web>,
    password: Option<String>,
    torbox: TorBoxScope,
    sites: Vec<crate::settings::SiteSignIn>,
}

impl Crawl {
    async fn look(&self, item: Item) -> Outcome {
        let stream = (item.explicit && Url::parse(&item.url).is_ok_and(|u| self.torbox.has_stream(&u)))
            .then(|| Found { kind: Kind::TorBoxOnly, name: text::name_of(&item.url), torbox: true, ..item.found() });
        let out = self.open(item).await;
        match (stream, out.found.as_slice()) {
            // Nothing Pathweft can fetch itself: TorBox knows the site.
            (Some(s), [f]) if out.next.is_empty() && f.kind == Kind::Direct && f.state == State::Unknown && f.detail.as_deref() != Some("Sign-in saved") => Outcome::one(s),
            _ => out,
        }
    }

    async fn open(&self, item: Item) -> Outcome {
        if item.url.starts_with("magnet:") {
            return Outcome::one(self.magnet(&item));
        }
        let Ok(url) = Url::parse(&item.url) else { return item.unknown("Not a usable address") };
        if !matches!(url.scheme(), "http" | "https") {
            return Outcome::one(Found { name: text::name_of(&item.url), ..item.found() });
        }
        if item.public && is_private_host(&url) {
            let f = Found { state: State::Offline, name: text::name_of(&item.url), detail: Some("Points at this PC or the local network".into()), ..item.found() };
            return Outcome::one(f);
        }
        let web = if item.public { &self.public } else { &self.web };
        if let Some(host) = host_for(&url) {
            // DL-13: what a host's script or page leads to is held to public addresses, also for a pasted link.
            return self.share(self.public.as_ref(), host.as_ref(), &url, item).await;
        }
        if self.torbox.has(&url) {
            let f = Found { kind: Kind::TorBoxOnly, name: text::name_of(&item.url), torbox: true, ..item.found() };
            return Outcome::one(f);
        }
        let mut req = Req::get(&item.url);
        if let Some(r) = &item.referer {
            req = req.header("Referer", r.as_str());
        }
        if text::is_container(&item.url) {
            return self.container_link(web.as_ref(), req, item).await;
        }
        // A link that names a file is asked for its headers only; not every server answers that.
        let (named, before) = (text::looks_like_file(&item.url) || item.name_known, web.cookie_header(&item.url));
        let head = if named { web.send(Req { headers: req.headers.clone(), ..Req::head(&item.url) }).await.ok().filter(text::is_file_answer) } else { None };
        let resp = match head {
            Some(r) => r,
            None => match web.send(req.clone().headers_only()).await {
                // DL-07: Byparr's browser passed the site's bot check and answers with its page; the file is asked for once more with the cookies it got.
                Ok(r) if named && !text::is_file_answer(&r) && web.cookie_header(&item.url) != before => web.send(req.file_headers()).await.ok().filter(text::is_file_answer).unwrap_or(r),
                Ok(r) => r,
                Err(e) => return item.unknown(e),
            },
        };
        let name = text::name_from_answer(&resp).or_else(|| text::name_of(&item.url));
        if resp.gone() {
            let f = Found { state: State::Offline, name, detail: Some("The file is no longer there".into()), ..item.found() };
            return Outcome::one(f);
        }
        if text::is_file_answer(&resp) {
            // The address asked for is kept, not the one it leads to: that one may expire.
            let f = Found { state: State::Online, name, size: text::size_from_answer(&resp), cookie: web.cookie_header(&item.url), ..item.found() };
            return Outcome::one(f);
        }
        if resp.status == 401 {
            // DL-21: report 401 as "Sign-in saved" when a site sign-in matches, else "Needs a sign-in".
            let saved = url
                .host_str()
                .is_some_and(|h| crate::modules::site_auth::find_site(&self.sites, h).is_some());
            let detail = if saved { "Sign-in saved" } else { "Needs a sign-in" };
            let f = Found { state: State::Unknown, name, detail: Some(detail.into()), ..item.found() };
            return Outcome::one(f);
        }
        if !resp.ok() {
            return item.unknown(format!("The site answered HTTP {}", resp.status));
        }
        let Ok(at) = Url::parse(&resp.url) else { return item.unknown("Not a usable address") };
        if at != url && item.depth < MAX_DEPTH && host_for(&at).is_some() {
            // A short link that leads to a share.
            let mut next = item.child(at, 0);
            next.explicit = item.explicit;
            return Outcome { next: vec![next], ..Default::default() };
        }
        if !is_page(&resp) {
            return item.unknown("This is not a file");
        }
        let page = resp.text();
        if item.listing.is_some() || item.explicit && text::is_listing(&page) {
            return self.listing(&page, &at, item);
        }
        if !item.explicit {
            return item.unknown("Opens a page instead of a file");
        }
        let public = item.public || !is_private_host(&at);
        let package = text::title(&page);
        let next: Vec<Item> = text::links_in_page(&page, &at)
            .into_iter()
            .filter(|l| *l != item.url && *l != at.as_str())
            .filter(|l| l.starts_with("magnet:") || text::is_container(l) || Url::parse(l).is_ok_and(|u| host_for(&u).is_some() || self.torbox.has(&u)) || text::looks_like_file(l))
            .enumerate()
            .map(|(i, l)| Item { public, package: item.package.clone().or_else(|| package.clone()), referer: Some(at.to_string()), ..item.child(l, i) })
            .collect();
        if next.is_empty() { item.unknown("No files found on this page") } else { Outcome { next, ..Default::default() } }
    }

    fn magnet(&self, item: &Item) -> Found {
        let size = item.url.split(['?', '&']).find_map(|p| p.strip_prefix("xl=")).and_then(|v| v.parse().ok());
        let name = item.url.split(['?', '&']).find_map(|p| p.strip_prefix("dn=")).map(|v| text::percent_decode(&v.replace('+', " ")));
        let valid = MagnetLink::parse(&item.url).is_ok();
        Found {
            kind: Kind::Magnet,
            name: name.filter(|n| !n.trim().is_empty()).or_else(|| Some("Magnet link".into())),
            size,
            detail: (!valid).then(|| "The magnet link is damaged".into()),
            state: if valid { State::Unknown } else { State::Offline },
            torbox: valid && self.torbox.torrents,
            ..item.found()
        }
    }

    async fn share(&self, web: &dyn Web, host: &dyn Host, url: &Url, item: Item) -> Outcome {
        let list = match host.list(web, url, self.password.as_deref()).await {
            Ok(l) => l,
            Err(e) => {
                let mut f = item.of_host(host, url, self.password.as_deref(), e.to_string());
                match e {
                    Refusal::Gone => f.state = State::Offline,
                    Refusal::Unusable(_) => f.no_file = true,
                    Refusal::Retry(seconds, _) => f.again_at = Some(now() + u64::from(seconds)),
                    Refusal::Limit(seconds, _) => {
                        let at = now() + u64::from(seconds);
                        f.again_at = Some(at);
                        f.limit_until = Some(at);
                    }
                    Refusal::Password | Refusal::Other(_) => {}
                }
                f.torbox = f.state != State::Offline && (self.torbox.has(url) || self.torbox.has_stream(url));
                return Outcome::one(f);
            }
        };
        let package = item.package.clone().or_else(|| list.package.clone());
        let join = |more: &[String]| item.folder.iter().chain(more).cloned().collect::<Vec<_>>();
        let mut out = Outcome { notes: list.notes, ..Default::default() };
        // What is typed for a host that has it in its addresses is there already.
        let password = self.password.clone().filter(|_| host.keyed_page(url, None).is_none());
        if list.unread > 0 {
            let detail = format!("{} files of this folder could not be read", list.unread);
            out.found.push(Found { name: package.clone(), package: package.clone(), no_file: true, ..item.of_host(host, url, self.password.as_deref(), detail) });
        }
        for (i, f) in list.files.into_iter().enumerate() {
            let torbox = Url::parse(&f.page).is_ok_and(|u| self.torbox.has(&u));
            out.found.push(Found {
                kind: Kind::Host(host.id()),
                name: f.name,
                size: f.size, size_precision: f.size_precision,
                state: if f.gone { State::Offline } else { State::Online },
                package: package.clone(),
                folder: join(&f.folder),
                password: password.clone(),
                key: f.key,
                unchosen: list.unchosen,
                torbox,
                referer: None,
                ..item.child(f.page, i).found()
            });
        }
        if item.depth < MAX_DEPTH {
            let first = out.found.len();
            out.next.extend(list.folders.into_iter().enumerate().map(|(i, (address, name))| Item { listing: Some(address.clone()), package: package.clone(), public: true, folder: join(&[name]), ..item.child(address, first + i) }));
            let links_start = first + out.next.len();
            out.next.extend(list.links.into_iter().enumerate().map(|(i, address)| Item { package: package.clone(), public: true, explicit: true, referer: None, ..item.child(address, links_start + i) }));
        }
        out
    }

    async fn container_link(&self, web: &dyn Web, req: Req, item: Item) -> Outcome {
        let resp = match web.send(req).await {
            Ok(r) if r.gone() => return Outcome::one(Found { state: State::Offline, name: text::name_of(&item.url), ..item.found() }),
            Ok(r) if !r.ok() => return item.unknown(format!("The site answered HTTP {}", r.status)),
            Ok(r) => r,
            Err(e) => return item.unknown(e),
        };
        let name = text::name_of(&item.url).unwrap_or_default();
        match containers::open(self.web.as_ref(), &name, &resp.body).await {
            Ok(c) => Outcome { next: contents(c, &item), ..Default::default() },
            Err(e) => item.unknown(e),
        }
    }

    /// A web server's folder listing: its files, and its folders below the one asked for.
    fn listing(&self, page: &str, at: &Url, item: Item) -> Outcome {
        let mut base = at.clone();
        base.set_query(None);
        base.set_fragment(None);
        if !base.path().ends_with('/') {
            let cut = base.path().rfind('/').map_or(0, |i| i + 1);
            let path = base.path()[..cut].to_string();
            base.set_path(&path);
        }
        let own = text::percent_decode(base.path().trim_end_matches('/').rsplit('/').next().unwrap_or(""));
        let package = item.package.clone().or_else(|| Some(own).filter(|n| !n.is_empty()).or_else(|| base.host_str().map(str::to_string)));
        let (mut next, mut files) = (Vec::new(), Vec::new());
        for (i, l) in text::links_in_page(page, &base).into_iter().enumerate() {
            let Ok(u) = Url::parse(&l) else { continue };
            // Only what lies directly in this folder; the column headers' sort links have a query.
            let Some(rest) = l.strip_prefix(base.as_str()).filter(|r| !r.is_empty() && u.query().is_none() && u.fragment().is_none()) else { continue };
            let name = text::percent_decode(rest.trim_end_matches('/'));
            if rest.trim_end_matches('/').contains('/') {
                continue;
            }
            let child = Item { package: package.clone(), referer: Some(base.to_string()), ..item.child(&l, i) };
            if rest.ends_with('/') {
                if item.depth < MAX_DEPTH {
                    let folder = item.folder.iter().cloned().chain([name]).collect();
                    next.push(Item { listing: Some(l), folder, ..child });
                }
            } else {
                files.push(Item { name_known: true, ..child });
            }
        }
        if next.is_empty() && files.is_empty() && item.listing.is_none() {
            return item.unknown("The folder is empty");
        }
        if files.len() <= CHECKED_IN_LISTING {
            next.extend(files);
            return Outcome { next, ..Default::default() };
        }
        let sizes = text::listing_sizes(page, &base);
        let found = files.into_iter().map(|f| {
            let size = sizes.get(&f.url).copied();
            Found { state: State::Online, name: text::name_of(&f.url), size: size.map(|s| s.0), size_precision: size.and_then(|s| s.1), ..f.found() }
        }).collect();
        Outcome { found, next, ..Default::default() }
    }
}

fn contents(c: containers::Contents, item: &Item) -> Vec<Item> {
    let mut next = Vec::new();
    for (name, links) in c.packages {
        for l in links {
            // Container links are what the site hands out: treated as pasted, but kept off the local network.
            next.push(Item { package: name.clone().or_else(|| item.package.clone()), public: true, explicit: Url::parse(&l).is_ok_and(|u| host_for(&u).is_some()), referer: None, ..item.child(l, next.len()) });
        }
    }
    next
}

pub fn magnet_hash(f: &Found) -> Option<String> {
    match &f.kind {
        Kind::Magnet => MagnetLink::parse(&f.url).ok().map(|m| m.info_hash_hex().to_ascii_lowercase()),
        Kind::Torrent(b) => TorrentMeta::parse(b).ok().map(|m| hex::encode(m.network_info_hash())),
        _ => None,
    }
}

pub fn is_metalink(name: &str) -> bool {
    let name = name.to_ascii_lowercase();
    name.ends_with(".metalink") || name.ends_with(".meta4")
}

async fn run(session: &Session, web: Arc<dyn Web>, public: Arc<dyn Web>, request: Request, torbox: TorBoxScope, mut cancelled: watch::Receiver<bool>) {
    ext::registry().refresh_if_changed();
    let crawl = Arc::new(Crawl { web, public, password: request.password.clone(), torbox, sites: request.sites.clone() });
    let mut queue: VecDeque<Item> = VecDeque::new();
    let mut notes: Vec<String> = Vec::new();
    let root = |i: usize| Item { order: vec![i as u32], explicit: true, public: request.from_page, package: request.package.clone(), ..Default::default() };
    for (i, (name, bytes)) in request.files.iter().enumerate() {
        let at = root(i);
        let lower = name.to_ascii_lowercase();
        if lower.ends_with(".torrent") {
            let f = opened::torrent(name, bytes, crawl.torbox.torrents, at.found());
            session.progress().found.push(f);
        } else if is_metalink(name) {
            session.progress().found.push(opened::metalink(name, bytes, &request.engine, at.found()));
        } else {
            match containers::open(crawl.web.as_ref(), name, bytes).await {
                Ok(c) => queue.extend(contents(c, &at)),
                Err(e) => notes.push(format!("{name}: {e}.")),
            }
        }
    }
    let first = request.files.len();
    queue.extend(text::links_in_text(&request.text).into_iter().enumerate().map(|(i, url)| Item { url, ..root(first + i) }));

    let mut seen: HashSet<String> = HashSet::new();
    let mut running: JoinSet<Outcome> = JoinSet::new();
    let mut open: HashMap<tokio::task::Id, (String, Item)> = HashMap::new();
    let (mut pages, mut links) = (0usize, 0usize);
    // A pasted page takes no place away from the links on it.
    let room = MAX_LINKS + queue.len().min(MAX_LINKS);
    let (mut more_links, mut more_pages) = (0usize, 0usize);
    // Links that were looked at one by one.
    let mut alone = 0usize;
    let deadline = tokio::time::Instant::now() + MAX_TIME;
    let host = |i: Item| (Url::parse(&i.url).ok().and_then(|u| u.host_str().map(str::to_string)).unwrap_or_default(), i);
    let mut queue: VecDeque<(String, Item)> = queue.into_iter().map(host).collect();
    let mut busy: HashMap<String, usize> = HashMap::new();
    let mega = Arc::default();
    loop {
        while running.len() < AT_ONCE {
            let Some((at, item)) = queue.iter().position(|(h, _)| busy.get(h).is_none_or(|n| *n < AT_ONCE_PER_HOST)).and_then(|i| queue.remove(i)) else { break };
            if !seen.insert(item.url.clone()) {
                continue;
            }
            if item.opens() {
                if pages >= MAX_PAGES { more_pages += 1; continue; }
                pages += 1;
            } else {
                if links >= room { more_links += 1; continue; }
                links += 1;
            }
            session.progress().total += 1;
            *busy.entry(at.clone()).or_default() += 1;
            let (crawl, asked) = (Arc::clone(&crawl), item.clone());
            let id = running.spawn(crate::mega::nodes::in_resolve(Arc::clone(&mega), async move { crawl.look(asked).await })).id();
            open.insert(id, (at, item));
        }
        if running.is_empty() {
            break;
        }
        tokio::select! {
            _ = cancelled.changed() => return,
            _ = tokio::time::sleep_until(deadline) => {
                notes.push("Stopped after 3 minutes; some links were not checked.".into());
                running.abort_all();
                // What was not reached is still offered, unchecked.
                let left = open.drain().map(|(_, (_, i))| i).chain(queue.drain(..).map(|(_, i)| i).filter(|i| seen.insert(i.url.clone())).collect::<Vec<_>>());
                let mut p = session.progress();
                for i in left {
                    if alone >= MAX_LINKS { more_links += 1; continue; }
                    alone += 1;
                    p.found.push(i.not_checked(crawl.password.as_deref()));
                }
                break;
            }
            next = running.join_next_with_id() => {
                let Some(next) = next else { continue };
                let id = next.as_ref().map(|(id, _)| *id).unwrap_or_else(|e| e.id());
                let Some((at, item)) = open.remove(&id) else { continue };
                if let Some(n) = busy.get_mut(&at) { *n -= 1; }
                // A look that broke off still leaves its link in the list.
                let out = next.map(|(_, out)| out).unwrap_or_else(|_| item.unknown("Could not be checked"));
                queue.extend(out.next.into_iter().map(host));
                out.notes.into_iter().for_each(|n| if !notes.contains(&n) { notes.push(n) });
                let mut p = session.progress();
                p.checked += 1;
                // What one answer lists costs no request for each file (MEGA-R4).
                let list = out.found.len() > 1;
                for f in out.found {
                    if !list && alone >= MAX_LINKS { more_links += 1; continue; }
                    alone += usize::from(!list);
                    p.found.push(f);
                }
            }
        }
    }
    if more_links > 0 {
        let listed = session.progress().found.len();
        notes.push(format!("Only the first {listed} links are listed ({more_links} more)."));
    }
    if more_pages > 0 {
        notes.push(format!("Only the first {MAX_PAGES} pages and folders were opened ({more_pages} more)."));
    }
    let mut p = session.progress();
    p.notes = notes;
    arrange(&mut p.found);
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |d| d.as_secs())
}

/// The order links were met in, packages for split archives, mirrors marked.
fn arrange(found: &mut Vec<Found>) {
    found.sort_by(|a, b| a.order.cmp(&b.order));
    // One file by two addresses: a host's file is known by its own page. Torrent files have no address. One that a link leads to stays chosen.
    let asked: HashSet<String> = if found.iter().any(|f| f.unchosen) { found.iter().filter(|f| !f.unchosen).map(|f| f.url.clone()).collect() } else { HashSet::new() };
    found.iter_mut().filter(|f| asked.contains(&f.url)).for_each(|f| f.unchosen = false);
    let mut same: HashSet<(&'static str, String)> = HashSet::new();
    found.retain(|f| {
        let host = if let Kind::Host(id) = f.kind { id } else { "" };
        f.url.is_empty() || same.insert((host, f.url.clone()))
    });
    let mut sets: HashMap<String, usize> = HashMap::new();
    let base = |f: &Found| f.name.as_deref().and_then(|n| text::split_archive(n).or_else(|| text::archive_base(n)));
    for f in found.iter().filter(|f| f.package.is_none()) {
        if let Some(b) = base(f) { *sets.entry(b.to_lowercase()).or_default() += 1; }
    }
    for f in found.iter_mut().filter(|f| f.package.is_none()) {
        if let Some(b) = base(f).filter(|b| sets.get(&b.to_lowercase()).is_some_and(|n| *n > 1)) { f.package = Some(b); }
    }
    let mut met = text::SameFiles::default();
    for (n, f) in found.iter_mut().enumerate() {
        if let Some(file) = f.file_name() {
            f.mirror = met.meet(format!("{}\\{file}", f.folder.join("\\").to_lowercase()), f.size, f.size_precision, n).is_some();
        }
    }
}

#[cfg(test)]
pub mod tests {
    use super::web::{Body, Read, Resp, USER_AGENT};
    use super::*;
    use aria2_core::engine::metalink::to_request_group::MetalinkToRequestGroup;
    use aria2_core::request::request_group::DownloadOptions;
    use async_trait::async_trait;
    use serde_json::Value;
    use std::sync::Mutex;

    /// A web of recorded pages: an address (with query) and what it answers.
    pub struct Pages {
        pages: HashMap<String, Resp>,
        sent: Mutex<Vec<(String, String)>>,
        cookies: Mutex<HashMap<String, String>>,
    }

    impl Pages {
        pub fn new<const N: usize>(pages: [(&str, u16, &str); N]) -> Self {
            Self::of(pages.into())
        }
        pub fn of(pages: Vec<(&str, u16, &str)>) -> Self {
            let one = |(url, status, body): (&str, u16, &str)| {
                let kind = if body.starts_with('<') { "text/html" } else if body.starts_with(['{', '[']) { "application/json" } else { "application/octet-stream" };
                let headers = vec![("content-type".to_string(), kind.to_string()), ("content-length".to_string(), body.len().to_string())];
                (url.to_string(), Resp { status, url: url.to_string(), headers, body: body.as_bytes().to_vec(), cut: false })
            };
            Self { pages: pages.into_iter().map(one).collect(), sent: Mutex::default(), cookies: Mutex::default() }
        }
        pub fn with_header(mut self, url: &str, name: &str, value: &str) -> Self {
            let page = self.pages.get_mut(url).expect("a page of this test");
            page.headers.retain(|(n, _)| n != name);
            page.headers.push((name.to_string(), value.to_string()));
            self
        }
        /// Address and body of everything asked for.
        pub fn sent(&self) -> Vec<(String, String)> {
            self.sent.lock().unwrap().clone()
        }
    }

    #[async_trait]
    impl Web for Pages {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            let body = match &req.body {
                Body::None => String::new(),
                Body::Form(f) => f.iter().map(|(k, v)| format!("{k}={v}")).collect::<Vec<_>>().join("&"),
                Body::Json(v) => v.to_string(),
                Body::Raw(_, b) => String::from_utf8_lossy(b).into_owned(),
            };
            self.sent.lock().unwrap().push((req.url.clone(), body));
            self.pages.get(&req.url).cloned().ok_or_else(|| format!("no such page in the test: {}", req.url))
        }
        fn cookie(&self, _url: &str, name: &str) -> Option<String> {
            self.cookies.lock().unwrap().get(name).cloned()
        }
        fn set_cookie(&self, _url: &str, name: &str, value: &str) {
            self.cookies.lock().unwrap().insert(name.into(), value.into());
        }
        fn cookie_header(&self, _url: &str) -> Option<String> {
            None
        }
        fn user_agent(&self, _url: &str) -> String {
            USER_AGENT.into()
        }
    }

    async fn resolve(web: impl Web + 'static, request: Request, torbox: TorBoxScope) -> Value {
        let web: Arc<dyn Web> = Arc::new(web);
        let sessions = Sessions::default();
        let id = sessions.start(Arc::clone(&web), web, request, &HashSet::new(), async move { torbox }, |h: Vec<String>| async move { Some(h.into_iter().take(1).collect()) }).unwrap();
        let s = sessions.get(&id).unwrap();
        while !s.done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        s.status()
    }

    fn text_request(text: &str) -> Request {
        Request { text: text.into(), ..Default::default() }
    }

    fn names(v: &Value) -> Vec<String> {
        v["packages"].as_array().unwrap().iter().flat_map(|p| {
            let n = p["name"].as_str().unwrap_or("-").to_string();
            p["links"].as_array().unwrap().iter().map(move |l| format!("{n}|{}|{}|{}|{}", l["folder"].as_str().unwrap(), l["name"].as_str().unwrap_or("?"), l["state"].as_str().unwrap(), l["size"].as_u64().map_or("-".into(), |s| s.to_string()))).collect::<Vec<_>>()
        }).collect()
    }

    #[tokio::test]
    async fn a_listing_with_a_subfolder_and_a_dead_link() {
        let web = Pages::new([
            ("https://a.example/pub/", 200, r#"<title>Index of /pub</title><a href="?C=N;O=D">Name</a><a href="/">Parent Directory</a><a href="a.zip">a</a><a href="gone.zip">g</a><a href="sub/">sub/</a>"#),
            ("https://a.example/pub/a.zip", 200, "12345"),
            ("https://a.example/pub/gone.zip", 404, "<p>no"),
            ("https://a.example/pub/sub/", 200, r#"<title>Index of /pub/sub</title><a href="../">up</a><a href="b.bin">b</a>"#),
            ("https://a.example/pub/sub/b.bin", 200, "123"),
        ]);
        let v = resolve(web, text_request("https://a.example/pub/"), TorBoxScope::default()).await;
        assert_eq!(names(&v), ["pub||a.zip|online|5", "pub||gone.zip|offline|-", "pub|sub|b.bin|online|3"]);
    }

    #[tokio::test]
    async fn a_long_listing_is_not_asked_file_by_file() {
        let rows: String = (0..60).map(|i| format!("<a href=\"f{i}.bin\">f{i}.bin</a>  2026-01-01 10:00  {}\n", if i == 0 { "1.5K".into() } else { i.to_string() })).collect();
        let web = Arc::new(Pages::new([("https://a.example/long/", 200, &format!("<title>Index of /long</title><pre>{rows}</pre>"))]));
        let sessions = Sessions::default();
        let id = sessions.start(web.clone(), web.clone(), text_request("https://a.example/long/"), &HashSet::new(), async { TorBoxScope::default() }, |_| async { None }).unwrap();
        while !sessions.get(&id).unwrap().done() {
            tokio::time::sleep(Duration::from_millis(5)).await;
        }
        let v = names(&sessions.get(&id).unwrap().status());
        assert_eq!((v.len(), v[0].as_str(), v[7].as_str(), web.sent().len()), (60, "long||f0.bin|online|1536", "long||f7.bin|online|7", 1));
    }

    #[tokio::test]
    async fn an_ordinary_page_gives_its_files_and_nothing_private() {
        let web = Pages::new([
            ("https://a.example/post", 200, r#"<title>A post</title><a href="/style.css">s</a><a href="/about">x</a><a href="/f.7z">f</a><a href="https://pixeldrain.com/u/abc">p</a><a href="http://192.168.0.1/f.zip">r</a>"#),
            ("https://a.example/f.7z", 200, "1234"),
            ("https://pixeldrain.com/api/file/abc/info", 200, r#"{"id":"abc","name":"f.7z","size":4}"#),
            ("https://a.example/empty", 200, "<title>Nothing</title>"),
        ]);
        // The same file by its page and by its API address is one row.
        let v = resolve(web, text_request("https://a.example/post https://pixeldrain.com/api/file/abc https://a.example/empty https://a.example/missing.zip"), TorBoxScope::default()).await;
        assert_eq!(names(&v), ["A post||f.7z|online|4", "A post||f.7z|online|4", "A post||f.zip|offline|-", "-||empty|unknown|-", "-||missing.zip|unknown|-"]);
        let l = &v["packages"][0]["links"];
        assert_eq!((l[0]["mirror"].as_bool(), l[1]["mirror"].as_bool(), l[1]["host"].as_str()), (Some(false), Some(true), Some("Pixeldrain")));
        assert_eq!(v["packages"][1]["links"][0]["detail"], "No files found on this page");
    }

    #[test]
    fn mirrors_are_told_by_name_folder_and_size() {
        let f = |name: &str, size: Option<u64>, state: State, folder: &str, n: u32| Found { url: format!("https://a.example/{n}"), name: Some(name.into()), size, state, folder: vec![folder.into()], order: vec![n], ..Default::default() };
        let mut l = vec![
            f("a.zip", Some(1 << 20), State::Online, "x", 0),
            f("A.zip", None, State::Online, "X", 1),
            f("a.zip", Some(2 << 20), State::Online, "x", 2),
            f("a.zip", Some(5), State::Unknown, "x", 3),
            f("a.zip", Some(5), State::Online, "y", 4),
            f("A.ZIP", Some(1 << 20), State::Online, "X", 5),
        ];
        arrange(&mut l);
        assert_eq!(l.iter().map(|f| f.mirror).collect::<Vec<_>>(), [false, false, false, false, false, true]);
        assert_eq!(crate::links::separate(&l.into_iter().map(Some).enumerate().collect::<Vec<_>>()), 5);
    }

    #[tokio::test]
    async fn a_hosts_links_never_point_home() {
        let id = "0123456789abcdef0123456789abcdef";
        let page = format!("https://multiup.io/en/mirror/{id}/a.zip");
        let web = Pages::new([
            (page.as_str(), 200, r#"<button link="http://192.168.1.1/a.zip">r</button><button link="https://a.example/a.zip">a</button>"#),
            ("http://192.168.1.1/a.zip", 200, "1234"),
            ("https://a.example/a.zip", 200, "1234"),
        ]);
        let v = resolve(web, text_request(&page), TorBoxScope::default()).await;
        assert_eq!(names(&v), ["a.zip||a.zip|offline|-", "a.zip||a.zip|online|4"]);
    }

    #[tokio::test]
    async fn a_container_and_split_archives() {
        use base64::Engine;
        let e = |s: &str| base64::engine::general_purpose::STANDARD.encode(s);
        let xml = format!("<dlc><content><package name=\"{}\"><file><url>{}</url></file></package></content></dlc>", e("Set"), e("https://a.example/x.bin"));
        let (file, answer) = containers::tests::make_dlc(&xml, b"0123456789abcdef");
        let web = Pages::new([
            (containers::DLC_SERVICE, 200, answer.as_str()),
            ("https://a.example/x.bin", 200, "1"),
            ("https://a.example/Film.part1.rar", 200, "12"),
            ("https://a.example/Film.part2.rar", 200, "123"),
        ]);
        let request = Request { files: vec![("set.dlc".into(), file.into_bytes()), ("bad.ccf".into(), b"nonsense".to_vec())], ..text_request("https://a.example/Film.part1.rar\nhttps://a.example/Film.part2.rar") };
        let v = resolve(web, request, TorBoxScope::default()).await;
        assert_eq!(names(&v), ["Set||x.bin|online|1", "Film||Film.part1.rar|online|2", "Film||Film.part2.rar|online|3"]);
        assert!(v["note"].as_str().unwrap().contains("bad.ccf"));
    }

    /// A site whose file opens only with the cookie Byparr's browser gets; `opens` is whether the cookie is enough.
    struct Checked { solved: Mutex<bool>, opens: bool }

    #[async_trait]
    impl Web for Checked {
        async fn send(&self, req: Req) -> Result<Resp, String> {
            let mut solved = self.solved.lock().unwrap();
            let (status, kind) = match (*solved && self.opens, req.method, req.read) {
                (true, ..) => (200, "application/octet-stream"),
                (_, "HEAD", _) | (.., Read::Headers) => (403, "text/html"),
                _ => { *solved = true; (200, "text/html") } // Byparr's page
            };
            let headers = vec![("content-type".into(), kind.into()), ("content-length".into(), "9".into())];
            Ok(Resp { status, url: req.url, headers, body: Vec::new(), cut: false })
        }
        fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
        fn set_cookie(&self, _: &str, _: &str, _: &str) {}
        fn cookie_header(&self, _: &str) -> Option<String> { self.solved.lock().unwrap().then(|| "cf_clearance=1".into()) }
        fn user_agent(&self, _: &str) -> String { USER_AGENT.into() }
    }

    #[tokio::test]
    async fn a_file_behind_a_bot_check_is_found_with_byparrs_cookies() {
        for opens in [true, false] {
            let v = resolve(Checked { solved: Mutex::new(false), opens }, text_request("https://files.example/set.bin"), TorBoxScope::default()).await;
            let l = &v["packages"][0]["links"][0];
            assert_eq!((l["state"].as_str(), l["nofile"].as_bool()), if opens { (Some("online"), Some(false)) } else { (Some("unknown"), Some(true)) }, "{v}");
        }
    }

    #[tokio::test]
    async fn torbox_takes_magnets_and_its_hosts() {
        let hash = "0123456789abcdef0123456789abcdef01234567";
        let scope = TorBoxScope { domains: vec!["rapid.example".into()], torrents: true, ..Default::default() };
        let v = resolve(Pages::new([]), text_request(&format!("magnet:?xt=urn:btih:{hash}&dn=My+Film&xl=99 https://www.rapid.example/file/1/a.rar")), scope).await;
        let l: Vec<&Value> = v["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).collect();
        assert_eq!((l[0]["name"].as_str(), l[0]["torbox"].as_str(), l[0]["size"].as_u64()), (Some("My Film"), Some("cached"), Some(99)));
        assert_eq!((l[1]["name"].as_str(), l[1]["torbox"].as_str()), (Some("a.rar"), Some("yes")));
    }

    #[tokio::test]
    async fn torbox_takes_a_video_page_only_when_it_has_no_file() {
        let scope = TorBoxScope { streams: vec!["tube.example".into()], ..Default::default() };
        let web = Pages::new([
            ("https://tube.example/watch/1", 200, "<html><title>A film</title><p>player</p></html>"),
            ("https://tube.example/files", 200, "<html><a href=\"/a.zip\">a</a></html>"),
        ]);
        let v = resolve(web, text_request("https://tube.example/watch/1 https://tube.example/files"), scope).await;
        let l: Vec<&Value> = v["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).collect();
        let of = |end: &str| l.iter().find(|x| x["url"].as_str().unwrap().ends_with(end)).map(|x| x["torbox"].as_str().unwrap().to_string());
        assert_eq!((of("/watch/1").as_deref(), of("/a.zip").as_deref(), l.len()), (Some("yes"), Some("no"), 2));
    }

    #[tokio::test]
    async fn a_file_a_host_lists_does_not_go_to_torbox_as_a_video_page() {
        let scope = TorBoxScope { streams: vec!["pixeldrain.com".into()], ..Default::default() };
        let web = Pages::new([("https://pixeldrain.com/api/file/abc/info", 200, r#"{"id":"abc","name":"f.7z","size":4}"#)]);
        let v = resolve(web, text_request("https://pixeldrain.com/u/abc"), scope).await;
        let l = &v["packages"][0]["links"][0];
        assert_eq!((names(&v)[0].as_str(), l["torbox"].as_str()), ("-||f.7z|online|4", Some("no")));
    }

    /// A site that never answers.
    struct Silent;

    #[async_trait]
    impl Web for Silent {
        async fn send(&self, _: Req) -> Result<Resp, String> {
            std::future::pending().await
        }
        fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
        fn set_cookie(&self, _: &str, _: &str, _: &str) {}
        fn cookie_header(&self, _: &str) -> Option<String> { None }
        fn user_agent(&self, _: &str) -> String { USER_AGENT.into() }
    }

    #[tokio::test(start_paused = true)]
    async fn what_the_check_did_not_come_to_stays_with_its_site() {
        let (key, other, folder_key) = ("BwcH".repeat(10) + "Bwc", "CAgI".repeat(10) + "CAg", "BwcH".repeat(5) + "Bw");
        let told = async |text: String, password: Option<String>| -> Vec<(String, bool, String)> {
            let v = resolve(Silent, Request { password, ..text_request(&text) }, TorBoxScope::default()).await;
            assert!(![&key, &other, &folder_key].iter().any(|k| v.to_string().contains(*k)) && v["note"].as_str().unwrap().contains("3 minutes"), "{v}");
            let of = |l: &Value| (l["host"].as_str().unwrap().into(), l["nofile"].as_bool().unwrap(), l["detail"].as_str().unwrap().into());
            v["packages"].as_array().unwrap().iter().flat_map(|p| p["links"].as_array().unwrap()).map(of).collect()
        };
        let waits = |host: &str, no_file| (host.to_string(), no_file, "Not checked".to_string());
        // A folder and a file with two keys to choose from are no file yet, one with a single key is.
        let folder = format!("https://mega.nz/folder/FFFFffff#{folder_key}");
        let text = format!("{folder} https://mega.nz/file/AAAAbbbb#{key} https://mega.nz/file/CCCCdddd https://pixeldrain.com/u/abc https://a.example/x.bin");
        assert_eq!(told(text, Some(other.clone())).await, [waits("Mega", true), waits("Mega", true), waits("Mega", false), waits("Pixeldrain", false), waits("a.example", false)]);
        // One without a key says so, also when its turn never came.
        let many: String = (0..AT_ONCE).map(|i| format!("https://mega.nz/file/AAAAbb{i:02}#{key} ")).collect();
        let mut told = told(format!("{many}https://mega.nz/file/CCCCdddd"), None).await;
        let (_, no_file, why) = told.pop().unwrap();
        assert!(no_file && why.contains("needs its password") && told.iter().all(|t| *t == waits("Mega", false)), "{why} {told:?}");
    }

    /// PROG-15: a chosen number is the engine's own, so the file that is shown under it is the one that comes.
    #[tokio::test]
    async fn a_link_list_is_numbered_as_the_engine_numbers_it() {
        let file = |name: &str, language: &str| format!("<file name=\"{name}\"><language>{language}</language><url>https://a.example/{name}</url></file>");
        let list = format!("<metalink xmlns=\"urn:ietf:params:xml:ns:metalink\">{}{}{}</metalink>", file("a.bin", "de"), file("b.bin", "en"), file("c.bin", "en"));
        for (language, shown) in [("", vec![(1, "a.bin"), (2, "b.bin"), (3, "c.bin")]), ("en", vec![(1, "b.bin"), (2, "c.bin")])] {
            let engine: HashMap<String, String> = [("metalink-language".to_string(), language.to_string())].into();
            let request = Request { files: vec![("set.META4".into(), list.clone().into_bytes())], engine: engine.clone(), ..Default::default() };
            let v = resolve(Silent, request, TorBoxScope::default()).await;
            let files = v["packages"][0]["links"][0]["files"].as_array().unwrap();
            assert_eq!(files.iter().map(|f| (f["index"].as_u64().unwrap(), f["path"].as_str().unwrap())).collect::<Vec<_>>(), shown, "{language}");
            for (number, name) in shown {
                let options = DownloadOptions { select_file: Some(number.to_string()), ..DownloadOptions::from_option_strings(&engine) };
                let mut gids = std::iter::repeat_with(aria2_core::request::request_group::GroupId::new_random);
                let made = MetalinkToRequestGroup::new().create_groups_from_bytes(list.as_bytes(), &options, &mut gids).unwrap().resource_groups;
                assert_eq!((made.len(), made[0].read().unwrap().output_name().as_deref()), (1, Some(name)));
            }
        }
    }

    #[tokio::test]
    async fn many_links_stop_at_the_limit() {
        let page: String = (0..700).map(|i| format!("<a href=\"/{i}.zip\">x</a>")).collect();
        let web = Pages::new([("https://a.example/many", 200, &format!("<title>Many</title>{page}"))]);
        let v = resolve(web, text_request("https://a.example/many"), TorBoxScope::default()).await;
        assert_eq!(names(&v).len(), MAX_LINKS);
        assert!(v["note"].as_str().unwrap().contains("200 more"));
    }

    /// Its files are in one answer; a link beside it keeps its place.
    #[tokio::test]
    async fn a_long_folder_is_listed_whole() {
        {
            let files = 20_001;
            let page: String = (0..files).map(|i| format!("<a href=\"{i}.zip\">{i}.zip</a>")).collect();
            let web = Pages::new([("https://a.example/many/", 200, &format!("<title>Index of /many</title>{page}")), ("https://a.example/one.zip", 200, "x")]);
            let v = resolve(web, text_request("https://a.example/many/ https://a.example/one.zip"), TorBoxScope::default()).await;
            assert_eq!((names(&v).len(), &v["note"]), (files + 1, &Value::Null));
        }
    }
}
