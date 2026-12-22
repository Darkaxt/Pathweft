//! Filebin.net: bins downloaded as zip archives. After JDownloader's hoster/FilebinNet.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["filebin.net"];

pub struct Filebin;

fn bin_id(url: &Url) -> Option<String> {
    let id = match parts(url)[..] {
        ["qr", id] | [id] => id,
        _ => return None,
    };
    (id.len() >= 12 && id.chars().all(|c| c.is_ascii_lowercase() || c.is_ascii_digit())).then(|| id.to_string())
}

#[async_trait]
impl Host for Filebin {
    fn id(&self) -> &'static str {
        "filebin"
    }
    fn name(&self) -> &'static str {
        "Filebin"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && bin_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = bin_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://filebin.net/{id}");
        let resp = web.send(Req::get(&page)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        if html.contains("This bin is empty") {
            return Err(Refusal::Gone);
        }
        if html.contains("Sorry, Filebin is currently down") {
            return Err(Refusal::Other("Filebin is currently down".into()));
        }
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)Total size\s*</dt>\s*<dd[^>]*>[^\(]+\((\d+) bytes\)").expect("valid"));
        let size = SIZE.captures(&html).and_then(|c| c[1].parse().ok());
        Ok(Listing::file(page, Some(format!("{id}.zip")), size))
    }

    async fn direct(&self, _web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = bin_id(page).ok_or(Refusal::Gone)?;
        Ok(Direct { url: format!("https://filebin.net/archive/{id}/zip"), name: Some(format!("{id}.zip")), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_bin_and_direct() {
        let web = Pages::new([
            ("https://filebin.net/abcdef123456", 200, r#"<dt>Total size</dt><dd class="col-sm-9">1 kB (1024 bytes)</dd>"#),
            ("https://filebin.net/000000000000", 200, "<p>This bin is empty</p>"),
        ]);
        assert_eq!(Filebin.list(&web, &Url::parse("https://filebin.net/qr/abcdef123456").unwrap(), None).await.unwrap(), Listing::file("https://filebin.net/abcdef123456", Some("abcdef123456.zip".into()), Some(1024)));
        assert_eq!(Filebin.list(&web, &Url::parse("https://filebin.net/000000000000").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Filebin.direct(&web, &Url::parse("https://filebin.net/abcdef123456").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://filebin.net/archive/abcdef123456/zip");
    }
}
