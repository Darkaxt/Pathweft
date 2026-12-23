//! Mail.ru Cloud: public files and folders. After JDownloader's hoster/CloudMailRu.java and decrypter/CloudMailRuDecrypter.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use url::Url;

const DOMAINS: [&str; 1] = ["cloud.mail.ru"];
const API: &str = "https://cloud.mail.ru/api/v2";

pub struct MailRu;

fn weblink(url: &Url) -> Option<String> {
    let p = parts(url);
    if p.len() >= 3 && p[0] == "public" {
        Some(p[1..].join("/"))
    } else {
        None
    }
}

#[async_trait]
impl Host for MailRu {
    fn id(&self) -> &'static str {
        "mailru"
    }
    fn name(&self) -> &'static str {
        "Mail.ru Cloud"
    }

    fn takes(&self, url: &Url) -> bool {
        on(url, &DOMAINS) && weblink(url).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let wl = weblink(url).ok_or(Refusal::Gone)?;
        let mut api = Url::parse(&format!("{API}/folder")).expect("valid");
        api.query_pairs_mut().append_pair("weblink", &wl).append_pair("offset", "0").append_pair("limit", "500").append_pair("api", "2");
        let resp = web.send(Req::get(api.to_string())).await?;
        if resp.gone() {
            return Err(Refusal::Gone);
        }
        let v = resp.json()?;
        if matches!(v["status"].as_u64(), Some(400 | 404)) {
            return Err(Refusal::Gone);
        }
        let body = &v["body"];
        let mut out = Listing { package: body["name"].as_str().map(str::to_string), ..Default::default() };
        for item in body["list"].as_array().into_iter().flatten() {
            let Some(iwl) = item["weblink"].as_str() else { continue };
            let page = format!("https://cloud.mail.ru/public/{iwl}");
            match item["kind"].as_str() {
                Some("file") => {
                    if out.files.len() >= 500 {
                        break;
                    }
                    out.files.push(HostFile { page, name: item["name"].as_str().map(str::to_string), size: item["size"].as_u64(), ..Default::default() });
                }
                Some("folder") => out.folders.push((page, item["name"].as_str().unwrap_or(iwl).to_string())),
                _ => {}
            }
        }
        if out.files.len() == 1 && out.folders.is_empty() {
            out.package = None;
        }
        Ok(out)
    }

    async fn direct(&self, web: &dyn Web, page: &Url, _password: Option<&str>) -> Result<Direct, Refusal> {
        let wl = weblink(page).ok_or(Refusal::Gone)?;
        let resp = web.send(Req::get(format!("{API}/dispatcher?api=2"))).await?;
        let v = resp.json()?;
        let base = v["body"]["weblink_get"][0]["url"].as_str().ok_or("Mail.ru Cloud did not give a download server")?;
        Ok(Direct { url: format!("{}/{wl}", base.trim_end_matches('/')), ..Default::default() })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::resolver::tests::Pages;

    #[tokio::test]
    async fn lists_folder_and_resolves_direct() {
        let web = Pages::new([
            (
                "https://cloud.mail.ru/api/v2/folder?weblink=a1%2Fb2&offset=0&limit=500&api=2",
                200,
                r#"{"status":200,"body":{"name":"Pack","list":[{"kind":"file","weblink":"a1/b2/x.zip","name":"x.zip","size":15},{"kind":"folder","weblink":"a1/b2/sub","name":"sub"}]}}"#,
            ),
            ("https://cloud.mail.ru/api/v2/folder?weblink=g1%2Fg2&offset=0&limit=500&api=2", 200, r#"{"status":400}"#),
            ("https://cloud.mail.ru/api/v2/dispatcher?api=2", 200, r#"{"body":{"weblink_get":[{"url":"https://cloclo.datacloudmail.ru/weblink/get"}]}}"#),
        ]);
        let dir = MailRu.list(&web, &Url::parse("https://cloud.mail.ru/public/a1/b2").unwrap(), None).await.unwrap();
        assert_eq!((dir.package.as_deref(), dir.files.len(), dir.folders.len()), (Some("Pack"), 1, 1));
        assert_eq!(MailRu.list(&web, &Url::parse("https://cloud.mail.ru/public/g1/g2").unwrap(), None).await, Err(Refusal::Gone));
        let dl = MailRu.direct(&web, &Url::parse("https://cloud.mail.ru/public/a1/b2/x.zip").unwrap(), None).await.unwrap();
        assert_eq!(dl.url, "https://cloclo.datacloudmail.ru/weblink/get/a1/b2/x.zip");
    }
}
