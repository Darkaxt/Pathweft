//! What is inside a torrent or a link list (DL-24), given as a file or behind a link that is to be started as one (PROG-13).

use super::web::{Req, Web};
use super::{Found, Kind, LinkFile, State, is_metalink, text};
use aria2_core::engine::metalink::to_request_group::MetalinkToRequestGroup;
use aria2_core::request::request_group::DownloadOptions;
use aria2_protocol::bittorrent::torrent::parser::TorrentMeta;
use std::collections::HashMap;

const MOST: usize = 16 * 1024 * 1024;

/// The files of a torrent as the engine numbers them; none when it cannot be read.
pub fn files_inside(bytes: &[u8]) -> Vec<LinkFile> {
    TorrentMeta::parse(bytes).map(|m| torrent_files(&m)).unwrap_or_default()
}

fn torrent_files(m: &TorrentMeta) -> Vec<LinkFile> {
    let listed = |files: Vec<(String, u64)>| files.into_iter().enumerate().map(|(i, (path, size))| LinkFile { index: i + 1, path, size }).collect();
    if let Some(files) = &m.info.files {
        listed(files.iter().map(|f| (f.path.join("/"), f.length)).collect())
    } else if let Some(files) = &m.info.v2_files {
        listed(files.iter().map(|f| (f.path.join("/"), f.length)).collect())
    } else {
        listed(vec![(m.info.name.clone(), m.total_size())])
    }
}

pub(super) fn torrent(name: &str, bytes: &[u8], torbox: bool, at: Found) -> Found {
    match TorrentMeta::parse(bytes) {
        Ok(m) => Found { size: Some(m.total_size()), name: Some(m.info.name.clone()), state: State::Online, torbox, files: torrent_files(&m), kind: Kind::Torrent(bytes.to_vec()), ..at },
        Err(_) => Found { name: Some(name.into()), state: State::Offline, detail: Some("This torrent file is damaged".into()), kind: Kind::Torrent(Vec::new()), ..at },
    }
}

/// `engine`: the options the add will have, as they decide which files there are and their numbers.
pub(super) fn metalink(name: &str, bytes: &[u8], engine: &HashMap<String, String>, at: Found) -> Found {
    let options = DownloadOptions::from_option_strings(engine);
    let (files, state) = match MetalinkToRequestGroup::new().selectable_files(bytes, &options) {
        Ok(files) => (files.iter().map(|(number, f)| LinkFile { index: *number, path: f.name.clone(), size: f.size.unwrap_or(0) }).collect(), State::Online),
        Err(_) => (Vec::new(), State::Unknown),
    };
    let total: u64 = files.iter().map(|f: &LinkFile| f.size).sum();
    Found { name: Some(name.into()), size: (total > 0).then_some(total), state, kind: Kind::Metalink(bytes.to_vec()), files, ..at }
}

/// A link that the engine would start as a torrent or a link list once it has the file.
pub fn starts_more(f: &Found) -> bool {
    f.kind == Kind::Direct && f.name.as_deref().is_some_and(|n| is_metalink(n) || n.to_ascii_lowercase().ends_with(".torrent"))
}

/// Fetches that file, so that what is in it is known before anything is added.
pub async fn open(web: &dyn Web, f: Found, engine: &HashMap<String, String>, torbox: bool) -> Result<Found, String> {
    let name = f.name.clone().unwrap_or_default();
    let mut req = Req::get(f.url.clone()).up_to(MOST);
    if let Some(r) = &f.referer {
        req = req.header("Referer", r.clone());
    }
    if let Some(c) = &f.cookie {
        req = req.header("Cookie", c.clone());
    }
    let shown = || text::without_sign_in(&f.url);
    let got = web.send(req).await.map_err(|e| format!("{} could not be fetched: {e}", shown()))?;
    if !got.ok() {
        return Err(format!("{} could not be fetched: HTTP {}", shown(), got.status));
    }
    if got.cut {
        return Err(format!("{} is too large for a torrent or link list", shown()));
    }
    let list = is_metalink(&name);
    let there = if list { metalink(&name, &got.body, engine, f.clone()) } else { torrent(&name, &got.body, torbox, f.clone()) };
    if there.files.is_empty() {
        return Err(format!("What {} gave is no {}", shown(), if list { "link list with files in it" } else { "torrent" }));
    }
    Ok(there)
}

#[cfg(test)]
mod tests {
    use super::super::tests::Pages;
    use super::*;

    fn link(name: &str) -> Found {
        Found { url: format!("https://files.example/{name}"), name: Some(name.into()), ..Default::default() }
    }

    #[tokio::test]
    async fn a_link_to_a_list_gives_its_files() {
        const LIST: &str = r#"<metalink xmlns="urn:ietf:params:xml:ns:metalink"><file name="a.bin"><size>3</size><url>http://h.example/a</url></file></metalink>"#;
        let web = Pages::new([("https://files.example/a.meta4", 200, LIST), ("https://files.example/b.torrent", 200, "<html>"), ("https://files.example/c.torrent", 404, "")]);
        let f = open(&web, link("a.meta4"), &HashMap::new(), false).await.unwrap();
        assert_eq!((f.files.len(), f.files[0].path.as_str(), f.files[0].index, f.url.as_str()), (1, "a.bin", 1, "https://files.example/a.meta4"));
        assert!(open(&web, link("b.torrent"), &HashMap::new(), false).await.unwrap_err().ends_with("is no torrent"));
        assert!(open(&web, link("c.torrent"), &HashMap::new(), false).await.unwrap_err().ends_with("HTTP 404"));
        assert!(starts_more(&link("x.TORRENT")) && !starts_more(&link("x.zip")));
    }
}
