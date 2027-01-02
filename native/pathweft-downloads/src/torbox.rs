//! TorBox's API (DL-14): https://api-docs.torbox.app, and what JDownloader's jd/plugins/hoster/TorboxApp.java does with it.
//! The key goes only to api.torbox.app and is never logged; its links hold a token too, so they are not logged either.

use crate::resolver::hosts::on;
use crate::resolver::text::safe_name;
use crate::resolver::web::{Body, Req, Resp, Web};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::HashSet;
use std::sync::Arc;

const API: &str = "https://api.torbox.app/v1/api";
const LIST_LIMIT: usize = 1000;

/// Valid rows are usable even when the response cannot prove that a row is absent.
pub struct Observation<T> {
    pub rows: T,
    pub complete: bool,
    /// All returned rows have their structural key, even if the page may omit other items.
    pub well_formed: bool,
}

fn download_hash(row: &Value) -> String {
    row["hash"].as_str().unwrap_or("").trim().to_ascii_lowercase()
}

pub(crate) fn incomplete_list() -> TorBoxError {
    TorBoxError { unreachable: true, retry: None, message: "TorBox gave an incomplete download list".into() }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Section {
    Torrents,
    Webdl,
}

impl Section {
    fn path(self) -> &'static str {
        match self { Self::Torrents => "torrents", Self::Webdl => "webdl" }
    }
    fn id(self) -> &'static str {
        match self { Self::Torrents => "torrent_id", Self::Webdl => "web_id" }
    }
    fn queue(self) -> &'static str {
        match self { Self::Torrents => "torrent", Self::Webdl => "webdl" }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TorBoxError {
    /// TorBox was not reached, or its answer was no answer of the API.
    pub unreachable: bool,
    /// Worth asking again, after this many seconds.
    pub retry: Option<u64>,
    /// As shown: "TorBox: ...".
    pub message: String,
}

#[derive(Debug, Clone, Default, PartialEq)]
pub struct File {
    pub id: u64,
    /// The folders inside the item and the file's name.
    pub folder: Vec<String>,
    pub name: String,
    pub size: u64,
    pub infected: bool,
}

/// One of the user's items in TorBox.
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Entry {
    pub id: u64,
    pub hash: String,
    pub name: String,
    pub size: u64,
    pub source: Option<String>,
    pub ready: bool,
    pub state: String,
    pub error: Option<String>,
    /// 0 to 1.
    pub progress: Option<f64>,
    pub speed: u64,
    pub files: Vec<File>,
}

impl Entry {
    /// TorBox can keep a torrent as one .zip, also when it was asked not to, and gives that as its only file (#1016). `own`: the paths of the
    /// torrent's files where they are known, which its list has to have then. Otherwise a single .zip is a pack unless the torrent itself is
    /// called like it. In doubt it is one: the engine always gets the right files.
    pub fn is_pack(&self, own: Option<&[String]>) -> bool {
        if let Some(own) = own {
            let mut there = HashSet::new();
            for f in &self.files {
                there.insert(plain(f.folder.iter().chain([&f.name]).map(String::as_str)));
                // The torrent's own folder may stand before the path.
                there.insert(plain(f.folder.iter().skip(1).chain([&f.name]).map(String::as_str)));
            }
            return !own.iter().all(|path| there.contains(&plain(path.split(['/', '\\']))));
        }
        let [only] = self.files.as_slice() else { return false };
        let name = safe_name(&only.name).to_lowercase();
        name.ends_with(".zip") && name != safe_name(&self.name).to_lowercase()
    }
}

/// A path as it is compared: names as they can be on the disk, without case.
fn plain<'a>(parts: impl Iterator<Item = &'a str>) -> String {
    parts.map(|p| safe_name(p).to_lowercase()).collect::<Vec<_>>().join("/")
}

/// What a create answers: the item's number, or none while it waits in TorBox's queue.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Created {
    pub id: Option<u64>,
    pub hash: String,
}

/// One site TorBox fetches from, with what the account may still take from it today (DL-33). A limit of 0 is none.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Hoster {
    pub name: String,
    pub domains: Vec<String>,
    /// Switched on by TorBox.
    pub up: bool,
    /// A video or music site: its links are pages.
    pub stream: bool,
    pub note: Option<String>,
    pub links_used: u64,
    pub links_limit: u64,
    pub bytes_used: u64,
    pub bytes_limit: u64,
}

impl Hoster {
    fn read(v: &Value) -> Option<Self> {
        let count = |k: &str| v[k].as_u64().or_else(|| v[k].as_f64().map(|n| n as u64)).unwrap_or(0);
        let mut domains: Vec<String> = v["domains"].as_array().into_iter().flatten().filter_map(|d| d.as_str()).map(|d| d.trim().trim_start_matches("www.").to_ascii_lowercase()).collect();
        // Usenet stands among the sites without an address of its own.
        domains.retain(|d| d.contains('.'));
        let name = v["name"].as_str().map(str::trim).filter(|n| !n.is_empty()).map(str::to_string).or_else(|| domains.first().cloned())?;
        (!domains.is_empty()).then(|| Self {
            name,
            domains,
            up: v["status"] == true,
            stream: v["type"] == "stream",
            note: v["note"].as_str().map(str::trim).filter(|n| !n.is_empty()).map(str::to_string),
            links_used: count("daily_link_used"),
            links_limit: count("daily_link_limit"),
            bytes_used: count("daily_bandwidth_used"),
            bytes_limit: count("daily_bandwidth_limit"),
        })
    }

    /// What of today's share is gone, if any is.
    fn used_up(&self) -> Option<String> {
        if self.links_limit > 0 && self.links_used >= self.links_limit {
            return Some(format!("today's {} links of {} are used up", self.links_limit, self.name));
        }
        (self.bytes_limit > 0 && self.bytes_used >= self.bytes_limit).then(|| format!("today's traffic of {} is used up", self.name))
    }
}

/// The addresses of the sites that are on: file hosts, or video and music sites.
pub fn domains(sites: &[Hoster], stream: bool) -> Vec<String> {
    sites.iter().filter(|h| h.up && h.stream == stream).flat_map(|h| h.domains.iter().cloned()).collect()
}

#[derive(Clone)]
pub struct TorBox {
    web: Arc<dyn Web>,
    key: String,
}

impl TorBox {
    pub fn new(web: Arc<dyn Web>, key: String) -> Self {
        // The site shows the key with dashes; both forms are the same key.
        Self { web, key: key.trim().to_string() }
    }

    async fn response(&self, req: Req) -> Result<Resp, TorBoxError> {
        let req = req.header("Authorization", format!("Bearer {}", self.key)).header("Accept", "application/json").header("User-Agent", "Pathweft").no_follow();
        self.web.send(req).await.map_err(|_| TorBoxError { unreachable: true, retry: None, message: "TorBox could not be reached".into() })
    }

    async fn call(&self, req: Req) -> Result<Value, TorBoxError> {
        read(&self.response(req).await?)
    }

    /// The plan the key belongs to: the check of the Settings row.
    pub async fn account(&self) -> Result<String, TorBoxError> {
        let me = self.call(Req::get(format!("{API}/user/me"))).await?;
        let plan = match me["plan"].as_u64() { Some(0) => "Free", Some(1) => "Essential", Some(2) => "Pro", Some(3) => "Standard", _ => "Unknown" };
        let until = me["premium_expires_at"].as_str().and_then(|d| d.get(..10)).filter(|_| me["plan"].as_u64() != Some(0));
        Ok(until.map_or_else(|| format!("{plan} plan"), |d| format!("{plan} plan until {d}")))
    }

    /// The sites TorBox knows, also those it has switched off.
    pub async fn hosters(&self) -> Result<Vec<Hoster>, TorBoxError> {
        let list = self.call(Req::get(format!("{API}/webdl/hosters"))).await?;
        Ok(list.as_array().into_iter().flatten().filter_map(Hoster::read).collect())
    }

    /// A refused link of a site whose share of today is gone says so and is tried again later (DL-33).
    async fn explained(&self, link: &str, e: TorBoxError) -> TorBoxError {
        let (false, Ok(url)) = (e.unreachable, url::Url::parse(link)) else { return e };
        let sites = self.hosters().await.unwrap_or_default();
        let gone = sites.iter().filter(|h| h.domains.iter().any(|d| on(&url, &[d.as_str()]))).find_map(Hoster::used_up);
        match gone {
            Some(gone) => TorBoxError { retry: Some(e.retry.unwrap_or(0).max(3600)), message: format!("{}; {gone}", e.message), ..e },
            None => e,
        }
    }

    pub async fn cached(&self, hashes: &[String]) -> Result<HashSet<String>, TorBoxError> {
        let got = self.call(Req::post(format!("{API}/torrents/checkcached?format=object"), Body::Json(json!({ "hashes": hashes })))).await?;
        Ok(got.as_object().into_iter().flatten().map(|(h, _)| h.to_ascii_lowercase()).collect())
    }

    pub async fn add_magnet(&self, magnet: &str) -> Result<Created, TorBoxError> {
        self.add_torrent(multipart(&[("magnet", None, magnet.as_bytes()), ("allow_zip", None, b"false")])).await
    }

    pub async fn add_torrent_file(&self, bytes: &[u8]) -> Result<Created, TorBoxError> {
        self.add_torrent(multipart(&[("file", Some("add.torrent"), bytes), ("allow_zip", None, b"false")])).await
    }

    async fn add_torrent(&self, body: Body) -> Result<Created, TorBoxError> {
        let v = self.call(Req::post(format!("{API}/torrents/createtorrent"), body)).await?;
        Ok(Created { id: v["torrent_id"].as_u64(), hash: download_hash(&v) })
    }

    pub async fn add_link(&self, link: &str, password: Option<&str>) -> Result<Created, TorBoxError> {
        let mut form = vec![("link".to_string(), link.to_string())];
        if let Some(p) = password {
            form.push(("password".into(), p.into()));
        }
        let v = match self.call(Req::post(format!("{API}/webdl/createwebdownload"), Body::Form(form))).await {
            Ok(v) => v,
            Err(e) => return Err(self.explained(link, e).await),
        };
        Ok(Created { id: v["webdownload_id"].as_u64(), hash: download_hash(&v) })
    }

    pub async fn list(&self, section: Section) -> Result<Observation<Vec<Entry>>, TorBoxError> {
        let v = self.call(Req::get(format!("{API}/{}/mylist?bypass_cache=true&limit={LIST_LIMIT}", section.path()))).await?;
        let list = v.as_array().ok_or_else(incomplete_list)?;
        let rows: Vec<_> = list.iter().filter_map(entry).collect();
        let well_formed = rows.len() == list.len();
        let complete = well_formed && list.len() < LIST_LIMIT && rows.iter().all(|e| !e.hash.is_empty());
        Ok(Observation { rows, complete, well_formed })
    }

    /// The hashes waiting for a free slot of the account.
    pub async fn queued(&self, section: Section) -> Result<Observation<HashSet<String>>, TorBoxError> {
        let v = self.call(Req::get(format!("{API}/queued/getqueued?type={}&bypass_cache=true", section.queue()))).await?;
        let list = v.as_array().ok_or_else(incomplete_list)?;
        let hashes: Vec<_> = list.iter().map(download_hash).filter(|h| !h.is_empty()).collect();
        let complete = hashes.len() == list.len();
        Ok(Observation { rows: hashes.into_iter().collect(), complete, well_formed: complete })
    }

    /// A direct link; TorBox lets a download start for three hours.
    pub async fn link(&self, section: Section, id: u64, file: u64) -> Result<String, TorBoxError> {
        let query = url::form_urlencoded::Serializer::new(String::new()).append_pair("token", &self.key).append_pair(section.id(), &id.to_string()).append_pair("file_id", &file.to_string()).append_pair("zip_link", "false").finish();
        let resp = self.response(Req::get(format!("{API}/{}/requestdl?{query}", section.path()))).await?;
        let v = read_reply(&resp, true)?;
        v.as_str().filter(|l| url::Url::parse(l).is_ok_and(|url| matches!(url.scheme(), "http" | "https") && url.has_host()))
            .map(str::to_owned)
            .ok_or_else(|| TorBoxError { unreachable: true, retry: None, message: "TorBox gave no usable link".into() })
    }
}

fn read(resp: &Resp) -> Result<Value, TorBoxError> {
    read_reply(resp, false)
}

fn read_reply(resp: &Resp, file_link: bool) -> Result<Value, TorBoxError> {
    let after = resp.header("retry-after").and_then(|s| s.trim().parse::<u64>().ok()).map(|r| r.clamp(5, 86_400));
    let http_wait = if file_link && resp.status == 429 { Some(after.unwrap_or(60)) }
        else if file_link && resp.status == 503 { after } else { None };
    let permanent_http = file_link && matches!(resp.status, 401 | 403 | 404);
    let unread = || TorBoxError {
        unreachable: !permanent_http && http_wait.is_none(),
        retry: if permanent_http { None } else { http_wait.or(after) },
        message: format!("TorBox answered HTTP {}", resp.status),
    };
    if resp.cut {
        return Err(unread());
    }
    let Ok(mut v) = resp.json() else { return Err(unread()) };
    if v["success"] == true {
        return if resp.ok() { Ok(v["data"].take()) } else { Err(unread()) };
    }
    if v["success"] != false {
        return Err(unread());
    }
    let code = v["error"].as_str().unwrap_or("");
    let detail = v["detail"].as_str().map(str::trim).filter(|d| !d.is_empty()).unwrap_or("the request was refused");
    let retry = match code {
        "RATE_LIMIT_EXCEEDED" => Some(after.unwrap_or(if detail.contains("hour") { 3600 } else { 60 })),
        "ACTIVE_LIMIT" | "COOLDOWN_LIMIT" | "DOWNLOAD_SERVER_ERROR" | "DOWNLOAD_SERVER_OFFLINE" | "AUTH_UNAVAILABLE" | "NO_SERVERS_AVAILABLE_ERROR" | "DATABASE_ERROR" | "STORAGE_ERROR" => Some(after.unwrap_or(60)),
        _ if permanent_http => None,
        _ => http_wait.or(after),
    };
    Err(TorBoxError { unreachable: false, retry: retry.map(|r| r.clamp(5, 86_400)), message: format!("TorBox: {detail}") })
}

fn entry(v: &Value) -> Option<Entry> {
    let present = v["download_present"] == true;
    let error = v["error"].as_str().map(str::to_string).filter(|e| !e.trim().is_empty());
    let state = v["download_state"].as_str().unwrap_or("").to_string();
    let failed = state.to_ascii_lowercase().starts_with("failed");
    Some(Entry {
        id: v["id"].as_u64()?,
        hash: download_hash(v),
        name: v["name"].as_str().unwrap_or("").to_string(),
        size: v["size"].as_u64().unwrap_or(0),
        source: v["original_url"].as_str().map(str::to_string),
        ready: present && (v["cached"] == true || v["download_finished"] == true),
        error: error.or_else(|| failed.then(|| state.clone())),
        state,
        progress: v["progress"].as_f64().map(|progress| progress.clamp(0.0, 1.0)),
        speed: v["download_speed"].as_u64().unwrap_or(0),
        // Decode member lists atomically, not the outer list. Keep the parent identity
        // for rechecks without hiding unrelated complete entries in the same response.
        files: v["files"].as_array().and_then(|rows| {
            let files: Vec<_> = rows.iter().map(file).collect::<Option<_>>()?;
            let mut ids = HashSet::new();
            files.iter().all(|f| ids.insert(f.id)).then_some(files)
        }).unwrap_or_default(),
    })
}

fn file(v: &Value) -> Option<File> {
    let path: Vec<String> = v["name"].as_str()?.split('/').map(str::to_string).collect();
    if path.iter().any(|p| matches!(p.as_str(), "" | "." | "..") || p.contains('\\') || p.chars().any(char::is_control)) {
        return None;
    }
    let (name, folder) = path.split_last()?;
    Some(File { id: v["id"].as_u64()?, folder: folder.to_vec(), name: name.clone(), size: v["size"].as_u64()?, infected: v["infected"] == true })
}

fn multipart(parts: &[(&str, Option<&str>, &[u8])]) -> Body {
    let mark = format!("pathweft{}", hex::encode(rand::random::<[u8; 12]>()));
    let mut out = Vec::new();
    for (name, file, bytes) in parts {
        out.extend_from_slice(format!("--{mark}\r\nContent-Disposition: form-data; name=\"{name}\"").as_bytes());
        if let Some(f) = file {
            out.extend_from_slice(format!("; filename=\"{f}\"\r\nContent-Type: application/x-bittorrent").as_bytes());
        }
        out.extend_from_slice(b"\r\n\r\n");
        out.extend_from_slice(bytes);
        out.extend_from_slice(b"\r\n");
    }
    out.extend_from_slice(format!("--{mark}--\r\n").as_bytes());
    Body::Raw(format!("multipart/form-data; boundary={mark}"), out)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    fn torbox(pages: Pages) -> TorBox {
        TorBox::new(Arc::new(pages), " key-1 ".into())
    }

    #[tokio::test]
    async fn reads_items_files_and_hosters() {
        let t = torbox(Pages::new([
            ("https://api.torbox.app/v1/api/webdl/hosters", 200, r#"{"success":true,"data":[{"name":"Rapid","domains":["Rapid.example","www.rg.example"],"status":true,"type":"hoster","note":" No folders ","daily_link_limit":50,"daily_link_used":2,"daily_bandwidth_limit":1000.0,"daily_bandwidth_used":10},{"domains":["off.example"],"status":false,"note":null},{"name":"Tube","domains":["tube.example"],"status":true,"type":"stream"},{"name":"usenet","domains":["usenet"],"status":true}]}"#),
            ("https://api.torbox.app/v1/api/torrents/mylist?bypass_cache=true&limit=1000", 200, r#"{"success":true,"data":[{"id":7,"hash":"ABC","name":"Film","size":10,"download_present":true,"download_finished":true,"progress":1,"files":[{"id":0,"name":"Film/sub/a.mkv","short_name":"a.mkv","size":9},{"id":1,"name":"Film/a.nfo","short_name":"a.nfo","size":1}]},{"id":8,"hash":"def","name":"Later","download_present":false,"progress":0.25,"download_speed":5,"files":null}]}"#),
        ]));
        let sites = t.hosters().await.unwrap();
        assert_eq!(sites.iter().map(|h| (h.name.as_str(), h.up, h.stream)).collect::<Vec<_>>(), [("Rapid", true, false), ("off.example", false, false), ("Tube", true, true)]);
        assert_eq!((sites[0].note.as_deref(), sites[0].links_used, sites[0].links_limit, sites[0].bytes_limit), (Some("No folders"), 2, 50, 1000));
        assert_eq!((domains(&sites, false), domains(&sites, true)), (vec!["rapid.example".to_string(), "rg.example".into()], vec!["tube.example".to_string()]));
        let list = t.list(Section::Torrents).await.unwrap();
        assert!(list.complete);
        let list = list.rows;
        assert!(list[0].ready && !list[1].ready && list[0].hash == "abc");
        assert_eq!((list[0].files[0].folder.join("/"), list[0].files[0].name.as_str()), ("Film/sub".into(), "a.mkv"));
        assert_eq!((list[1].progress, list[1].speed), (Some(0.25), 5));
    }

    #[tokio::test]
    async fn tells_refusals_from_limits_and_no_answer() {
        let t = torbox(Pages::new([
            ("https://api.torbox.app/v1/api/user/me", 401, r#"{"success":false,"error":"BAD_TOKEN","detail":"The provided token is invalid.","data":null}"#),
            ("https://api.torbox.app/v1/api/webdl/createwebdownload", 429, r#"{"success":false,"error":"RATE_LIMIT_EXCEEDED","detail":"60 per 1 hour"}"#),
        ])
        .with_header("https://api.torbox.app/v1/api/webdl/createwebdownload", "retry-after", "90"));
        assert_eq!(t.account().await.unwrap_err(), TorBoxError { unreachable: false, retry: None, message: "TorBox: The provided token is invalid.".into() });
        assert_eq!(t.add_link("https://rapid.example/1", None).await.unwrap_err().retry, Some(90));
        assert!(t.hosters().await.unwrap_err().unreachable);
    }

    #[tokio::test]
    async fn a_refused_link_tells_that_todays_share_is_gone() {
        let t = torbox(Pages::new([
            ("https://api.torbox.app/v1/api/user/me", 200, r#"{"success":true,"data":{"plan":2,"premium_expires_at":"2027-03-01T00:00:00Z"}}"#),
            ("https://api.torbox.app/v1/api/webdl/createwebdownload", 400, r#"{"success":false,"error":"ANY","detail":"Refused."}"#),
            ("https://api.torbox.app/v1/api/webdl/hosters", 200, r#"{"success":true,"data":[{"name":"Rapid","domains":["rapid.example"],"status":true,"daily_link_limit":50,"daily_link_used":50},{"name":"Other","domains":["other.example"],"status":true,"daily_link_limit":50,"daily_link_used":1}]}"#),
        ]));
        assert_eq!(t.account().await.unwrap(), "Pro plan until 2027-03-01");
        let gone = t.add_link("https://www.rapid.example/1", None).await.unwrap_err();
        assert_eq!((gone.retry, gone.message.as_str()), (Some(3600), "TorBox: Refused.; today's 50 links of Rapid are used up"));
        assert_eq!(t.add_link("https://other.example/1", None).await.unwrap_err().retry, None);
    }
}
