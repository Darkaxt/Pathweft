//! TorBox's API (DL-14): https://api-docs.torbox.app, and what JDownloader's jd/plugins/hoster/TorboxApp.java does with it.
//! The key goes only to api.torbox.app and is never logged; its links hold a token too, so they are not logged either.

use crate::resolver::web::{Body, Req, Resp, Web};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::HashSet;
use std::sync::Arc;

const API: &str = "https://api.torbox.app/v1/api";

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
    pub progress: f64,
    pub speed: u64,
    pub files: Vec<File>,
}

/// What a create answers: the item's number, or none while it waits in TorBox's queue.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct Created {
    pub id: Option<u64>,
    pub hash: String,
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

    async fn call(&self, req: Req) -> Result<Value, TorBoxError> {
        let req = req.header("Authorization", format!("Bearer {}", self.key)).header("Accept", "application/json").header("User-Agent", "Pathweft").no_follow();
        let resp = self.web.send(req).await.map_err(|_| TorBoxError { unreachable: true, retry: None, message: "TorBox could not be reached".into() })?;
        read(&resp)
    }

    /// The plan the key belongs to: the check of the Settings row.
    pub async fn account(&self) -> Result<String, TorBoxError> {
        let me = self.call(Req::get(format!("{API}/user/me"))).await?;
        Ok(match me["plan"].as_u64() { Some(0) => "Free", Some(1) => "Essential", Some(2) => "Pro", Some(3) => "Standard", _ => "Unknown" }.to_string() + " plan")
    }

    /// The domains TorBox can download from now.
    pub async fn hosters(&self) -> Result<Vec<String>, TorBoxError> {
        let list = self.call(Req::get(format!("{API}/webdl/hosters"))).await?;
        Ok(list
            .as_array()
            .into_iter()
            .flatten()
            // Its streaming sites belong to a video downloader.
            .filter(|h| h["status"] == true && h["type"] != "stream")
            .flat_map(|h| h["domains"].as_array().into_iter().flatten())
            .filter_map(|d| d.as_str().map(|d| d.trim().trim_start_matches("www.").to_ascii_lowercase()))
            .filter(|d| d.contains('.'))
            .collect())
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
        Ok(Created { id: v["torrent_id"].as_u64(), hash: v["hash"].as_str().unwrap_or("").to_ascii_lowercase() })
    }

    pub async fn add_link(&self, link: &str, password: Option<&str>) -> Result<Created, TorBoxError> {
        let mut form = vec![("link".to_string(), link.to_string())];
        if let Some(p) = password {
            form.push(("password".into(), p.into()));
        }
        let v = self.call(Req::post(format!("{API}/webdl/createwebdownload"), Body::Form(form))).await?;
        Ok(Created { id: v["webdownload_id"].as_u64(), hash: v["hash"].as_str().unwrap_or("").to_ascii_lowercase() })
    }

    pub async fn list(&self, section: Section) -> Result<Vec<Entry>, TorBoxError> {
        let v = self.call(Req::get(format!("{API}/{}/mylist?bypass_cache=true&limit=1000", section.path()))).await?;
        Ok(v.as_array().into_iter().flatten().filter_map(entry).collect())
    }

    /// The hashes waiting for a free slot of the account.
    pub async fn queued(&self, section: Section) -> Result<HashSet<String>, TorBoxError> {
        let v = self.call(Req::get(format!("{API}/queued/getqueued?type={}&bypass_cache=true", section.queue()))).await?;
        Ok(v.as_array().into_iter().flatten().filter_map(|q| q["hash"].as_str().map(str::to_ascii_lowercase)).collect())
    }

    /// A direct link; TorBox lets a download start for three hours.
    pub async fn link(&self, section: Section, id: u64, file: u64) -> Result<String, TorBoxError> {
        let query = url::form_urlencoded::Serializer::new(String::new()).append_pair("token", &self.key).append_pair(section.id(), &id.to_string()).append_pair("file_id", &file.to_string()).append_pair("zip_link", "false").finish();
        let v = self.call(Req::get(format!("{API}/{}/requestdl?{query}", section.path()))).await?;
        v.as_str().filter(|l| l.starts_with("http")).map(str::to_string).ok_or_else(|| TorBoxError { unreachable: false, retry: Some(30), message: "TorBox gave no link".into() })
    }
}

fn read(resp: &Resp) -> Result<Value, TorBoxError> {
    let Ok(mut v) = resp.json() else {
        return Err(TorBoxError { unreachable: true, retry: None, message: format!("TorBox answered HTTP {}", resp.status) });
    };
    if v["success"] == true {
        return Ok(v["data"].take());
    }
    let code = v["error"].as_str().unwrap_or("");
    let detail = v["detail"].as_str().map(str::trim).filter(|d| !d.is_empty()).unwrap_or("the request was refused");
    let after = resp.header("retry-after").and_then(|s| s.trim().parse::<u64>().ok());
    let retry = match code {
        "RATE_LIMIT_EXCEEDED" => Some(after.unwrap_or(if detail.contains("hour") { 3600 } else { 60 })),
        "ACTIVE_LIMIT" | "COOLDOWN_LIMIT" | "DOWNLOAD_SERVER_ERROR" | "DOWNLOAD_SERVER_OFFLINE" | "AUTH_UNAVAILABLE" | "NO_SERVERS_AVAILABLE_ERROR" | "DATABASE_ERROR" | "STORAGE_ERROR" => Some(after.unwrap_or(60)),
        _ => None,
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
        hash: v["hash"].as_str().unwrap_or("").to_ascii_lowercase(),
        name: v["name"].as_str().unwrap_or("").to_string(),
        size: v["size"].as_u64().unwrap_or(0),
        source: v["original_url"].as_str().map(str::to_string),
        ready: present && (v["cached"] == true || v["download_finished"] == true),
        error: error.or_else(|| failed.then(|| state.clone())),
        state,
        progress: v["progress"].as_f64().unwrap_or(0.0).clamp(0.0, 1.0),
        speed: v["download_speed"].as_u64().unwrap_or(0),
        files: v["files"].as_array().into_iter().flatten().filter_map(file).collect(),
    })
}

fn file(v: &Value) -> Option<File> {
    let path: Vec<String> = v["name"].as_str().unwrap_or("").split('/').filter(|p| !p.is_empty()).map(str::to_string).collect();
    let name = v["short_name"].as_str().filter(|n| !n.is_empty()).map(str::to_string).or_else(|| path.last().cloned())?;
    let folder = path.split_last().map(|(_, f)| f.to_vec()).unwrap_or_default();
    Some(File { id: v["id"].as_u64()?, folder, name, size: v["size"].as_u64().unwrap_or(0), infected: v["infected"] == true })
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
            ("https://api.torbox.app/v1/api/webdl/hosters", 200, r#"{"success":true,"data":[{"domains":["Rapid.example","rg.example"],"status":true,"type":"hoster"},{"domains":["off.example"],"status":false},{"domains":["tube.example"],"status":true,"type":"stream"}]}"#),
            ("https://api.torbox.app/v1/api/torrents/mylist?bypass_cache=true&limit=1000", 200, r#"{"success":true,"data":[{"id":7,"hash":"ABC","name":"Film","size":10,"download_present":true,"download_finished":true,"progress":1,"files":[{"id":0,"name":"Film/sub/a.mkv","short_name":"a.mkv","size":9},{"id":1,"name":"Film/a.nfo","short_name":"a.nfo","size":1}]},{"id":8,"hash":"def","name":"Later","download_present":false,"progress":0.25,"download_speed":5,"files":null}]}"#),
        ]));
        assert_eq!(t.hosters().await.unwrap(), ["rapid.example", "rg.example"]);
        let list = t.list(Section::Torrents).await.unwrap();
        assert!(list[0].ready && !list[1].ready && list[0].hash == "abc");
        assert_eq!((list[0].files[0].folder.join("/"), list[0].files[0].name.as_str()), ("Film/sub".into(), "a.mkv"));
        assert_eq!((list[1].progress, list[1].speed), (0.25, 5));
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
}
