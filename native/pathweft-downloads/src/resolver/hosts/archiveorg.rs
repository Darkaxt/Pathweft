//! Archive.org: public items and files. After JDownloader's hoster/ArchiveOrg.java and decrypter/ArchiveOrgCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::text::percent_decode;
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["archive.org"];

pub struct ArchiveOrg;

fn item_and_subpath(url: &Url) -> Option<(String, Option<String>)> {
    let p = parts(url);
    match p[..] {
        ["details" | "download", id, ..] if !id.is_empty() => {
            let rest = if p.len() > 2 { Some(p[2..].iter().map(|s| percent_decode(s)).collect::<Vec<_>>().join("/")) } else { None };
            Some((id.to_string(), rest))
        }
        _ => None,
    }
}

fn file_url(id: &str, name: &str) -> String {
    let mut u = Url::parse("https://archive.org/").expect("valid");
    u.set_path(&format!("/download/{id}/{name}"));
    u.to_string()
}

#[async_trait]
impl Host for ArchiveOrg {
    fn id(&self) -> &'static str {
        "archiveorg"
    }
    fn name(&self) -> &'static str {
        "Internet Archive"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && item_and_subpath(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let (id, subpath) = item_and_subpath(url).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("https://archive.org/metadata/{id}"))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if v.as_object().is_none_or(|m| m.is_empty()) || v["is_dark"].as_bool() == Some(true) {
            return Err(Refusal::Gone);
        }
        let mut out = Listing { package: v["metadata"]["title"].as_str().map(str::to_string).or_else(|| Some(id.clone())), ..Default::default() };
        for f in v["files"].as_array().into_iter().flatten() {
            if out.files.len() >= 500 {
                break;
            }
            let Some(raw_name) = f["name"].as_str() else { continue };
            if f["private"].as_str() == Some("true") || f["private"].as_bool() == Some(true) {
                continue;
            }
            if let Some(sub) = &subpath {
                if raw_name != sub && !raw_name.starts_with(&format!("{sub}/")) {
                    continue;
                }
            }
            let size = f["size"].as_u64().or_else(|| f["size"].as_str().and_then(|s| s.parse().ok()));
            let segs: Vec<String> = raw_name.split('/').filter(|s| !s.is_empty()).map(str::to_string).collect();
            let (name, folder) = match segs.split_last() {
                Some((n, dir)) => (Some(n.clone()), dir.to_vec()),
                None => (Some(raw_name.to_string()), Vec::new()),
            };
            out.files.push(HostFile { page: file_url(&id, raw_name), name, size, folder, size_precision: None, gone: false, key: None });
        }
        if out.files.is_empty() {
            return Err(Refusal::Gone);
        }
        if subpath.is_some() && out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, _web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        Ok(Direct { url: page.to_string(), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_item_and_single_file() {
        let web = Pages::new([
            (
                "https://archive.org/metadata/demo1",
                200,
                r#"{"metadata":{"title":"Demo Set"},"files":[{"name":"sub/a.iso","size":"123"},{"name":"b.txt","size":"5"}]}"#,
            ),
            ("https://archive.org/metadata/gone1", 200, "{}"),
        ]);
        let list = async |a: &str| ArchiveOrg.list(&web, &Url::parse(a).unwrap(), None).await;
        let item = list("https://archive.org/details/demo1").await.unwrap();
        assert_eq!((item.package.as_deref(), item.files.len()), (Some("Demo Set"), 2));
        assert_eq!(item.files[0].folder, ["sub"]);
        assert_eq!(list("https://archive.org/download/demo1/b.txt").await.unwrap(), Listing::file("https://archive.org/download/demo1/b.txt", Some("b.txt".into()), Some(5)));
        assert_eq!(list("https://archive.org/details/gone1").await, Err(Refusal::Gone));
        let dl = ArchiveOrg.direct(&web, &Url::parse("https://archive.org/download/demo1/b.txt").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://archive.org/download/demo1/b.txt");
    }
}
