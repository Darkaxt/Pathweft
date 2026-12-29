//! MEGA-R8: what becomes of a finished file that does not match the check value in its key. The stop rule is that of JDownloader's MegaNz
//! plugin (https://svn.jdownloader.org/projects/jd): not again after the same wrong value twice in a row, nor after three times.

use super::mirrors::folder_and_name;
use super::replacement::Next;
use super::retry::STARTING;
use super::{Handed, Links, keys};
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
    pub(super) fn is_empty(&self) -> bool {
        self.times == 0 && self.last.is_empty()
    }

    /// A value that is not known, after a restart, is not the same as another.
    fn once_more(&self, value: &str) -> bool {
        self.times < MOST && (value.is_empty() || self.last != value)
    }

    fn note(&mut self, value: String) {
        self.times += 1;
        self.last = value;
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

/// Only the very file that was checked: opened with DELETE access, not following reparse points, sharing neither write nor delete,
/// compared on that handle and unlinked through it. Any doubt leaves the file untouched.
#[cfg(windows)]
fn remove(file: &Path, wrong: Option<&Wrong>) -> bool {
    use std::fs::File;
    use std::os::windows::ffi::OsStrExt;
    use std::os::windows::io::{AsRawHandle, FromRawHandle};
    use windows_sys::Win32::Foundation::INVALID_HANDLE_VALUE;
    use windows_sys::Win32::Storage::FileSystem::{
        CreateFileW, DELETE, FILE_DISPOSITION_INFO, FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES, FILE_SHARE_READ,
        FileDispositionInfo, OPEN_EXISTING, SetFileInformationByHandle,
    };
    let Some(w) = wrong.filter(|w| w.path == file) else { return false };
    let Some(expected) = w.identity else { return false };
    let wide: Vec<u16> = file.as_os_str().encode_wide().chain(std::iter::once(0)).collect();
    let handle = unsafe {
        CreateFileW(
            wide.as_ptr(),
            DELETE | FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ,
            std::ptr::null(),
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT,
            std::ptr::null_mut(),
        )
    };
    if handle == INVALID_HANDLE_VALUE {
        return false;
    }
    let open = unsafe { File::from_raw_handle(handle as _) };
    if pathweft_crypt::file_identity(&open) != Some(expected) {
        return false;
    }
    let info = FILE_DISPOSITION_INFO { DeleteFile: true };
    unsafe {
        SetFileInformationByHandle(
            open.as_raw_handle() as _,
            FileDispositionInfo,
            &info as *const _ as *const _,
            std::mem::size_of::<FILE_DISPOSITION_INFO>() as u32,
        ) != 0
    }
}

#[cfg(not(windows))]
fn remove(_file: &Path, _wrong: Option<&Wrong>) -> bool {
    false
}

impl Links {
    fn damage_choice(&self) -> Choice {
        Choice::of(&self.settings().mega.damaged)
    }

    /// The words for a damaged file that is fetched again in a moment.
    pub(super) fn fetched_again(&self, h: &Handed, d: &Value) -> Option<&'static str> {
        let again = is_damaged(h, d) && self.damage_choice().again();
        (again && h.damage.once_more(&said(wrong(d).as_ref()))).then_some(STARTING)
    }

    /// The user starts it again, so it is counted anew.
    pub(super) fn forget_damage(&self, gid: &str) {
        if let Some(h) = self.store().downloads.get_mut(gid) {
            h.damage = Damage::default();
        }
    }

    /// None: it is no such failure, or the file stays as it is. Else whether it has to be looked at again.
    pub(super) async fn damaged(&self, gid: &str, d: &Value) -> Option<bool> {
        let choice = self.damage_choice();
        let can_retry = {
            let s = self.store();
            let h = s.downloads.get(gid).filter(|h| choice != Choice::Keep && is_damaged(h, d))?;
            h.damage.clone()
        };
        let (dir, name) = folder_and_name(d)?;
        let file = dir.join(&name);
        let wrong = wrong(d);
        let value = said(wrong.as_ref());
        if choice.again() && can_retry.once_more(&value) {
            let Ok(options) = self.kept_options(gid, d).await else { return Some(true) };
            // Counted before anything is taken away; without that on the disk it could go on without end.
            let before = {
                let mut s = self.store();
                let Some(h) = s.downloads.get_mut(gid) else { return Some(false) };
                let before = h.damage.clone();
                h.damage.note(value);
                before
            };
            if self.save().is_err() {
                if let Some(h) = self.store().downloads.get_mut(gid) {
                    h.damage = before;
                }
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

    #[test]
    fn remove_deletes_only_the_checked_file_and_keeps_a_replacement() {
        let dir = std::env::temp_dir().join(format!("pathweft-dmg-{}", hex::encode(rand::random::<[u8; 6]>())));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("file.bin");
        std::fs::write(&path, b"damaged!").unwrap();
        let identity = pathweft_crypt::file_identity(&std::fs::File::open(&path).unwrap());
        let w = Wrong { value: [1; 8], path: path.clone(), identity };
        // Replace the file with another of the same length before cleanup: it must stay.
        std::fs::remove_file(&path).unwrap();
        std::fs::write(&path, b"restored").unwrap();
        assert!(!remove(&path, Some(&w)));
        assert_eq!(std::fs::read(&path).unwrap(), b"restored");
        // An unchanged file matching the checked handle is removed.
        let id2 = pathweft_crypt::file_identity(&std::fs::File::open(&path).unwrap());
        let w2 = Wrong { value: [2; 8], path: path.clone(), identity: id2 };
        assert!(remove(&path, Some(&w2)));
        assert!(!path.exists());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
