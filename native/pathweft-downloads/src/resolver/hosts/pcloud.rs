//! pCloud: public files and folders. After JDownloader's hoster/PCloudCom.java and decrypter/PCloudComFolder.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use serde_json::Value;
use url::Url;

const DOMAINS: [&str; 2] = ["pcloud.com", "pcloud.link"];

pub struct PCloud;

fn api_base(url: &Url) -> &'static str {
    if url.host_str().is_some_and(|h| h.starts_with("e.")) { "https://eapi.pcloud.com" } else { "https://api.pcloud.com" }
}

fn check_result(v: &Value) -> Result<(), Refusal> {
    match v["result"].as_u64() {
        Some(0) | None => Ok(()),
        Some(1125 | 2258) => Err(Refusal::Password),
        Some(2009 | 7002) => Err(Refusal::Gone),
        _ => Err(Refusal::Other("pCloud refused this link".into())),
    }
}

fn collect(contents: &[Value], base_url: &str, folder: &[String], out: &mut Listing) {
    for item in contents {
        if item["isfolder"].as_bool() == Some(true) {
            if let Some(sub) = item["contents"].as_array() {
                let mut next = folder.to_vec();
                if let Some(n) = item["name"].as_str() {
                    next.push(n.to_string());
                }
                collect(sub, base_url, &next, out);
            }
        } else if let Some(fid) = item["fileid"].as_u64() {
            out.files.push(HostFile {
                page: format!("{base_url}&fileid={fid}"),
                name: item["name"].as_str().map(str::to_string),
                size: item["size"].as_u64(),
                folder: folder.to_vec(),
                size_precision: None, gone: false, key: None,
            });
        }
    }
}

#[async_trait]
impl Host for PCloud {
    fn id(&self) -> &'static str {
        "pcloud"
    }
    fn name(&self) -> &'static str {
        "pCloud"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && query(url, "code").is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let code = query(url, "code").ok_or(Refusal::Gone)?;
        let api = api_base(url);
        let mut req_url = Url::parse(&format!("{api}/showpublink")).expect("valid");
        {
            let mut q = req_url.query_pairs_mut();
            q.append_pair("code", &code);
            if let Some(pw) = password {
                q.append_pair("linkpassword", pw);
            }
        }
        let resp = web.send(Req::get(req_url.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        check_result(&v)?;
        let meta = &v["metadata"];
        let host = url.host_str().unwrap_or("u.pcloud.link");
        let base_page = format!("https://{host}/publink/show?code={code}");
        if meta["isfolder"].as_bool() != Some(true) {
            return Ok(Listing::file(base_page, meta["name"].as_str().map(str::to_string), meta["size"].as_u64()));
        }
        let mut out = Listing { package: meta["name"].as_str().map(str::to_string), ..Default::default() };
        if let Some(contents) = meta["contents"].as_array() {
            collect(contents, &base_page, &[], &mut out);
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        let code = query(page, "code").ok_or(Refusal::Gone)?;
        let api = api_base(page);
        let mut req_url = Url::parse(&format!("{api}/getpublinkdownload")).expect("valid");
        {
            let mut q = req_url.query_pairs_mut();
            q.append_pair("code", &code);
            if let Some(fid) = query(page, "fileid") {
                q.append_pair("fileid", &fid);
            }
            if let Some(pw) = password {
                q.append_pair("linkpassword", pw);
            }
        }
        let resp = web.send(Req::get(req_url.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        check_result(&v)?;
        let host = v["hosts"][0].as_str().ok_or("pCloud did not give a download server")?;
        let path = v["path"].as_str().ok_or("pCloud did not give a download path")?;
        Ok(Direct { url: format!("https://{host}{path}"), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_password_and_direct() {
        let web = Pages::new([
            ("https://api.pcloud.com/showpublink?code=c1", 200, r#"{"result":0,"metadata":{"isfolder":false,"name":"a.zip","size":10}}"#),
            ("https://api.pcloud.com/showpublink?code=gone", 200, r#"{"result":7002}"#),
            ("https://api.pcloud.com/showpublink?code=pw1", 200, r#"{"result":2258}"#),
            ("https://api.pcloud.com/showpublink?code=dir1", 200, r#"{"result":0,"metadata":{"isfolder":true,"name":"Dir","contents":[{"isfolder":false,"fileid":9,"name":"b.bin","size":5}]}}"#),
            ("https://api.pcloud.com/getpublinkdownload?code=dir1&fileid=9", 200, r#"{"result":0,"hosts":["dl.pcloud.com"],"path":"/dl/b.bin"}"#),
        ]);
        let list = async |a: &str| PCloud.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://u.pcloud.link/publink/show?code=c1").await.unwrap(), Listing::file("https://u.pcloud.link/publink/show?code=c1", Some("a.zip".into()), Some(10)));
        assert_eq!(list("https://u.pcloud.link/publink/show?code=gone").await, Err(Refusal::Gone));
        assert_eq!(list("https://u.pcloud.link/publink/show?code=pw1").await, Err(Refusal::Password));
        let dir = list("https://u.pcloud.link/publink/show?code=dir1").await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len()), (Some("Dir"), 1));
        let dl = PCloud.direct(&web, &Url::parse("https://u.pcloud.link/publink/show?code=dir1&fileid=9").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.pcloud.com/dl/b.bin");
    }

    #[tokio::test]
    async fn lists_more_than_500_files_including_nested() {
        let mut items: Vec<String> = (1..=500).map(|i| format!(r#"{{"isfolder":false,"fileid":{i},"name":"f{i}.bin","size":{i}}}"#)).collect();
        items.push(r#"{"isfolder":true,"name":"Sub","contents":[{"isfolder":false,"fileid":501,"name":"last.bin","size":501}]}"#.into());
        let body = format!(r#"{{"result":0,"metadata":{{"isfolder":true,"name":"Big","contents":[{}]}}}}"#, items.join(","));
        let web = Pages::new([("https://api.pcloud.com/showpublink?code=big", 200, body.as_str())]);
        let dir = PCloud.list(&web, &Url::parse("https://u.pcloud.link/publink/show?code=big").unwrap(), None).await.unwrap();
        assert_eq!(dir.files.len(), 501);
        let last = dir.files.last().unwrap();
        assert_eq!((last.page.as_str(), last.name.as_deref(), last.folder.as_slice()), ("https://u.pcloud.link/publink/show?code=big&fileid=501", Some("last.bin"), &["Sub".to_string()][..]));
    }
}
