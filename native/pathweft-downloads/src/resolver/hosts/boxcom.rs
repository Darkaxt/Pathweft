//! Box.com: public shared files. After JDownloader's hoster/BoxCom.java and decrypter/BoxComCrawler.java.

use super::{Direct, Host, Listing, Refusal, on, parts};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use regex::Regex;
use serde_json::{Value, json};
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 2] = ["box.com", "box.net"];

pub struct BoxCom;

fn share_and_file(url: &Url) -> Option<(String, String)> {
    match parts(url)[..] {
        ["s" | "shared", share, "file", fid, ..] if !share.is_empty() && fid.chars().all(|c| c.is_ascii_digit()) => Some((share.to_string(), fid.to_string())),
        _ => None,
    }
}

async fn fetch_file_info(web: &dyn Web, url: &Url, password: Option<&str>) -> Result<(Value, String), Refusal> {
    let (share, fid) = share_and_file(url).ok_or(Refusal::Gone)?;
    let host = url.host_str().unwrap_or("app.box.com").replace("box.net", "box.com");
    let root = format!("https://{host}/s/{share}");
    let resp = match password {
        Some(pw) => web.send(Req::post(&root, Body::Form(vec![("password".into(), pw.into())]))).await?,
        None => web.send(Req::get(&root)).await?,
    };
    if resp.gone() {
        return Err(Refusal::Gone);
    }
    let html = resp.text();
    if html.contains("error_message_not_found") || html.contains("<title>Box | 404 Page Not Found</title>") {
        return Err(Refusal::Gone);
    }
    if html.contains("passwordRequired") || (html.contains("incorrectPassword") && html.contains("\"status\":403")) {
        return Err(Refusal::Password);
    }
    static TOKEN: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"(?:Box\.config\.requestToken\s*=\s*'([^']+)'|"requestToken"\s*:\s*"([^"]+)")"#).expect("valid"));
    let req_token = TOKEN.captures(&html).and_then(|c| c.get(1).or(c.get(2))).map(|m| m.as_str()).ok_or("Box did not give a request token")?;
    let tok_resp = web
        .send(
            Req::post(format!("https://{host}/app-api/enduserapp/elements/tokens"), Body::Json(json!({ "fileIDs": [format!("file_{fid}")] })))
                .header("Request-Token", req_token)
                .header("X-Request-Token", req_token)
                .header("X-Box-EndUser-API", format!("sharedName={share}"))
                .header("X-Box-Client-Name", "box_preview_client")
                .header("X-Box-Client-Version", "development")
                .header("Origin", format!("https://{host}")),
        )
        .await?;
    let tok_v = tok_resp.json()?;
    let read_token = tok_v[format!("file_{fid}")]["read"].as_str().ok_or("Box did not give a read token")?.to_string();
    let info_resp = web
        .send(
            Req::get(format!("https://api.box.com/2.0/files/{fid}?fields=permissions,shared_link,sha1,file_version,name,size,authenticated_download_url,is_download_available"))
                .header("Authorization", format!("Bearer {read_token}"))
                .header("BoxApi", format!("shared_link=https://app.box.com/s/{share}"))
                .header("X-Box-Client-Name", "ContentPreview")
                .header("Origin", "https://app.box.com"),
        )
        .await?;
    if info_resp.gone() {
        return Err(Refusal::Gone);
    }
    Ok((info_resp.json()?, read_token))
}

#[async_trait]
impl Host for BoxCom {
    fn id(&self) -> &'static str {
        "box"
    }
    fn name(&self) -> &'static str {
        "Box"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && share_and_file(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let (v, _) = fetch_file_info(web, url, password).await?;
        Ok(Listing::file(url.as_str(), v["name"].as_str().map(str::to_string), v["size"].as_u64()))
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let (v, token) = fetch_file_info(web, page, password).await?;
        let dl = v["authenticated_download_url"].as_str().ok_or("Box did not give a download link")?;
        Ok(Direct { url: dl.to_string(), headers: vec![("Authorization".into(), format!("Bearer {token}"))], name: v["name"].as_str().map(str::to_string), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_password_and_direct() {
        let web = Pages::new([
            ("https://app.box.com/s/sh1", 200, r#"<script>Box.config.requestToken = 'rt1';</script>"#),
            ("https://app.box.com/s/gone", 404, ""),
            ("https://app.box.com/s/pw1", 200, r#"{"passwordRequired":true}"#),
            ("https://app.box.com/app-api/enduserapp/elements/tokens", 200, r#"{"file_99":{"read":"tok99"}}"#),
            (
                "https://api.box.com/2.0/files/99?fields=permissions,shared_link,sha1,file_version,name,size,authenticated_download_url,is_download_available",
                200,
                r#"{"name":"doc.pdf","size":123,"authenticated_download_url":"https://dl.boxcloud.com/doc.pdf"}"#,
            ),
        ]);
        assert_eq!(BoxCom.list(&web, &Url::parse("https://app.box.com/s/sh1/file/99").unwrap(), None).await.unwrap(), Listing::file("https://app.box.com/s/sh1/file/99", Some("doc.pdf".into()), Some(123)));
        assert_eq!(BoxCom.list(&web, &Url::parse("https://app.box.com/s/gone/file/99").unwrap(), None).await, Err(Refusal::Gone));
        assert_eq!(BoxCom.list(&web, &Url::parse("https://app.box.com/s/pw1/file/99").unwrap(), None).await, Err(Refusal::Password));
        let dl = BoxCom.direct(&web, &Url::parse("https://app.box.com/s/sh1/file/99").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.boxcloud.com/doc.pdf");
    }
}
