//! Dropbox: public files and folders. After JDownloader's hoster/DropboxCom.java and decrypter/DropBoxComCrawler.java.

use super::{Direct, Host, Listing, Refusal, on, parts, query};
use crate::resolver::text::title;
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["dropbox.com"];

pub struct Dropbox;

fn with_dl1(url: &Url) -> String {
    let mut u = url.clone();
    let _ = u.set_host(Some("www.dropbox.com"));
    let pairs: Vec<(String, String)> = u.query_pairs().filter(|(k, _)| k != "dl").map(|(k, v)| (k.into_owned(), v.into_owned())).collect();
    {
        let mut q = u.query_pairs_mut();
        q.clear();
        for (k, v) in pairs {
            q.append_pair(&k, &v);
        }
        q.append_pair("dl", "1");
    }
    u.to_string()
}

fn clean_title(raw: String) -> String {
    let s = raw.strip_prefix("Dropbox - ").unwrap_or(&raw);
    let s = s.strip_suffix(" - Simplify your life").unwrap_or(s);
    s.trim().to_string()
}

async fn unlock_if_needed(web: &dyn Web, page_url: &str, html: &str, password: Option<&str>) -> Result<(), Refusal> {
    if !html.contains("password-form") && !html.contains("/sm/auth") {
        return Ok(());
    }
    let pw = password.ok_or(Refusal::Password)?;
    let parsed = Url::parse(page_url).map_err(|_| Refusal::Gone)?;
    let content_id = query(&parsed, "content_id").unwrap_or_default();
    let mut fields = vec![("password".into(), pw.into()), ("is_xhr".into(), "true".into()), ("content_id".into(), content_id)];
    if let Some(t) = web.cookie("https://www.dropbox.com/", "t") {
        fields.push(("t".into(), t));
    }
    let resp = web.send(Req::post("https://www.dropbox.com/sm/auth", Body::Form(fields)).header("X-Requested-With", "XMLHttpRequest")).await?;
    let v = resp.json()?;
    if v["status"].as_str() == Some("error") {
        return Err(Refusal::Password);
    }
    Ok(())
}

#[async_trait]
impl Host for Dropbox {
    fn id(&self) -> &'static str {
        "dropbox"
    }
    fn name(&self) -> &'static str {
        "Dropbox"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && matches!(parts(url)[..], ["s" | "sh" | "sc", _, ..] | ["scl", "fi" | "fo", _, ..])
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        web.set_cookie("https://www.dropbox.com/", "locale", "en");
        let resp = web.send(Req::get(url.as_str())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let html = resp.text();
        unlock_if_needed(web, &resp.url, &html, password).await?;
        let mut name = title(&html).map(clean_title);
        // A dead link is answered with an ordinary page.
        if matches!(name.as_deref(), Some("Error" | "Invalid Link")) {
            return Err(Refusal::Gone);
        }
        // Dropbox sends a folder as one ZIP file.
        if matches!(parts(url)[..], ["sh", ..] | ["scl", "fo", ..]) {
            name = name.map(|n| n + ".zip");
        }
        Ok(Listing::file(url.as_str(), name, None))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        web.set_cookie("https://www.dropbox.com/", "locale", "en");
        if password.is_some() {
            let resp = web.send(Req::get(page.as_str())).await?;
            if resp.gone() {
                return Err(Refusal::Gone);
            }
            let html = resp.text();
            unlock_if_needed(web, &resp.url, &html, password).await?;
        }
        Ok(Direct { url: with_dl1(page), connections: Some(1), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_password_and_builds_dl1() {
        let web = Pages::new([
            ("https://www.dropbox.com/scl/fi/abc/doc.pdf?rlkey=k1&dl=0", 200, "<title>Dropbox - doc.pdf - Simplify your life</title>"),
            ("https://www.dropbox.com/scl/fi/gone/x.zip", 200, "<title>Dropbox - Error - Simplify your life</title>"),
            ("https://www.dropbox.com/scl/fi/wrong/x.zip", 200, "<title>Dropbox - Invalid Link - Simplify your life</title>"),
            ("https://www.dropbox.com/scl/fi/pw1/s.zip?content_id=cid1", 200, r#"<form id="password-form"></form>"#),
            ("https://www.dropbox.com/sm/auth", 200, r#"{"status":"authed"}"#),
        ]);
        let list = async |a: &str, p: Option<&str>| Dropbox.list(&web, &Url::parse(a).unwrap(), p).await;
        assert_eq!(list("https://www.dropbox.com/scl/fi/abc/doc.pdf?rlkey=k1&dl=0", None).await.unwrap(), Listing::file("https://www.dropbox.com/scl/fi/abc/doc.pdf?rlkey=k1&dl=0", Some("doc.pdf".into()), None));
        assert_eq!(list("https://www.dropbox.com/scl/fi/gone/x.zip", None).await, Err(Refusal::Gone));
        assert_eq!(list("https://www.dropbox.com/scl/fi/wrong/x.zip", None).await, Err(Refusal::Gone));
        assert_eq!(list("https://www.dropbox.com/scl/fi/pw1/s.zip?content_id=cid1", None).await, Err(Refusal::Password));
        assert!(list("https://www.dropbox.com/scl/fi/pw1/s.zip?content_id=cid1", Some("ok")).await.is_ok());
        let dl = Dropbox.direct(&web, &Url::parse("https://www.dropbox.com/scl/fi/abc/doc.pdf?rlkey=k1&dl=0").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://www.dropbox.com/scl/fi/abc/doc.pdf?rlkey=k1&dl=1", Some(1)));
    }
}
