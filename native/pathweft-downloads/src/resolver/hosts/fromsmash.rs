//! FromSmash: transfers and files. After JDownloader's hoster/FromsmashCom.java and decrypter/FromsmashComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["fromsmash.com"];
const API: &str = "https://api.fromsmash.com";

pub struct FromSmash;

fn transfer_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        [id] if !id.is_empty() && !matches!(id, "about" | "pricing" | "faq" | "terms") => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for FromSmash {
    fn id(&self) -> &'static str {
        "fromsmash"
    }
    fn name(&self) -> &'static str {
        "Smash"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && transfer_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let id = transfer_id(url).ok_or(Refusal::Gone)?;
        let mut req = Req::get(format!("{API}/transfer/{id}/preview"));
        if let Some(pw) = password {
            req = req.header("Smash-Password", pw);
        }
        let resp = web.send(req).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        let t = &v["transfer"];
        let files = t["files"].as_array().ok_or(Refusal::Gone)?;
        let mut out = Listing { package: t["title"].as_str().filter(|s| !s.is_empty()).map(str::to_string), ..Default::default() };
        for f in files.iter().take(500) {
            let Some(fid) = f["id"].as_str() else { continue };
            out.files.push(HostFile {
                page: format!("https://fromsmash.com/{id}?file={fid}"),
                name: f["name"].as_str().map(str::to_string),
                size: f["size"].as_u64(),
                ..Default::default()
            });
        }
        if out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = transfer_id(page).ok_or(Refusal::Gone)?;
        let fid = query(page, "file").ok_or(Refusal::Gone)?;
        let mut req = Req::get(format!("{API}/transfer/{id}/file/{fid}/download"));
        if let Some(pw) = password {
            req = req.header("Smash-Password", pw);
        }
        let resp = web.send(req).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        let dl = v["url"].as_str().ok_or("Smash did not give a download link")?;
        Ok(Direct { url: dl.to_string(), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_transfer_password_and_direct() {
        let web = Pages::new([
            ("https://api.fromsmash.com/transfer/tr1/preview", 200, r#"{"transfer":{"title":"Photos","files":[{"id":"f1","name":"a.jpg","size":10},{"id":"f2","name":"b.jpg","size":20}]}}"#),
            ("https://api.fromsmash.com/transfer/gone/preview", 404, ""),
            ("https://api.fromsmash.com/transfer/pw1/preview", 401, ""),
            ("https://api.fromsmash.com/transfer/tr1/file/f1/download", 200, r#"{"url":"https://dl.fromsmash.com/f1"}"#),
        ]);
        let dir = FromSmash.list(&web, &Url::parse("https://fromsmash.com/tr1").unwrap(), None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len()), (Some("Photos"), 2));
        assert_eq!(FromSmash.list(&web, &Url::parse("https://fromsmash.com/gone").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(FromSmash.list(&web, &Url::parse("https://fromsmash.com/pw1").unwrap(), None).await, Err(Refusal::Password));
        let dl = FromSmash.direct(&web, &Url::parse("https://fromsmash.com/tr1?file=f1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.fromsmash.com/f1");
    }
}
