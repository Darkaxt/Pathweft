//! Yandex Disk: public files and folders. After JDownloader's hoster/DiskYandexNet.java and decrypter/DiskYandexNetFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use std::collections::HashSet;
use url::Url;

const DOMAINS: [&str; 4] = ["disk.yandex.net", "disk.yandex.com", "disk.yandex.ru", "yadi.sk"];
const API: &str = "https://cloud-api.yandex.net/v1/disk/public/resources";
const PAGE: usize = 500;
const MAX_PAGES: usize = 500;

pub struct YandexDisk;

fn public_base(url: &Url) -> String {
    let mut u = url.clone();
    u.set_query(None);
    u.set_fragment(None);
    u.to_string()
}

fn with_path(base: &str, path: &str) -> String {
    let mut u = Url::parse(base).expect("valid");
    u.query_pairs_mut().append_pair("path", path);
    u.to_string()
}

#[async_trait]
impl Host for YandexDisk {
    fn id(&self) -> &'static str {
        "yandexdisk"
    }
    fn name(&self) -> &'static str {
        "Yandex Disk"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && matches!(parts(url)[..], ["d" | "i" | "public", ..])
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let base = public_base(url);
        let sub = query(url, "path");
        let mut out = Listing::default();
        let mut seen = HashSet::new();
        let mut offset = 0usize;
        let mut cut = false;
        for page in 0..MAX_PAGES {
            let mut api = Url::parse(API).expect("valid");
            {
                let mut q = api.query_pairs_mut();
                q.append_pair("public_key", &base);
                q.append_pair("limit", &PAGE.to_string());
                if offset > 0 {
                    q.append_pair("offset", &offset.to_string());
                }
                if let Some(p) = &sub {
                    q.append_pair("path", p);
                }
            }
            let resp = web.send(Req::get(api.to_string())).await?;
            if resp.gone() {
                return Err(Refusal::Gone);
            }
            let v = resp.json()?;
            if v["error"].is_string() {
                return Err(Refusal::Gone);
            }
            if page == 0 {
                if v["type"].as_str() == Some("file") {
                    let link = match sub {
                        Some(p) => with_path(&base, &p),
                        None => base,
                    };
                    return Ok(Listing::file(link, v["name"].as_str().map(str::to_string), v["size"].as_u64()));
                }
                out.package = v["name"].as_str().map(str::to_string);
            }
            let items = v["_embedded"]["items"].as_array().map(Vec::as_slice).unwrap_or(&[]);
            let mut added = 0usize;
            for item in items {
                let Some(p) = item["path"].as_str() else { continue };
                if !seen.insert(p.to_string()) {
                    continue;
                }
                match item["type"].as_str() {
                    Some("file") => {
                        out.files.push(HostFile { page: with_path(&base, p), name: item["name"].as_str().map(str::to_string), size: item["size"].as_u64(), ..Default::default() });
                        added += 1;
                    }
                    Some("dir") => {
                        out.folders.push((with_path(&base, p), item["name"].as_str().unwrap_or(p).to_string()));
                        added += 1;
                    }
                    _ => {}
                }
            }
            if added == 0 {
                break;
            }
            offset += items.len();
            let total = v["_embedded"]["total"].as_u64().map(|n| n as usize);
            let more = match total {
                Some(t) => offset < t,
                None => items.len() >= PAGE,
            };
            if !more {
                break;
            }
            if page + 1 == MAX_PAGES {
                cut = true;
            }
        }
        if cut {
            out.notes.push(format!("Only the first {} files of this folder are listed.", out.files.len()));
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let base = public_base(page);
        let sub = query(page, "path");
        let mut api = Url::parse(&format!("{API}/download")).expect("valid");
        {
            let mut q = api.query_pairs_mut();
            q.append_pair("public_key", &base);
            if let Some(p) = &sub {
                q.append_pair("path", p);
            }
        }
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        let href = v["href"].as_str().ok_or("Yandex Disk did not give a download link")?;
        Ok(Direct { url: href.to_string(), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_and_direct() {
        let web = Pages::new([
            (
                "https://cloud-api.yandex.net/v1/disk/public/resources?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fk1&limit=500",
                200,
                r#"{"type":"dir","name":"Docs","_embedded":{"items":[{"type":"file","path":"/a.pdf","name":"a.pdf","size":12},{"type":"dir","path":"/sub","name":"sub"}]}}"#,
            ),
            ("https://cloud-api.yandex.net/v1/disk/public/resources?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fgone&limit=500", 404, ""),
            (
                "https://cloud-api.yandex.net/v1/disk/public/resources/download?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fk1&path=%2Fa.pdf",
                200,
                r#"{"href":"https://downloader.disk.yandex.ru/disk/a.pdf"}"#,
            ),
        ]);
        let dir = YandexDisk.list(&web, &Url::parse("https://disk.yandex.com/d/k1").unwrap(), None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Docs"), 1, 1));
        assert_eq!(YandexDisk.list(&web, &Url::parse("https://disk.yandex.com/d/gone").unwrap(), None).await, Err(Refusal::Gone));
        let dl = YandexDisk.direct(&web, &Url::parse("https://disk.yandex.com/d/k1?path=%2Fa.pdf").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://downloader.disk.yandex.ru/disk/a.pdf");
    }

    #[tokio::test]
    async fn pages_past_500_and_notes_bound() {
        let p1: Vec<String> = (1..=500).map(|i| format!(r#"{{"type":"file","path":"/f{i}.bin","name":"f{i}.bin","size":{i}}}"#)).collect();
        let b1 = format!(r#"{{"type":"dir","name":"Big","_embedded":{{"total":501,"items":[{}]}}}}"#, p1.join(","));
        let b2 = r#"{"type":"dir","name":"Big","_embedded":{"total":501,"items":[{"type":"file","path":"/f501.bin","name":"f501.bin","size":501}]}}"#;
        let small = r#"{"type":"dir","name":"Small","_embedded":{"total":2,"items":[{"type":"file","path":"/a.bin","name":"a.bin","size":1},{"type":"dir","path":"/sub","name":"sub"}]}}"#;
        let web = Pages::new([
            ("https://cloud-api.yandex.net/v1/disk/public/resources?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fbig&limit=500", 200, b1.as_str()),
            ("https://cloud-api.yandex.net/v1/disk/public/resources?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fbig&limit=500&offset=500", 200, b2),
            ("https://cloud-api.yandex.net/v1/disk/public/resources?public_key=https%3A%2F%2Fdisk.yandex.com%2Fd%2Fsm&limit=500", 200, small),
        ]);
        let dir = YandexDisk.list(&web, &Url::parse("https://disk.yandex.com/d/big").unwrap(), None).await.unwrap();
        assert_eq!((dir.files.len(), dir.notes.is_empty()), (501, true));
        assert_eq!(dir.files.last().unwrap().name.as_deref(), Some("f501.bin"));
        let sm = YandexDisk.list(&web, &Url::parse("https://disk.yandex.com/d/sm").unwrap(), None).await.unwrap();
        assert_eq!((sm.files.len(), sm.folders.len()), (1, 1));
        assert_eq!(web.sent().iter().filter(|(u, _)| u.contains("disk.yandex.com%2Fd%2Fbig")).count(), 2);
        assert_eq!(web.sent().iter().filter(|(u, _)| u.contains("disk.yandex.com%2Fd%2Fsm")).count(), 1);

        struct Endless;
        #[async_trait]
        impl Web for Endless {
            async fn send(&self, req: Req) -> Result<crate::resolver::web::Resp, String> {
                let u = Url::parse(&req.url).unwrap();
                let off: usize = u.query_pairs().find(|(k, _)| k == "offset").and_then(|(_, v)| v.parse().ok()).unwrap_or(0);
                let body = format!(r#"{{"type":"dir","name":"Huge","_embedded":{{"total":999999,"items":[{{"type":"file","path":"/f{off}.bin","name":"f{off}.bin","size":1}}]}}}}"#);
                Ok(crate::resolver::web::Resp { status: 200, url: req.url, headers: vec![], body: body.into_bytes(), cut: false })
            }
            fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
            fn set_cookie(&self, _: &str, _: &str, _: &str) {}
            fn cookie_header(&self, _: &str) -> Option<String> { None }
            fn user_agent(&self, _: &str) -> String { String::new() }
        }
        let capped = YandexDisk.list(&Endless, &Url::parse("https://disk.yandex.com/d/huge").unwrap(), None).await.unwrap();
        assert_eq!(capped.files.len(), MAX_PAGES);
        assert!(capped.notes.iter().any(|n| n.contains(&format!("Only the first {MAX_PAGES} files"))));
    }
}
