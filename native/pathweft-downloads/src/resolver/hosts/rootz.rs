//! Rootz.so: single files. After JDownloader's hoster/RootzSo.java and decrypter/RootzSoFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use serde_json::Value;
use url::Url;

const DOMAINS: [&str; 1] = ["rootz.so"];

pub struct Rootz;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["d", id] if !id.is_empty() && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

async fn fetch_meta(web: &dyn Web, id: &str) -> Result<Value, Refusal> {
    let resp = web.send(Req::get(format!("https://rootz.so/api/files/download-by-short/{id}"))).await?;
    if resp.gone() {
        return Err(Refusal::Gone);
    }
    let v = resp.json()?;
    if v["success"].as_bool() == Some(false) {
        return Err(Refusal::Gone);
    }
    Ok(v)
}

#[async_trait]
impl Host for Rootz {
    fn id(&self) -> &'static str {
        "rootz"
    }
    fn name(&self) -> &'static str {
        "Rootz"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let v = fetch_meta(web, &id).await?;
        let d = &v["data"];
        Ok(Listing::file(format!("https://rootz.so/d/{id}"), d["name"].as_str().map(str::to_string), d["size"].as_u64()))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let v = fetch_meta(web, &id).await?;
        let internal = v["data"]["id"].as_str().ok_or("Rootz did not give a file id")?;
        Ok(Direct { url: format!("https://rootz.so/api/files/proxy-download/{internal}"), name: v["data"]["name"].as_str().map(str::to_string), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_and_direct() {
        let web = Pages::new([
            ("https://rootz.so/api/files/download-by-short/s1", 200, r#"{"success":true,"data":{"id":"int99","name":"a.zip","size":12}}"#),
            ("https://rootz.so/api/files/download-by-short/gone", 404, ""),
        ]);
        assert_eq!(Rootz.list(&web, &Url::parse("https://rootz.so/d/s1").unwrap(), None).await.unwrap(), Listing::file("https://rootz.so/d/s1", Some("a.zip".into()), Some(12)));
        assert_eq!(Rootz.list(&web, &Url::parse("https://rootz.so/d/gone").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Rootz.direct(&web, &Url::parse("https://rootz.so/d/s1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://rootz.so/api/files/proxy-download/int99");
    }
}
