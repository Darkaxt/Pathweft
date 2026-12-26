//! FuckingFast: single files. After JDownloader's hoster/FuckingfastCo.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, size_label, percent_decode};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["fuckingfast.co"];

pub struct FuckingFast;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        [id] if id.len() == 12 && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for FuckingFast {
    fn id(&self) -> &'static str {
        "fuckingfast"
    }
    fn name(&self) -> &'static str {
        "FuckingFast"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let resp = web.send(Req::get(url.as_str())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static META: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?i)<meta\s+name="title"\s+content="([^"]+)""#).expect("valid"));
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r">\s*Size\s*(?::|-)\s*([^<]+)\s*\|").expect("valid"));
        let name = META
            .captures(&html)
            .map(|c| decode_entities(&c[1]).trim().to_string())
            .filter(|s| !s.is_empty())
            .or_else(|| url.fragment().map(percent_decode));
        let size = SIZE.captures(&html).and_then(|c| size_label(&c[1]));
        Ok(Listing::labeled_file(url.as_str(), name, size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(page.as_str())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static WIN: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"window\.open\("(https?://[^"]+)""#).expect("valid"));
        if let Some(c) = WIN.captures(&html) {
            return Ok(Direct { url: decode_entities(&c[1]), ..Default::default() });
        }
        let go_path = format!("/f/{id}/go");
        if html.contains(&go_path) {
            if html.contains("challenges.cloudflare.com/turnstile/") && html.contains("turnstileSuccess: false") {
                return Err(Refusal::Other("FuckingFast asks for a CAPTCHA for this file".into()));
            }
            let go = web.send(Req::post(format!("https://fuckingfast.co{go_path}"), Body::Form(Vec::new()))).await?;
            if let Some(hx) = go.header("hx-redirect") {
                return Ok(Direct { url: hx.to_string(), ..Default::default() });
            }
        }
        Err(Refusal::Other("FuckingFast did not give a download link".into()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_resolves_direct() {
        let web = Pages::new([
            ("https://fuckingfast.co/abc123def456", 200, r#"<meta name="title" content="game.rar"><span>Size: 2 MB |</span><script>window.open("https://cdn.fuckingfast.co/dl/game.rar")</script>"#),
            ("https://fuckingfast.co/000000000000", 404, ""),
        ]);
        assert_eq!(
            FuckingFast.list(&web, &Url::parse("https://fuckingfast.co/abc123def456").unwrap(), None).await.unwrap(),
            Listing::labeled_file("https://fuckingfast.co/abc123def456", Some("game.rar".into()), Some((2 * 1024 * 1024, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 0 }))))
        );
        assert_eq!(FuckingFast.list(&web, &Url::parse("https://fuckingfast.co/000000000000").unwrap(), None).await, Err(Refusal::Gone));
        let dl = FuckingFast.direct(&web, &Url::parse("https://fuckingfast.co/abc123def456").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://cdn.fuckingfast.co/dl/game.rar");
    }
}
