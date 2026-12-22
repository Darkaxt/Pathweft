//! WeTransfer: transfers and files. After JDownloader's hoster/WeTransferCom.java and decrypter/WeTransferComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use serde_json::json;
use url::Url;

const DOMAINS: [&str; 2] = ["wetransfer.com", "we.tl"];

pub struct WeTransfer;

fn transfer_parts(url: &Url) -> Option<(String, Option<String>, String)> {
    match parts(url)[..] {
        ["downloads", id, hash] => Some((id.to_string(), None, hash.to_string())),
        ["downloads", id, rec, hash] => Some((id.to_string(), Some(rec.to_string()), hash.to_string())),
        _ => None,
    }
}

fn prep_cookies(web: &dyn Web) {
    web.set_cookie("https://wetransfer.com/", "wt_tandc", "20240117%3A1");
    web.set_cookie("https://wetransfer.com/", "wt_lang", "en");
}

#[async_trait]
impl Host for WeTransfer {
    fn id(&self) -> &'static str {
        "wetransfer"
    }
    fn name(&self) -> &'static str {
        "WeTransfer"
    }

    fn takes(&self, url: &Url) -> bool {
        (on(url, &["we.tl"]) && !parts(url).is_empty()) || (on(url, &["wetransfer.com"]) && transfer_parts(url).is_some())
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        prep_cookies(web);
        let resolved = if on(url, &["we.tl"]) {
            let r = web.send(Req::get(url.as_str()).headers_only()).await?;
            if r.gone() {
                return Err(Refusal::Gone);
            }
            Url::parse(&r.url).map_err(|_| Refusal::Gone)?
        } else {
            url.clone()
        };
        let (id, rec, hash) = transfer_parts(&resolved).ok_or(Refusal::Gone)?;
        let mut body = json!({ "security_hash": hash });
        if let Some(r) = &rec {
            body["recipient_id"] = json!(r);
        }
        if let Some(pw) = password {
            body["password"] = json!(pw);
        }
        let resp = web.send(Req::post(format!("https://wetransfer.com/api/v4/transfers/{id}/prepare-download"), Body::Json(body))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if v["message"].as_str() == Some("invalid_transfer_password") || v["password_protected"].as_bool() == Some(true) && v["items"].as_array().is_none() {
            return Err(Refusal::Password);
        }
        let items = v["items"].as_array().ok_or(Refusal::Gone)?;
        let mut out = Listing { package: v["display_name"].as_str().map(str::to_string), ..Default::default() };
        let base_page = match &rec {
            Some(r) => format!("https://wetransfer.com/downloads/{id}/{r}/{hash}"),
            None => format!("https://wetransfer.com/downloads/{id}/{hash}"),
        };
        for item in items.iter().take(500) {
            let Some(fid) = item["id"].as_str() else { continue };
            out.files.push(HostFile {
                page: format!("{base_page}?item={fid}"),
                name: item["name"].as_str().map(str::to_string),
                size: item["size"].as_u64(),
                ..Default::default()
            });
        }
        if out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        prep_cookies(web);
        let (id, rec, hash) = transfer_parts(page).ok_or(Refusal::Gone)?;
        let mut body = json!({ "security_hash": hash });
        if let Some(r) = rec {
            body["recipient_id"] = json!(r);
        }
        if let Some(fid) = query(page, "item") {
            body["file_ids"] = json!([fid]);
        }
        if let Some(pw) = password {
            body["password"] = json!(pw);
        }
        let resp = web.send(Req::post(format!("https://wetransfer.com/api/v4/transfers/{id}/download"), Body::Json(body))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if v["message"].as_str() == Some("invalid_transfer_password") {
            return Err(Refusal::Password);
        }
        let url = v["direct_link"].as_str().ok_or("WeTransfer did not give a download link")?;
        Ok(Direct { url: url.to_string(), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_transfer_password_and_direct() {
        let web = Pages::new([
            (
                "https://wetransfer.com/api/v4/transfers/tr1/prepare-download",
                200,
                r#"{"display_name":"Bundle","items":[{"id":"i1","name":"a.zip","size":10},{"id":"i2","name":"b.zip","size":20}]}"#,
            ),
            ("https://wetransfer.com/api/v4/transfers/gone/prepare-download", 404, ""),
            ("https://wetransfer.com/api/v4/transfers/tr1/download", 200, r#"{"direct_link":"https://dl.wetransfer.com/a.zip"}"#),
            ("https://wetransfer.com/api/v4/transfers/pw1/download", 403, r#"{"message":"invalid_transfer_password"}"#),
        ]);
        let dir = WeTransfer.list(&web, &Url::parse("https://wetransfer.com/downloads/tr1/h1").unwrap(), None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len()), (Some("Bundle"), 2));
        assert_eq!(WeTransfer.list(&web, &Url::parse("https://wetransfer.com/downloads/gone/h1").unwrap(), None).await, Err(Refusal::Gone));
        let dl = WeTransfer.direct(&web, &Url::parse("https://wetransfer.com/downloads/tr1/h1?item=i1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.wetransfer.com/a.zip");
        assert_eq!(WeTransfer.direct(&web, &Url::parse("https://wetransfer.com/downloads/pw1/h1?item=i1").unwrap(), None).await, Err(Refusal::Password));
    }
}
