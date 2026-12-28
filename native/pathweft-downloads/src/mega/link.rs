//! The forms of MEGA's public links.

use super::crypt::{FileKey, FolderKey};
use std::borrow::Cow;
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
            Self::NoKey => "The Mega link has no key",
            Self::KeyLength => "The key in the Mega link is incomplete or damaged",
            Self::Id => "The Mega link is incomplete or damaged",
        })
    }
}

impl FileLink {
    /// The link as MEGA's own page writes it.
    pub fn address(&self) -> String {
        format!("https://mega.nz/file/{}#{}", self.id, self.key.encode())
    }
}

/// None for anything but a link to a file or folder of MEGA.
pub fn parse(text: &str) -> Option<MegaLink> {
    read(text)?.judged()
}

/// The same link with the key the user typed for it: the key alone, or a whole link that has it.
pub fn keyed(text: &str, typed: &str) -> Option<MegaLink> {
    Parts { key: typed_key(typed), ..read(text)? }.judged()
}

fn typed_key(typed: &str) -> String {
    match read(typed) {
        Some(other) => other.key,
        None => run(typed.trim().trim_start_matches(['#', '!'])).into(),
    }
}

/// The address without its key, for what others see: the Add box, the list, programs and names. Anything but a link of MEGA is as it was.
pub fn shown(text: &str) -> Cow<'_, str> {
    read(text).map_or(Cow::Borrowed(text), |parts| Cow::Owned(parts.address(false)))
}

/// Whether nothing can be downloaded before Mega has answered for this link: it leads to a folder, or two different keys may be the right one.
pub fn needs_list(text: &str, typed: Option<&str>) -> bool {
    let Some(own) = read(text) else { return false };
    let other = || Some(Parts { key: typed_key(typed?), ..read(text)? }).filter(|other| other.whole() && other.key != own.key);
    own.folder || own.whole() && other().is_some()
}

/// The link to keep: with its own key when that is whole, or else with the typed one.
pub fn kept(text: &str, typed: Option<&str>) -> Option<String> {
    let own = read(text)?;
    if own.whole() {
        return Some(own.address(true));
    }
    let keyed = Parts { key: typed_key(typed?), ..own };
    keyed.whole().then(|| keyed.address(true))
}

/// The ordinary address of a link in one of the forms other programs write: `mega:#!...`, `mega://enc?...`, the old browser extension's.
pub fn web_form(text: &str) -> Option<String> {
    let web = text.get(..4).is_some_and(|s| s.eq_ignore_ascii_case("http"));
    let address = format!("https://mega.nz/{}", tail(text).filter(|_| !web)?);
    parse(&address).map(|_| address)
}

struct Parts {
    folder: bool,
    id: String,
    key: String,
    /// What the link is about inside the folder: `file` or `folder`, and its id.
    node: Option<(&'static str, String)>,
}

impl Parts {
    fn address(&self, with_key: bool) -> String {
        let mut address = format!("https://mega.nz/{}/{}", if self.folder { "folder" } else { "file" }, self.id);
        if with_key {
            address += &format!("#{}", self.key);
        }
        if let Some((kind, node)) = &self.node {
            address += &format!("/{kind}/{node}");
        }
        address
    }

    fn whole(&self) -> bool {
        matches!(self.judged(), Some(MegaLink::File(_) | MegaLink::Folder(_)))
    }

    fn judged(&self) -> Option<MegaLink> {
        if self.folder { folder(&self.id, &self.key, self.node.as_ref().map(|(_, node)| node.as_str())) } else { file(&self.id, &self.key) }
    }
}

fn read(text: &str) -> Option<Parts> {
    let rest = tail(text)?;
    if let Some(old) = rest.strip_prefix("#F!") {
        let mut parts = old.split('!').map(|p| run(p).to_string());
        return Some(Parts { folder: true, id: parts.next()?, key: parts.next().unwrap_or_default(), node: parts.next().filter(|n| !n.is_empty()).map(|n| ("folder", n)) });
    }
    if let Some(old) = rest.strip_prefix("#!") {
        let mut parts = old.split('!').map(|p| run(p).to_string());
        return Some(Parts { folder: false, id: parts.next()?, key: parts.next().unwrap_or_default(), node: None });
    }
    let (kind, rest) = rest.split_once('/')?;
    // Some pages write `file/!<id>!<key>`.
    let rest = rest.strip_prefix('!').unwrap_or(rest);
    let (before, after) = rest.split_once(['#', '!']).unwrap_or((rest, ""));
    let (id, key) = (run(before).to_string(), run(after).to_string());
    match kind.to_ascii_lowercase().as_str() {
        "file" | "embed" => Some(Parts { folder: false, id, key, node: None }),
        "folder" => {
            // Behind the key, or behind the id when the key comes last or not at all.
            let node = inside(after[key.len()..].trim_start_matches('=')).or_else(|| inside(&before[id.len()..]));
            Some(Parts { folder: true, id, key, node })
        }
        _ => None,
    }
}

/// What a link has behind the site's name.
fn tail(text: &str) -> Option<String> {
    let text = text.trim();
    let after = |start: &str| text.get(..start.len()).filter(|s| s.eq_ignore_ascii_case(start)).map(|_| &text[start.len()..]);
    let rest = if let Some(rest) = after("chrome://mega/content/secure.html") {
        rest.to_string()
    } else if let Some(rest) = after("mega:") {
        let rest = rest.trim_start_matches('/');
        hidden(rest).unwrap_or_else(|| rest.to_string())
    } else {
        let (scheme, rest) = text.split_once("://")?;
        if !scheme.eq_ignore_ascii_case("https") && !scheme.eq_ignore_ascii_case("http") {
            return None;
        }
        let (host, rest) = rest.split_once('/')?;
        let host = host.to_ascii_lowercase();
        if !matches!(host.strip_prefix("www.").unwrap_or(&host), "mega.nz" | "mega.co.nz") {
            return None;
        }
        rest.to_string()
    };
    Some(rest.replace("%21", "!").replace("%23", "#").replace("%20", ""))
}

/// `enc?...`, `enc2?...` and the same with an f for a folder: the link written unreadably, always with the same two keys. After
/// JDownloader's MegaEncDecrypter.
fn hidden(rest: &str) -> Option<String> {
    let (kind, coded) = rest.split_once('?')?;
    let kind = kind.to_ascii_lowercase();
    let (mark, number) = match kind.strip_prefix("fenc") {
        Some(number) => ("#F", number),
        None => ("#", kind.strip_prefix("enc")?),
    };
    if !number.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    let key: &[u8; 32] = if number == "2" {
        b"\xed\x1f\x4c\x20\x0b\x35\x13\x98\x06\xb2\x60\x56\x3b\x3d\x38\x76\xf0\x11\xb4\x75\x0f\x3a\x1a\x4a\x5e\xfd\x0b\xbe\x67\x55\x4b\x44"
    } else {
        b"k1o6Al-1kz?!z05yXXXXXXXXXXXXXXXX"
    };
    let plain = super::crypt::open_link(run(coded), key)?;
    // It begins with the ! before the id.
    plain.starts_with('!').then(|| format!("{mark}{plain}"))
}

/// `/file/<node>` or `/folder/<node>`.
fn inside(rest: &str) -> Option<(&'static str, String)> {
    let (kind, node) = rest.strip_prefix('/')?.split_once('/')?;
    let kind = ["file", "folder"].into_iter().find(|k| kind.eq_ignore_ascii_case(k))?;
    Some((kind, run(node).to_string())).filter(|(_, n)| !n.is_empty())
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
