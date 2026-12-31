//! Pathweft #971: the places on the disk that the files of a torrent have taken. A file at any other place is somebody else's, until
//! it is settled what becomes of it.

use std::collections::{BTreeSet, HashMap};
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};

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

/// What a file looked like when nothing of its download wrote to it any more.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub(super) struct Seen {
    length: u64,
    written: u64,
    made: u64,
}

impl Seen {
    fn of(path: &Path) -> Option<Self> {
        let file = std::fs::metadata(path).ok().filter(|file| file.is_file())?;
        let number = |time: std::io::Result<SystemTime>| {
            let since = time.ok().and_then(|time| time.duration_since(UNIX_EPOCH).ok());
            since.map_or(0, |since| since.as_nanos() as u64)
        };
        Some(Self { length: file.len(), written: number(file.modified()), made: number(file.created()) })
    }
}

fn no(value: &bool) -> bool {
    !value
}

/// The place that a file of a torrent has taken.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub(super) struct OwnPlace {
    at: u64,
    /// The whole file lay there already: this download did not write it.
    #[serde(default, skip_serializing_if = "no")]
    found: bool,
    /// Where it was to go, when another file there gave it this name.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    asked: Option<String>,
    /// It was not chosen, or its download had ended: what lies there may be anybody's by now.
    #[serde(default, skip_serializing_if = "no")]
    left: bool,
    /// None while the download has it in its hands, and after a stop without an end.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    seen: Option<Seen>,
}

impl OwnPlace {
    fn is_at(&self, path: &Path) -> bool {
        self.at == key_of(path)
    }

    /// Without reading the file.
    fn is_ours(&self, path: &Path) -> bool {
        self.is_at(path) && (!self.left || self.is_as_seen(path))
    }

    fn is_as_seen(&self, path: &Path) -> bool {
        self.seen.is_some() && self.seen == Seen::of(path)
    }
}

/// Whether what lies at a place is the file of this download.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Ownership {
    Own,
    /// It was, and the file may be another one by now: only its content tells.
    Unproven,
    Foreign,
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

    /// `there`: the files at the places of a download that an earlier version began. That one kept no list of them. `proven`: its
    /// state speaks for this very file.
    pub(crate) fn know_own_places(&self, there: impl Iterator<Item = (usize, PathBuf)>, proven: bool) {
        let place = |path: PathBuf| OwnPlace { at: key_of(&path), left: !proven, ..OwnPlace::default() };
        let places = there.map(|(index, path)| (index, place(path))).collect();
        self.carried.recover_mut().own_places.get_or_insert(places);
    }

    fn of_place<T>(&self, index: usize, ask: impl FnOnce(&OwnPlace) -> T) -> Option<T> {
        self.carried.recover().own_places.as_ref()?.get(&index).map(ask)
    }

    /// The file has taken this place. Whether it still lies there is another question.
    pub(crate) fn has_place(&self, index: usize, path: &Path) -> bool {
        self.of_place(index, |place| place.is_at(path)).unwrap_or(false)
    }

    pub(crate) fn is_own_place(&self, index: usize, path: &Path) -> bool {
        self.of_place(index, |place| place.is_ours(path)).unwrap_or(false)
    }

    /// Before the download takes the file into its hands, or deletes it.
    pub(crate) fn ownership(&self, index: usize, path: &Path) -> Ownership {
        let look = |place: &OwnPlace| match &place.seen {
            _ if !place.is_at(path) => Ownership::Foreign,
            Some(_) if place.is_as_seen(path) => Ownership::Own,
            None if !place.left => Ownership::Own,
            _ => Ownership::Unproven,
        };
        self.of_place(index, look).unwrap_or(Ownership::Foreign)
    }

    /// The whole file lay there before this download.
    pub(crate) fn was_found(&self, index: usize) -> bool {
        self.of_place(index, |place| place.found).unwrap_or(false)
    }

    /// The download writes to it from now on.
    pub(crate) fn hold_place(&self, index: usize) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index)) {
            (place.left, place.seen) = (false, None);
        }
    }

    /// What lies at `path` has turned out to be another file.
    pub(crate) fn lose_place(&self, index: usize, path: &Path) {
        if let Some(places) = &mut self.carried.recover_mut().own_places
            && places.get(&index).is_some_and(|place| place.is_at(path))
        {
            places.remove(&index);
        }
    }

    /// Nothing writes to the file at `path` any more. `left`: nobody has chosen it.
    pub(crate) fn rest_place(&self, index: usize, path: &Path, left: bool) {
        let mut carried = self.carried.recover_mut();
        if let Some(place) = carried.own_places.as_mut().and_then(|all| all.get_mut(&index))
            && place.is_at(path)
        {
            place.left |= left;
            if place.seen.is_none() {
                place.seen = Seen::of(path);
            }
        }
    }

    /// These files are not chosen any more. What the running download still writes is seen by that one.
    pub(super) fn leave_files(&self, files: impl Iterator<Item = (usize, String)>) {
        let written = self.is_being_written();
        for (index, path) in files {
            let mut carried = self.carried.recover_mut();
            if let Some(told) = &mut carried.told {
                told.remove(&index);
            }
            let from = carried.unplaced.get(&index).and_then(|file| file.from.clone());
            if let Some(place) = carried.own_places.as_mut().and_then(|all| all.get_mut(&index)) {
                place.left = true;
                let path = Some(PathBuf::from(path)).into_iter().chain(from).find(|path| place.is_at(path));
                if place.seen.is_none() && !written {
                    place.seen = path.and_then(|path| Seen::of(&path));
                }
            }
        }
    }

    /// See `asked_path` of a result.
    pub fn asked_path(&self, index: usize, path: &str) -> Option<String> {
        self.of_place(index, |place| place.asked.clone().filter(|_| place.is_at(Path::new(path))))?
    }

    /// Somebody asks for another place.
    pub(super) fn forget_asked_path(&self, index: usize) {
        if let Some(place) = self.carried.recover_mut().own_places.as_mut().and_then(|all| all.get_mut(&index)) {
            place.asked = None;
        }
    }

    /// #985: takes this file down as told. False when it was already.
    pub(crate) fn note_told(&self, index: usize) -> bool {
        self.carried.recover_mut().told.get_or_insert_default().insert(index)
    }

    pub(crate) fn forget_told(&self, index: usize) {
        if let Some(told) = &mut self.carried.recover_mut().told {
            told.remove(&index);
        }
    }

    /// `whole`: the files that are whole before the first start here. An earlier version kept no list of those it told.
    pub(crate) fn know_told_files(&self, whole: impl FnOnce() -> BTreeSet<usize>) {
        if self.carried.recover().told.is_none() {
            let whole = whole();
            self.carried.recover_mut().told = Some(whole);
        }
    }

    /// `whole`: the files that are whole as the torrent starts. Gives those that nobody was told of.
    pub(crate) fn untold_files(&self, whole: BTreeSet<usize>) -> BTreeSet<usize> {
        let mut carried = self.carried.recover_mut();
        let told = carried.told.get_or_insert_default();
        let new = whole.difference(told).copied().collect();
        *told = whole;
        new
    }

    /// The file is written at `real` from now on. `asked`: where it was to go; when that has changed since, the next look at the
    /// places follows. `own`: nobody else has anything there. `found`: the whole file was there.
    pub(crate) fn file_is_at(&mut self, index: usize, asked: &Path, real: &Path, own: bool, found: bool) {
        {
            let mut carried = self.carried.recover_mut();
            carried.refused.remove(&index);
            if own {
                let places = carried.own_places.get_or_insert_default();
                let before = places.get(&index).cloned().unwrap_or_default();
                // The name that was asked for first counts, when that file has gone too.
                let first = before.asked.clone().filter(|_| before.is_at(asked));
                let asked = first.or_else(|| (asked != real).then(|| asked.to_string_lossy().into_owned()));
                let found = if before.is_at(real) { before.found } else { found };
                places.insert(index, OwnPlace { at: key_of(real), found, asked, ..OwnPlace::default() });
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
            Some(places) => places.get(&index).is_some_and(|place| place.is_ours(Path::new(&file.path))),
            None => file.completed_length > 0 && !self.carried().unplaced.contains_key(&index),
        }
    }

    /// #971: the place that was asked for, while the file has another name because of a file that was there. `index` from 1.
    pub fn asked_path(&self, index: usize, path: &str) -> Option<String> {
        let place = self.carried().own_places.as_ref()?.get(&index.checked_sub(1)?)?;
        place.asked.clone().filter(|_| place.is_at(Path::new(path)))
    }

    /// The files that a download in its place needs not tell again. An earlier version kept no list of them.
    pub(super) fn told_files(&self) -> BTreeSet<usize> {
        let whole = self.files.iter().filter(|file| self.is_file_delivered(file));
        whole.filter_map(|file| file.index.checked_sub(1)).collect()
    }

    /// The places of a download that goes on after this one. Until then anything can come to lie there.
    pub(super) fn places_left(&self) -> Option<std::collections::BTreeMap<usize, OwnPlace>> {
        let mut places = self.carried().own_places.clone().or_else(|| self.written_places())?;
        places.values_mut().for_each(|place| place.left = true);
        Some(places)
    }

    /// The files an earlier version has written at their places.
    fn written_places(&self) -> Option<std::collections::BTreeMap<usize, OwnPlace>> {
        let written = self.files.iter().filter(|file| file.selected && self.is_file_claimed(file));
        let place = |path: &str| OwnPlace { at: key_of(Path::new(path)), ..OwnPlace::default() };
        let places: std::collections::BTreeMap<usize, OwnPlace> =
            written.filter_map(|file| Some((file.index.checked_sub(1)?, place(&file.path)))).collect();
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
