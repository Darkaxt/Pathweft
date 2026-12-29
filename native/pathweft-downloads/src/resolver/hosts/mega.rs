//! Mega's public files and folders; a file's address is asked for with the user's account when there is one. After JDownloader's hoster/MegaConz.java and decrypter/MegaConz.java; the
//! protocol is in src/mega. The key after # is not sent to Mega.

use super::{Direct, DirectHooks, Host, HostFile, Listing, Refusal};
use crate::links::SignedIn;
use crate::mega::api::{self, Http};
use crate::mega::crypt::FileKey;
use crate::mega::link::{self, FileLink, FolderLink, MegaLink, keyed, kept, parse};
use crate::mega::{MegaError, folder};
use crate::resolver::web::{Body, Req, Web};
use async_trait::async_trait;
use serde_json::Value;
use std::sync::Arc;
use url::Url;

pub struct Mega;

pub struct Api<'a>(pub &'a dyn Web);

#[async_trait]
impl Http for Api<'_> {
    async fn post(&self, url: &str, body: Value, most: usize) -> Result<(u16, Option<u64>, Vec<u8>), String> {
        let text = if body.is_null() { Vec::new() } else { body.to_string().into_bytes() };
        let body = Body::Raw("text/plain;charset=UTF-8".into(), text);
        let resp = self.0.send(Req::post(url, body).up_to(most)).await?;
        if resp.cut {
            return Err("Mega's answer is too long".into());
        }
        let time_left = resp.header("x-mega-time-left").and_then(|v| v.trim().parse().ok());
        Ok((resp.status, time_left, resp.body))
    }
}

fn refusal(e: MegaError, user: Option<String>) -> Refusal {
    match e {
        MegaError::Gone => Refusal::Gone,
        MegaError::Limit { seconds } => Refusal::Limit(u32::try_from(seconds).unwrap_or(u32::MAX), e.to_string(), user),
        MegaError::Again { seconds } => Refusal::Retry(u32::try_from(seconds).unwrap_or(u32::MAX), e.to_string()),
        MegaError::WrongKey | MegaError::SignedOut | MegaError::Other(_) => Refusal::Other(e.to_string()),
    }
}

fn files_in(found: folder::Listing, link: &FolderLink) -> Result<Listing, Refusal> {
    if found.skipped > 0 {
        tracing::warn!("Mega: {} files of a folder could not be read", found.skipped);
    }
    if found.files.is_empty() {
        return Err(Refusal::Unusable(if found.skipped > 0 { "The files of this folder could not be read" } else { "The folder is empty" }.into()));
    }
    let start = format!("https://mega.nz/folder/{}#{}/file/", link.id, link.key.encode());
    let files = found.files.into_iter().map(|f| HostFile { page: format!("{start}{}", f.node), name: Some(f.name), size: Some(f.size), folder: f.path, key: Some(f.key), ..Default::default() });
    let files = files.collect();
    let mut notes = Vec::new();
    if let Some(why) = &found.instead {
        notes.push(format!("Mega: {why}. Nothing is chosen."));
    }
    if !found.newest {
        notes.push("Mega: What changed in the folder lately could not be read; this list may not be the newest.".into());
    }
    Ok(Listing { package: found.name, files, unread: found.skipped, unchosen: found.instead.is_some(), notes, ..Default::default() })
}

/// "needs its password" makes the Add box ask.
fn needs_key(why: &str) -> Refusal {
    Refusal::Unusable(format!("{why}. The link needs its password: the key, which is the part after #"))
}

/// The file or the folder this may be, once for each key that has the right form; the link itself says when there is none.
fn candidates(url: &Url, password: Option<&str>) -> Result<(Vec<FileLink>, Vec<FolderLink>), Refusal> {
    let own = parse(url.as_str()).ok_or(Refusal::Gone)?;
    let mut reason = String::new();
    let (mut files, mut folders) = (Vec::new(), Vec::new());
    for link in [Some(own), password.and_then(|typed| keyed(url.as_str(), typed))].into_iter().flatten() {
        match link {
            MegaLink::File(link) => files.push(link),
            MegaLink::Folder(link) => folders.push(link),
            MegaLink::Refused(link::Refusal::Id) => return Err(Refusal::Unusable(link::Refusal::Id.to_string())),
            MegaLink::Refused(why) => reason = why.to_string(),
        }
    }
    files.dedup();
    folders.dedup();
    if files.is_empty() && folders.is_empty() { Err(needs_key(&reason)) } else { Ok((files, folders)) }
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

    fn needs_list(&self, url: &Url, password: Option<&str>) -> bool {
        link::needs_list(url.as_str(), password)
    }

    fn refused(&self, url: &Url, password: Option<&str>) -> Option<Refusal> {
        candidates(url, password).err()
    }

    fn keyed_page(&self, url: &Url, password: Option<&str>) -> Option<String> {
        Some(kept(url.as_str(), password).unwrap_or_else(|| url.to_string()))
    }

    /// The key typed for a link counts only where the link's own is missing or wrong: one is typed for all links of the Add box.
    async fn list(&self, web: &dyn Web, url: &Url, password: Option<&str>) -> Result<Listing, Refusal> {
        let api = Api(web);
        let (files, folders) = candidates(url, password)?;
        // One question answers for both keys.
        let answer = if !files.is_empty() {
            api::file_info(&api, &files).await.map(|(n, info)| Ok(Listing::file(files[n].address(), Some(info.name), Some(info.size))))
        } else {
            folder::list(&api, &folders, web.folder_lists()).await.map(|(n, found)| files_in(found, &folders[n]))
        };
        match answer {
            Ok(listing) => listing,
            Err(e @ MegaError::WrongKey) => Err(needs_key(&e.to_string())),
            Err(e) => Err(refusal(e, None)),
        }
    }

    async fn direct(&self, web: &dyn Web, page: &Url, password: Option<&str>) -> Result<Direct, Refusal> {
        self.direct_keyed(web, page, None, None, password, None).await
    }

    async fn direct_keyed(&self, web: &dyn Web, page: &Url, key: Option<&FileKey>, account: Option<&SignedIn<'_>>, _password: Option<&str>, _hooks: Option<Arc<dyn DirectHooks>>) -> Result<Direct, Refusal> {
        let link = match parse(page.as_str()).ok_or(Refusal::Gone)? {
            MegaLink::File(link) => link,
            MegaLink::Folder(FolderLink { id, node, .. }) => match (node, key) {
                (Some(node), Some(key)) => FileLink { id: node, key: key.clone(), folder: Some(id) },
                _ => return Err("This link leads to a folder that could not be opened; add it again to get its files".into()),
            },
            MegaLink::Refused(why) => return Err(Refusal::Other(why.to_string())),
        };
        let (address, used_user) = match account {
            Some(own) => own.account.address_for(&Api(web), &own.identity, &own.user, &link).await,
            None => api::address(&Api(web), &link, None).await.map(|a| (a, None)).map_err(|e| (e, None)),
        }
        .map_err(|(e, user)| refusal(e, user))?;
        // Up to ten connections, as the reference opens them.
        Ok(Direct { url: address.url, connections: Some(10), name: address.name, size: Some(address.size), with_account: used_user.is_some(), ..Default::default() })
    }
}
