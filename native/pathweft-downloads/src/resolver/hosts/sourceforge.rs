//! SourceForge: the files of a project folder and single files, from the project's public feed; its pages ask browsers for a check.
//! Addresses after JDownloader's hoster/SourceForgeNet.java and decrypter/SourceForgeNetCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, percent_decode};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const AGENT: &str = "Pathweft";

pub struct SourceForge;

/// The project and the decoded path below its files; empty for all of them.
fn place(url: &Url) -> Option<(String, Vec<String>)> {
    let p = parts(url);
    let rest = match p[..] {
        ["projects", _, "files", ref rest @ ..] | ["project", _, ref rest @ ..] => rest,
        _ => return None,
    };
    let mut rest: Vec<String> = rest.iter().map(|s| percent_decode(s)).collect();
    if rest.last().is_some_and(|l| l == "download") {
        rest.pop();
    }
    Some((p[1].to_string(), rest))
}

/// The address SourceForge's own links use; it picks a mirror.
fn stable(project: &str, path: &str) -> String {
    let mut u = Url::parse("https://downloads.sourceforge.net/").expect("valid address");
    u.set_path(&format!("/project/{project}/{}", path.trim_start_matches('/')));
    u.to_string()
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
        on(url, &["sourceforge.net"]) && place(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let (project, path) = place(url).ok_or(Refusal::Gone)?;
        let asked = format!("/{}", path.join("/"));
        let mut feed = Url::parse(&format!("https://sourceforge.net/projects/{project}/rss")).map_err(|_| Refusal::Gone)?;
        feed.query_pairs_mut().append_pair("path", &asked).append_pair("limit", "100"); // the most the feed gives
        let resp = web.send(Req::get(feed).header("User-Agent", AGENT)).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if !resp.ok() {
            return Err(Refusal::Other("SourceForge did not list the files".into()));
        }
        static ITEM: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<item>(.*?)</item>").expect("valid pattern"));
        static TITLE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<title>\s*(?:<!\[CDATA\[(.*?)\]\]>|(.*?))\s*</title>").expect("valid pattern"));
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"fileSize="(\d+)""#).expect("valid pattern"));
        let page = resp.text();
        let mut out = Listing::default();
        for item in ITEM.captures_iter(&page) {
            let Some(title) = TITLE.captures(&item[1]) else { continue };
            let full = title.get(1).map(|m| m.as_str().to_string()).or_else(|| title.get(2).map(|m| decode_entities(m.as_str()))).unwrap_or_default();
            // The feed gives everything below the path; a file is its own path.
            let below = if full == asked { full.rsplit('/').next().unwrap_or("") } else { full.strip_prefix(asked.trim_end_matches('/')).filter(|r| r.starts_with('/')).unwrap_or("") };
            let mut folder: Vec<String> = below.split('/').filter(|s| !s.is_empty()).map(str::to_string).collect();
            let Some(name) = folder.pop() else { continue };
            out.files.push(HostFile { page: stable(&project, &full), name: Some(name), size: SIZE.captures(&item[1]).and_then(|c| c[1].parse().ok()), folder, size_precision: None, gone: false, key: None });
        }
        if out.files.is_empty() {
            return Err(Refusal::Gone);
        }
        if out.files.len() > 1 {
            out.package = Some(path.last().cloned().unwrap_or(project));
        }
        Ok(out)
    }

    async fn direct(&self, _web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        // A browser's name brings the page with the check instead of the file.
        Ok(Direct { url: page.to_string(), headers: vec![("User-Agent".into(), AGENT.into())], connections: Some(2), name: None, size: None, with_account: false })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_a_folder_and_a_file_from_the_feed() {
        let feed = |items: &str| format!("<rss><channel><title>Demo</title>{items}</channel></rss>");
        let one = |path: &str, size: u32| format!("<item><title><![CDATA[{path}]]></title><media:content url=\"x\" fileSize=\"{size}\"></media:content></item>");
        let folder = feed(&(one("/v1/demo a.zip", 5) + &one("/v1/docs/read.txt", 7) + &one("/v10/other.zip", 9)));
        let single = feed(&one("/v1/demo a.zip", 5));
        let web = Pages::new([
            ("https://sourceforge.net/projects/demo/rss?path=%2Fv1&limit=100", 200, folder.as_str()),
            ("https://sourceforge.net/projects/demo/rss?path=%2Fv1%2Fdemo+a.zip&limit=100", 200, single.as_str()),
            ("https://sourceforge.net/projects/gone/rss?path=%2F&limit=100", 404, ""),
        ]);
        let list = async |a: &str| SourceForge.list(&web, &Url::parse(a).unwrap(), None).await;
        let l = list("https://sourceforge.net/projects/demo/files/v1/").await.unwrap();
        assert_eq!((l.package.as_deref(), l.files.len()), (Some("v1"), 2));
        assert_eq!((l.files[0].page.as_str(), l.files[0].size), ("https://downloads.sourceforge.net/project/demo/v1/demo%20a.zip", Some(5)));
        assert_eq!((l.files[1].folder.join("/"), l.files[1].name.as_deref()), ("docs".to_string(), Some("read.txt")));
        let f = list("https://sourceforge.net/projects/demo/files/v1/demo%20a.zip/download").await.unwrap();
        assert_eq!((f.package, f.files[0].name.as_deref()), (None, Some("demo a.zip")));
        assert_eq!(list("https://sourceforge.net/projects/gone/files/").await, Err(Refusal::Gone));
        assert!(!SourceForge.takes(&Url::parse("https://sourceforge.net/projects/demo/").unwrap()));
    }
}
