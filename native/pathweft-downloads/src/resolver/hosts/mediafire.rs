//! MediaFire: files and folders. After JDownloader's hoster/MediafireCom.java and decrypter/MediafireComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::text::{base64_any, decode_entities, is_file_answer};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use regex::Regex;
use serde_json::Value;
use std::sync::LazyLock;
use url::Url;

const DOMAINS: [&str; 2] = ["mediafire.com", "mfi.re"];
const API: &str = "https://www.mediafire.com/api/1.5";

pub struct Mediafire;

fn file_id(url: &Url) -> Option<String> {
    if let Some(q) = query(url, "quickkey") {
        return Some(q);
    }
    match parts(url)[..] {
        ["file" | "file_premium" | "download" | "listen" | "watch" | "view", id, ..] if !id.is_empty() => Some(id.to_string()),
        _ => None,
    }
}

fn folder_id(url: &Url) -> Option<String> {
    match parts(url)[..] {
        ["folder", id, ..] if id.len() == 13 && id.chars().all(|c| c.is_ascii_alphanumeric()) => Some(id.to_string()),
        _ => None,
    }
}

fn parse_file(v: &Value) -> HostFile {
    let qk = v["quickkey"].as_str().unwrap_or("");
    let size = v["size"].as_u64().or_else(|| v["size"].as_str().and_then(|s| s.parse().ok()));
    let deleted = v["delete_date"].as_str().is_some_and(|d| d.len() >= 10 && d.as_bytes()[4] == b'-');
    HostFile {
        page: format!("https://www.mediafire.com/file/{qk}"),
        name: v["filename"].as_str().map(str::to_string),
        size,
        size_precision: None, gone: deleted,
        ..Default::default()
    }
}

fn extract_direct(html: &str) -> Option<String> {
    static KNO: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"kNO\s*=\s*"(https?://[^"]+)""#).expect("valid"));
    static BTN: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"href\s*=\s*"(https?://[^"]+)"\s+id\s*=\s*"downloadButton""#).expect("valid"));
    static DIRECT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"https?://download\d+\.mediafire(?:cdn)?\.com/[^"'<>]+"#).expect("valid"));
    static SCRAMBLED: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"data-scrambled-url\s*=\s*"([^"]+)""#).expect("valid"));
    KNO.captures(html)
        .or_else(|| BTN.captures(html))
        .map(|c| decode_entities(&c[1]))
        .or_else(|| DIRECT.find(html).map(|m| decode_entities(m.as_str())))
        .or_else(|| SCRAMBLED.captures(html).and_then(|c| base64_any(&c[1])).and_then(|b| String::from_utf8(b).ok()))
}

#[async_trait]
impl Host for Mediafire {
    fn id(&self) -> &'static str {
        "mediafire"
    }
    fn name(&self) -> &'static str {
        "MediaFire"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && (file_id(url).is_some() || folder_id(url).is_some())
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        if let Some(fid) = file_id(url) {
            let resp = web.send(Req::get(format!("{API}/file/get_info.php?quick_key={fid}&response_format=json"))).await?;
            if resp.gone() {
                return Err(Refusal::Gone);
            }
            let v = resp.json()?;
            let r = &v["response"];
            if r["result"].as_str() != Some("Success") {
                return Err(Refusal::Gone);
            }
            let info = if r["file_info"].is_object() { &r["file_info"] } else { &r["file_infos"][0] };
            if !info.is_object() {
                return Err(Refusal::Gone);
            }
            if info["privacy"].as_str().is_some_and(|p| !p.eq_ignore_ascii_case("public")) {
                return Err(Refusal::Other("MediaFire says this file is private".into()));
            }
            let f = parse_file(info);
            return if f.gone { Err(Refusal::Gone) } else { Ok(Listing { files: vec![f], ..Default::default() }) };
        }
        let key = folder_id(url).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("{API}/folder/get_info.php?folder_key={key}&response_format=json"))).await?;
        let v = resp.json()?;
        let fi = &v["response"]["folder_info"];
        if v["response"]["result"].as_str() != Some("Success") || !fi.is_object() {
            return Err(Refusal::Gone);
        }
        let mut out = Listing { package: fi["name"].as_str().map(str::to_string), ..Default::default() };
        let mut more_files = false;
        for chunk in 1..=20 {
            let r = web.send(Req::get(format!("{API}/folder/get_content.php?folder_key={key}&content_type=files&chunk={chunk}&response_format=json"))).await?.json()?;
            let fc = &r["response"]["folder_content"];
            for f in fc["files"].as_array().into_iter().flatten() {
                out.files.push(parse_file(f));
            }
            if fc["more_chunks"].as_str() != Some("yes") {
                break;
            }
            if chunk == 20 {
                more_files = true;
            }
        }
        if more_files {
            out.notes.push(format!("Only the first {} files of this folder are listed.", out.files.len()));
        }
        let mut more_folders = false;
        for chunk in 1..=10 {
            let r = web.send(Req::get(format!("{API}/folder/get_content.php?folder_key={key}&content_type=folders&chunk={chunk}&response_format=json"))).await?.json()?;
            let fc = &r["response"]["folder_content"];
            for sub in fc["folders"].as_array().into_iter().flatten() {
                if let Some(sk) = sub["folderkey"].as_str() {
                    out.folders.push((format!("https://www.mediafire.com/folder/{sk}"), sub["name"].as_str().unwrap_or(sk).to_string()));
                }
            }
            if fc["more_chunks"].as_str() != Some("yes") {
                break;
            }
            if chunk == 10 {
                more_folders = true;
            }
        }
        if more_folders {
            out.notes.push(format!("Only the first {} folders of this folder are listed.", out.folders.len()));
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let fid = file_id(page).ok_or(Refusal::Gone)?;
        let mut resp = web.send(Req::get(format!("https://www.mediafire.com/file/{fid}")).headers_only()).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        if is_file_answer(&resp) {
            return Ok(Direct { url: resp.url, connections: Some(15), ..Default::default() });
        }
        let mut html = resp.text();
        if html.contains("name=\"form_captcha\"") || html.contains("g-recaptcha-response") {
            return Err(Refusal::Other("MediaFire asks for a CAPTCHA for this file".into()));
        }
        if html.contains("aria-labelledby=\"passwordmsg\"") || html.contains("class=\"passwordPrompt\"") {
            let pw = password.ok_or(Refusal::Password)?;
            resp = web.send(Req::post(resp.url, Body::Form(vec![("downloadp".into(), pw.into())])).no_follow()).await?;
            if let Some(loc) = resp.header("location") {
                return Ok(Direct { url: loc.to_string(), connections: Some(15), ..Default::default() });
            }
            html = resp.text();
            if html.contains("aria-labelledby=\"passwordmsg\"") || html.contains("class=\"passwordPrompt\"") {
                return Err(Refusal::Password);
            }
        }
        let url = extract_direct(&html).ok_or("MediaFire did not give a download link")?;
        Ok(Direct { url, connections: Some(15), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_files_folders_and_resolves_direct() {
        let web = Pages::new([
            (
                "https://www.mediafire.com/api/1.5/file/get_info.php?quick_key=abc123&response_format=json",
                200,
                r#"{"response":{"result":"Success","file_info":{"quickkey":"abc123","filename":"demo.zip","size":"42","privacy":"public"}}}"#,
            ),
            ("https://www.mediafire.com/api/1.5/file/get_info.php?quick_key=gone99&response_format=json", 200, r#"{"response":{"result":"Error"}}"#),
            (
                "https://www.mediafire.com/api/1.5/folder/get_info.php?folder_key=1234567890abc&response_format=json",
                200,
                r#"{"response":{"result":"Success","folder_info":{"name":"Dir","file_count":"1","folder_count":"1"}}}"#,
            ),
            (
                "https://www.mediafire.com/api/1.5/folder/get_content.php?folder_key=1234567890abc&content_type=files&chunk=1&response_format=json",
                200,
                r#"{"response":{"folder_content":{"more_chunks":"no","files":[{"quickkey":"f1","filename":"one.bin","size":"5"}]}}}"#,
            ),
            (
                "https://www.mediafire.com/api/1.5/folder/get_content.php?folder_key=1234567890abc&content_type=folders&chunk=1&response_format=json",
                200,
                r#"{"response":{"folder_content":{"more_chunks":"no","folders":[{"folderkey":"abcdefghijklm","name":"Sub"}]}}}"#,
            ),
            ("https://www.mediafire.com/file/abc123", 200, r#"<a href="https://download99.mediafire.com/xyz/abc123/demo.zip" id="downloadButton">Download</a>"#),
            ("https://www.mediafire.com/file/pw1", 200, r#"<form class="passwordPrompt"><input name="downloadp"></form>"#),
        ])
        .with_header("https://www.mediafire.com/file/pw1", "content-type", "text/html");
        let list = async |a: &str| Mediafire.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://www.mediafire.com/file/abc123/demo.zip").await.unwrap(), Listing::file("https://www.mediafire.com/file/abc123", Some("demo.zip".into()), Some(42)));
        assert_eq!(list("https://www.mediafire.com/file/gone99").await, Err(Refusal::Gone));
        let dir = list("https://www.mediafire.com/folder/1234567890abc").await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Dir"), 1, 1));
        let dl = Mediafire.direct(&web, &Url::parse("https://www.mediafire.com/file/abc123").unwrap(), None).await.unwrap();
        assert_eq!((dl.url.as_str(), dl.connections), ("https://download99.mediafire.com/xyz/abc123/demo.zip", Some(15)));
        assert_eq!(Mediafire.direct(&web, &Url::parse("https://www.mediafire.com/file/pw1").unwrap(), None).await, Err(Refusal::Password));
    }

    #[tokio::test]
    async fn lists_more_than_500_files() {
        let files: Vec<String> = (1..=501).map(|i| format!(r#"{{"quickkey":"qk{i}","filename":"f{i}.bin","size":"{i}"}}"#)).collect();
        let chunk = format!(r#"{{"response":{{"folder_content":{{"more_chunks":"no","files":[{}]}}}}}}"#, files.join(","));
        let web = Pages::new([
            ("https://www.mediafire.com/api/1.5/folder/get_info.php?folder_key=big1234567890&response_format=json", 200, r#"{"response":{"result":"Success","folder_info":{"name":"Big"}}}"#),
            ("https://www.mediafire.com/api/1.5/folder/get_content.php?folder_key=big1234567890&content_type=files&chunk=1&response_format=json", 200, chunk.as_str()),
            ("https://www.mediafire.com/api/1.5/folder/get_content.php?folder_key=big1234567890&content_type=folders&chunk=1&response_format=json", 200, r#"{"response":{"folder_content":{"more_chunks":"no","folders":[]}}}"#),
        ]);
        let dir = Mediafire.list(&web, &Url::parse("https://www.mediafire.com/folder/big1234567890").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 501);
        let last = dir.files.last().unwrap();
        assert_eq!((last.page.as_str(), last.name.as_deref()), ("https://www.mediafire.com/file/qk501", Some("f501.bin")));
        assert!(dir.notes.is_empty());
    }
}
