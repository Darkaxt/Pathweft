//! Pathweft #733: what a torrent knows of its files beside the pieces: which of them are at their own places, whether a change of
//! the choice has reached the disk, and the web seeds that others bring.

use std::collections::{BTreeMap, HashMap};
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering};

use serde::{Deserialize, Serialize};

use super::{DownloadResult, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

/// A chosen file of which bytes may be somewhere else than at its place: in the part file, or where it was before.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(crate) struct Unplaced {
    /// Where it was when it got another place.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub(crate) from: Option<PathBuf>,
    /// Why it could not be written.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub(super) error: Option<String>,
}

/// Which change of the choice the layout on the disk has, and how many commands write by such a layout.
#[derive(Debug, Default)]
pub(crate) struct LayoutState {
    writers: AtomicUsize,
    applied: AtomicU64,
}

/// Held by a command as long as it can write to the files of the torrent.
pub(crate) struct LayoutInUse(Arc<LayoutState>);

impl Drop for LayoutInUse {
    fn drop(&mut self) {
        self.0.writers.fetch_sub(1, Ordering::AcqRel);
    }
}

impl RequestGroup {
    /// The caller reads the choice and the places after this.
    pub(crate) fn use_layout(&self) -> LayoutInUse {
        self.layout_state.applied.store(self.bt_selection_generation(), Ordering::Release);
        self.layout_state.writers.fetch_add(1, Ordering::AcqRel);
        LayoutInUse(Arc::clone(&self.layout_state))
    }

    pub(crate) fn layout_has(&self, generation: u64) {
        self.layout_state.applied.store(generation, Ordering::Release);
    }

    /// #947: false from an accepted change of files, places or pauses until nothing is written by the old layout any more.
    pub fn is_selection_settled(&self) -> bool {
        self.layout_state.writers.load(Ordering::Acquire) == 0
            || self.layout_state.applied.load(Ordering::Acquire) == self.bt_selection_generation()
    }

    pub(super) fn is_being_written(&self) -> bool {
        self.layout_state.writers.load(Ordering::Acquire) > 0
    }

    pub(crate) fn has_pieces(&self) -> bool {
        self.get_bt_bitfield().is_some_and(|bits| bits.iter().any(|byte| *byte != 0))
    }

    /// Before a file gets another place. `path`: the new one.
    pub(super) fn note_new_place(&self, index: usize, old: String, path: &str) {
        if self.has_pieces() && Path::new(&old) != Path::new(path) {
            let mut carried = self.carried.recover_mut();
            carried.unplaced.entry(index).or_default().from.get_or_insert(old.into());
        }
    }

    /// A file that gets chosen may have its bytes in the part file.
    pub(super) fn note_chosen(&self, indices: impl Iterator<Item = usize>) {
        if self.has_pieces() {
            let mut carried = self.carried.recover_mut();
            for index in indices {
                carried.unplaced.entry(index).or_default();
            }
        }
    }

    pub(crate) fn unplaced_files(&self) -> BTreeMap<usize, Unplaced> {
        self.carried.recover().unplaced.clone()
    }

    /// The bytes that are there of this file are at `path`. One that got another place since then stays noted.
    pub(crate) fn file_is_placed(&self, index: usize, path: &Path) {
        let still = self.get_download_context().is_some_and(|context| {
            context
                .get_file_entries()
                .get(index)
                .is_some_and(|file| file.is_requested() && Path::new(&file.effective_path()) == path)
        }) && !self.pending_options().contains_key("pathweft-file-places");
        if still {
            self.carried.recover_mut().unplaced.remove(&index);
        }
    }

    /// The next start hashes what is there: its files were moved, or belong to a download that had ended.
    pub(crate) fn check_files_at_start(&self) {
        self.carried.recover_mut().check_files = true;
    }

    pub(crate) fn must_check_files(&self) -> bool {
        self.carried.recover().check_files
    }

    pub(crate) fn files_are_checked(&self) {
        self.carried.recover_mut().check_files = false;
    }

    /// Forgets why files could not be written, so that it is tried again. They are not at their places until then.
    pub fn clear_bt_file_errors(&self) {
        let mut errors = self.bt_file_errors.recover_mut();
        let mut carried = self.carried.recover_mut();
        let failed: HashMap<usize, String> =
            errors.extract_if(|index, _| !carried.refused.contains(index)).collect();
        for index in failed.into_keys() {
            carried.unplaced.entry(index).or_default();
        }
    }

    /// #935: whether all bytes of a file with all its pieces are at its own place. `index` from 0.
    pub fn is_file_delivered(&self, index: usize) -> bool {
        self.is_torrent()
            && self.bt_file_error(index).is_none()
            && !self.carried.recover().unplaced.contains_key(&index)
    }

    /// #933: the web seeds another request brings, for the torrent and for each of its files. An address that was taken out of a
    /// file stays out, as it is known already.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn join_web_seeds(&self, seeds: &[String]) {
        use crate::download::{BtFileMode, ContextAttributeType, TorrentAttribute};
        use crate::engine::bittorrent::download::command::file_web_seed_urls;

        if self.is_private_torrent() {
            return;
        }
        let known = self.web_seeds();
        let new: Vec<String> = seeds.iter().filter(|seed| !known.contains(seed)).cloned().collect();
        self.note_web_seeds(&new);
        let new: Vec<String> =
            self.web_seeds().into_iter().filter(|seed| !known.contains(seed)).collect();
        if new.is_empty() {
            return;
        }
        if let Some(context) = self.get_download_context()
            && let Some(torrent) = context
                .get_attribute(ContextAttributeType::BitTorrent)
                .and_then(|value| value.downcast_ref::<TorrentAttribute>())
        {
            let single = matches!(torrent.mode, BtFileMode::Single);
            for (at, file) in context.get_file_entries().iter().enumerate() {
                let path: Vec<String> =
                    file.original_name().split('/').map(str::to_string).collect();
                let there = file.uris();
                let mut urls = file_web_seed_urls(&new, &torrent.name, &path, single);
                urls.retain(|url| !there.contains(url));
                file.change_uris_shared(&[], &urls, None);
                if self.has_changed_uris(at) {
                    self.note_changed_file(at, file);
                }
            }
        }
        self.notify_uri_changed();
    }

    /// #941: goes on with what a download of the same torrent had when it ended, before anybody knows this one.
    #[cfg(feature = "bittorrent")]
    pub(crate) fn go_on_from(&mut self, ended: &DownloadResult) {
        self.join_web_seeds(ended.web_seeds());
        let own = self.carried();
        self.take_over(ended);
        self.note_web_seeds(own.web_seeds());
        if let Some(context) = self.get_download_context() {
            self.apply_changed_files(&context);
        }
        if !self.is_private_torrent() && !ended.attrs.contains_key("pathweftPrivate") {
            let trackers: Vec<String> = ended.own_trackers.iter().flatten().cloned().collect();
            self.append_bt_trackers(&trackers);
        }
        if let Some(mark) = ended.attrs.get("pathweftMark")
            && self.options.pathweft_mark.is_none()
        {
            Arc::make_mut(&mut self.options).pathweft_mark = Some(mark.clone());
            if let Some(snapshot) = &mut self.option_snapshot {
                snapshot.insert("pathweft-mark".into(), mark.clone().into());
            }
        }
        if let Some(listed) = ended.attrs.get("pathweftListed") {
            self.note_listed(listed);
        }
        self.check_files_at_start();
    }

    /// #966: a link list chose these files, besides those that one chose before.
    #[cfg(feature = "bittorrent")]
    pub(super) fn note_listed(&mut self, files: &str) {
        let all = match &self.options.pathweft_listed {
            Some(before) if before != files => format!("{before},{files}"),
            _ => files.to_string(),
        };
        if let Some(snapshot) = &mut self.option_snapshot {
            snapshot.insert("pathweft-listed".into(), all.clone().into());
        }
        Arc::make_mut(&mut self.options).pathweft_listed = Some(all);
    }

    /// Only for one that is in no list yet.
    pub(crate) fn take_id(&mut self, gid: super::GroupId) {
        self.gid = gid;
    }
}

impl DownloadResult {
    /// Why this file, counted from 1, could not be written.
    pub fn file_error(&self, index: usize) -> Option<&str> {
        self.carried().unplaced.get(&index.checked_sub(1)?)?.error.as_deref()
    }

    /// As `pathweftFiles` tells it. A download that is no torrent has delivered its files when it is complete.
    pub fn is_file_delivered(&self, file: &super::download_result::FileEntry) -> bool {
        let whole = file.selected && file.completed_length >= file.length;
        if self.info_hash.is_empty() {
            return whole && matches!(self.status, super::DownloadStatus::Complete);
        }
        whole && file.index > 0 && !self.carried().unplaced.contains_key(&(file.index - 1))
    }

    pub(crate) fn info_hash_keys(&self) -> &[crate::request::request_group_man::InfoHashKey] {
        &self.carried().hashes
    }

    /// An option it had of its own.
    pub(crate) fn own_option(&self, name: &str) -> Option<String> {
        self.option_snapshot()
            .and_then(|all| all.get(name))
            .and_then(super::option_value_to_string)
            .or_else(|| self.options_without_snapshot()?.get(name).cloned())
            .filter(|value| !value.is_empty())
    }
}
