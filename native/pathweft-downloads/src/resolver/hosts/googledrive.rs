//! Google Drive: public files and folders. After JDownloader's hoster/GoogleDrive.java and decrypter/GoogleDriveCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::text::{decode_entities, is_file_answer, title};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 3] = ["drive.google.com", "docs.google.com", "drive.usercontent.google.com"];

pub struct GoogleDrive;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["file", "d", id, ..] => Some(id.to_string()),
        ["a", _, "file", "d", id, ..] => Some(id.to_string()),
        ["uc" | "download" | "open" | "leaf", ..] => query(url, "id"),
        ["u", _, "uc", ..] => query(url, "id"),
        _ => None,
    }
}

fn folder_id(url: &Url) -> Option<String> {
    let p = parts(url);
    if let Some(pos) = p.iter().rposition(|&s| s == "folders") {
        if let Some(id) = p.get(pos + 1) {
            return Some((*id).to_string());
        }
    }
    match p[..] {
        ["folder", "d", id, ..] => Some(id.to_string()),
        ["embeddedfolderview" | "folderview", ..] => query(url, "id"),
        _ => None,
    }
}

fn page_url(id: &str, rk: Option<&str>) -> String {
    match rk {
        Some(k) => format!("https://drive.google.com/file/d/{id}/view?resourcekey={k}"),
        None => format!("https://drive.google.com/file/d/{id}/view"),
    }
}

fn clean_title(raw: String) -> String {
    for suffix in [" - Google Drive", " – Google Drive"] {
        if let Some(s) = raw.strip_suffix(suffix) {
            return s.trim().to_string();
        }
    }
    raw
}

fn refused(html: &str) -> Refusal {
    let over = html.contains("Quota exceeded") || html.contains("too many users have viewed or downloaded");
    Refusal::Other(if over { "the file is over its download limit; Google allows it again within a day" } else { "no download link was given" }.into())
}

/// The address of the "Download anyway" button.
fn confirmed(html: &str, at: &str) -> Result<String, Refusal> {
    static FORM: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?s)<form[^>]*id="download-form"[^>]*action="([^"]+)"[^>]*>(.*?)</form>"#).expect("valid pattern"));
    static FIELD: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"type="hidden"\s+name="([^"]+)"\s+value="([^"]*)""#).expect("valid pattern"));
    static LINK: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#""([^"]*?/uc[^"]+export=download[^<>"]*?confirm=[^<>"]+)""#).expect("valid pattern"));
    let base = Url::parse(at).map_err(|_| Refusal::Gone)?;
    if let Some(f) = FORM.captures(html) {
        let mut u = base.join(&decode_entities(&f[1])).map_err(|_| refused(html))?;
        u.query_pairs_mut().clear().extend_pairs(FIELD.captures_iter(&f[2]).map(|c| (c[1].to_string(), decode_entities(&c[2]))));
        return Ok(u.to_string());
    }
    let link = LINK.captures(html).ok_or_else(|| refused(html))?;
    base.join(&decode_entities(&link[1])).map(|u| u.to_string()).map_err(|_| refused(html))
}

#[async_trait]
impl Host for GoogleDrive {
    fn id(&self) -> &'static str {
        "googledrive"
    }
    fn name(&self) -> &'static str {
        "Google Drive"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && (file_id(url).is_some() || folder_id(url).is_some())
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let rk = query(url, "resourcekey");
        if let Some(fid) = folder_id(url) {
            let mut u = format!("https://drive.google.com/embeddedfolderview?id={fid}");
            if let Some(k) = &rk {
                u.push_str(&format!("&resourcekey={k}"));
            }
            let resp = web.send(Req::get(u)).await?;
            if resp.gone() {
                return Err(Refusal::Gone);
            }
            if resp.status == 403 {
                return Err(Refusal::Other("Google Drive says this folder is private".into()));
            }
            let html = resp.text();
            static FILE_RX: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="https://drive\.google\.com/file/d/([A-Za-z0-9_-]+)/[^"]*"[^>]*>.*?<div class="flip-entry-title">([^<]+)</div>"#).expect("valid"));
            static DIR_RX: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="https://drive\.google\.com/drive/folders/([A-Za-z0-9_-]+)[^"]*"[^>]*>.*?<div class="flip-entry-title">([^<]+)</div>"#).expect("valid"));
            let mut out = Listing { package: title(&html).map(clean_title), ..Default::default() };
            for c in FILE_RX.captures_iter(&html) {
                out.files.push(HostFile { page: page_url(&c[1], None), name: Some(decode_entities(&c[2])), ..Default::default() });
            }
            for c in DIR_RX.captures_iter(&html) {
                out.folders.push((format!("https://drive.google.com/drive/folders/{}", &c[1]), decode_entities(&c[2])));
            }
            return Ok(out);
        }
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let p = page_url(&id, rk.as_deref());
        let resp = web.send(Req::get(&p)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 403 {
            return Err(Refusal::Other("Google Drive says this file is private".into()));
        }
        let html = resp.text();
        Ok(Listing::file(p, title(&html).map(clean_title), None))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let rk = query(page, "resourcekey");
        let mut uc = format!("https://drive.google.com/uc?id={id}&export=download");
        if let Some(k) = &rk {
            uc.push_str(&format!("&resourcekey={k}"));
        }
        let resp = web.send(Req::get(&uc).headers_only()).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if is_file_answer(&resp) {
            return Ok(Direct { url: resp.url, connections: Some(6), ..Default::default() });
        }
        // Too large for Google's virus scan: the page's own form leads on.
        let url = confirmed(&resp.text(), &resp.url)?;
        let last = web.send(Req::get(&url).headers_only()).await?;
        if is_file_answer(&last) { Ok(Direct { url, connections: Some(6), ..Default::default() }) } else { Err(refused(&last.text())) }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_and_confirms_download() {
        let web = Pages::new([
            ("https://drive.google.com/file/d/id1/view", 200, "<title>Report.pdf - Google Drive</title>"),
            ("https://drive.google.com/file/d/gone/view", 404, ""),
            (
                "https://drive.google.com/embeddedfolderview?id=fld1",
                200,
                r#"<title>Docs - Google Drive</title><a href="https://drive.google.com/file/d/f1/view"><div class="flip-entry-title">a.txt</div></a><a href="https://drive.google.com/drive/folders/sub1"><div class="flip-entry-title">Sub</div></a>"#,
            ),
            ("https://drive.google.com/uc?id=id1&export=download", 200, r#"<form id="download-form" action="https://drive.usercontent.google.com/download" method="get"><input type="submit" value="Download anyway"/><input type="hidden" name="id" value="id1"><input type="hidden" name="confirm" value="t"></form>"#),
            ("https://drive.usercontent.google.com/download?id=id1&confirm=t", 200, "data"),
            ("https://drive.google.com/uc?id=busy&export=download", 200, "<title>Google Drive - Quota exceeded</title>"),
        ]);
        let list = async |a: &str| GoogleDrive.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://drive.google.com/file/d/id1/view").await.unwrap(), Listing::file("https://drive.google.com/file/d/id1/view", Some("Report.pdf".into()), None));
        assert_eq!(list("https://drive.google.com/file/d/gone/view").await, Err(Refusal::Gone));
        let dir = list("https://drive.google.com/drive/folders/fld1").await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Docs"), 1, 1));
        let dl = GoogleDrive.direct(&web, &Url::parse("https://drive.google.com/file/d/id1/view").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://drive.usercontent.google.com/download?id=id1&confirm=t", Some(6)));
        let busy = GoogleDrive.direct(&web, &Url::parse("https://drive.google.com/file/d/busy/view").unwrap(), None).await;
        assert!(matches!(busy, Err(Refusal::Other(m)) if m.contains("download limit")));
    }

    #[tokio::test]
    async fn lists_more_than_500_files() {
        let rows: String = (1..=501).map(|i| format!(r#"<a href="https://drive.google.com/file/d/id{i}/view"><div class="flip-entry-title">f{i}.txt</div></a>"#)).collect();
        let body = format!(r#"<title>Big - Google Drive</title>{rows}"#);
        let web = Pages::new([("https://drive.google.com/embeddedfolderview?id=big", 200, body.as_str())]);
        let dir = GoogleDrive.list(&web, &Url::parse("https://drive.google.com/drive/folders/big").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 501);
        let last = dir.files.last().unwrap();
        assert_eq!((last.page.as_str(), last.name.as_deref()), ("https://drive.google.com/file/d/id501/view", Some("f501.txt")));
    }
}
