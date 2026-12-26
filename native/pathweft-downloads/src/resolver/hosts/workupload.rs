//! Workupload: single files. After JDownloader's hoster/WorkuploadCom.java and decrypter/WorkuploadComFolder.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::text::{decode_entities, size_label, title};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use regex::Regex;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 1] = ["workupload.com"];

pub struct Workupload;

fn file_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["file" | "start" | "report", id, ..] if !id.is_empty() && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

fn check_page(status_gone: bool, html: &str) -> Result<(), Refusal> {
    if status_gone || html.contains("img/404.jpg\"") || html.contains(">Whoops! 404") || html.contains("> Datei gesperrt") {
        return Err(Refusal::Gone);
    }
    if html.contains("class=\"fa fa-shield-check\"") {
        return Err(Refusal::Other("Workupload asks for a browser check".into()));
    }
    Ok(())
}

#[async_trait]
impl Host for Workupload {
    fn id(&self) -> &'static str {
        "workupload"
    }
    fn name(&self) -> &'static str {
        "Workupload"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && file_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = file_id(url).ok_or(Refusal::Gone)?;
        let page = format!("https://workupload.com/file/{id}");
        let resp = web.send(Req::get(&page)).await?;
        let html = resp.text();
        check_page(resp.gone(), &html)?;
        if html.contains("id=\"passwordprotected_file_password\"") {
            return Ok(Listing::file(page, None, None));
        }
        static NAME: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"<td>\s*Dateiname\s*:\s*(?:&nbsp;)?\s*</td><td[^>]*>\s*([^<>]+?)\s*<").expect("valid"));
        static SIZE: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"<td>\s*Dateigröße:\s*(?:&nbsp;)?\s*</td><td[^>]*>\s*([^<>]+?)\s*<").expect("valid"));
        let name = NAME.captures(&html).map(|c| decode_entities(&c[1]).trim().to_string()).or_else(|| title(&html));
        let size = SIZE.captures(&html).and_then(|c| size_label(&c[1]));
        Ok(Listing::labeled_file(page, name, size))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = file_id(page).ok_or(Refusal::Gone)?;
        let file_url = format!("https://workupload.com/file/{id}");
        let resp = web.send(Req::get(&file_url)).await?;
        let html = resp.text();
        check_page(resp.gone(), &html)?;
        if html.contains("id=\"passwordprotected_file_password\"") {
            let pw = password.ok_or(Refusal::Password)?;
            let unlocked = web
                .send(Req::post(
                    &resp.url,
                    Body::Form(vec![
                        ("passwordprotected_file[password]".into(), pw.into()),
                        ("passwordprotected_file[submit]".into(), String::new()),
                        ("passwordprotected_file[key]".into(), id.clone()),
                    ]),
                ))
                .await?;
            if unlocked.text().contains("id=\"passwordprotected_file_password\"") {
                return Err(Refusal::Password);
            }
        }
        let _ = web.send(Req::get(format!("https://workupload.com/start/{id}"))).await?;
        let api = web
            .send(Req::get(format!("https://workupload.com/api/file/getDownloadServer/{id}")).header("X-Requested-With", "XMLHttpRequest").header("Accept", "application/json"))
            .await?;
        let v = api.json()?;
        let dl = v["data"]["url"].as_str().filter(|s| !s.is_empty()).ok_or("Workupload did not give a download link")?;
        Ok(Direct { url: dl.to_string(), headers: vec![("Referer".into(), file_url)], connections: Some(1), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_password_and_direct() {
        let web = Pages::new([
            ("https://workupload.com/file/abc12", 200, "<td>Dateiname:</td><td>doc.zip</td><td>Dateigröße:</td><td>2 MB</td>"),
            ("https://workupload.com/file/gone1", 410, ""),
            ("https://workupload.com/file/pw1", 200, r#"<input id="passwordprotected_file_password">"#),
            ("https://workupload.com/start/abc12", 200, ""),
            ("https://workupload.com/api/file/getDownloadServer/abc12", 200, r#"{"success":true,"data":{"url":"https://s1.workupload.com/dl/abc12"}}"#),
        ]);
        assert_eq!(Workupload.list(&web, &Url::parse("https://workupload.com/file/abc12").unwrap(), None).await.unwrap(), Listing::labeled_file("https://workupload.com/file/abc12", Some("doc.zip".into()), Some((2 * 1024 * 1024, Some(crate::resolver::text::SizePrecision { power: 2, decimals: 0 })))));
        assert_eq!(Workupload.list(&web, &Url::parse("https://workupload.com/file/gone1").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Workupload.direct(&web, &Url::parse("https://workupload.com/file/abc12").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://s1.workupload.com/dl/abc12", Some(1)));
        assert_eq!(Workupload.direct(&web, &Url::parse("https://workupload.com/file/pw1").unwrap(), None).await, Err(Refusal::Password));
    }
}
