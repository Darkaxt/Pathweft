//! TransferNow: transfers and files. After JDownloader's hoster/TransfernowNet.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["transfernow.net"];
const API: &str = "https://www.transfernow.net/api/v1";

pub struct TransferNow;

fn transfer_ids(url: &Url) -> Option<(String, Option<String>)> {
    match parts(url)[..] {
        ["dl", id] if !id.is_empty() => Some((id.to_string(), None)),
        ["dl", id, secret, ..] if !id.is_empty() => Some((id.to_string(), Some(secret.to_string()))),
        _ => None,
    }
}

#[async_trait]
impl Host for TransferNow {
    fn id(&self) -> &'static str {
        "transfernow"
    }
    fn name(&self) -> &'static str {
        "TransferNow"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && transfer_ids(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let (id, secret) = transfer_ids(url).ok_or(Refusal::Gone)?;
        let mut api = Url::parse(&format!("{API}/transfer/downloads/metadata")).expect("valid");
        {
            let mut q = api.query_pairs_mut();
            q.append_pair("transferId", &id);
            if let Some(s) = &secret {
                q.append_pair("secret", s);
            }
        }
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        let files = v["files"].as_array().ok_or(Refusal::Gone)?;
        let base = match &secret {
            Some(s) => format!("https://www.transfernow.net/dl/{id}/{s}"),
            None => format!("https://www.transfernow.net/dl/{id}"),
        };
        let mut out = Listing { package: v["subject"].as_str().filter(|s| !s.is_empty()).map(str::to_string), ..Default::default() };
        for f in files.iter().take(500) {
            let Some(fid) = f["id"].as_str() else { continue };
            out.files.push(HostFile {
                page: format!("{base}?file={fid}"),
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
        let (id, secret) = transfer_ids(page).ok_or(Refusal::Gone)?;
        let fid = query(page, "file").ok_or(Refusal::Gone)?;
        let mut api = Url::parse(&format!("{API}/transfer/downloads/link")).expect("valid");
        {
            let mut q = api.query_pairs_mut();
            q.append_pair("transferId", &id);
            q.append_pair("fileId", &fid);
            if let Some(s) = &secret {
                q.append_pair("secret", s);
            }
            if let Some(pw) = password {
                q.append_pair("password", pw);
            }
        }
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        let dl = v["url"].as_str().ok_or("TransferNow did not give a download link")?;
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
            ("https://www.transfernow.net/api/v1/transfer/downloads/metadata?transferId=t1&secret=s1", 200, r#"{"needPassword":true,"files":[{"id":"f1","name":"a.zip","size":10}]}"#),
            ("https://www.transfernow.net/api/v1/transfer/downloads/metadata?transferId=gone", 404, ""),
            ("https://www.transfernow.net/api/v1/transfer/downloads/link?transferId=t1&fileId=f1&secret=s1", 403, ""),
            ("https://www.transfernow.net/api/v1/transfer/downloads/link?transferId=t1&fileId=f1&secret=s1&password=ok", 200, r#"{"url":"https://dl.transfernow.net/a.zip"}"#),
        ]);
        assert_eq!(TransferNow.list(&web, &Url::parse("https://www.transfernow.net/dl/t1/s1").unwrap(), None).await.unwrap(), Listing::file("https://www.transfernow.net/dl/t1/s1?file=f1", Some("a.zip".into()), Some(10)));
        assert_eq!(TransferNow.list(&web, &Url::parse("https://www.transfernow.net/dl/gone").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(TransferNow.direct(&web, &Url::parse("https://www.transfernow.net/dl/t1/s1?file=f1").unwrap(), None).await, Err(Refusal::Password));
        let dl = TransferNow.direct(&web, &Url::parse("https://www.transfernow.net/dl/t1/s1?file=f1").unwrap(), Some("ok")).await.unwrap();
        assert_eq!(dl.url, "https://dl.transfernow.net/a.zip");
    }
}
