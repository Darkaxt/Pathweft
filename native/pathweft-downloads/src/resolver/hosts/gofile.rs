//! Gofile.io: files and folders. After JDownloader's hoster/GofileIo.java and decrypter/GoFileIoCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::time::{SystemTime, UNIX_EPOCH};
use url::Url;

const DOMAINS: [&str; 1] = ["gofile.io"];
const API: &str = "https://api.gofile.io";
const UA: &str = "JDownloader<->Gofile";

pub struct Gofile;

fn folder_id(url: &Url) -> Option<String> {
    if let ["d", id, ..] = parts(url)[..] {
        return Some(id.to_string());
    }
    if let Some(c) = query(url, "c") {
        return Some(c);
    }
    url.fragment().and_then(|f| f.strip_prefix("download#")).filter(|s| !s.is_empty()).map(str::to_string)
}

fn sha256_hex(s: &str) -> String {
    hex::encode(Sha256::digest(s.as_bytes()))
}

fn website_token(token: &str) -> String {
    let sec = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    sha256_hex(&format!("{UA}::::{token}::{}::9844d94d963d30", sec / 14400))
}

async fn guest_token(web: &dyn Web) -> Result<String, Refusal> {
    if let Some(t) = web.cookie("https://gofile.io/", "accountToken") {
        return Ok(t);
    }
    let resp = web
        .send(
            Req::post(format!("{API}/accounts"), Body::Json(json!({})))
                .header("User-Agent", UA)
                .header("Origin", "https://gofile.io")
                .header("Referer", "https://gofile.io"),
        )
        .await?;
    let v = resp.json()?;
    if v["status"].as_str() != Some("ok") {
        return Err(Refusal::Other("Gofile refused to start a guest session".into()));
    }
    let token = v["data"]["token"].as_str().ok_or("Gofile did not return a guest token")?.to_string();
    web.set_cookie("https://gofile.io/", "accountToken", &token);
    Ok(token)
}

async fn fetch_contents(web: &dyn Web, id: &str, password: Option<&str>) -> Result<Value, Refusal> {
    let token = guest_token(web).await?;
    let mut u = Url::parse(&format!("{API}/contents/{id}")).map_err(|_| Refusal::Gone)?;
    {
        let mut q = u.query_pairs_mut();
        q.append_pair("contentId", id);
        if let Some(pw) = password {
            q.append_pair("password", &sha256_hex(pw));
        }
    }
    let resp = web
        .send(
            Req::get(u.to_string())
                .header("User-Agent", UA)
                .header("Authorization", format!("Bearer {token}"))
                .header("X-Website-Token", website_token(&token))
                .header("Origin", "https://gofile.io")
                .header("Referer", "https://gofile.io"),
        )
        .await?;
    if resp.gone() {
        return Err(Refusal::Gone);
    }
    let v = resp.json()?;
    let data = &v["data"];
    if matches!(data["passwordStatus"].as_str(), Some("passwordRequired" | "passwordWrong")) {
        return Err(Refusal::Password);
    }
    match v["status"].as_str() {
        Some("ok") => {}
        Some("error-notPremium") => return Err(Refusal::Other("Gofile requires a premium account for this link".into())),
        _ => return Err(Refusal::Gone),
    }
    if data["canAccess"].as_bool() == Some(false) {
        return Err(Refusal::Other("Gofile says this link is private".into()));
    }
    Ok(v)
}

#[async_trait]
impl Host for Gofile {
    fn id(&self) -> &'static str {
        "gofile"
    }
    fn name(&self) -> &'static str {
        "Gofile"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && folder_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let id = folder_id(url).ok_or(Refusal::Gone)?;
        let v = fetch_contents(web, &id, password).await?;
        let data = &v["data"];
        let kind = data["type"].as_str().unwrap_or("");
        if kind == "file" {
            return Ok(Listing::file(
                format!("https://gofile.io/d/{id}?file={id}"),
                data["name"].as_str().map(str::to_string),
                data["size"].as_u64(),
            ));
        }
        let mut out = Listing { package: data["name"].as_str().map(str::to_string), ..Default::default() };
        if let Some(children) = data["children"].as_object() {
            for (cid, entry) in children {
                match entry["type"].as_str() {
                    Some("file") => out.files.push(HostFile {
                        page: format!("https://gofile.io/d/{id}?file={cid}"),
                        name: entry["name"].as_str().map(str::to_string),
                        size: entry["size"].as_u64(),
                        ..Default::default()
                    }),
                    Some("folder") => {
                        if let Some(code) = entry["code"].as_str() {
                            out.folders.push((format!("https://gofile.io/d/{code}"), entry["name"].as_str().unwrap_or(code).to_string()));
                        }
                    }
                    _ => {}
                }
            }
        }
        if out.files.len() == 1 && out.folders.is_empty() {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let id = folder_id(page).ok_or(Refusal::Gone)?;
        let target = query(page, "file");
        let v = fetch_contents(web, &id, password).await?;
        let data = &v["data"];
        let entry = if data["type"].as_str() == Some("file") {
            data
        } else if let Some(fid) = target.as_deref() {
            data["children"].get(fid).ok_or(Refusal::Gone)?
        } else {
            data["children"].as_object().and_then(|m| m.values().find(|e| e["type"].as_str() == Some("file"))).ok_or(Refusal::Gone)?
        };
        let url = entry["link"].as_str().filter(|s| !s.is_empty()).or_else(|| entry["directLink"].as_str().filter(|s| !s.is_empty())).ok_or("Gofile did not give a download link")?;
        Ok(Direct {
            url: url.to_string(),
            headers: vec![("Referer".into(), "https://gofile.io/".into()), ("User-Agent".into(), UA.into())],
            connections: Some(3),
            name: entry["name"].as_str().map(str::to_string),
            size: None,
            with_account: false,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_files_folders_and_passwords() {
        let pw_hash = sha256_hex("secret");
        let web = Pages::new([
            ("https://api.gofile.io/accounts", 200, r#"{"status":"ok","data":{"token":"tok123"}}"#),
            (
                "https://api.gofile.io/contents/fld1?contentId=fld1",
                200,
                r#"{"status":"ok","data":{"type":"folder","name":"Pack","canAccess":true,"children":{"f1":{"type":"file","name":"a.zip","size":10,"link":"https://store1.gofile.io/download/f1/a.zip"},"s1":{"type":"folder","code":"sub1","name":"Sub"}}}}"#,
            ),
            ("https://api.gofile.io/contents/gone?contentId=gone", 200, r#"{"status":"error-notFound","data":{}}"#),
            ("https://api.gofile.io/contents/locked?contentId=locked", 200, r#"{"status":"ok","data":{"passwordStatus":"passwordRequired"}}"#),
            (
                &format!("https://api.gofile.io/contents/locked?contentId=locked&password={pw_hash}"),
                200,
                r#"{"status":"ok","data":{"type":"file","id":"locked","name":"sec.bin","size":99,"canAccess":true,"link":"https://store1.gofile.io/download/locked/sec.bin"}}"#,
            ),
        ]);
        let list = async |a: &str, p: Option<&str>| Gofile.list(&web, &Url::parse(a).unwrap(), p).await;
        let dir = list("https://gofile.io/d/fld1", None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Pack"), 1, 1));
        assert_eq!(dir.files[0].page, "https://gofile.io/d/fld1?file=f1");
        assert_eq!(list("https://gofile.io/d/gone", None).await, Err(Refusal::Gone));
        assert_eq!(list("https://gofile.io/d/locked", None).await, Err(Refusal::Password));
        assert_eq!(list("https://gofile.io/d/locked", Some("secret")).await.unwrap(), Listing::file("https://gofile.io/d/locked?file=locked", Some("sec.bin".into()), Some(99)));
        let dl = Gofile.direct(&web, &Url::parse("https://gofile.io/d/fld1?file=f1").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://store1.gofile.io/download/f1/a.zip", Some(3)));
    }

    #[tokio::test]
    async fn lists_more_than_500_files() {
        let children: Vec<String> = (1..=501).map(|i| format!(r#""f{i:03}":{{"type":"file","name":"f{i}.bin","size":{i}}}"#)).collect();
        let body = format!(r#"{{"status":"ok","data":{{"type":"folder","name":"Big","canAccess":true,"children":{{{}}}}}}}"#, children.join(","));
        let web = Pages::new([
            ("https://api.gofile.io/accounts", 200, r#"{"status":"ok","data":{"token":"tok123"}}"#),
            ("https://api.gofile.io/contents/big?contentId=big", 200, body.as_str()),
        ]);
        let dir = Gofile.list(&web, &Url::parse("https://gofile.io/d/big").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 501);
        assert!(dir.files.iter().any(|f| f.page == "https://gofile.io/d/big?file=f501" && f.name.as_deref() == Some("f501.bin")));
    }
}
