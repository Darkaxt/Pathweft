//! Mega's public files and folders without an account. After JDownloader's hoster/MegaConz.java and decrypter/MegaConz.java; the
//! protocol is in src/mega. The key after # is not sent to Mega.

use super::{Direct, DirectHooks, Host, HostFile, Listing, Refusal};
use crate::mega::api::{self, Http};
use crate::mega::crypt::FileKey;
use crate::mega::link::{FileLink, FolderLink, MegaLink, parse};
use crate::mega::{MegaError, folder};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use serde_json::Value;
use std::sync::Arc;
use url::Url;

/// A folder's list has every file in one answer.
const LARGEST: usize = 256 * 1024 * 1024;

pub struct Mega;

struct Api<'a>(&'a dyn Web);

#[async_trait]
impl Http for Api<'_> {
    async fn post(&self, url: &str, body: Value) -> Result<(u16, Option<u64>, Vec<u8>), String> {
        let body = Body::Raw("text/plain;charset=UTF-8".into(), body.to_string().into_bytes());
        let resp = self.0.send(Req::post(url, body).up_to(LARGEST)).await?;
        if resp.cut {
            return Err("Mega's list of files is too long".into());
        }
        let time_left = resp.header("x-mega-time-left").and_then(|v| v.trim().parse().ok());
        Ok((resp.status, time_left, resp.body))
    }
}

fn refusal(e: MegaError) -> Refusal {
    match e {
        MegaError::Gone => Refusal::Gone,
        MegaError::Limit { seconds } | MegaError::Again { seconds } => Refusal::Retry(u32::try_from(seconds).unwrap_or(u32::MAX), e.to_string()),
        MegaError::WrongKey | MegaError::Other(_) => Refusal::Other(e.to_string()),
    }
}

async fn files_in(api: &Api<'_>, link: &FolderLink) -> Result<Listing, Refusal> {
    let found = folder::list(api, link).await.map_err(refusal)?;
    if found.skipped > 0 {
        tracing::warn!("Mega: {} files of a folder could not be read", found.skipped);
    }
    if found.files.is_empty() {
        return Err(if found.skipped > 0 { "The files of this folder could not be read" } else { "The folder is empty" }.into());
    }
    let start = format!("https://mega.nz/folder/{}#{}/file/", link.id, link.key.encode());
    let files = found.files.into_iter().map(|f| HostFile { page: format!("{start}{}", f.node), name: Some(f.name), size: Some(f.size), folder: f.path, key: Some(f.key), ..Default::default() });
    Ok(Listing { package: found.name, files: files.collect(), ..Default::default() })
}

#[async_trait]
impl Host for Mega {
    fn id(&self) -> &'static str {
        "mega"
    }
    fn name(&self) -> &'static str {
        "Mega"
    }

    /// Also links that cannot work, so that they say why.
    fn takes(&self, url: &Url) -> bool {
        parse(url.as_str()).is_some()
    }

    async fn list(&self, web: &dyn Web, url: &Url, _password: Option<&str>) -> Result<Listing, Refusal> {
        let api = Api(web);
        match parse(url.as_str()).ok_or(Refusal::Gone)? {
            MegaLink::File(link) => {
                let info = api::file_info(&api, &link).await.map_err(refusal)?;
                Ok(Listing::file(url.as_str(), Some(info.name), Some(info.size)))
            }
            MegaLink::Folder(link) => files_in(&api, &link).await,
            MegaLink::Refused(why) => Err(Refusal::Other(why.to_string())),
        }
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        self.direct_keyed(web, page, None, password, None).await
    }

    async fn direct_keyed(&self, web: &dyn Web, page: &Url, key: Option<&FileKey>, _password: Option<&str>, _hooks: Option<Arc<dyn DirectHooks>>) -> Result<Direct, Refusal> {
        let link = match parse(page.as_str()).ok_or(Refusal::Gone)? {
            MegaLink::File(link) => link,
            MegaLink::Folder(FolderLink { id, node, .. }) => match (node, key) {
                (Some(node), Some(key)) => FileLink { id: node, key: key.clone(), folder: Some(id) },
                _ => return Err("This link leads to a folder that could not be opened; add it again to get its files".into()),
            },
            MegaLink::Refused(why) => return Err(Refusal::Other(why.to_string())),
        };
        let address = api::address(&Api(web), &link).await.map_err(refusal)?;
        // Up to ten connections, as the reference opens them.
        Ok(Direct { url: address.url, connections: Some(10), name: address.name, size: Some(address.size), ..Default::default() })
    }
}
