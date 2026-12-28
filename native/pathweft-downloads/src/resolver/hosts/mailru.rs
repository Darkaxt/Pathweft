//! Mail.ru Cloud: public files and folders. After JDownloader's hoster/CloudMailRu.java and decrypter/CloudMailRuDecrypter.java.

use super::{Direct, Host, HostFile, Listing, Refusal, on, parts};
use crate::resolver::web::{Req, Web};
use async_trait::async_trait;
use std::collections::HashSet;
use url::Url;

const DOMAINS: [&str; 1] = ["cloud.mail.ru"];
const API: &str = "https://cloud.mail.ru/api/v2";
const PAGE: usize = 500;
const MAX_PAGES: usize = 500;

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
        let mut out = Listing::default();
        let mut seen = HashSet::new();
        let mut offset = 0usize;
        let mut cut = false;
        for page in 0..MAX_PAGES {
            let mut api = Url::parse(&format!("{API}/folder")).expect("valid");
            api.query_pairs_mut().append_pair("weblink", &wl).append_pair("offset", &offset.to_string()).append_pair("limit", &PAGE.to_string()).append_pair("api", "2");
            let resp = web.send(Req::get(api.to_string())).await?;
            if resp.gone() {
                return Err(Refusal::Gone);
            }
            let v = resp.json()?;
            if matches!(v["status"].as_u64(), Some(400 | 404)) {
                return Err(Refusal::Gone);
            }
            let body = &v["body"];
            if page == 0 {
                out.package = body["name"].as_str().map(str::to_string);
            }
            let items = body["list"].as_array().map(Vec::as_slice).unwrap_or(&[]);
            let mut added = 0usize;
            for item in items {
                let Some(iwl) = item["weblink"].as_str() else { continue };
                if !seen.insert(iwl.to_string()) {
                    continue;
                }
                let link = format!("https://cloud.mail.ru/public/{iwl}");
                match item["kind"].as_str() {
                    Some("file") => {
                        out.files.push(HostFile { page: link, name: item["name"].as_str().map(str::to_string), size: item["size"].as_u64(), ..Default::default() });
                        added += 1;
                    }
                    Some("folder") => {
                        out.folders.push((link, item["name"].as_str().unwrap_or(iwl).to_string()));
                        added += 1;
                    }
                    _ => {}
                }
            }
            if added == 0 {
                break;
            }
            offset += items.len();
            let total = body["count"]["files"].as_u64().zip(body["count"]["folders"].as_u64()).map(|(f, d)| (f + d) as usize);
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
        if out.files.len() == 1 && out.folders.is_empty() && out.notes.is_empty() {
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

    #[tokio::test]
    async fn pages_past_500_and_notes_bound() {
        let p1: Vec<String> = (1..=500).map(|i| format!(r#"{{"kind":"file","weblink":"big/f{i}","name":"f{i}.bin","size":{i}}}"#)).collect();
        let b1 = format!(r#"{{"status":200,"body":{{"name":"Big","count":{{"files":501,"folders":0}},"list":[{}]}}}}"#, p1.join(","));
        let b2 = r#"{"status":200,"body":{"name":"Big","count":{"files":501,"folders":0},"list":[{"kind":"file","weblink":"big/f501","name":"f501.bin","size":501}]}}"#;
        let small = r#"{"status":200,"body":{"name":"Small","count":{"files":1,"folders":0},"list":[{"kind":"file","weblink":"sm/only","name":"only.bin","size":1}]}}"#;
        let web = Pages::new([
            ("https://cloud.mail.ru/api/v2/folder?weblink=big%2F1&offset=0&limit=500&api=2", 200, b1.as_str()),
            ("https://cloud.mail.ru/api/v2/folder?weblink=big%2F1&offset=500&limit=500&api=2", 200, b2),
            ("https://cloud.mail.ru/api/v2/folder?weblink=sm%2F1&offset=0&limit=500&api=2", 200, small),
        ]);
        let dir = MailRu.list(&web, &Url::parse("https://cloud.mail.ru/public/big/1").unwrap(), None).await.unwrap();
        assert_eq!((dir.files.len(), dir.notes.is_empty()), (501, true));
        assert_eq!(dir.files.last().unwrap().name.as_deref(), Some("f501.bin"));
        let one = MailRu.list(&web, &Url::parse("https://cloud.mail.ru/public/sm/1").unwrap(), None).await.unwrap();
        assert_eq!((one.package, one.files.len()), (None, 1));
        assert_eq!(web.sent().iter().filter(|(u, _)| u.contains("weblink=big%2F1")).count(), 2);
        assert_eq!(web.sent().iter().filter(|(u, _)| u.contains("weblink=sm%2F1")).count(), 1);

        struct Endless;
        #[async_trait]
        impl Web for Endless {
            async fn send(&self, req: Req) -> Result<crate::resolver::web::Resp, String> {
                let u = Url::parse(&req.url).unwrap();
                let off: usize = u.query_pairs().find(|(k, _)| k == "offset").and_then(|(_, v)| v.parse().ok()).unwrap_or(0);
                let body = format!(r#"{{"status":200,"body":{{"name":"Huge","count":{{"files":999999,"folders":0}},"list":[{{"kind":"file","weblink":"h/{off}","name":"f{off}.bin","size":1}}]}}}}"#);
                Ok(crate::resolver::web::Resp { status: 200, url: req.url, headers: vec![], body: body.into_bytes(), cut: false })
            }
            fn cookie(&self, _: &str, _: &str) -> Option<String> { None }
            fn set_cookie(&self, _: &str, _: &str, _: &str) {}
            fn cookie_header(&self, _: &str) -> Option<String> { None }
            fn user_agent(&self, _: &str) -> String { String::new() }
        }
        let capped = MailRu.list(&Endless, &Url::parse("https://cloud.mail.ru/public/h/1").unwrap(), None).await.unwrap();
        assert_eq!(capped.files.len(), MAX_PAGES);
        assert!(capped.notes.iter().any(|n| n.contains(&format!("Only the first {MAX_PAGES} files"))));
    }
}
