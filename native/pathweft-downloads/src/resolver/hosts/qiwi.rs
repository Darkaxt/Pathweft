//! Qiwi.gg: single files. After JDownloader's hoster/QiwiGg.java and decrypter/QiwiGgFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, size_label, SizePrecision};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 2] = ["qiwi.gg", "spyderrock.com"];

pub struct Qiwi;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["file", id, ..] if !id.is_empty() => Some(id.to_string()),
        _ => None,
    }
}

fn parse_name_size(html: &str) -> (Option<String>, Option<(u64, Option<SizePrecision>)>) {
    static H1: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"<h1 class="page_TextHeading[^"]*"[^>]*>([^<]+)</h1>"#).expect("valid"));
    static OG: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)<meta\s+property="og:title"\s+content="([^"]+)""#).expect("valid"));
    static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r">\s*Download (?:\([^0-9]*)?(\d+\.\d{1,2}\s*[A-Za-z]{2,5})").expect("valid"));
    let name = H1.captures(html).or_else(|| OG.captures(html)).map(|c| {
        let s = decode_entities(&c[1]);
        s.trim().strip_suffix(" • Download").unwrap_or(s.trim()).to_string()
    });
    let size = SIZE.captures(html).and_then(|c| size_label(&c[1]));
    (name, size)
}

#[async_trait]
impl Host for Qiwi {
    fn id(&self) -> &'static str {
        "qiwi"
    }
    fn name(&self) -> &'static str {
        "Qiwi.gg"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://qiwi.gg/file/{id}");
        let resp = web.send(Req::get(&page)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let (name, size) = parse_name_size(&resp.text());
        Ok(Listing::labeled_file(page, name, size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("https://qiwi.gg/file/{id}"))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let (name, _) = parse_name_size(&resp.text());
        let ext = name.as_deref().and_then(|n| n.rsplit_once('.')).map(|(_, e)| format!(".{e}")).unwrap_or_default();
        Ok(Direct { url: format!("https://spyderrock.com/{id}{ext}"), connections: Some(1), name, ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://qiwi.gg/file/abc-1", 200, r#"<h1 class="page_TextHeading_x">pack.zip</h1><button>Download 1.50 MB</button>"#),
            ("https://qiwi.gg/file/gone", 404, ""),
        ]);
        assert_eq!(Qiwi.list(&web, &Url::parse("https://qiwi.gg/file/abc-1").unwrap(), None).await.unwrap(), Listing::labeled_file("https://qiwi.gg/file/abc-1", Some("pack.zip".into()), Some((1_572_864, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 2 })))));
        assert_eq!(Qiwi.list(&web, &Url::parse("https://qiwi.gg/file/gone").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Qiwi.direct(&web, &Url::parse("https://qiwi.gg/file/abc-1").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://spyderrock.com/abc-1.zip", Some(1)));
    }
}
