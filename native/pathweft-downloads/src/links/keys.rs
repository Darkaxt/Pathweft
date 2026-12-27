//! HOST-17: the keys of Mega's files on their way from links.json to the engine, and the waits its file servers want.

use super::{Handed, Links, Source, Store, Work, session_file};
use crate::mega::crypt::FileKey;
use crate::mega::link::{MegaLink, parse};
use crate::modules::byparr::http_status;
use crate::resolver::text::SizePrecision;
use aria2_core::request::request_group::GroupId;
use aria2_core::util::pathweft_crypt::{self, Cipher};
use serde_json::{Map, Value, json};
use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::Arc;

/// The engine's mark for a download it must not write without a key.
pub(super) const MARK: &str = "pathweft-encrypted";

/// A key beside its page in links.json, as a link has it. One that is damaged is none: the rest of the list stays.
pub(super) mod stored {
    use super::{FileKey, Value};
    use serde::{Deserialize, Deserializer, Serializer};

    pub fn serialize<S: Serializer>(key: &Option<FileKey>, s: S) -> Result<S::Ok, S::Error> {
        match key {
            Some(key) => s.serialize_some(&key.encode()),
            None => s.serialize_none(),
        }
    }

    pub fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<Option<FileKey>, D::Error> {
        Ok(Value::deserialize(d)?.as_str().and_then(FileKey::parse))
    }
}

fn is_mega(source: &Source) -> bool {
    matches!(source, Source::Host { host, .. } if host == "mega")
}

/// The key a source's file is encrypted with: kept for a file of a folder, in the link itself for others.
pub(super) fn of(source: &Source) -> Option<FileKey> {
    let Source::Host { page, key, .. } = source else { return None };
    if !is_mega(source) {
        return None;
    }
    key.clone().or_else(|| match parse(page)? {
        MegaLink::File(link) => Some(link.key),
        _ => None,
    })
}

/// Every id the engine has, or is about to get, for an encrypted file, with the file's size when it is known.
fn held(s: &Store) -> HashMap<u64, (FileKey, Option<u64>)> {
    let row = |h: &Handed| (h.size, h.size_precision);
    let rows = s.downloads.iter().map(|(gid, h)| (gid, &h.source, row(h)));
    let moving = s.moving.iter().filter_map(|(old, m)| s.downloads.get(old).map(|h| (&m.to, &h.source, row(h))));
    let jobs = s.jobs.iter().filter(|j| !j.gid.is_empty()).filter_map(|j| match &j.work {
        Work::File { source } => Some((&j.gid, source, (j.size, j.size_precision))),
        _ => None,
    });
    // Mega names the size with every address, so none is an empty file and not an unknown size.
    let exact = |(size, precision): (u64, Option<SizePrecision>)| precision.is_none().then_some(size);
    rows.chain(moving).chain(jobs).filter_map(|(gid, source, size)| Some((GroupId::from_hex_string(gid)?.value(), (of(source)?, exact(size))))).collect()
}

fn lend(s: &Store) -> HashSet<u64> {
    let held = held(s);
    for (gid, (key, size)) in &held {
        let (key, nonce, check) = key.parts();
        pathweft_crypt::set(*gid, Arc::new(Cipher::new(&key, nonce, check, *size)));
    }
    held.into_keys().collect()
}

/// Before the engine loads its session: what goes on by itself there needs its key at once.
pub fn lend_keys(downloads_dir: &Path) {
    let raw = session_file::read_there(&downloads_dir.join("links.json")).ok().flatten();
    if let Some(s) = raw.and_then(|raw| serde_json::from_slice::<Store>(&raw).ok()) {
        lend(&s);
    }
}

impl Links {
    /// The engine's table follows the list: called with every change of an id, before the engine is asked.
    pub(super) fn lend_keys(&self) {
        // Held over both, so that an older list cannot follow a newer one.
        let mut before = self.lent.lock().unwrap_or_else(|e| e.into_inner());
        let now = lend(&self.store());
        before.difference(&now).for_each(|gid| pathweft_crypt::forget(*gid));
        *before = now;
    }
}

/// The words for a failure of one of Mega's file servers that passes, and how long to wait: with the limit as long as Mega said, which
/// is `left`, and at least the half hour the reference waits.
pub(super) fn passing(message: &str, source: &Source, left: u64) -> Option<(&'static str, u64)> {
    match http_status(message).filter(|_| is_mega(source))? {
        509 => Some(("Mega's transfer limit is reached", left.max(1800))),
        500 => Some(("Mega has a fault at the moment (500)", 600)),
        503 => Some(("Mega is busy (503)", 300)),
        _ => None,
    }
}

/// A site's limit of connections holds over a larger number set for the download; a smaller one stays. `own` is what the download itself has.
pub(super) fn at_most(o: &mut Map<String, Value>, own: &Map<String, Value>, connections: Option<u8>) {
    let Some(most) = connections.map(|n| u32::from(n).max(1)) else { return };
    for name in ["max-connection-per-server", "split"] {
        let set = |o: &Map<String, Value>| o.get(name)?.as_str()?.parse::<u32>().ok();
        let n = set(own).or_else(|| set(o)).unwrap_or(most).clamp(1, most);
        // HOST-13: one connection asks once.
        if n == 1 {
            o.insert("use-head".into(), json!("false"));
        }
        o.insert(name.into(), json!(n.to_string()));
    }
}

#[cfg(test)]
#[path = "keys_tests.rs"]
mod tests;
