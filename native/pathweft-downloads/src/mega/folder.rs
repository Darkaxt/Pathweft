//! What is in a shared folder.

use super::MegaError;
use super::api::{self, Http};
use super::crypt::{FileKey, FolderKey};
use super::link::{FileLink, FolderLink};
use crate::resolver::text::safe_name;
use serde_json::{Value, json};
use std::collections::HashMap;

/// Deeper than any path Windows takes; it also ends a list whose folders lie in each other.
const DEEPEST: usize = 256;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Listing {
    /// The linked folder's name; None for a link to one file in a folder.
    pub name: Option<String>,
    pub files: Vec<FolderFile>,
    /// Files of the linked folder whose key, name or size could not be read.
    pub skipped: usize,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FolderFile {
    pub node: String,
    /// The folders between the linked one and the file, outermost first; like the name, each is one Windows takes.
    pub path: Vec<String>,
    pub name: String,
    pub size: u64,
    pub key: FileKey,
}

impl FolderFile {
    /// What `api::file_info` and `api::address` take; `folder` is the id in the folder's link.
    pub fn link(&self, folder: &str) -> FileLink {
        FileLink { id: self.node.clone(), key: self.key.clone(), folder: Some(folder.into()) }
    }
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

pub async fn list(http: &dyn Http, link: &FolderLink) -> Result<Listing, MegaError> {
    let answer = api::ask(http, Some(&link.id), json!({ "a": "f", "c": 1, "r": 1, "ca": 1 })).await?;
    let nodes = answer.body["f"].as_array().or_else(|| answer.body.pointer("/a/0/t/f")?.as_array());
    let nodes = nodes.ok_or_else(|| answer.lacks("Mega sent no list of files"))?;
    let mut folders = HashMap::new();
    let mut order = Vec::new();
    let mut files = Vec::new();
    let mut fits = false;
    for node in nodes {
        let id = node["h"].as_str().unwrap_or_default().to_string();
        let parent = node["p"].as_str().unwrap_or_default().to_string();
        match api::number(&node["t"]) {
            Some(0) => {
                let opened = open_file(node, &link.key);
                fits |= opened.is_some();
                files.push(File { node: id, parent, opened });
            }
            Some(1) => {
                let name = open_folder(node, &link.key);
                fits |= name.is_some();
                // Without its name the folder still holds its files together.
                let name = name.unwrap_or_else(|| safe_name(&id));
                order.push(id.clone());
                folders.insert(id, Folder { parent, name });
            }
            _ => {}
        }
    }
    if !fits && !(files.is_empty() && folders.is_empty()) {
        return Err(MegaError::WrongKey);
    }
    // The shared folder itself is the one whose parent is not in the list.
    let top = order.iter().find(|id| !folders.contains_key(&folders[*id].parent));
    select(link.node.as_deref(), top.map(String::as_str), &folders, files)
}

fn select(node: Option<&str>, top: Option<&str>, folders: &HashMap<String, Folder>, files: Vec<File>) -> Result<Listing, MegaError> {
    let start = node.or(top);
    let mut listing = Listing { name: start.and_then(|s| folders.get(s)).map(|f| f.name.clone()), files: Vec::new(), skipped: 0 };
    let one = node.filter(|n| !folders.contains_key(*n));
    if one.is_some_and(|n| files.iter().all(|f| f.node != n)) {
        return Err(MegaError::Gone);
    }
    for file in files {
        let path = match one {
            Some(n) if file.node == n => Vec::new(),
            Some(_) => continue,
            None => match path_from(start, &file.parent, folders) {
                Some(path) => path,
                // Not under the linked subfolder. In a link to the whole folder a lost parent does not lose the file.
                None if node.is_some() => continue,
                None => Vec::new(),
            },
        };
        match file.opened {
            Some((name, size, key)) => listing.files.push(FolderFile { node: file.node, path, name, size, key }),
            None => listing.skipped += 1,
        }
    }
    Ok(listing)
}

/// The names of the folders from `start` (left out) down to `folder`; None when `folder` is not under `start`.
fn path_from(start: Option<&str>, folder: &str, folders: &HashMap<String, Folder>) -> Option<Vec<String>> {
    let mut path = Vec::new();
    let mut at = folder;
    while path.len() < DEEPEST {
        if Some(at) == start {
            path.reverse();
            return Some(path);
        }
        let folder = folders.get(at)?;
        path.push(folder.name.clone());
        at = &folder.parent;
    }
    None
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
