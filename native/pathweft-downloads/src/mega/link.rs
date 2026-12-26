//! The forms of MEGA's public links.

use super::crypt::{FileKey, FolderKey};
use std::fmt;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum MegaLink {
    File(FileLink),
    Folder(FolderLink),
    /// A MEGA link that cannot work, so nothing is asked for it.
    Refused(Refusal),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FileLink {
    pub id: String,
    pub key: FileKey,
    /// The shared folder the file is in: MEGA then wants its id with every request.
    pub folder: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FolderLink {
    pub id: String,
    pub key: FolderKey,
    /// The one file or subfolder inside that the link is about.
    pub node: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Refusal {
    NoKey,
    KeyLength,
    Id,
}

impl fmt::Display for Refusal {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::NoKey => "The Mega link has no key; copy the whole link with the part after #",
            Self::KeyLength => "The key in the Mega link is incomplete or damaged",
            Self::Id => "The Mega link is incomplete or damaged",
        })
    }
}

/// None for anything but a link to a file or folder of MEGA.
pub fn parse(text: &str) -> Option<MegaLink> {
    let (scheme, rest) = text.trim().split_once("://")?;
    if !scheme.eq_ignore_ascii_case("https") && !scheme.eq_ignore_ascii_case("http") {
        return None;
    }
    let (host, rest) = rest.split_once('/')?;
    let host = host.to_ascii_lowercase();
    if !matches!(host.strip_prefix("www.").unwrap_or(&host), "mega.nz" | "mega.co.nz") {
        return None;
    }
    let rest = rest.replace("%21", "!").replace("%20", "");
    if let Some(old) = rest.strip_prefix("#F!") {
        let mut parts = old.split('!').map(run);
        let (id, key, node) = (parts.next()?, parts.next().unwrap_or(""), parts.next().filter(|n| !n.is_empty()));
        return folder(id, key, node);
    }
    if let Some(old) = rest.strip_prefix("#!") {
        let mut parts = old.split('!').map(run);
        return file(parts.next()?, parts.next().unwrap_or(""));
    }
    let (kind, rest) = rest.split_once('/')?;
    let (id, rest) = rest.split_once('#').unwrap_or((rest, ""));
    let (id, key) = (run(id), run(rest));
    match kind.to_ascii_lowercase().as_str() {
        "file" | "embed" => file(id, key),
        "folder" => folder(id, key, inside(rest[key.len()..].trim_start_matches('='))),
        _ => None,
    }
}

/// `/file/<node>` or `/folder/<node>` after the key.
fn inside(rest: &str) -> Option<&str> {
    let (kind, node) = rest.strip_prefix('/')?.split_once('/')?;
    let known = kind.eq_ignore_ascii_case("file") || kind.eq_ignore_ascii_case("folder");
    Some(run(node)).filter(|n| known && !n.is_empty())
}

/// The characters an id or a key has; what a page or an application put behind them is dropped.
fn run(text: &str) -> &str {
    let end = text.find(|c: char| !c.is_ascii_alphanumeric() && c != '-' && c != '_').unwrap_or(text.len());
    &text[..end]
}

fn is_id(id: &str) -> bool {
    id.len() == 8
}

fn file(id: &str, key: &str) -> Option<MegaLink> {
    if id.is_empty() {
        return None;
    }
    Some(match FileKey::parse(key) {
        _ if !is_id(id) => MegaLink::Refused(Refusal::Id),
        _ if key.is_empty() => MegaLink::Refused(Refusal::NoKey),
        None => MegaLink::Refused(Refusal::KeyLength),
        Some(key) => MegaLink::File(FileLink { id: id.into(), key, folder: None }),
    })
}

fn folder(id: &str, key: &str, node: Option<&str>) -> Option<MegaLink> {
    if id.is_empty() {
        return None;
    }
    Some(match FolderKey::parse(key) {
        _ if !is_id(id) || node.is_some_and(|n| !is_id(n)) => MegaLink::Refused(Refusal::Id),
        _ if key.is_empty() => MegaLink::Refused(Refusal::NoKey),
        None => MegaLink::Refused(Refusal::KeyLength),
        Some(key) => MegaLink::Folder(FolderLink { id: id.into(), key, node: node.map(str::to_string) }),
    })
}
