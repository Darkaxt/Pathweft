//! What is in a shared folder.

use super::MegaError;
use super::api::{self, Http};
use super::nodes::{self, Lists, Nodes};
use super::crypt::{FileKey, FolderKey};
use super::link::FolderLink;
use crate::resolver::text::{numbered, safe_name};
use serde_json::Value;
use std::collections::{HashMap, HashSet};
use std::sync::Arc;
use std::time::Duration;

/// Deeper than any path Windows takes.
const DEEPEST: usize = 256;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Listing {
    /// The linked folder's name; None for a link to one file in a folder.
    pub name: Option<String>,
    pub files: Vec<FolderFile>,
    /// Files of the linked folder whose key, name or size could not be read.
    pub skipped: usize,
    /// Why this is the whole shared folder and not the place in it that the link names.
    pub instead: Option<String>,
    /// False: MEGA may have a newer list.
    pub newest: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FolderFile {
    pub node: String,
    /// The folders between the linked one and the file, outermost first; like the name, each is one Windows takes, and no two files of the
    /// linked folder have the same path and name.
    pub path: Vec<String>,
    pub name: String,
    pub size: u64,
    pub key: FileKey,
}

struct Folder {
    parent: String,
    name: String,
}

struct File {
    node: String,
    parent: String,
    /// None when the file cannot be read.
    opened: Option<(String, u64, FileKey)>,
}

/// One question for a folder with the keys it may have, the likeliest first; gives the number of the key that opens it. `kept`: the lists of
/// the last minutes, and how old one may be.
pub async fn list(http: &dyn Http, links: &[FolderLink], kept: Option<(&Arc<Lists>, Duration)>) -> Result<(usize, Listing), MegaError> {
    let link = links.first().ok_or(MegaError::WrongKey)?;
    let Nodes { list: nodes, newest } = match kept {
        Some((lists, keep)) => lists.nodes(http, &link.id, keep).await?,
        None => nodes::ask(http, &link.id).await?,
    };
    let opens = |link: &FolderLink| nodes.iter().any(|n| is(n, 0) && open_file(n, &link.key).is_some() || is(n, 1) && open_folder(n, &link.key).is_some());
    let empty = !nodes.iter().any(|n| is(n, 0) || is(n, 1));
    let fits = links.iter().position(|link| empty || opens(link)).ok_or(MegaError::WrongKey)?;
    let link = &links[fits];
    let place = link.node.as_deref();
    let mut listing = match part(&nodes, link, place) {
        // MEGA-R6, as the reference does: what else is there is offered.
        Err(MegaError::Gone) if place.is_some() => whole(&nodes, link, "What this link leads to is no longer in the shared folder").ok_or(MegaError::Gone)?,
        Ok(l) if place.is_some() && l.files.is_empty() && l.skipped == 0 => whole(&nodes, link, "The folder this link leads to is empty").unwrap_or(l),
        listing => listing?,
    };
    listing.newest = newest;
    Ok((fits, listing))
}

fn is(node: &Value, kind: u64) -> bool {
    api::number(&node["t"]) == Some(kind)
}

/// Everything in the shared folder in place of what the link names; None when there is nothing.
fn whole(nodes: &[Value], link: &FolderLink, why: &str) -> Option<Listing> {
    let listing = part(nodes, link, None).ok().filter(|l| !l.files.is_empty())?;
    Some(Listing { instead: Some(format!("{why}; this is all that is in it")), ..listing })
}

fn part(nodes: &[Value], link: &FolderLink, place: Option<&str>) -> Result<Listing, MegaError> {
    let mut folders = HashMap::new();
    let mut order = Vec::new();
    let mut files = Vec::new();
    for node in nodes {
        let id = node["h"].as_str().unwrap_or_default().to_string();
        let parent = node["p"].as_str().unwrap_or_default().to_string();
        if is(node, 0) {
            files.push(File { node: id, parent, opened: open_file(node, &link.key) });
        } else if is(node, 1) {
            // Without its name the folder still holds its files together.
            let name = open_folder(node, &link.key).unwrap_or_else(|| safe_name(&id));
            order.push(id.clone());
            folders.insert(id, Folder { parent, name });
        }
    }
    // The shared folder itself is the one whose parent is not in the list.
    let top = order.into_iter().find(|id| !folders.contains_key(&folders[id].parent)).unwrap_or_default();
    select(place, &top, folders, files)
}

fn select(node: Option<&str>, top: &str, mut folders: HashMap<String, Folder>, mut files: Vec<File>) -> Result<Listing, MegaError> {
    let mut listing = Listing { name: None, files: Vec::new(), skipped: 0, instead: None, newest: true };
    if let Some(one) = node.filter(|n| !folders.contains_key(*n)) {
        let file = files.into_iter().find(|f| f.node == one).ok_or(MegaError::Gone)?;
        match file.opened {
            Some((name, size, key)) => listing.files.push(FolderFile { node: file.node, path: Vec::new(), name, size, key }),
            None => listing.skipped = 1,
        }
        return Ok(listing);
    }
    let start = node.unwrap_or(top);
    let mut under = HashMap::from([(start.to_string(), true)]);
    if node.is_none() {
        // A lost parent does not lose the file: it lies in the shared folder itself.
        files.iter_mut().filter(|f| !is_under(&f.parent, &folders, &mut under)).for_each(|f| f.parent = top.to_string());
    } else {
        files.retain(|f| is_under(&f.parent, &folders, &mut under));
    }
    folders.retain(|id, _| under.get(id).copied().unwrap_or(false));
    apart(start, &mut folders, &mut files);
    listing.name = folders.get(start).map(|f| f.name.clone());
    for file in files {
        let Some((name, size, key)) = file.opened else {
            listing.skipped += 1;
            continue;
        };
        match path_from(start, &file.parent, &folders) {
            Some(path) => listing.files.push(FolderFile { node: file.node, path, name, size, key }),
            None => listing.skipped += 1,
        }
    }
    Ok(listing)
}

/// Whether a folder is the linked one or lies in it. `known` holds that one, and gets every folder met on the way, so that each is looked at
/// once however many files it has. Folders that lie in each other are under nothing.
fn is_under(folder: &str, folders: &HashMap<String, Folder>, known: &mut HashMap<String, bool>) -> bool {
    let (mut met, mut at) = (Vec::new(), folder);
    let under = loop {
        if let Some(under) = known.get(at) {
            break *under;
        }
        let Some(folder) = folders.get(at) else { break false };
        known.insert(at.to_string(), false);
        met.push(at);
        at = &folder.parent;
    };
    if under {
        met.into_iter().for_each(|id| _ = known.insert(id.to_string(), true));
    }
    under
}

/// Two names in one folder that Windows takes for the same get a number, files and folders alike. The order is that of the ids, so a
/// file has the same name each time its folder is listed, whatever order MEGA sends.
fn apart(start: &str, folders: &mut HashMap<String, Folder>, files: &mut [File]) {
    let inner = folders.iter_mut().filter(|(id, _)| *id != start).map(|(id, f)| (id.as_str(), f.parent.as_str(), &mut f.name));
    let opened = files.iter_mut().filter_map(|f| Some((f.node.as_str(), f.parent.as_str(), &mut f.opened.as_mut()?.0)));
    let mut all: Vec<_> = inner.chain(opened).collect();
    all.sort_by_key(|(id, _, _)| *id);
    let mut taken = HashSet::new();
    let again: Vec<_> = all.into_iter().filter(|(_, parent, name)| !taken.insert((*parent, name.to_lowercase()))).collect();
    let mut last = HashMap::new();
    for (_, parent, name) in again {
        let n = last.entry((parent, name.to_lowercase())).or_insert(1);
        *name = loop {
            *n += 1;
            let other = numbered(name, *n);
            if taken.insert((parent, other.to_lowercase())) {
                break other;
            }
        };
    }
}

/// The names of the folders from `start` (left out) down to `folder`, which is under it; None when there are too many.
fn path_from(start: &str, folder: &str, folders: &HashMap<String, Folder>) -> Option<Vec<String>> {
    let mut path = Vec::new();
    let mut at = folder;
    while at != start {
        let folder = folders.get(at).filter(|_| path.len() < DEEPEST)?;
        path.push(folder.name.clone());
        at = &folder.parent;
    }
    path.reverse();
    Some(path)
}

/// The keys of a node, each after its owner: `<owner>:<key>/<owner>:<key>`. The reference takes the last one, so it comes first.
fn keys<'a>(node: &'a Value, key: &'a FolderKey) -> impl Iterator<Item = Vec<u8>> + 'a {
    let coded = node["k"].as_str().unwrap_or_default();
    coded.rsplit('/').filter_map(move |pair| key.open(pair.rsplit(':').next()?))
}

fn open_file(node: &Value, key: &FolderKey) -> Option<(String, u64, FileKey)> {
    let size = api::number(&node["s"])?;
    let coded = node["a"].as_str()?;
    keys(node, key).find_map(|bytes| {
        let key = FileKey::from_bytes(&bytes)?;
        let name = api::name(coded, &key.cipher()).ok()?;
        Some((name, size, key))
    })
}

fn open_folder(node: &Value, key: &FolderKey) -> Option<String> {
    let coded = node["a"].as_str()?;
    keys(node, key).find_map(|bytes| api::name(coded, &FolderKey::from_bytes(&bytes)?.cipher()).ok())
}
