//! Send.cm / Send.now: single files. After JDownloader's hoster/SendCm.java and decrypter/SendCmFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, size_label, title};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 6] = ["send.now", "send.cm", "sendit.cloud", "usersfiles.com", "tusfiles.com", "tusfiles.net"];

pub struct SendCm;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        [id, ..] if id.len() == 12 && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for SendCm {
    fn id(&self) -> &'static str {
        "sendcm"
    }
    fn name(&self) -> &'static str {
        "Send.cm"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://send.now/{id}");
        let resp = web.send(Req::get(&page)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        if html.contains("File Not Found") {
            return Err(Refusal::Gone);
        }
        static FNAME: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"name="fname"\s+value="([^"]+)""#).expect("valid"));
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)Download\s*\(([^)]+)\)").expect("valid"));
        let name = FNAME.captures(&html).map(|c| decode_entities(&c[1])).or_else(|| title(&html));
        let size = SIZE.captures(&html).and_then(|c| size_label(&c[1]));
        Ok(Listing::labeled_file(page, name, size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let url = format!("https://send.now/{id}");
        let resp = web.send(Req::get(&url)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        if html.contains("File Not Found") {
            return Err(Refusal::Gone);
        }
        let mut fields = vec![("op".into(), "download2".into()), ("id".into(), id)];
        if html.contains("Enter File Password") {
            let pw = password.ok_or(Refusal::Password)?;
            fields.push(("password".into(), pw.into()));
        }
        let post = web.send(Req::post(&resp.url, Body::Form(fields)).no_follow()).await?;
        if let Some(loc) = post.header("location") {
            return Ok(Direct { url: loc.to_string(), ..Default::default() });
        }
        let body = post.text();
        if body.contains("Wrong password") || body.contains("Enter File Password") {
            return Err(Refusal::Password);
        }
        static DIRECT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="(https?://[^"]+/d/[^"]+)""#).expect("valid"));
        let dl = DIRECT.captures(&body).map(|c| decode_entities(&c[1])).ok_or("Send.cm did not give a download link")?;
        Ok(Direct { url: dl, ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_password_and_direct() {
        let web = Pages::new([
            ("https://send.now/abc123def456", 200, r#"<input name="fname" value="pack.rar"><button>Download (4 MB)</button>"#),
            ("https://send.now/000000000000", 200, "File Not Found"),
            ("https://send.now/pw1234567890", 200, "<input placeholder=\"Enter File Password\">"),
        ])
        .with_header("https://send.now/abc123def456", "location", "https://s1.send.now/d/tok/pack.rar");
        assert_eq!(SendCm.list(&web, &Url::parse("https://send.cm/abc123def456").unwrap(), None).await.unwrap(), Listing::labeled_file("https://send.now/abc123def456", Some("pack.rar".into()), Some((4 * 1024 * 1024, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 0 })))));
        assert_eq!(SendCm.list(&web, &Url::parse("https://send.now/000000000000").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(SendCm.direct(&web, &Url::parse("https://send.now/pw1234567890").unwrap(), None).await, Err(Refusal::Password));
        let dl = SendCm.direct(&web, &Url::parse("https://send.now/abc123def456").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://s1.send.now/d/tok/pack.rar");
    }
}
