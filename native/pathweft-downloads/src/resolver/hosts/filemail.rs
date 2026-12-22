//! Filemail: transfers and files. After JDownloader's hoster/FilemailCom.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts, query};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 2] = ["filemail.com", "fil.email"];

pub struct Filemail;

fn transfer_id(url: &Url) -> Option<String> {
    if let Some(id) = query(url, "t") {
        return Some(id);
    }
    match parts(url)[..] {
        ["d", id, ..] if !id.is_empty() => Some(id.to_string()),
        _ => None,
    }
}

#[async_trait]
impl Host for Filemail {
    fn id(&self) -> &'static str {
        "filemail"
    }
    fn name(&self) -> &'static str {
        "Filemail"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && transfer_id(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let id = transfer_id(url).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("https://www.filemail.com/api/transfer/get?filesLimit=100&skipreg=false&transferid={id}"))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        let files = v["files"].as_array().ok_or(Refusal::Gone)?;
        if files.is_empty() {
            return Err(Refusal::Gone);
        }
        let mut out = Listing { package: v["subject"].as_str().filter(|s| !s.is_empty()).map(str::to_string), ..Default::default() };
        for (idx, f) in files.iter().take(500).enumerate() {
            let fid = f["fileid"].as_str().map(str::to_string).unwrap_or_else(|| idx.to_string());
            out.files.push(HostFile {
                page: format!("https://www.filemail.com/d/{id}?file={fid}"),
                name: f["filename"].as_str().map(str::to_string),
                size: f["size"].as_u64(),
                ..Default::default()
            });
        }
        if out.files.len() == 1 {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let id = transfer_id(page).ok_or(Refusal::Gone)?;
        let target = query(page, "file");
        let resp = web.send(Req::get(format!("https://www.filemail.com/api/transfer/get?filesLimit=100&skipreg=false&transferid={id}"))).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        let files = v["files"].as_array().ok_or(Refusal::Gone)?;
        let entry = match target.as_deref() {
            Some(fid) => files.iter().enumerate().find(|(i, f)| f["fileid"].as_str() == Some(fid) || i.to_string() == fid).map(|(_, f)| f),
            None => files.first(),
        }
        .ok_or(Refusal::Gone)?;
        let dl = entry["downloadurl"].as_str().ok_or("Filemail did not give a download link")?;
        Ok(Direct { url: dl.to_string(), name: entry["filename"].as_str().map(str::to_string), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_transfer_and_direct() {
        let web = Pages::new([
            (
                "https://www.filemail.com/api/transfer/get?filesLimit=100&skipreg=false&transferid=t1",
                200,
                r#"{"subject":"Clips","files":[{"fileid":"f1","filename":"a.mp4","size":100,"downloadurl":"https://dl.filemail.com/a.mp4"}]}"#,
            ),
            ("https://www.filemail.com/api/transfer/get?filesLimit=100&skipreg=false&transferid=gone", 404, ""),
        ]);
        assert_eq!(Filemail.list(&web, &Url::parse("https://www.filemail.com/d/t1").unwrap(), None).await.unwrap(), Listing::file("https://www.filemail.com/d/t1?file=f1", Some("a.mp4".into()), Some(100)));
        assert_eq!(Filemail.list(&web, &Url::parse("https://www.filemail.com/d/gone").unwrap(), None).await, Err(Refusal::Gone));
        let dl = Filemail.direct(&web, &Url::parse("https://www.filemail.com/d/t1?file=f1").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://dl.filemail.com/a.mp4");
    }
}
