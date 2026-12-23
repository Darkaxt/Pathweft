//! Yandex Disk: public files and folders. After JDownloader's hoster/DiskYandexNet.java and decrypter/DiskYandexNetFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 4] = ["disk.yandex.net", "disk.yandex.com", "disk.yandex.ru", "yadi.sk"];
const API: &str = "https://cloud-api.yandex.net/v1/disk/public/resources";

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
        let mut api = Url::parse(API).expect("valid");
        {
            let mut q = api.query_pairs_mut();
            q.append_pair("public_key", &base);
            q.append_pair("limit", "500");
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
        if v["type"].as_str() == Some("file") {
            let page = match sub {
                Some(p) => with_path(&base, &p),
                None => base,
            };
            return Ok(Listing::file(page, v["name"].as_str().map(str::to_string), v["size"].as_u64()));
        }
        let mut out = Listing { package: v["name"].as_str().map(str::to_string), ..Default::default() };
        for item in v["_embedded"]["items"].as_array().into_iter().flatten() {
            let Some(p) = item["path"].as_str() else { continue };
            match item["type"].as_str() {
                Some("file") => {
                    if out.files.len() >= 500 {
                        break;
                    }
                    out.files.push(HostFile { page: with_path(&base, p), name: item["name"].as_str().map(str::to_string), size: item["size"].as_u64(), ..Default::default() });
                }
                Some("dir") => out.folders.push((with_path(&base, p), item["name"].as_str().unwrap_or(p).to_string())),
                _ => {}
            }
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
}
