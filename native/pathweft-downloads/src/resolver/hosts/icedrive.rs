//! Icedrive: public files. After JDownloader's hoster/IcedriveNet.java and decrypter/IcedriveNetFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use serde_json::Value;
use url::Url;

const DOMAINS: [&str; 1] = ["icedrive.net"];
const API: &str = "https://apis.icedrive.net/v3/webapp";

pub struct Icedrive;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["file", id, ..] if !id.is_empty() && id.chars().all(|c| c.is_ascii_digit()) => Some(id.to_string()),
        _ => None,
    }
}

async fn fetch_mirror(web: &dyn Web, id: &str) -> Result<Value, Refusal> {
    let resp = web.send(Req::get(format!("{API}/download-multi&items=file-{id}&public=1")).header("X-Requested-With", "XMLHttpRequest")).await?;
    if resp.gone() {
        return Err(Refusal::Gone);
    }
    let v = resp.json()?;
    if v["error"].as_bool() == Some(true) {
        return Err(match v["message"].as_str() {
            Some("No files found" | "Error 5050") => Refusal::Gone,
            _ => Refusal::Other("Icedrive could not prepare this file".into()),
        });
    }
    let mirror = v["urls"].as_array().and_then(|a| a.first()).cloned().ok_or("Icedrive did not give a download mirror")?;
    Ok(mirror)
}

#[async_trait]
impl Host for Icedrive {
    fn id(&self) -> &'static str {
        "icedrive"
    }
    fn name(&self) -> &'static str {
        "Icedrive"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let m = fetch_mirror(web, &id).await?;
        let size = m["filesize"].as_u64().or_else(|| m["filesize"].as_str().and_then(|s| s.parse().ok()));
        Ok(Listing::file(format!("https://icedrive.net/file/{id}"), m["filename"].as_str().map(str::to_string), size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let m = fetch_mirror(web, &id).await?;
        let dl = m["url"].as_str().ok_or("Icedrive did not give a download link")?;
        Ok(Direct { url: dl.to_string(), name: m["filename"].as_str().map(str::to_string), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://apis.icedrive.net/v3/webapp/download-multi&items=file-123&public=1", 200, r#"{"error":false,"urls":[{"filename":"a.zip","filesize":55,"url":"https://cdn.icedrive.net/a.zip"}]}"#),
            ("https://apis.icedrive.net/v3/webapp/download-multi&items=file-999&public=1", 200, r#"{"error":true,"message":"No files found"}"#),
        ]);
        assert_eq!(Icedrive.list(&web, &Url::parse("https://icedrive.net/file/123").unwrap(), None).await.unwrap(), Listing::file("https://icedrive.net/file/123", Some("a.zip".into()), Some(55)));
        assert_eq!(Icedrive.list(&web, &Url::parse("https://icedrive.net/file/999").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Icedrive.direct(&web, &Url::parse("https://icedrive.net/file/123").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://cdn.icedrive.net/a.zip");
    }
}
