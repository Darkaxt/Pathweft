//! HOST-17: the keys of Mega's files on their way from links.json to the engine, and the waits its file servers want.

use super::{Links, Source, Store, Work, session_file};
use crate::mega::crypt::FileKey;
use crate::mega::link::{MegaLink, parse};
use crate::modules::byparr::http_status;
use aria2_core::request::request_group::GroupId;
use aria2_core::util::pathweft_crypt::{self, Cipher};
use serde_json::Value;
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

/// Every id the engine has, or is about to get, for an encrypted file.
fn held(s: &Store) -> HashMap<u64, FileKey> {
    let rows = s.downloads.iter().map(|(gid, h)| (gid, &h.source));
    let moving = s.moving.iter().filter_map(|(old, m)| Some((&m.to, &s.downloads.get(old)?.source)));
    let jobs = s.jobs.iter().filter(|j| !j.gid.is_empty()).filter_map(|j| match &j.work {
        Work::File { source } => Some((&j.gid, source)),
        _ => None,
    });
    rows.chain(moving).chain(jobs).filter_map(|(gid, source)| Some((GroupId::from_hex_string(gid)?.value(), of(source)?))).collect()
}

fn lend(s: &Store) -> HashSet<u64> {
    let held = held(s);
    for (gid, key) in &held {
        let (key, nonce, check) = key.parts();
        pathweft_crypt::set(*gid, Arc::new(Cipher::new(&key, nonce, check)));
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

/// The words for a failure of one of Mega's file servers that passes, and how long to wait. The time Mega names with its limit does not
/// come through the engine, so it is the half hour the reference waits without one.
pub(super) fn passing(message: &str, source: &Source) -> Option<(&'static str, u64)> {
    match http_status(message).filter(|_| is_mega(source))? {
        509 => Some(("Mega's transfer limit is reached", 1800)),
        503 => Some(("Mega is busy (503)", 300)),
        _ => None,
    }
}

#[cfg(test)]
#[path = "keys_tests.rs"]
mod tests;
