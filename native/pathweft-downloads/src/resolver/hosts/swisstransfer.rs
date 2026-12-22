//! SwissTransfer: transfers and files. After JDownloader's hoster/SwisstransferCom.java and decrypter/SwisstransferComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use base64::Engine;
use serde_json::json;
use url::Url;

const DOMAINS: [&str; 1] = ["swisstransfer.com"];

pub struct SwissTransfer;

fn link_uuid(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["d" | "dl", id, ..] if !id.is_empty() => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for SwissTransfer {
    fn id(&self) -> &'static str {
        "swisstransfer"
    }
    fn name(&self) -> &'static str {
        "SwissTransfer"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && link_uuid(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let uuid = link_uuid(url).ok_or(Refusal::Gone)?;
        let mut req = Req::get(format!("https://www.swisstransfer.com/api/links/{uuid}")).header("Accept", "application/json");
        if let Some(pw) = password {
            req = req.header("Authorization", base64::engine::general_purpose::STANDARD.encode(pw));
        }
        let resp = web.send(req).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        let data = &v["data"];
        if data["type"].as_str() == Some("need_password") {
            return Err(Refusal::Password);
        }
        let files = data["container"]["files"].as_array().ok_or(Refusal::Gone)?;
        let mut out = Listing { package: data["container"]["message"].as_str().filter(|s| !s.is_empty()).map(str::to_string), ..Default::default() };
        for f in files.iter().take(500) {
            let Some(fid) = f["UUID"].as_str() else { continue };
            out.files.push(HostFile {
                page: format!("https://www.swisstransfer.com/dl/{uuid}?file={fid}"),
                name: f["fileName"].as_str().map(str::to_string),
                size: f["fileSizeInBytes"].as_u64(),
                ..Default::default()
            });
        }
        if out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let uuid = link_uuid(page).ok_or(Refusal::Gone)?;
        let fid = query(page, "file").ok_or(Refusal::Gone)?;
        if let Some(pw) = password {
            let r = web
                .send(Req::post(format!("https://www.swisstransfer.com/api/1/links/{uuid}/password"), Body::Json(json!({ "password": pw }))).header("Accept", "application/json"))
                .await?;
            if r.status == 401 || r.status == 403 {
                return Err(Refusal::Password);
            }
        }
        let resp = web.send(Req::get(format!("https://www.swisstransfer.com/api/1/links/{uuid}/files/{fid}")).header("Accept", "application/json")).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if resp.status == 401 || resp.status == 403 {
            return Err(Refusal::Password);
        }
        let v = resp.json()?;
        if v["message"].as_str().is_some_and(|m| m.eq_ignore_ascii_case("Download Number Exceeded")) {
            return Err(Refusal::Gone);
        }
        let url = v["data"]["url"].as_str().ok_or("SwissTransfer did not give a download link")?;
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
                "https://www.swisstransfer.com/api/links/u1",
                200,
                r#"{"data":{"container":{"message":"Trip","files":[{"UUID":"f1","fileName":"a.jpg","fileSizeInBytes":11},{"UUID":"f2","fileName":"b.jpg","fileSizeInBytes":22}]}}}"#,
            ),
            ("https://www.swisstransfer.com/api/links/gone", 404, ""),
            ("https://www.swisstransfer.com/api/links/pw1", 401, ""),
            ("https://www.swisstransfer.com/api/1/links/u1/files/f1", 200, r#"{"result":"success","data":{"url":"https://dl.swisstransfer.com/f1"}}"#),
        ]);
        let dir = SwissTransfer.list(&web, &Url::parse("https://www.swisstransfer.com/d/u1").unwrap(), None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len()), (Some("Trip"), 2));
        assert_eq!(SwissTransfer.list(&web, &Url::parse("https://www.swisstransfer.com/d/gone").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(SwissTransfer.list(&web, &Url::parse("https://www.swisstransfer.com/d/pw1").unwrap(), None).await, Err(Refusal::Password));
        let dl = SwissTransfer.direct(&web, &Url::parse("https://www.swisstransfer.com/dl/u1?file=f1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.swisstransfer.com/f1");
    }
}
