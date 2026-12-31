//! Pathweft #971: the places on the disk that the files of a torrent have taken. A file at any other place is somebody else's, until
//! it is settled what becomes of it.

use std::collections::{BTreeSet, HashMap};
use std::path::{Path, PathBuf};

use super::{DownloadResult, RequestGroup};
use crate::util::rwlock_ext::RwLockRecover;

const PLACES: &str = "pathweft-file-places";

/// What is kept of a place. Only whether two are the same is ever asked, and a torrent can have many thousand files.
fn key_of(path: &Path) -> u64 {
    let text = path.to_string_lossy().replace('/', "\\").to_lowercase();
    text.bytes().fold(0xcbf2_9ce4_8422_2325, |hash, byte| {
        (hash ^ u64::from(byte)).wrapping_mul(0x0100_0000_01b3)
    })
}

/// The place these lines give the file `number`, from 1.
fn place_in(lines: &str, number: usize) -> Option<String> {
    let places = crate::config::parse_file_places(lines).ok()?;
    places.into_iter().find_map(|(index, path)| (index == number).then_some(path))
}

/// The lines with this place of the file `number`.
fn with_place(lines: &str, number: usize, place: &str) -> String {
    let of_it = |line: &str| {
        line.split_once('=').and_then(|(n, _)| n.trim().parse::<usize>().ok()) == Some(number)
    };
    let others = lines.lines().filter(|line| !line.trim().is_empty() && !of_it(line));
    others.map(str::to_string).chain([format!("{number}={place}")]).collect::<Vec<_>>().join("\n")
}

impl RequestGroup {
    pub(crate) fn knows_own_places(&self) -> bool {
        self.carried.recover().own_places.is_some()
    }

    /// `there`: the files a download has at its places that an earlier version began. That one kept no list of them.
    pub(crate) fn know_own_places(&self, there: impl Iterator<Item = (usize, PathBuf)>) {
        let places = there.map(|(index, path)| (index, key_of(&path))).collect();
        self.carried.recover_mut().own_places.get_or_insert(places);
    }

    pub(crate) fn is_own_place(&self, index: usize, path: &Path) -> bool {
        let carried = self.carried.recover();
        let places = carried.own_places.as_ref();
        places.is_some_and(|places| places.get(&index) == Some(&key_of(path)))
    }

    /// The file is written at `real` from now on. `asked`: where it was to go; when that has changed since, the next look at the
    /// places follows. `own`: nobody else has anything there.
    pub(crate) fn file_is_at(&mut self, index: usize, asked: &Path, real: &Path, own: bool) {
        {
            let mut carried = self.carried.recover_mut();
            carried.refused.remove(&index);
            if own {
                carried.own_places.get_or_insert_default().insert(index, key_of(real));
            }
        }
        if asked == real {
            return;
        }
        let place = real.to_string_lossy().into_owned();
        let of_asked = |lines: &str| {
            place_in(lines, index + 1).is_some_and(|path| Path::new(&path) == asked)
        };
        if let Ok(mut pending) = self.pending_options.write()
            && let Some(lines) = pending.get(PLACES).and_then(|value| value.as_str())
            && of_asked(lines)
        {
            let lines = with_place(lines, index + 1, &place);
            pending.insert(PLACES.into(), lines.into());
        }
        let still = self.get_download_context().is_some_and(|context| {
            let file = context.get_file_entries().get(index);
            file.filter(|file| Path::new(&file.effective_path()) == asked)
                .map(|file| file.set_path_live(place.clone()))
                .is_some()
        });
        if !still {
            return;
        }
        if index == 0 {
            self.set_resolved_output_path(place.clone());
        }
        let lines = self.options.pathweft_file_places.as_deref().unwrap_or_default();
        let lines = with_place(lines, index + 1, &place);
        if let Some(snapshot) = &mut self.option_snapshot {
            snapshot.insert(PLACES.into(), lines.clone().into());
        }
        std::sync::Arc::make_mut(&mut self.options).pathweft_file_places = Some(lines);
    }

    /// Another file is at the place of this one and stays. The error lasts until the place is looked at again.
    pub(crate) fn refuse_file(&self, index: usize, error: String) {
        let mut errors = self.bt_file_errors.recover_mut();
        let mut carried = self.carried.recover_mut();
        carried.refused.insert(index);
        carried.unplaced.entry(index).or_default();
        errors.insert(index, error);
    }

    /// Its place is its own.
    pub(crate) fn allow_file(&self, index: usize) {
        self.carried.recover_mut().refused.remove(&index);
    }

    pub(crate) fn refused_files(&self) -> BTreeSet<usize> {
        self.carried.recover().refused.clone()
    }

    /// Before all places are looked at anew.
    pub(crate) fn forget_refused(&self) {
        self.carried.recover_mut().refused.clear();
        self.clear_bt_file_errors();
    }

    /// Whether what is at the place of this file, from 0, is of this download. What is not must not be deleted with it.
    pub fn is_file_claimed(&self, index: usize) -> bool {
        if !self.is_torrent() {
            return true;
        }
        if !self.knows_own_places() {
            return self.has_pieces() && !self.unplaced_files().contains_key(&index);
        }
        self.get_download_context().is_some_and(|context| {
            let file = context.get_file_entries().get(index);
            file.is_some_and(|file| self.is_own_place(index, Path::new(&file.effective_path())))
        })
    }

    /// #974: the chosen files, from 0, that the changes give another place which the command that runs cannot bring them to, each with
    /// the place it has: the writer of a torrent with one file cannot be moved, and one that only shares looks at no places. Such a
    /// change waits for a start of its own, and until then the known place is told.
    pub(crate) fn files_that_need_a_start(
        &self,
        changes: &HashMap<String, serde_json::Value>,
    ) -> Vec<(usize, String)> {
        let places = changes
            .get(PLACES)
            .and_then(|value| value.as_str())
            .and_then(|lines| crate::config::parse_file_places(lines).ok());
        let (Some(places), Some(context)) = (places, self.get_download_context()) else {
            return Vec::new();
        };
        let written = self.is_being_written();
        if !written && self.num_commands() == 0 || written && !self.has_one_file(&context) {
            return Vec::new();
        }
        let files = context.get_file_entries();
        let moved = places.into_iter().filter_map(|(number, new)| {
            let index = number.checked_sub(1)?;
            let file = files.get(index).filter(|file| file.is_requested())?;
            let old = file.effective_path();
            (Path::new(&old) != Path::new(&new)).then_some((index, old))
        });
        moved.collect()
    }

    /// Pieces can still arrive at the old places until the command has ended.
    pub(crate) fn files_move_at_start(&self, moved: Vec<(usize, String)>) {
        let mut carried = self.carried.recover_mut();
        for (index, old) in moved {
            carried.unplaced.entry(index).or_default().from.get_or_insert(old.into());
        }
    }

    #[cfg(feature = "bittorrent")]
    fn has_one_file(&self, context: &crate::download::DownloadContext) -> bool {
        use crate::download::{BtFileMode, ContextAttributeType, TorrentAttribute};
        context
            .get_attribute(ContextAttributeType::BitTorrent)
            .and_then(|value| value.downcast_ref::<TorrentAttribute>())
            .is_some_and(|torrent| matches!(torrent.mode, BtFileMode::Single))
    }

    #[cfg(not(feature = "bittorrent"))]
    fn has_one_file(&self, _context: &crate::download::DownloadContext) -> bool {
        false
    }
}

impl DownloadResult {
    /// See `RequestGroup::is_file_claimed`.
    pub fn is_file_claimed(&self, file: &super::download_result::FileEntry) -> bool {
        if self.info_hash.is_empty() {
            return true;
        }
        let Some(index) = file.index.checked_sub(1) else { return false };
        match &self.carried().own_places {
            Some(places) => places.get(&index) == Some(&key_of(Path::new(&file.path))),
            None => file.completed_length > 0 && !self.carried().unplaced.contains_key(&index),
        }
    }

    /// The files an earlier version has written at their places.
    pub(super) fn written_places(&self) -> Option<std::collections::BTreeMap<usize, u64>> {
        let written = self.files.iter().filter(|file| file.selected && self.is_file_claimed(file));
        let places: std::collections::BTreeMap<usize, u64> = written
            .filter_map(|file| Some((file.index.checked_sub(1)?, key_of(Path::new(&file.path)))))
            .collect();
        (!places.is_empty()).then_some(places)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_place_is_known_by_any_spelling_and_replaced_in_its_line() {
        assert_eq!(key_of(Path::new("D:/A/b.bin")), key_of(Path::new("d:\\a\\B.bin")));
        assert_ne!(key_of(Path::new("D:/A/b.bin")), key_of(Path::new("D:/A/b.1.bin")));
        assert_eq!(with_place("1=D:/a\n12=D:/c", 1, "D:/a.1"), "12=D:/c\n1=D:/a.1");
        assert_eq!(with_place("", 2, "D:/b"), "2=D:/b");
    }
}
