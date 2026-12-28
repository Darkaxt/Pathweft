//! MEGA-R8: what becomes of a finished file that does not match the check value in its key. The stop rule is that of JDownloader's MegaNz
//! plugin (https://svn.jdownloader.org/projects/jd): not again after the same wrong value twice in a row, nor after three times.

use super::mirrors::folder_and_name;
use super::replacement::Next;
use super::retry::STARTING;
use super::{Handed, Links, Source, Store, Work, keys};
use aria2_core::request::request_group::GroupId;
use aria2_core::util::pathweft_crypt::{self, Wrong};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::path::Path;

const MOST: u32 = 3;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum Choice {
    Keep,
    Delete,
    AgainKeep,
    AgainDelete,
}

impl Choice {
    pub(super) fn of(text: &str) -> Self {
        match text {
            "delete" => Self::Delete,
            "again_keep" => Self::AgainKeep,
            "again_delete" => Self::AgainDelete,
            _ => Self::Keep,
        }
    }

    fn again(self) -> bool {
        matches!(self, Self::AgainKeep | Self::AgainDelete)
    }

    fn deletes(self) -> bool {
        matches!(self, Self::Delete | Self::AgainDelete)
    }
}

/// How often a file was fetched again, and the last wrong value.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Damage {
    times: u32,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    last: String,
}

impl Damage {
    /// A value that is not known, after a restart, is not the same as another.
    fn once_more(&self, value: &str) -> bool {
        self.times < MOST && (value.is_empty() || self.last != value)
    }
}

fn page_of(source: &Source) -> &str {
    match source {
        Source::Host { page, .. } => page,
        _ => "",
    }
}

/// One of several addresses has its next one to go on with, as before.
fn is_damaged(h: &Handed, d: &Value) -> bool {
    d["errorCode"] == "32" && !h.settled() && !h.mirrors.several() && keys::of(&h.source).is_some()
}

fn wrong(d: &Value) -> Option<Wrong> {
    pathweft_crypt::wrong(GroupId::from_hex_string(d["gid"].as_str()?)?.value())
}

fn said(wrong: Option<&Wrong>) -> String {
    wrong.map(|w| hex::encode(w.value)).unwrap_or_default()
}

/// Only the very file that was checked: whatever has its name by now is not touched.
fn remove(file: &Path, wrong: Option<&Wrong>) -> bool {
    let Some(w) = wrong.filter(|w| w.path == file) else { return false };
    let same = std::fs::symlink_metadata(file).is_ok_and(|now| now.is_file() && now.len() == w.length && now.modified().ok() == w.modified);
    same && std::fs::remove_file(file).is_ok()
}

impl Store {
    /// The count of a file that is no longer in the list goes with the next one's.
    fn note_damage(&mut self, page: &str, value: String) {
        let here = |p: &str| {
            let of_job = |w: &Work| matches!(w, Work::File { source } if page_of(source) == p);
            self.downloads.values().any(|h| page_of(&h.source) == p) || self.jobs.iter().any(|j| of_job(&j.work))
        };
        let gone: Vec<String> = self.damaged.keys().filter(|p| !here(p)).cloned().collect();
        gone.iter().for_each(|p| { self.damaged.remove(p); });
        let damage = self.damaged.entry(page.into()).or_default();
        damage.times += 1;
        damage.last = value;
    }
}

impl Links {
    fn damage_choice(&self) -> Choice {
        Choice::of(&self.settings().mega.damaged)
    }

    /// The words for a damaged file that is fetched again in a moment.
    pub(super) fn fetched_again(&self, s: &Store, h: &Handed, d: &Value) -> Option<&'static str> {
        let again = is_damaged(h, d) && self.damage_choice().again();
        (again && s.damaged.get(page_of(&h.source)).cloned().unwrap_or_default().once_more(&said(wrong(d).as_ref()))).then_some(STARTING)
    }

    /// The user starts it again, so it is counted anew.
    pub(super) fn forget_damage(&self, gid: &str) {
        let mut s = self.store();
        if let Some(page) = s.downloads.get(gid).map(|h| page_of(&h.source).to_string()) {
            s.damaged.remove(&page);
        }
    }

    /// None: it is no such failure, or the file stays as it is. Else whether it has to be looked at again.
    pub(super) async fn damaged(&self, gid: &str, d: &Value) -> Option<bool> {
        let choice = self.damage_choice();
        let page = {
            let s = self.store();
            let h = s.downloads.get(gid).filter(|h| choice != Choice::Keep && is_damaged(h, d))?;
            page_of(&h.source).to_string()
        };
        let (dir, name) = folder_and_name(d)?;
        let file = dir.join(&name);
        let wrong = wrong(d);
        let value = said(wrong.as_ref());
        if choice.again() && self.store().damaged.get(&page).cloned().unwrap_or_default().once_more(&value) {
            let Ok(options) = self.kept_options(gid, d).await else { return Some(true) };
            // Counted before anything is taken away; without that on the disk it could go on without end.
            let before = {
                let mut s = self.store();
                let before = s.damaged.clone();
                s.note_damage(&page, value);
                before
            };
            if self.save().is_err() {
                self.store().damaged = before;
                return Some(true);
            }
            tracing::info!("A damaged file is fetched again");
            remove(&file, wrong.as_ref());
            // What could not be taken away stays, and the new one gets a name of its own.
            let name = if file.exists() { self.free_name(&dir, &name).await.ok() } else { Some(name) };
            let Some(name) = name else { return Some(true) };
            return Some(self.back_to_waiting(gid, 0, &dir, &name, options, |_| Next::Restart).await.map_err(|e| tracing::warn!("{e}")).is_err());
        }
        let deleted = choice.deletes() && remove(&file, wrong.as_ref());
        if let Some(h) = self.store().downloads.get_mut(gid) {
            if deleted {
                h.note = "The damaged file was deleted".into();
            }
            h.settle();
        }
        let _ = self.save();
        Some(false)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn it_stops_after_the_same_value_or_three_times() {
        let mut d = Damage::default();
        assert!(d.once_more("aa"));
        d = Damage { times: 1, last: "aa".into() };
        assert!(!d.once_more("aa") && d.once_more("bb") && d.once_more(""));
        d = Damage { times: 2, last: "bb".into() };
        assert!(d.once_more("aa"));
        assert!(!Damage { times: 3, last: "cc".into() }.once_more("dd"));
        assert_eq!([Choice::of("keep"), Choice::of("anything"), Choice::of("again_delete")], [Choice::Keep, Choice::Keep, Choice::AgainDelete]);
    }
}
