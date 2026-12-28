//! Buzzheavier: files and folders. After JDownloader's hoster/BuzzheavierCom.java and decrypter/BuzzheavierComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, is_file_answer, size_label};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 4] = ["buzzheavier.com", "bzzhr.co", "bzzhr.to", "fuckingfast.net"];

pub struct Buzzheavier;

fn is_id(s: &str) -> bool {
    s.len() == 12 && s.chars().all(|c| c.is_ascii_alphanumeric())
}

fn meta_title(html: &str) -> Option<String> {
    static META: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)<meta\s+name="title"\s+content="([^"]+)""#).expect("valid"));
    META.captures(html).map(|c| decode_entities(&c[1]).trim().to_string()).filter(|s| !s.is_empty())
}

#[async_trait]
impl Host for Buzzheavier {
    fn id(&self) -> &'static str {
        "buzzheavier"
    }
    fn name(&self) -> &'static str {
        "Buzzheavier"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && matches!(parts(url)[..], [id] if is_id(id))
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let resp = web.send(Req::get(url.as_str())).await?;
        if resp.gone() || resp.url.ends_with("/notfound") {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        if html.contains("File Not Found Or Deleted") {
            return Err(Refusal::Gone);
        }
        static CHILD: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="/([a-zA-Z0-9]{12})"[^>]*>([^<]+)</a>"#).expect("valid"));
        if html.contains("id=\"tbody\"") {
            let mut out = Listing { package: meta_title(&html), ..Default::default() };
            let base = Url::parse(&resp.url).unwrap_or_else(|_| url.clone());
            for c in CHILD.captures_iter(&html) {
                if let Ok(u) = base.join(&format!("/{}", &c[1])) {
                    out.files.push(HostFile { page: u.to_string(), name: Some(decode_entities(&c[2]).trim().to_string()), ..Default::default() });
                }
            }
            if !out.files.is_empty() {
                return Ok(out);
            }
        }
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"Size - ([^<]+)\s*\|\s*Views - \d+").expect("valid"));
        let size = SIZE.captures(&html).and_then(|c| size_label(&c[1]));
        Ok(Listing::labeled_file(resp.url, meta_title(&html), size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let dl_url = format!("{}/download", page.as_str().trim_end_matches('/'));
        let resp = web.send(Req::get(&dl_url).headers_only()).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if is_file_answer(&resp) {
            return Ok(Direct { url: resp.url, ..Default::default() });
        }
        let base = Url::parse(&resp.url).unwrap_or_else(|_| page.clone());
        if let Some(hx) = resp.header("hx-redirect") {
            let resolved = base.join(hx).map(|u| u.to_string()).unwrap_or_else(|_| hx.to_string());
            return Ok(Direct { url: resolved, ..Default::default() });
        }
        static HX_GET: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"hx-get\s*=\s*"([^"]*download[^"]*)""#).expect("valid"));
        let html = resp.text();
        if let Some(c) = HX_GET.captures(&html) {
            let resolved = base.join(&decode_entities(&c[1])).map(|u| u.to_string()).unwrap_or_else(|_| c[1].to_string());
            return Ok(Direct { url: resolved, ..Default::default() });
        }
        Err(Refusal::Other("Buzzheavier did not give a download link".into()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_and_hx_redirect() {
        let web = Pages::new([
            ("https://buzzheavier.com/abc123def456", 200, r#"<meta name="title" content="pack.7z">Size - 10 MB | Views - 3"#),
            ("https://buzzheavier.com/000000000000", 404, ""),
            ("https://buzzheavier.com/fld123456789", 200, r#"<meta name="title" content="Folder"><tbody id="tbody"><a href="/111111111111">a.zip</a></tbody>"#),
            ("https://buzzheavier.com/abc123def456/download", 200, ""),
        ])
        .with_header("https://buzzheavier.com/abc123def456/download", "hx-redirect", "https://dl.buzzheavier.com/file/pack.7z");
        let list = async |a: &str| Buzzheavier.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://buzzheavier.com/abc123def456").await.unwrap(), Listing::labeled_file("https://buzzheavier.com/abc123def456", Some("pack.7z".into()), Some((10 * 1024 * 1024, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 0 })))));
        assert_eq!(list("https://buzzheavier.com/000000000000").await, Err(Refusal::Gone));
        assert_eq!(list("https://buzzheavier.com/fld123456789").await.unwrap().files.len(), 1);
        let dl = Buzzheavier.direct(&web, &Url::parse("https://buzzheavier.com/abc123def456").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.buzzheavier.com/file/pack.7z");
    }

    #[tokio::test]
    async fn lists_more_than_500_files() {
        let rows: String = (1..=501).map(|i| format!(r#"<a href="/{i:012}">f{i}.zip</a>"#)).collect();
        let body = format!(r#"<meta name="title" content="Big"><tbody id="tbody">{rows}</tbody>"#);
        let web = Pages::new([("https://buzzheavier.com/big123456789", 200, body.as_str())]);
        let dir = Buzzheavier.list(&web, &Url::parse("https://buzzheavier.com/big123456789").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 501);
        let last = dir.files.last().unwrap();
        assert_eq!((last.page.as_str(), last.name.as_deref()), ("https://buzzheavier.com/000000000501", Some("f501.zip")));
    }
}
