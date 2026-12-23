//! GigaFile.nu: single files. After JDownloader's hoster/GigafileNu.java and decrypter/GigafileNuFolderCrawler.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::decode_entities;
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["gigafile.nu"];

pub struct Gigafile;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        [id] if id.len() >= 10 && id.contains('-') => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for Gigafile {
    fn id(&self) -> &'static str {
        "gigafile"
    }
    fn name(&self) -> &'static str {
        "GigaFile"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(url.as_str())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        static NAME: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"class="matomete_file_name"[^>]*>([^<]+)<"#).expect("valid"));
        let name = NAME.captures(&html).map(|c| decode_entities(&c[1]).trim().to_string()).or(Some(id));
        Ok(Listing::file(resp.url, name, None))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(page.as_str())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let host = page.host_str().unwrap_or("gigafile.nu");
        let mut dl = Url::parse(&format!("https://{host}/download.php")).expect("valid");
        {
            let mut q = dl.query_pairs_mut();
            q.append_pair("file", &id);
            if let Some(pw) = password {
                q.append_pair("dlkey", pw);
            }
        }
        Ok(Direct { url: dl.to_string(), headers: vec![("Referer".into(), resp.url)], ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://12.gigafile.nu/1234-abcdef123456", 200, r#"<span class="matomete_file_name">archive.zip</span>"#),
            ("https://12.gigafile.nu/0000-gone00000000", 404, ""),
        ]);
        assert_eq!(Gigafile.list(&web, &Url::parse("https://12.gigafile.nu/1234-abcdef123456").unwrap(), None).await.unwrap(), Listing::file("https://12.gigafile.nu/1234-abcdef123456", Some("archive.zip".into()), None));
        assert_eq!(Gigafile.list(&web, &Url::parse("https://12.gigafile.nu/0000-gone00000000").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Gigafile.direct(&web, &Url::parse("https://12.gigafile.nu/1234-abcdef123456").unwrap(), Some("1234")).await.unwrap();
        assert_eq!(dl.url, "https://12.gigafile.nu/download.php?file=1234-abcdef123456&dlkey=1234");
    }
}
