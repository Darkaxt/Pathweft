//! OneDrive: public files and folders. After JDownloader's hoster/OneDriveLiveCom.java and decrypter/OneDriveLiveComCrawler.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 4] = ["onedrive.live.com", "skydrive.live.com", "1drv.ms", "sdrv.ms"];
const API: &str = "https://api.onedrive.com/v1.0";

/// Of 100 entries each; no folder seen comes near.
const MAX_PAGES: usize = 500;

pub struct OneDrive;

fn ids(url: &Url) -> Option<(String, String, Option<String>)> {
    let cid = query(url, "cid")?;
    let resid = query(url, "resid").or_else(|| query(url, "id"))?;
    let authkey = query(url, "authkey");
    Some((cid.to_ascii_lowercase(), resid, authkey))
}

fn item_page(cid: &str, id: &str, authkey: Option<&str>) -> String {
    let mut u = Url::parse("https://onedrive.live.com/").expect("valid");
    {
        let mut q = u.query_pairs_mut();
        q.append_pair("cid", cid);
        q.append_pair("resid", id);
        if let Some(a) = authkey {
            q.append_pair("authkey", a);
        }
    }
    u.to_string()
}

#[async_trait]
impl Host for OneDrive {
    fn id(&self) -> &'static str {
        "onedrive"
    }
    fn name(&self) -> &'static str {
        "OneDrive"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && url.path().len() > 1 || (on(url, &["onedrive.live.com"]) && ids(url).is_some())
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let (cid, resid, authkey) = match ids(url) {
            Some(x) => x,
            None => {
                let r = web.send(Req::get(url.as_str()).headers_only()).await?;
                if r.gone() {
                    return Err(Refusal::Gone);
                }
                let final_url = Url::parse(&r.url).map_err(|_| Refusal::Gone)?;
                ids(&final_url).ok_or(Refusal::Gone)?
            }
        };
        let mut meta_url = Url::parse(&format!("{API}/drives/{cid}/items/{resid}")).map_err(|_| Refusal::Gone)?;
        {
            let mut q = meta_url.query_pairs_mut();
            q.append_pair("ump", "1");
            if let Some(a) = &authkey {
                q.append_pair("authKey", a);
            }
        }
        let resp = web.send(Req::get(meta_url.to_string()).header("Origin", "https://onedrive.live.com").header("Referer", "https://onedrive.live.com/")).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if v["error"].is_object() {
            return Err(Refusal::Gone);
        }
        if !v["folder"].is_object() {
            return Ok(Listing::file(item_page(&cid, &resid, authkey.as_deref()), v["name"].as_str().map(str::to_string), v["size"].as_u64()));
        }
        let mut out = Listing { package: v["name"].as_str().map(str::to_string), ..Default::default() };
        let mut next_u = Url::parse(&format!("{API}/drives/{cid}/items/{resid}/children")).map_err(|_| Refusal::Gone)?;
        {
            let mut q = next_u.query_pairs_mut();
            q.append_pair("$top", "100");
            q.append_pair("ump", "1");
            if let Some(a) = &authkey {
                q.append_pair("authKey", a);
            }
        }
        let mut next = Some(next_u.to_string());
        for _ in 0..MAX_PAGES {
            let Some(u) = next.take() else { break };
            let page = web.send(Req::get(u).header("Origin", "https://onedrive.live.com").header("Referer", "https://onedrive.live.com/")).await?.json()?;
            for item in page["value"].as_array().into_iter().flatten() {
                let Some(iid) = item["id"].as_str() else { continue };
                let p = item_page(&cid, iid, authkey.as_deref());
                if item["file"].is_object() {
                    out.files.push(HostFile { page: p, name: item["name"].as_str().map(str::to_string), size: item["size"].as_u64(), ..Default::default() });
                } else if item["folder"].is_object() {
                    out.folders.push((p, item["name"].as_str().unwrap_or(iid).to_string()));
                }
            }
            next = page["@odata.nextLink"].as_str().map(str::to_string);
        }
        if next.is_some() {
            out.notes.push(format!("Only the first {} files of this folder are listed.", out.files.len()));
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let (cid, resid, authkey) = ids(page).ok_or(Refusal::Gone)?;
        let mut u = Url::parse(&format!("{API}/drives/{cid}/items/{resid}")).map_err(|_| Refusal::Gone)?;
        {
            let mut q = u.query_pairs_mut();
            if let Some(a) = &authkey {
                q.append_pair("authkey", a);
            }
            q.append_pair("select", "id,@content.downloadUrl");
        }
        let resp = web.send(Req::get(u.to_string()).header("Origin", "https://onedrive.live.com").header("Referer", "https://onedrive.live.com/")).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        let dl = v["@content.downloadUrl"].as_str().ok_or("OneDrive did not give a download link")?;
        Ok(Direct { url: dl.to_string(), headers: vec![("Accept-Encoding".into(), "identity".into())], ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_file_folder_and_direct() {
        let web = Pages::new([
            ("https://api.onedrive.com/v1.0/drives/c1/items/r1?ump=1&authKey=k1", 200, r#"{"id":"r1","name":"a.zip","size":77,"file":{}}"#),
            ("https://api.onedrive.com/v1.0/drives/c1/items/gone?ump=1", 404, r#"{"error":{"code":"itemNotFound"}}"#),
            ("https://api.onedrive.com/v1.0/drives/c1/items/d1?ump=1", 200, r#"{"id":"d1","name":"Dir","folder":{}}"#),
            (
                "https://api.onedrive.com/v1.0/drives/c1/items/d1/children?%24top=100&ump=1",
                200,
                r#"{"value":[{"id":"f1","name":"x.bin","size":9,"file":{}},{"id":"s1","name":"Sub","folder":{}}]}"#,
            ),
            ("https://api.onedrive.com/v1.0/drives/c1/items/r1?authkey=k1&select=id%2C%40content.downloadUrl", 200, r#"{"id":"r1","@content.downloadUrl":"https://dl.onedrive.com/file"}"#),
        ]);
        let list = async |a: &str| OneDrive.list(&web, &Url::parse(a).unwrap(), None).await;
        assert_eq!(list("https://onedrive.live.com/?cid=C1&resid=r1&authkey=k1").await.unwrap(), Listing::file("https://onedrive.live.com/?cid=c1&resid=r1&authkey=k1", Some("a.zip".into()), Some(77)));
        assert_eq!(list("https://onedrive.live.com/?cid=c1&resid=gone").await, Err(Refusal::Gone));
        let dir = list("https://onedrive.live.com/?cid=c1&resid=d1").await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Dir"), 1, 1));
        let dl = OneDrive.direct(&web, &Url::parse("https://onedrive.live.com/?cid=c1&resid=r1&authkey=k1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.onedrive.com/file");
    }
}
