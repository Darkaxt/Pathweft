//! SendGB: transfers and files. After JDownloader's hoster/SendgbCom.java and decrypter/SendgbComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["sendgb.com"];
const API: &str = "https://api.sendgb.com/api/download";

pub struct SendGb;

fn transfer_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        [id] if id.len() >= 6 && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        [_, "download", id, ..] | ["download", id, ..] if !id.is_empty() => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for SendGb {
    fn id(&self) -> &'static str {
        "sendgb"
    }
    fn name(&self) -> &'static str {
        "SendGB"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && transfer_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let id = transfer_id(url).ok_or(Refusal::Gone)?;
        let mut api = Url::parse(&format!("{API}/{id}")).expect("valid");
        if let Some(pw) = password {
            api.query_pairs_mut().append_pair("password", pw);
        }
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        if v["password_required"].as_bool() == Some(true) {
            return Err(Refusal::Password);
        }
        let files = v["files"].as_array().ok_or(Refusal::Gone)?;
        let mut out = Listing { package: v["message"].as_str().filter(|s| !s.is_empty()).map(str::to_string), ..Default::default() };
        for f in files.iter().take(500) {
            let Some(key) = f["key"].as_str() else { continue };
            let mut p = Url::parse(&format!("https://www.sendgb.com/{id}")).expect("valid");
            p.query_pairs_mut().append_pair("key", key);
            out.files.push(HostFile { page: p.to_string(), name: f["name"].as_str().map(str::to_string), size: f["size"].as_u64(), ..Default::default() });
        }
        if out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = transfer_id(page).ok_or(Refusal::Gone)?;
        let key = query(page, "key").ok_or(Refusal::Gone)?;
        let mut api = Url::parse(&format!("{API}/{id}/presign")).expect("valid");
        {
            let mut q = api.query_pairs_mut();
            q.append_pair("key", &key);
            if let Some(pw) = password {
                q.append_pair("password", pw);
            }
        }
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        let dl = v["url"].as_str().ok_or("SendGB did not give a download link")?;
        Ok(Direct { url: dl.to_string(), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_transfer_password_and_presign() {
        let web = Pages::new([
            ("https://api.sendgb.com/api/download/abc123", 200, r#"{"files":[{"key":"k1","name":"a.zip","size":10},{"key":"k2","name":"b.zip","size":20}]}"#),
            ("https://api.sendgb.com/api/download/gone99", 404, ""),
            ("https://api.sendgb.com/api/download/pw1234", 401, ""),
            ("https://api.sendgb.com/api/download/abc123/presign?key=k1", 200, r#"{"url":"https://s3.sendgb.com/a.zip"}"#),
        ]);
        let dir = SendGb.list(&web, &Url::parse("https://www.sendgb.com/abc123").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 2);
        assert_eq!(SendGb.list(&web, &Url::parse("https://www.sendgb.com/gone99").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(SendGb.list(&web, &Url::parse("https://www.sendgb.com/pw1234").unwrap(), None).await, Err(Refusal::Password));
        let dl = SendGb.direct(&web, &Url::parse("https://www.sendgb.com/abc123?key=k1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://s3.sendgb.com/a.zip");
    }
}
