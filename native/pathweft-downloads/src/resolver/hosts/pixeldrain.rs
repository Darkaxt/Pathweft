//! Pixeldrain: files, lists and folders. After JDownloader's hoster/PixeldrainCom.java and decrypter/PixeldrainComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Resp, Web};
use async_trait::async_trait;
use serde_json::Value;
use url::Url;

const DOMAINS: [&str; 7] = ["pixeldrain.com", "pixeldrain.net", "pixeldra.in", "pixeldrain.nl", "pixeldrain.biz", "pixeldrain.tech", "pixeldrain.dev"];
const API: &str = "https://pixeldrain.com/api";

pub struct Pixeldrain;

fn answer(resp: Resp) -> Result<Value, Refusal> {
    if resp.gone() {
        return Err(Refusal::Gone);
    }
    let v = resp.json()?;
    if v["success"] == false {
        return Err(if v["value"] == "not_found" { Refusal::Gone } else { Refusal::Other(format!("Pixeldrain: {}", v["message"].as_str().unwrap_or("the file is not available"))) });
    }
    Ok(v)
}

fn file(v: &Value) -> HostFile {
    HostFile {
        page: format!("https://pixeldrain.com/u/{}", v["id"].as_str().unwrap_or("")),
        name: v["name"].as_str().map(str::to_string),
        size: v["size"].as_u64(),
        size_precision: None, gone: v["abuse_type"].as_str().is_some_and(|a| !a.is_empty()),
        ..Default::default()
    }
}

#[async_trait]
impl Host for Pixeldrain {
    fn id(&self) -> &'static str {
        "pixeldrain"
    }
    fn name(&self) -> &'static str {
        "Pixeldrain"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && matches!(parts(url)[..], ["u" | "l" | "d", _, ..] | ["api", "file" | "filesystem", _, ..])
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        match parts(url)[..] {
            ["u", id, ..] | ["api", "file", id, ..] => {
                let v = answer(web.send(Req::get(format!("{API}/file/{id}/info"))).await?)?;
                let f = file(&v);
                if f.gone { Err(Refusal::Gone) } else { Ok(Listing { files: vec![f], ..Default::default() }) }
            }
            ["l", id, ..] => {
                let v = answer(web.send(Req::get(format!("{API}/list/{id}"))).await?)?;
                Ok(Listing { package: v["title"].as_str().map(str::to_string), files: v["files"].as_array().into_iter().flatten().map(file).collect(), ..Default::default() })
            }
            ["d", ..] | ["api", "filesystem", ..] => {
                let path = url.path().strip_prefix("/api/filesystem").or_else(|| url.path().strip_prefix("/d")).unwrap_or("").to_string();
                let v = answer(web.send(Req::get(format!("{API}/filesystem{path}?stat"))).await?)?;
                let at = |c: &Value| {
                    // The API gives the path as text; Url encodes it.
                    let mut u = Url::parse("https://pixeldrain.com/api/filesystem").expect("valid address");
                    u.set_path(&format!("/api/filesystem{}", c["path"].as_str().unwrap_or("")));
                    u
                };
                let base = v["base_index"].as_u64().unwrap_or(0) as usize;
                let this = &v["path"][base];
                let one = |c: &Value| HostFile { page: at(c).to_string(), name: c["name"].as_str().map(str::to_string), size: c["file_size"].as_u64(), ..Default::default() };
                if this["type"] == "file" {
                    return Ok(Listing { files: vec![one(this)], ..Default::default() });
                }
                let mut out = Listing { package: this["name"].as_str().map(str::to_string), ..Default::default() };
                for c in v["children"].as_array().into_iter().flatten() {
                    if c["type"] == "dir" {
                        out.folders.push((at(c).to_string(), c["name"].as_str().unwrap_or("folder").to_string()));
                    } else {
                        out.files.push(one(c));
                    }
                }
                Ok(out)
            }
            _ => Err(Refusal::Gone),
        }
    }

    async fn direct(&self, _web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        Ok(match parts(page)[..] {
            ["u", id, ..] | ["api", "file", id, ..] => Direct { url: format!("{API}/file/{id}?download"), connections: Some(1), ..Default::default() },
            _ => Direct { url: format!("{page}?attach"), ..Default::default() },
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_files_lists_and_folders() {
        let web = Pages::new([
            ("https://pixeldrain.com/api/file/abc/info", 200, r#"{"success":true,"id":"abc","name":"a.zip","size":12,"abuse_type":""}"#),
            ("https://pixeldrain.com/api/file/gone/info", 404, r#"{"success":false,"value":"not_found"}"#),
            ("https://pixeldrain.com/api/list/xyz", 200, r#"{"title":"Set","files":[{"id":"a1","name":"1.zip","size":1},{"id":"a2","name":"2.zip","size":2}]}"#),
            ("https://pixeldrain.com/api/filesystem/dirid?stat", 200, r#"{"path":[{"type":"dir","path":"/dirid","name":"Top"}],"base_index":0,"children":[{"type":"dir","path":"/dirid/sub","name":"sub"},{"type":"file","path":"/dirid/b c.bin","name":"b c.bin","file_size":5}]}"#),
        ]);
        let list = async |a: &str| Pixeldrain.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://pixeldrain.com/u/abc").await.unwrap(), Listing::file("https://pixeldrain.com/u/abc", Some("a.zip".into()), Some(12)));
        assert_eq!(list("https://pixeldrain.com/u/gone").await, Err(Refusal::Gone));
        let set = list("https://pixeldrain.com/l/xyz").await.unwrap();
        assert_eq!((set.package.as_deref(), set.files.len()), (Some("Set"), 2));
        let dir = list("https://pixeldrain.com/d/dirid").await.unwrap();
        assert_eq!(dir.folders, [("https://pixeldrain.com/api/filesystem/dirid/sub".to_string(), "sub".to_string())]);
        assert_eq!(dir.files[0].page, "https://pixeldrain.com/api/filesystem/dirid/b%20c.bin");
        let link = Pixeldrain.direct(&web, &Url::parse("https://pixeldrain.com/u/abc").unwrap(), None).await.unwrap();
        assert_eq!((link.url.as_str(), link.connections), ("https://pixeldrain.com/api/file/abc?download", Some(1)));
        assert!(!Pixeldrain.takes(&Url::parse("https://pixeldrain.com/about").unwrap()));
    }
}
