//! Ranoz.gg: single files. After JDownloader's hoster/RanozGg.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, size_label, title};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["ranoz.gg"];

pub struct Ranoz;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["file", id] if id.len() == 8 && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for Ranoz {
    fn id(&self) -> &'static str {
        "ranoz"
    }
    fn name(&self) -> &'static str {
        "Ranoz"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://ranoz.gg/file/{id}");
        let resp = web.send(Req::get(&page)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)(\d+(?:\.\d+)?\s*[KMGT]?B)").expect("valid"));
        let name = title(&html).map(|t| t.strip_suffix(" - Ranoz").unwrap_or(&t).trim().to_string());
        let size = SIZE.captures(&html).and_then(|c| size_label(&c[1]));
        Ok(Listing::labeled_file(page, name, size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("https://ranoz.gg/file/{id}"))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static DL: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="(https?://st\d+\.ranoz\.gg/[^"]+)""#).expect("valid"));
        let url = DL.captures(&html).map(|c| decode_entities(&c[1])).ok_or("Ranoz did not give a download link")?;
        Ok(Direct { url, ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://ranoz.gg/file/abc12345", 200, r#"<title>demo.zip - Ranoz</title><span>3 MB</span><a href="https://st1.ranoz.gg/abc12345-demo.zip">Download</a>"#),
            ("https://ranoz.gg/file/00000000", 404, ""),
        ]);
        assert_eq!(Ranoz.list(&web, &Url::parse("https://ranoz.gg/file/abc12345").unwrap(), None).await.unwrap(), Listing::labeled_file("https://ranoz.gg/file/abc12345", Some("demo.zip".into()), Some((3 * 1024 * 1024, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 0 })))));
        assert_eq!(Ranoz.list(&web, &Url::parse("https://ranoz.gg/file/00000000").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Ranoz.direct(&web, &Url::parse("https://ranoz.gg/file/abc12345").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://st1.ranoz.gg/abc12345-demo.zip");
    }
}
