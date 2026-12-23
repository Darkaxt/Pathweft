//! Files.fm: single files. After JDownloader's hoster/FilesFm.java and decrypter/FilesFmFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts, query};
use crate::resolver::text::{decode_entities, percent_decode};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["files.fm"];

pub struct FilesFm;

fn file_id(url: &Url) -> Option<String> {
    if let Some(i) = query(url, "i") {
        return Some(i);
    }
    match parts(url)[..] {
        ["f", id, ..] if !id.is_empty() && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for FilesFm {
    fn id(&self) -> &'static str {
        "filesfm"
    }
    fn name(&self) -> &'static str {
        "Files.fm"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://files.fm/f/{id}");
        let resp = web.send(Req::get(&page)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static DISP: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"var\s+arrDisplayNames\s*=\s*\["([^"]+)"\]"#).expect("valid"));
        static NAMES: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"var\s+arrNames\s*=\s*\["([^"]+)"\]"#).expect("valid"));
        static SIZES: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"arrSizesInBytes\s*=\s*\[(\d+)\]").expect("valid"));
        let name = DISP
            .captures(&html)
            .map(|c| decode_entities(&c[1]))
            .or_else(|| NAMES.captures(&html).map(|c| percent_decode(&c[1].replace('+', " "))));
        let size = SIZES.captures(&html).and_then(|c| c[1].parse().ok());
        Ok(Listing::file(page, name, size))
    }

    async fn direct(&self, _web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        Ok(Direct { url: format!("https://files.fm/down.php?i={id}"), headers: vec![("Referer".into(), page.to_string())], connections: Some(1), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://files.fm/f/abc123", 200, r#"<script>var arrDisplayNames = ["demo.zip"]; var arrSizesInBytes = [4096];</script>"#),
            ("https://files.fm/f/gone", 404, ""),
        ]);
        assert_eq!(FilesFm.list(&web, &Url::parse("https://files.fm/f/abc123").unwrap(), None).await.unwrap(), Listing::file("https://files.fm/f/abc123", Some("demo.zip".into()), Some(4096)));
        assert_eq!(FilesFm.list(&web, &Url::parse("https://files.fm/f/gone").unwrap(), None).await, Err(Refusal::Gone));
        let dl = FilesFm.direct(&web, &Url::parse("https://files.fm/f/abc123").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://files.fm/down.php?i=abc123", Some(1)));
    }
}
