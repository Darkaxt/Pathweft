//! GitHub releases: the files of one release, or of the latest. Not in JDownloader; GitHub's own public API.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

pub struct GitHub;

#[async_trait]
impl Host for GitHub {
    fn id(&self) -> &'static str {
        "github"
    }
    fn name(&self) -> &'static str {
        "GitHub"
    }

    /// A release page. Its files (`/releases/download/...`) are ordinary direct links.
    fn takes(&self, url: &Url) -> bool {
        on(url, &["github.com"]) && matches!(parts(url)[..], [_, _, "releases"] | [_, _, "releases", "latest"] | [_, _, "releases", "tag", _])
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let p = parts(url);
        let (owner, repo) = (p[0], p[1]);
        let which = match p[..] {
            [_, _, _, "tag", tag] => format!("tags/{tag}"),
            _ => "latest".into(),
        };
        let resp = web.send(Req::get(format!("https://api.github.com/repos/{owner}/{repo}/releases/{which}")).header("Accept", "application/vnd.github+json").header("User-Agent", "Pathweft")).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if !resp.ok() {
            return Err(Refusal::Other("GitHub allows no more requests for now".into()));
        }
        let files = v["assets"].as_array().into_iter().flatten().filter_map(|a| {
            Some(HostFile { page: a["browser_download_url"].as_str()?.to_string(), name: a["name"].as_str().map(str::to_string), size: a["size"].as_u64(), ..Default::default() })
        });
        let tag = v["tag_name"].as_str().unwrap_or("release");
        Ok(Listing { package: Some(format!("{repo} {tag}")), files: files.collect(), ..Default::default() })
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
    async fn lists_a_release() {
        let web = Pages::new([("https://api.github.com/repos/o/r/releases/tags/v1", 200, r#"{"tag_name":"v1","assets":[{"name":"a.zip","size":3,"browser_download_url":"https://github.com/o/r/releases/download/v1/a.zip"}]}"#)]);
        let l = GitHub.list(&web, &Url::parse("https://github.com/o/r/releases/tag/v1").unwrap(), None).await.unwrap();
        assert_eq!((l.package.as_deref(), l.files[0].name.as_deref(), l.files[0].size), (Some("r v1"), Some("a.zip"), Some(3)));
        assert!(!GitHub.takes(&Url::parse("https://github.com/o/r/releases/download/v1/a.zip").unwrap()) && !GitHub.takes(&Url::parse("https://github.com/o/r").unwrap()));
    }
}
