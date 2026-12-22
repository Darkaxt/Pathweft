//! SourceForge: project files and folders. After JDownloader's hoster/SourceForgeNet.java and decrypter/SourceForgeNetCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, name_of};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["sourceforge.net"];

pub struct SourceForge;

fn is_file_url(url: &Url) -> bool {
    let p = parts(url);
    p.last() == Some(&"download") || matches!(p[..], ["projects", _, "files", ..] if !url.path().ends_with('/'))
}

fn extract_mirror(html: &str) -> Option<String> {
    static PLEASE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"Please use this[\s]*<a href="([^"]+)""#).expect("valid"));
    static MIRROR: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#""(https?://downloads\.sourceforge\.net/project/[^"]+use_mirror=[^"]+)""#).expect("valid"));
    static DIRECT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"<a href="(https?://downloads\.sourceforge\.net/[^"]+)" class="direct-download""#).expect("valid"));
    PLEASE.captures(html).or_else(|| MIRROR.captures(html)).or_else(|| DIRECT.captures(html)).map(|c| decode_entities(&c[1]))
}

#[async_trait]
impl Host for SourceForge {
    fn id(&self) -> &'static str {
        "sourceforge"
    }
    fn name(&self) -> &'static str {
        "SourceForge"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && matches!(parts(url)[..], ["projects", _, "files", ..] | ["project", _, ..])
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let resp = web.send(Req::get(url.as_str())).await?;
        if resp.gone() || resp.status == 403 {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        if html.contains("Error 404") || html.contains("The page you were looking for cannot be found") {
            return Err(Refusal::Gone);
        }
        if is_file_url(url) {
            let name = parts(url).iter().rev().find(|&&s| s != "download").map(|s| (*s).to_string()).or_else(|| name_of(url.as_str()));
            return Ok(Listing::file(url.as_str(), name, None));
        }
        static ROW: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href="(https?://sourceforge\.net/projects/[^"]+/files/[^"]+/download)""#).expect("valid"));
        let mut out = Listing { package: parts(url).get(1).map(|s| (*s).to_string()), ..Default::default() };
        for c in ROW.captures_iter(&html) {
            if out.files.len() >= 500 {
                break;
            }
            let link = decode_entities(&c[1]);
            let name = Url::parse(&link).ok().and_then(|u| parts(&u).iter().rev().find(|&&s| s != "download").map(|s| (*s).to_string()));
            out.files.push(HostFile { page: link, name, ..Default::default() });
        }
        if out.files.is_empty() {
            return Err(Refusal::Gone);
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let resp = web.send(Req::get(page.as_str())).await?;
        if resp.gone() || resp.status == 403 {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        let url = extract_mirror(&html).ok_or("SourceForge did not give a mirror link")?;
        Ok(Direct { url, headers: vec![("Referer".into(), resp.url)], connections: Some(2), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_and_mirror() {
        let web = Pages::new([
            (
                "https://sourceforge.net/projects/app/files/v1/app.zip/download",
                200,
                r#"Please use this <a href="https://downloads.sourceforge.net/project/app/v1/app.zip?ts=1&amp;use_mirror=netix">link</a>"#,
            ),
            ("https://sourceforge.net/projects/app/files/gone/download", 404, ""),
            (
                "https://sourceforge.net/projects/app/files/v1/",
                200,
                r#"<a href="https://sourceforge.net/projects/app/files/v1/a.zip/download">a.zip</a>"#,
            ),
        ]);
        let list = async |a: &str| SourceForge.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://sourceforge.net/projects/app/files/v1/app.zip/download").await.unwrap(), Listing::file("https://sourceforge.net/projects/app/files/v1/app.zip/download", Some("app.zip".into()), None));
        assert_eq!(list("https://sourceforge.net/projects/app/files/gone/download").await, Err(Refusal::Gone));
        let dir = list("https://sourceforge.net/projects/app/files/v1/").await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len()), (Some("app"), 1));
        let dl = SourceForge.direct(&web, &Url::parse("https://sourceforge.net/projects/app/files/v1/app.zip/download").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://downloads.sourceforge.net/project/app/v1/app.zip?ts=1&use_mirror=netix", Some(2)));
    }
}
